using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.Finance;
using StreetBiz.Application.Features.PenaltyReceipts;

namespace StreetBiz.Application.Features.SanctionComplaints;

/// <summary>SanctionComplaints.target_type: what decision the complaint is against.</summary>
public static class ComplaintTargets
{
    public const string Penalty = "PENALTY";
    public const string Revocation = "REVOCATION";

    public static bool IsValid(string? value) => value is Penalty or Revocation;
}

/// <summary>SanctionComplaints.complaint_status.</summary>
public static class SanctionComplaintStatuses
{
    public const string Submitted = "SUBMITTED";
    public const string Accepted = "ACCEPTED";
    public const string NotAccepted = "NOT_ACCEPTED";
    public const string Withdrawn = "WITHDRAWN";
    public const string Resolved = "RESOLVED";

    public static bool IsOpen(string? value) => value is Submitted or Accepted;

    public static bool IsValid(string? value) => value is Submitted or Accepted or NotAccepted or Withdrawn or Resolved;
}

/// <summary>What the household asks for (requested_outcome) and what the decision did (outcome).</summary>
public static class ComplaintOutcomes
{
    public const string Annul = "ANNUL";
    public const string Amend = "AMEND";

    public const string Upheld = "UPHELD";
    public const string Amended = "AMENDED";
    public const string Annulled = "ANNULLED";

    public static bool IsRequest(string? value) => value is Annul or Amend;

    public static bool IsDecision(string? value) => value is Upheld or Amended or Annulled;

    public static string Label(string? outcome) => outcome switch
    {
        Upheld => "Giữ nguyên quyết định",
        Amended => "Sửa quyết định",
        Annulled => "Hủy quyết định",
        Annul => "Hủy quyết định",
        Amend => "Sửa (giảm) quyết định",
        _ => outcome ?? "",
    };
}

/// <summary>PenaltyRefunds.refund_status, in the order the money comes back.</summary>
public static class PenaltyRefundStatuses
{
    public const string AwaitingAccount = "AWAITING_ACCOUNT";
    public const string AwaitingOrder = "AWAITING_ORDER";
    public const string OrderSent = "ORDER_SENT";
    public const string Refunded = "REFUNDED";
    public const string Confirmed = "CONFIRMED";
    public const string Disputed = "DISPUTED";

    public static bool IsValid(string? value) =>
        value is AwaitingAccount or AwaitingOrder or OrderSent or Refunded or Confirmed or Disputed;

    public static string Label(string status) => status switch
    {
        AwaitingAccount => "Chờ hộ kinh doanh nhập tài khoản nhận hoàn",
        AwaitingOrder => "Chờ phường lập Lệnh hoàn trả",
        OrderSent => "Đã gửi Lệnh hoàn trả tới Kho bạc",
        Refunded => "Kho bạc đã hoàn, chờ hộ kinh doanh xác nhận",
        Confirmed => "Hộ kinh doanh đã nhận tiền",
        Disputed => "Hộ kinh doanh báo chưa nhận được tiền",
        _ => status,
    };
}

/// <summary>PermitRevocations.revocation_kind: why the slot is taken back.</summary>
public static class RevocationKinds
{
    public const string Violation = "VIOLATION";
    public const string PublicInterest = "PUBLIC_INTEREST";
    public const string ForceMajeure = "FORCE_MAJEURE";

    public static bool IsValid(string? value) => value is Violation or PublicInterest or ForceMajeure;

    public static string Label(string kind) => kind switch
    {
        Violation => "Do vi phạm điều kiện sử dụng ô",
        PublicInterest => "Vì lợi ích công cộng (chỉnh trang, thi công, sự kiện...)",
        ForceMajeure => "Do sự kiện bất khả kháng",
        _ => kind,
    };
}

/// <summary>PermitRevocations.revocation_status.</summary>
public static class RevocationStatuses
{
    public const string Noticed = "NOTICED";
    public const string Decided = "DECIDED";
    public const string Withdrawn = "WITHDRAWN";
    public const string Annulled = "ANNULLED";
}

/// <summary>
/// The time limits of a first complaint (Luật Khiếu nại 2011, sửa đổi bởi Luật 136/2025/QH15):
/// 90 days from the decision to complain (Điều 9), 7 working days to accept or refuse it (Điều 27),
/// 30 days from acceptance to decide, 45 for a complex case (Điều 28), 3 working days to send the
/// decision (Điều 32), 30 days for the second complaint (Điều 33). The 5 working days for the ward to
/// issue the Treasury refund order once it has the household's account is StreetBiz's own target.
/// </summary>
public static class ComplaintDeadlines
{
    public const int ComplaintWindowDays = 90;
    public const int AcceptanceWorkingDays = 7;
    public const int ResolutionDays = 30;
    public const int ComplexResolutionDays = 45;
    public const int SendDecisionWorkingDays = 3;
    public const int SecondComplaintDays = 30;
    public const int RefundOrderWorkingDays = 5;

