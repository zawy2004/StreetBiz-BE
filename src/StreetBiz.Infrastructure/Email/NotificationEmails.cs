using System.Globalization;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.Notifications;
using StreetBiz.Infrastructure.Persistence;

namespace StreetBiz.Infrastructure.Email;

/// <summary>
/// The in-app notifications that also deserve a mail. Business code does not send email itself:
/// it writes its Notifications row as before, NotificationPushInterceptor hands the committed rows
/// here, and <see cref="NotificationEmailDispatcher"/> mails the few kinds below to an owner who
/// verified an address and kept email on. A rolled-back change mails nothing.
/// </summary>
public static class NotificationEmailKinds
{
    public const string RegistrationDecision = "ENROLLMENT_STATUS_UPDATE";
    public const string PermitIssued = "PERMIT_ISSUED";
    public const string PermitRejected = "PERMIT_APPLICATION_REJECTED";
    public const string PermitExpiring = "PERMIT_EXPIRING";

    /// <summary>A cheap first filter on the type and the record it points at; the composer decides the rest.</summary>
    public static bool MayMail(PushMessage message) => (message.Type, message.EntityType) switch
    {
        (RegistrationDecision, "BusinessRegistration") => true,
        (PermitIssued, "RentalContract") => true,
        (PermitRejected, "RentalApplication") => true,
        (PermitExpiring, "RentalContract") => true,
        (FinanceNotificationTypes.Fee, "FeeScheduleItem") => true, // a receipt only if an invoice was issued with it
        (FinanceNotificationTypes.Penalty, "Penalty") => true,
        _ => false,
    };
}

public interface INotificationEmailQueue
{
    void Enqueue(IEnumerable<PushMessage> messages);
}

/// <summary>Bounded and lossy on overflow, like the push queue: the in-app notification is the record.</summary>
public sealed class NotificationEmailQueue : INotificationEmailQueue
{
    private readonly Channel<PushMessage> channel = Channel.CreateBounded<PushMessage>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelReader<PushMessage> Reader => channel.Reader;

    public void Enqueue(IEnumerable<PushMessage> messages)
    {
        foreach (var message in messages.Where(NotificationEmailKinds.MayMail))
        {
            channel.Writer.TryWrite(message);
        }
    }
}

