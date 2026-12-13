using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Infrastructure.Persistence;

namespace StreetBiz.Infrastructure.Services;

public sealed class SanctionDeadlineOptions
{
    public const string SectionName = "SanctionDeadlines";

    public bool Enabled { get; set; } = true;

    public int IntervalMinutes { get; set; } = 60;
}

/// <summary>
/// Reminds whoever must act before a time limit runs out: the ward, to accept a complaint (Điều 27),
/// to decide it (Điều 28), to issue a Treasury refund order, to decide or withdraw a revocation notice
/// whose explanation time is over and to refund a deposit; the household, to give the account a fine
/// is refunded to. At most one reminder per record per day (last_reminded_on).
/// </summary>
public sealed class SanctionDeadlineSweeper(StreetBizDbContext db, TimeProvider clock) : ISanctionDeadlineSweeper
{
    private const int AcceptanceLeadDays = 2;
    private const int ResolutionLeadDays = 5;
    private const int DepositLeadDays = 3;
    private const int AccountReminderEveryDays = 7;

    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = BusinessCalendar.Today(clock);
        var sent = 0;

        var complaints = await db.SanctionComplaints
            .Where(c => (c.complaint_status == SanctionComplaintStatuses.Submitted
                    || c.complaint_status == SanctionComplaintStatuses.Accepted)
                && (c.last_reminded_on == null || c.last_reminded_on < today))
            .ToListAsync(ct);
        foreach (var c in complaints)
        {
            var (due, lead, what) = c.complaint_status == SanctionComplaintStatuses.Submitted
                ? (c.acceptance_due_on, AcceptanceLeadDays, "xem xét thụ lý")
                : (c.resolution_due_on ?? today, ResolutionLeadDays, "ra quyết định giải quyết");
            var left = ComplaintDeadlines.DaysLeft(due, today);
            if (left > lead)
            {
                continue;
            }

            c.last_reminded_on = today;
            await WorkNotices.AddForWardAsync(db, c.ward_unit_id, new WorkNotice(SanctionRecords.ComplaintNotice,
                left < 0 ? "Đơn khiếu nại đã quá hạn" : "Đơn khiếu nại sắp đến hạn",
                left < 0
                    ? $"Đơn khiếu nại số {c.complaint_id} đã quá hạn {what} {-left} ngày (hạn {due:dd/MM/yyyy})."
                    : $"Đơn khiếu nại số {c.complaint_id}: còn {left} ngày để {what} (hạn {due:dd/MM/yyyy}).",
                "SanctionComplaint", c.complaint_id), now, ct, authorityOnly: true);
            sent++;
        }

        var refunds = await db.PenaltyRefunds
            .Where(r => (r.refund_status == PenaltyRefundStatuses.AwaitingOrder || r.refund_status == PenaltyRefundStatuses.AwaitingAccount)
                && (r.last_reminded_on == null || r.last_reminded_on < today))
            .ToListAsync(ct);
        foreach (var r in refunds)
        {
            if (r.refund_status == PenaltyRefundStatuses.AwaitingOrder)
            {
                var left = r.order_due_on is { } due ? ComplaintDeadlines.DaysLeft(due, today) : 0;
                if (left > 1)
                {
                    continue;
                }

                r.last_reminded_on = today;
                await WorkNotices.AddForWardAsync(db, r.ward_unit_id, new WorkNotice(SanctionRecords.RefundNotice,
                    "Lập Lệnh hoàn trả tiền phạt",
                    $"Khoản hoàn {SanctionRecords.Vnd(r.fine_amount + r.late_amount)} "
                        + (left < 0 ? $"đã quá hạn lập Lệnh hoàn trả {-left} ngày." : $"cần lập Lệnh hoàn trả trước ngày {r.order_due_on:dd/MM/yyyy}."),
                    "PenaltyRefund", r.refund_id), now, ct, authorityOnly: true);
                sent++;
            }
            else
            {
                var since = BusinessCalendar.DateOf(r.created_at);
                var last = r.last_reminded_on ?? since;
                if (today.DayNumber - last.DayNumber < AccountReminderEveryDays)
                {
                    continue;
                }

                r.last_reminded_on = today;
                await WorkNotices.AddForVendorAsync(db, r.vendor_id, new WorkNotice(SanctionRecords.RefundNotice,
                    "Nhập tài khoản để nhận hoàn tiền phạt",
                    $"Bạn có {SanctionRecords.Vnd(r.fine_amount + r.late_amount)} tiền phạt được hoàn. Nhập tài khoản ngân hàng đứng tên chủ hộ "
                        + "ở mục Khiếu nại → Hoàn tiền phạt để phường lập Lệnh hoàn trả.",
                    "PenaltyRefund", r.refund_id), now, ct);
                sent++;
            }
        }

        var revocations = await db.PermitRevocations
            .Where(r => (r.revocation_status == RevocationStatuses.Noticed || r.revocation_status == RevocationStatuses.Decided)
                && (r.last_reminded_on == null || r.last_reminded_on < today))
            .Select(r => new
            {
                Row = r,
                DepositRefunded = db.DepositRefunds.Any(d => d.contract_id == r.contract_id),
            })
            .ToListAsync(ct);
        foreach (var item in revocations)
        {
            var r = item.Row;
            if (r.revocation_status == RevocationStatuses.Noticed)
            {
                if (r.explained_at is null && today <= r.explanation_due_on)
                {
                    continue;
                }

                r.last_reminded_on = today;
                await WorkNotices.AddForWardAsync(db, r.ward_unit_id, new WorkNotice(SanctionRecords.RevocationNotice,
                    "Thông báo dự kiến thu hồi chờ quyết định",
                    $"Thông báo dự kiến thu hồi số {r.revocation_id} đã {(r.explained_at is null ? "hết hạn giải trình" : "có giải trình")}: "
                        + "quyết định thu hồi hoặc rút thông báo.",
                    "PermitRevocation", r.revocation_id), now, ct, authorityOnly: true);
                sent++;
            }
            else if (!item.DepositRefunded && r.deposit_paid > 0 && r.deposit_refund_due_on is { } due
                && ComplaintDeadlines.DaysLeft(due, today) <= DepositLeadDays)
            {
                r.last_reminded_on = today;
                var left = ComplaintDeadlines.DaysLeft(due, today);
                await WorkNotices.AddForWardAsync(db, r.ward_unit_id, new WorkNotice(SanctionRecords.RevocationNotice,
                    "Hoàn tiền cọc sau thu hồi",
                    $"Hợp đồng {r.contract_id} bị thu hồi: "
                        + (left < 0 ? $"đã quá hạn hoàn cọc {-left} ngày." : $"hoàn cọc trước ngày {due:dd/MM/yyyy}.")
                        + " Ghi nhận ở mục Thu phí → Hợp đồng → Hoàn cọc.",
                    "PermitRevocation", r.revocation_id), now, ct);
                sent++;
            }
        }

        await db.SaveChangesAsync(ct);
        return sent;
    }
}

public sealed class SanctionDeadlineService(
    IServiceScopeFactory scopeFactory,
    IOptions<SanctionDeadlineOptions> options,
    TimeProvider clock,
    ILogger<SanctionDeadlineService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(5, settings.IntervalMinutes)), clock);
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var sent = await scope.ServiceProvider.GetRequiredService<ISanctionDeadlineSweeper>().SweepAsync(ct);
            if (sent > 0)
            {
                logger.LogInformation("Sanction deadline reminders sent: {Count}.", sent);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Sanction deadline sweep deferred ({ErrorType}); retrying on the next tick.", ex.GetType().Name);
        }
    }
}
