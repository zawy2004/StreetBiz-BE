using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// What a changed sanction decision does, shared by the resolution of a complaint and the decider's
/// own correction, and the rules both the threshold and the complaint module read. Nothing is saved
/// here: the caller saves in its own transaction.
/// </summary>
internal static class SanctionRecords
{
    public const string ComplaintNotice = "SANCTION_COMPLAINT";
    public const string RefundNotice = "PENALTY_REFUND";
    public const string RevocationNotice = "PERMIT_REVOCATION";

    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Audit details keep Vietnamese readable, as the ward configuration audit does.</summary>
    public static readonly JsonSerializerOptions AuditJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Vnd(decimal amount) => $"{amount.ToString("N0", Vi)} đ";

    /// <summary>A violation has no ward column: its slot's ward, else its contract's slot's, else the recording officer's.</summary>
    public static Expression<Func<Violation, bool>> ViolationInWard(int wardId) => v =>
        (v.slot_id != null && v.slot!.zone.ward_unit_id == wardId)
        || (v.slot_id == null && v.contract_id != null && v.contract!.slot.zone.ward_unit_id == wardId)
        || (v.slot_id == null && v.contract_id == null && v.UserAccount!.ward_unit_id == wardId);

    /// <summary>The ward a penalty belongs to, by the same rule.</summary>
    public static Task<int?> WardOfPenaltyAsync(StreetBizDbContext db, long penaltyId, CancellationToken ct) =>
        db.Penalties.AsNoTracking()
            .Where(p => p.penalty_id == penaltyId)
            .Select(p => p.violation.slot_id != null ? (int?)p.violation.slot!.zone.ward_unit_id
                : p.violation.contract_id != null ? (int?)p.violation.contract!.slot.zone.ward_unit_id
                : p.violation.UserAccount!.ward_unit_id)
            .SingleOrDefaultAsync(ct);

    /// <summary>
    /// The household a penalty bills: the violation's, else its contract's (a penalty always has one,
    /// TR_Penalties_RequireIdentifiedOffender).
    /// </summary>
    public static Task<long> VendorOfPenaltyAsync(StreetBizDbContext db, long penaltyId, CancellationToken ct) =>
        db.Penalties.AsNoTracking()
            .Where(p => p.penalty_id == penaltyId)
            .Select(p => p.violation.vendor_id ?? p.violation.contract!.vendor_id)
            .SingleAsync(ct);

    /// <summary>
    /// A sanction decision that counts toward the ward's revocation threshold: in force (unpaid, paid
    /// or a warning; not annulled or waived) and not under a complaint still running. A decision that
    /// may yet be annulled must not be the reason a slot is taken back.
    /// </summary>
    public static Expression<Func<Penalty, bool>> CountsTowardThreshold(StreetBizDbContext db) => p =>
        (p.penalty_status == PenaltyStatuses.Unpaid
            || p.penalty_status == PenaltyStatuses.Paid
            || p.penalty_status == PenaltyStatuses.Warned)
        && !db.SanctionComplaints.Any(c => c.penalty_id == p.penalty_id
            && (c.complaint_status == SanctionComplaintStatuses.Submitted || c.complaint_status == SanctionComplaintStatuses.Accepted));

    /// <summary>Ends a suspension of execution: the payment term moves by the days it was suspended.</summary>
    public static void ResumeExecution(Penalty penalty, DateOnly today)
    {
        if (penalty.execution_suspended_on is not { } suspendedOn)
        {
            return;
        }

        penalty.payment_due_date = PenaltyRefundCalculator.ResumedDueDate(penalty.payment_due_date, suspendedOn, today);
        penalty.execution_suspended_on = null;
    }