/// <summary>A mail ready to send.</summary>
public sealed record ComposedEmail(EmailTemplate Template, string To, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// Turns one notification into a mail, reading the record it is about. Returns null when nothing
/// should be sent: no verified address, email turned off, or not a kind worth a mail after all
/// (a fee reminder rather than a receipt, a registration that is not decided).
/// </summary>
public sealed class NotificationEmailComposer(StreetBizDbContext db, IOptions<EmailSettings> options)
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    private string Site => options.Value.FrontendBaseUrl.TrimEnd('/');

    public async Task<ComposedEmail?> ComposeAsync(PushMessage message, CancellationToken cancellationToken)
    {
        var owner = await db.UserAccounts.AsNoTracking()
            .Where(u => u.user_id == message.UserId)
            .Select(u => new { u.email, u.email_verified_at, u.email_notifications_enabled, u.full_name, u.account_status })
            .SingleOrDefaultAsync(cancellationToken);
        if (owner is null || owner.email is null || owner.email_verified_at is null
            || !owner.email_notifications_enabled || owner.account_status != "ACTIVE"
            || message.EntityId is not { } entityId)
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(owner.full_name) ? "Quý hộ kinh doanh" : owner.full_name;
        var values = message.Type switch
        {
            NotificationEmailKinds.RegistrationDecision => await RegistrationAsync(message.UserId, entityId, cancellationToken),
            NotificationEmailKinds.PermitIssued => await PermitIssuedAsync(message.UserId, entityId, cancellationToken),
            NotificationEmailKinds.PermitRejected => await PermitRejectedAsync(message.UserId, entityId, cancellationToken),
            NotificationEmailKinds.PermitExpiring => await PermitExpiringAsync(message.UserId, entityId, cancellationToken),
            FinanceNotificationTypes.Fee => await FeeReceiptAsync(message, entityId, cancellationToken),
            FinanceNotificationTypes.Penalty => await PenaltyReceiptAsync(message, entityId, cancellationToken),
            _ => null,
        };
        if (values is null)
        {
            return null;
        }

        values.Values["userName"] = name;
        return new ComposedEmail(values.Template, owner.email, values.Values);
    }

    private sealed record Draft(EmailTemplate Template, Dictionary<string, string> Values);

    private async Task<Draft?> RegistrationAsync(long userId, long registrationId, CancellationToken ct)
    {
        var r = await db.BusinessRegistrations.AsNoTracking()
            .Where(x => x.registration_id == registrationId && x.vendor.user_id == userId)
            .Select(x => new { x.registration_id, x.display_name, x.registration_status, x.review_decision_reason })
            .SingleOrDefaultAsync(ct);
        if (r is null)
        {
            return null; // e.g. the copy of the notification that goes to the ward
        }

        var code = $"HKD-{r.registration_id:D4}";
        var url = $"{Site}/vendor/registrations/{r.registration_id}";
        return r.registration_status switch
        {
            RegistrationStatuses.Approved => Decision(
                $"Hồ sơ {code} đã được phường duyệt", "Hồ sơ đăng ký kinh doanh", r.display_name, code,
                Tone.Approved, "Đã được duyệt",
                "Chúc mừng! Hồ sơ đăng ký hộ kinh doanh của bạn đã được UBND phường duyệt. Bước tiếp theo: chọn một ô vỉa hè và gửi đơn thuê để được cấp giấy phép.",
                null, "Chọn ô vỉa hè", $"{Site}/vendor/slots"),
            RegistrationStatuses.Rejected => Decision(
                $"Hồ sơ {code} chưa được duyệt", "Hồ sơ đăng ký kinh doanh", r.display_name, code,
                Tone.Rejected, "Không được duyệt",
                "UBND phường đã xem xét và chưa duyệt hồ sơ đăng ký hộ kinh doanh của bạn. Bạn có thể nộp hồ sơ mới sau khi khắc phục nội dung dưới đây.",
                r.review_decision_reason, "Xem hồ sơ", url),
            RegistrationStatuses.MoreInformationRequired => Decision(
                $"Hồ sơ {code} cần bổ sung giấy tờ", "Hồ sơ đăng ký kinh doanh", r.display_name, code,
                Tone.MoreInfo, "Cần bổ sung",
                "Cán bộ phường cần bạn bổ sung hoặc chỉnh sửa hồ sơ trước khi xét tiếp. Hãy cập nhật theo yêu cầu dưới đây rồi nộp lại.",
                r.review_decision_reason, "Bổ sung hồ sơ", url),
            _ => null,
        };
    }

    private async Task<Draft?> PermitIssuedAsync(long userId, long contractId, CancellationToken ct)
    {
        var c = await db.RentalContracts.AsNoTracking()
            .Where(x => x.contract_id == contractId && x.vendor.user_id == userId)
            .Select(x => new { x.contract_id, x.slot.slot_code, Street = x.slot.zone.zone_name, x.start_date, x.end_date, x.application.registration.display_name })
            .SingleOrDefaultAsync(ct);
        return c is null
            ? null
            : Decision(
                $"Đã cấp giấy phép vỉa hè ô {c.slot_code}", "Đơn thuê ô vỉa hè", c.display_name, $"Ô {c.slot_code}",
                Tone.Approved, "Đã cấp phép",
                $"UBND phường đã duyệt đơn và cấp giấy phép sử dụng tạm thời vỉa hè cho ô {c.slot_code} ({c.Street}), hiệu lực {Day(c.start_date)} – {Day(c.end_date)}. Hãy đóng kỳ phí đầu tiên và xuất trình mã QR giấy phép khi cán bộ kiểm tra.",
                null, "Xem giấy phép", $"{Site}/vendor/slots/contracts/{c.contract_id}/permit");
    }

    private async Task<Draft?> PermitRejectedAsync(long userId, long applicationId, CancellationToken ct)
    {
        var a = await db.RentalApplications.AsNoTracking()
            .Where(x => x.application_id == applicationId && x.registration.vendor.user_id == userId)
            .Select(x => new { x.application_id, x.slot.slot_code, x.review_decision_reason, x.registration.display_name })
            .SingleOrDefaultAsync(ct);
        return a is null
            ? null
            : Decision(
                $"Đơn thuê ô {a.slot_code} chưa được duyệt", "Đơn thuê ô vỉa hè", a.display_name, $"Ô {a.slot_code}",
                Tone.Rejected, "Không được duyệt",
                $"UBND phường đã từ chối đơn thuê ô {a.slot_code}. Bạn có thể chọn ô khác còn trống và gửi đơn mới.",
                a.review_decision_reason, "Chọn ô khác", $"{Site}/vendor/slots");
    }

    private async Task<Draft?> PermitExpiringAsync(long userId, long contractId, CancellationToken ct)
    {
        var c = await db.RentalContracts.AsNoTracking()
            .Where(x => x.contract_id == contractId && x.vendor.user_id == userId && x.contract_status == ContractStatuses.Active)
            .Select(x => new { x.contract_id, x.slot.slot_code, Street = x.slot.zone.zone_name, x.end_date, x.application.registration.display_name })
            .SingleOrDefaultAsync(ct);
        if (c is null)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, BusinessCalendar.TimeZone));
        var daysLeft = Math.Max(0, c.end_date.DayNumber - today.DayNumber);
        return new Draft(EmailTemplate.PermitExpiring, new Dictionary<string, string>
        {
            ["slotCode"] = c.slot_code,
            ["street"] = c.Street,
            ["shopName"] = c.display_name,
            ["endDate"] = Day(c.end_date),
            ["daysLeft"] = daysLeft.ToString(CultureInfo.InvariantCulture),
            ["ctaUrl"] = $"{Site}/vendor/slots/contracts/{c.contract_id}/renewal",
            ["contractUrl"] = $"{Site}/vendor/slots/contracts/{c.contract_id}",
        });
    }

    private async Task<Draft?> FeeReceiptAsync(PushMessage message, long feeItemId, CancellationToken ct)
    {
        // The payment notification and its invoice are written with the same instant; a reminder
        // about the same instalment has no invoice beside it and mails nothing.
        var sentAt = await SentAt(message, ct);
        var row = await db.Invoices.AsNoTracking()
            .Where(i => i.fee_item_id == feeItemId && i.issued_at == sentAt && i.fee_item!.fee_schedule.contract.vendor.user_id == message.UserId)
            .Select(i => new
            {
                i.invoice_id, i.invoice_number, i.amount, i.issued_at,
                i.fee_item!.due_date,
                i.fee_item.fee_schedule.contract.slot.slot_code,
                Street = i.fee_item.fee_schedule.contract.slot.zone.zone_name,
            })
            .SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var provider = await Provider(p => p.fee_item_id == feeItemId, ct);
        return Receipt("phí thuê ô", row.invoice_id, row.invoice_number, row.amount, row.issued_at, provider,
            $"Phí thuê ô {row.slot_code} ({row.Street}) – kỳ hạn {Day(row.due_date)}");
    }

    private async Task<Draft?> PenaltyReceiptAsync(PushMessage message, long penaltyId, CancellationToken ct)
    {
        var sentAt = await SentAt(message, ct);
        var row = await db.Invoices.AsNoTracking()
            .Where(i => i.penalty_id == penaltyId && i.issued_at == sentAt && i.penalty!.violation.vendor!.user_id == message.UserId)
            .Select(i => new
            {
                i.invoice_id, i.invoice_number, i.amount, i.issued_at,
                Violation = i.penalty!.violation.violation_typeNavigation.description,
                i.penalty.decision_number,
            })
            .SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var provider = await Provider(p => p.penalty_id == penaltyId, ct);
        var detail = string.IsNullOrWhiteSpace(row.decision_number)
            ? $"Tiền phạt: {row.Violation}"
            : $"Tiền phạt theo quyết định {row.decision_number}: {row.Violation}";
        return Receipt("tiền phạt", row.invoice_id, row.invoice_number, row.amount, row.issued_at, provider, detail);
    }

    private async Task<DateTime?> SentAt(PushMessage message, CancellationToken ct) =>
        await db.Notifications.AsNoTracking()
            .Where(n => n.notification_id == message.NotificationId)
            .Select(n => (DateTime?)n.sent_at)
            .SingleOrDefaultAsync(ct);

    private async Task<string> Provider(
        System.Linq.Expressions.Expression<Func<Persistence.ScaffoldedModels.PaymentTransaction, bool>> forItem,
        CancellationToken ct)
    {
        var code = await db.PaymentTransactions.AsNoTracking()
            .Where(forItem)
            .Where(p => p.transaction_status == PaymentStatuses.Success)
            .OrderByDescending(p => p.transaction_id)
            .Select(p => p.provider)
            .FirstOrDefaultAsync(ct);
        return code switch
        {
            "MOMO" => "Ví MoMo",
            "ZALOPAY" => "ZaloPay",
            "PAYOS" => "Chuyển khoản ngân hàng (VietQR)",
            null => "Nộp tại phường",
            _ => code,
        };
    }

    private Draft Receipt(
        string kind, long invoiceId, string invoiceNumber, decimal amount, DateTime issuedAt, string provider, string detail) =>
        new(EmailTemplate.PaymentReceipt, new Dictionary<string, string>
        {
            ["receiptKind"] = kind,
            ["invoiceNumber"] = invoiceNumber,
            ["amount"] = $"{amount.ToString("N0", Vietnamese)} đ",
            ["detail"] = detail,
            ["paidAt"] = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(issuedAt, DateTimeKind.Utc), BusinessCalendar.TimeZone)
                .ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture),
            ["provider"] = provider,
            ["ctaUrl"] = $"{Site}/vendor/finance/invoices/{invoiceId}",
        });

    private enum Tone { Approved, Rejected, MoreInfo }

    private static Draft Decision(
        string subject, string caseLabel, string caseName, string caseCode, Tone tone, string statusLabel,
        string message, string? reason, string ctaLabel, string ctaUrl)
    {
        var (color, background) = tone switch
        {
            Tone.Approved => ("#0A743D", "#E6F6EC"),
            Tone.Rejected => ("#B42318", "#FDECEA"),
            _ => ("#8A3200", "#FFF3E8"),
        };
        return new Draft(EmailTemplate.CaseDecision, new Dictionary<string, string>
        {
            ["subject"] = subject,
            ["headline"] = subject,
            ["caseLabel"] = caseLabel,
            ["caseName"] = caseName,
            ["caseCode"] = caseCode,
            ["statusLabel"] = statusLabel,
            ["statusColor"] = color,
            ["statusBg"] = background,
            ["message"] = message,
            ["reason"] = reason?.Trim() ?? string.Empty,
            ["reasonDisplay"] = string.IsNullOrWhiteSpace(reason) ? "none" : "block",
            ["reasonLabel"] = tone == Tone.MoreInfo ? "Nội dung cần bổ sung" : "Lý do",
            ["ctaLabel"] = ctaLabel,
            ["ctaUrl"] = ctaUrl,
        });
    }

    private static string Day(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}