    /// <summary>The last day a complaint is in time, counting from the day of the decision.</summary>
    public static DateOnly LastDayToComplain(DateOnly decidedOn) => decidedOn.AddDays(ComplaintWindowDays);

    public static DateOnly AcceptanceDue(DateOnly submittedOn) =>
        BusinessCalendar.AddWorkingDays(submittedOn, AcceptanceWorkingDays);

    public static DateOnly ResolutionDue(DateOnly acceptedOn, bool isComplex) =>
        acceptedOn.AddDays(isComplex ? ComplexResolutionDays : ResolutionDays);

    public static DateOnly RefundOrderDue(DateOnly accountOn) =>
        BusinessCalendar.AddWorkingDays(accountOn, RefundOrderWorkingDays);

    /// <summary>Days left until <paramref name="due"/> (negative once past it).</summary>
    public static int DaysLeft(DateOnly due, DateOnly today) => due.DayNumber - today.DayNumber;
}

/// <summary>
/// The time limits of a revocation (contract Điều 6 khoản 4 and Điều 7, modelled on Điều 61 Luật XLVPHC):
/// the household explains within 2 working days in person or 5 in writing; a revocation for the public
/// interest is noticed 30 days ahead unless urgent; the slot is handed back within 3 days of the
/// decision and the deposit refunded within 15 days of the handover.
/// </summary>
public static class RevocationTerms
{
    public const string Direct = "DIRECT";
    public const string Written = "WRITTEN";
    public const int DirectExplanationWorkingDays = 2;
    public const int WrittenExplanationWorkingDays = 5;
    public const int PublicInterestNoticeDays = 30;
    public const int HandoverDays = 3;
    public const int DepositRefundDays = 15;

    /// <summary>Why the old one-click REVOKE is refused.</summary>
    public const string UseTwoStepRevocation =
        "Thu hồi giấy phép phải qua thông báo dự kiến, giải trình của hộ kinh doanh rồi mới ra quyết định (mục Thu hồi ô). Ở đây chỉ tạm đình chỉ hoặc gỡ đình chỉ.";

    public static bool IsMethod(string? value) => value is Direct or Written;

    public static DateOnly ExplanationDue(DateOnly noticedOn, string method) =>
        BusinessCalendar.AddWorkingDays(noticedOn,
            method == Direct ? DirectExplanationWorkingDays : WrittenExplanationWorkingDays);

    public static DateOnly HandoverDue(DateOnly effectiveOn) => effectiveOn.AddDays(HandoverDays);

    public static DateOnly DepositRefundDue(DateOnly effectiveOn) => HandoverDue(effectiveOn).AddDays(DepositRefundDays);

    /// <summary>Why a decision cannot be signed yet, or null when it can.</summary>
    public static string? DecideBlockedReason(
        string kind, DateOnly noticedOn, DateOnly explanationDueOn, bool explained, DateOnly today, bool urgent)
    {
        if (!explained && today <= explanationDueOn)
        {
            return $"Hộ kinh doanh còn hạn giải trình đến hết ngày {explanationDueOn:dd/MM/yyyy}. Chờ giải trình hoặc hết hạn rồi mới quyết định.";
        }

        if (kind == RevocationKinds.PublicInterest && !urgent && today < noticedOn.AddDays(PublicInterestNoticeDays))
        {
            return $"Thu hồi vì lợi ích công cộng phải thông báo trước {PublicInterestNoticeDays} ngày (đến ngày "
                + $"{noticedOn.AddDays(PublicInterestNoticeDays):dd/MM/yyyy}). Nếu cấp bách, ghi rõ lý do cấp bách.";
        }

        return null;
    }
}

/// <summary>One instalment of the contract's current fee schedule, as the settlement reads it.</summary>
public sealed record SettlementInstalment(long FeeItemId, DateOnly DueDate, decimal Amount, decimal DepositAmount, string Status);

/// <summary>
/// What a revocation settles. <see cref="UnusedDays"/> are the days of the current period after the
/// last day of use; <see cref="RentRefund"/> is what of the rent paid comes back; the deposit is
/// refunded through the deposit refund, less the fees still owed (never less a fine).
/// </summary>
public sealed record RevocationSettlement(
    int UnusedDays,
    decimal RentRefund,
    decimal DepositPaid,
    decimal OutstandingFees,
    decimal DepositRefundEstimate,
    DateOnly DepositRefundDueOn,
    IReadOnlyList<string> Notes);