    /// <summary>
    /// Annuls a sanction decision, or lowers its fine, by a numbered decision of the person with
    /// authority. A paid fine becomes a refund through the State Treasury (the money is in the
    /// budget, not with the ward or StreetBiz); an unpaid one is simply owed less, or not at all.
    /// A permit suspension the decision imposed is lifted with it.
    /// </summary>
    public static async Task<(string Message, PenaltyRefund? Refund)> ApplyPenaltyChangeAsync(
        StreetBizDbContext db,
        long penaltyId,
        PenaltyDecisionChange change,
        WardActor actor,
        int wardId,
        DateTime now,
        CancellationToken ct)
    {
        var penalty = await db.Penalties.Include(p => p.violation)
            .SingleOrDefaultAsync(p => p.penalty_id == penaltyId, ct)
            ?? throw new NotFoundException(PenaltyReceiptMessages.PenaltyNotFound);
        if (penalty.penalty_status is PenaltyStatuses.Cancelled or PenaltyStatuses.Waived)
        {
            throw new DomainRuleException("Quyết định này đã bị hủy hoặc tiền phạt đã được miễn, không thay đổi được nữa.");
        }

        if (await db.PenaltyPaymentReceipts.AnyAsync(
                r => r.penalty_id == penaltyId && r.status == PenaltyReceiptStatuses.Submitted, ct))
        {
            throw new ConflictException(
                "Hộ kinh doanh đã gửi biên lai nộp phạt đang chờ kiểm tra. Kiểm tra biên lai trước (nhận hoặc từ chối), "
                + "rồi mới hủy hoặc sửa quyết định để tính đúng số tiền phải hoàn.");
        }

        var today = BusinessCalendar.Today(now);
        var vendorId = penalty.violation.vendor_id ?? await VendorOfPenaltyAsync(db, penaltyId, ct);
        var before = penalty.amount;
        var annul = change.Change == ComplaintOutcomes.Annul;
        var newAmount = annul ? 0m : change.NewAmount ?? 0m;
        if (!annul)
        {
            if (penalty.sanction_form == SanctionForms.Warning)
            {
                throw new DomainRuleException("Quyết định cảnh cáo không có tiền phạt để sửa. Chỉ có thể giữ nguyên hoặc hủy.");
            }

            if (newAmount <= 0 || newAmount >= before)
            {
                throw new WardException(400, "amount_outside_range",
                    $"Số tiền phạt mới phải lớn hơn 0 và nhỏ hơn số tiền hiện tại ({Vnd(before)}). Muốn bỏ hẳn thì chọn hủy quyết định.");
            }
        }

        var wasPaid = penalty.penalty_status == PenaltyStatuses.Paid;
        PenaltyRefund? refund = null;
        if (wasPaid)
        {
            var payment = await db.PaymentTransactions
                .Where(t => t.penalty_id == penaltyId && t.transaction_status == PaymentStatuses.Success)
                .OrderByDescending(t => t.transaction_id)
                .FirstOrDefaultAsync(ct);
            var paidOn = BusinessCalendar.DateOf(penalty.paid_at ?? payment?.created_at ?? now);
            var (fine, late) = PenaltyRefundCalculator.Refund(before, newAmount, penalty.payment_due_date, paidOn);
            if (annul && payment is not null)
            {
                // The payment stays on file as money owed back; the refund row tracks its return.
                payment.transaction_status = PaymentStatuses.RefundRequired;
            }

            refund = new PenaltyRefund
            {
                penalty_id = penaltyId,
                complaint_id = change.ComplaintId,
                payment_transaction_id = payment?.transaction_id,
                vendor_id = vendorId,
                ward_unit_id = wardId,
                ward_unit_type = "WARD",
                basis_decision_number = change.DecisionNumber,
                basis_decided_at = now,
                fine_amount = fine,
                late_amount = late,
                refund_status = PenaltyRefundStatuses.AwaitingAccount,
                created_at = now,
            };
            db.PenaltyRefunds.Add(refund);
        }

        if (annul)
        {
            penalty.penalty_status = PenaltyStatuses.Cancelled;
            penalty.waived_by = actor.UserId;
            penalty.waiver_reason = Truncate(change.Reason, 500);
            penalty.waived_at = now;
            penalty.relief_decision_number = change.DecisionNumber;
            penalty.execution_suspended_on = null;
            await LiftSuspensionImposedByAsync(db, penalty, ct);
        }
        else
        {
            penalty.amount_before_relief ??= before;
            penalty.amount = newAmount;
            penalty.relief_decision_number = change.DecisionNumber;
            ResumeExecution(penalty, today);
        }

        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = annul ? "PENALTY_DECISION_ANNULLED" : "PENALTY_DECISION_AMENDED",
            entity_type = "Penalty",
            entity_id = penaltyId,
            details = JsonSerializer.Serialize(new
            {
                before,
                after = annul ? 0m : newAmount,
                penalty.decision_number,
                changeDecisionNumber = change.DecisionNumber,
                signer = actor.SanctionAuthorityTitle,
                complaintId = change.ComplaintId,
                reason = change.Reason,
                refund = refund is null ? null : new { refund.fine_amount, refund.late_amount },
            }, AuditJson),
            created_at = now,
        });

        var refundText = refund is null
            ? ""
            : $" Số tiền bạn đã nộp được hoàn {Vnd(refund.fine_amount + refund.late_amount)}"
              + (refund.late_amount > 0 ? $" (gồm {Vnd(refund.late_amount)} tiền chậm nộp)" : "")
              + " qua Kho bạc Nhà nước: vào mục Khiếu nại → Hoàn tiền phạt để nhập tài khoản nhận hoàn.";
        var body = annul
            ? $"Quyết định xử phạt{(penalty.decision_number is null ? "" : $" số {penalty.decision_number}")} đã bị hủy theo quyết định số {change.DecisionNumber}.{refundText}"
            : $"Quyết định xử phạt{(penalty.decision_number is null ? "" : $" số {penalty.decision_number}")} được sửa theo quyết định số {change.DecisionNumber}: "
              + $"tiền phạt từ {Vnd(before)} còn {Vnd(newAmount)}.{(wasPaid ? refundText : " Nộp số tiền mới vào Kho bạc.")}";
        await WorkNotices.AddForVendorAsync(db, vendorId,
            new WorkNotice(FinanceNotificationTypes.Penalty, annul ? "Quyết định xử phạt đã bị hủy" : "Quyết định xử phạt đã được sửa",
                body, "Penalty", penaltyId), now, ct);

        var message = annul
            ? $"Đã hủy quyết định xử phạt {Vnd(before)}."
            : $"Đã sửa tiền phạt từ {Vnd(before)} còn {Vnd(newAmount)}.";
        if (refund is not null)
        {
            message += $" Phải hoàn {Vnd(refund.fine_amount + refund.late_amount)} qua Kho bạc: chờ hộ kinh doanh nhập tài khoản, "
                + "sau đó lập Lệnh hoàn trả ở mục Khiếu nại → Hoàn tiền phạt.";
        }

        return (message, refund);
    }

    /// <summary>The permit suspension (Điều 25) this decision imposed, lifted when the decision goes.</summary>
    private static async Task LiftSuspensionImposedByAsync(StreetBizDbContext db, Penalty penalty, CancellationToken ct)
    {
        if (penalty.permit_suspension_months is null || penalty.decision_number is null || penalty.violation.contract_id is not { } contractId)
        {
            return;
        }

        var marker = $"Theo Quyết định xử phạt số {penalty.decision_number}:";
        var permit = await db.DigitalPermits.Include(p => p.contract)
            .Where(p => p.contract_id == contractId && p.permit_status == PermitStatuses.Suspended)
            .FirstOrDefaultAsync(ct);
        if (permit?.suspension_reason is { } reason && reason.StartsWith(marker, StringComparison.Ordinal))
        {
            WardComplianceService.LiftSuspension(permit);
        }
    }

    public static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