/// <summary>
/// Sends the queued mails one by one in the background, so no request waits on the mail server.
/// A refused mail is retried twice, then dropped with a warning: the in-app notification remains.
/// </summary>
public sealed class NotificationEmailDispatcher(
    NotificationEmailQueue queue,
    IServiceScopeFactory scopes,
    ILogger<NotificationEmailDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await DeliverAsync(message, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Email for notification {NotificationId} failed.", message.NotificationId);
            }
        }
    }

    private async Task DeliverAsync(PushMessage message, CancellationToken stoppingToken)
    {
        ComposedEmail? mail;
        using (var scope = scopes.CreateScope())
        {
            mail = await scope.ServiceProvider.GetRequiredService<NotificationEmailComposer>()
                .ComposeAsync(message, stoppingToken);
        }

        if (mail is null)
        {
            return;
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IEmailService>()
                    .SendTemplateAsync(mail.Template, mail.To, mail.Values, stoppingToken);
                return;
            }
            catch (EmailDeliveryException) when (attempt < Backoff.Length)
            {
                await Task.Delay(Backoff[attempt], stoppingToken);
            }
            catch (EmailDeliveryException)
            {
                logger.LogWarning("Gave up on the {Template} email for notification {NotificationId}.",
                    mail.Template, message.NotificationId);
                return;
            }
        }
    }
}