/// <summary>
/// The money of a revocation, from the contract's instalments (FeeInstalmentPlanner: 30-day periods
/// from the start date). Periods that never began are cancelled when unpaid and refunded in full when
/// paid ahead. The current period's unused days are refunded only when the household is not at fault
/// (public interest, force majeure, or a revocation later annulled): for a violation the contract keeps
/// them (Điều 6 khoản 7), as a land revocation for a violation carries no compensation.
/// </summary>
public static class RevocationSettlementCalculator
{
    public static RevocationSettlement Compute(
        DateOnly contractStart,
        DateOnly contractEnd,
        DateOnly lastDayOfUse,
        IReadOnlyList<SettlementInstalment> instalments,
        bool refundCurrentPeriod)
    {
        var notes = new List<string>();
        var unusedDays = 0;
        var rentRefund = 0m;
        var outstanding = 0m;
        var depositPaid = 0m;
        var ordered = instalments.OrderBy(i => i.DueDate).ThenBy(i => i.FeeItemId).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            var item = ordered[index];
            var periodStart = contractStart.AddDays(index * FeeInstalmentPlanner.PeriodDays);
            var periodEnd = Min(periodStart.AddDays(FeeInstalmentPlanner.PeriodDays - 1), contractEnd);
            if (periodEnd < periodStart)
            {
                continue;
            }

            var days = periodEnd.DayNumber - periodStart.DayNumber + 1;
            var paid = item.Status == FeeItemStatuses.Paid;
            var deposit = paid ? Math.Min(item.DepositAmount, item.Amount) : 0m;
            depositPaid += deposit;
            var rent = item.Amount - Math.Min(item.DepositAmount, item.Amount);

            if (periodStart > lastDayOfUse)
            {
                if (paid && rent > 0)
                {
                    rentRefund += rent;
                    notes.Add($"Kỳ {index + 1} ({periodStart:dd/MM/yyyy}–{periodEnd:dd/MM/yyyy}) chưa bắt đầu nhưng đã nộp: hoàn {Money(rent)}.");
                }
                continue;
            }

            if (lastDayOfUse < periodEnd)
            {
                unusedDays = periodEnd.DayNumber - lastDayOfUse.DayNumber;
                if (paid && refundCurrentPeriod && rent > 0)
                {
                    var part = decimal.Round(rent * unusedDays / days, 0, MidpointRounding.AwayFromZero);
                    rentRefund += part;
                    notes.Add($"Kỳ {index + 1} đang dùng: hoàn {unusedDays}/{days} ngày chưa dùng = {Money(part)}.");
                }
                else if (paid && rent > 0)
                {
                    notes.Add($"Kỳ {index + 1} đang dùng: còn {unusedDays} ngày nhưng thu hồi do vi phạm nên không hoàn (hợp đồng Điều 6 khoản 7).");
                }
            }

            if (FeeItemStatuses.IsOutstanding(item.Status))
            {
                outstanding += item.Amount;
            }
        }

        if (outstanding > 0)
        {
            notes.Add($"Phí đã đến kỳ còn nợ {Money(outstanding)}: được trừ vào tiền cọc. Tiền phạt không trừ vào tiền cọc.");
        }

        var depositRefund = Math.Max(0m, depositPaid - outstanding);
        return new RevocationSettlement(
            unusedDays, rentRefund, depositPaid, outstanding, depositRefund,
            RevocationTerms.DepositRefundDue(lastDayOfUse), notes);
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private static string Money(decimal amount) =>
        $"{amount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))} đ";
}

/// <summary>
/// The money a changed sanction decision gives back. The fine paid down to the new amount (zero when
/// annulled), and with it the late-payment money paid on that part (Điều 78 khoản 3: 0,05% a day).
/// </summary>
public static class PenaltyRefundCalculator
{
    public static (decimal Fine, decimal Late) Refund(decimal paidAmount, decimal newAmount, DateOnly? dueDate, DateOnly paidOn)
    {
        if (newAmount < 0 || newAmount >= paidAmount)
        {
            return (0m, 0m);
        }

        var lateBefore = PenaltyPaymentTerms.Late(paidAmount, dueDate, paidOn).Amount;
        var lateAfter = PenaltyPaymentTerms.Late(newAmount, dueDate, paidOn).Amount;
        return (paidAmount - newAmount, Math.Max(0m, lateBefore - lateAfter));
    }

    /// <summary>
    /// The payment term after a suspension of execution ends: the days suspended do not count
    /// (Điều 15 khoản 3 Luật XLVPHC), so the due date moves by them.
    /// </summary>
    public static DateOnly? ResumedDueDate(DateOnly? dueDate, DateOnly suspendedOn, DateOnly resumedOn) =>
        dueDate is { } due && resumedOn > suspendedOn && due >= suspendedOn
            ? due.AddDays(resumedOn.DayNumber - suspendedOn.DayNumber)
            : dueDate;
}
