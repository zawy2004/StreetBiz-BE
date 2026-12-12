namespace StreetBiz.Application.Common.Security;

/// <summary>PaymentTransactions.payment_purpose values (DB CHECK CK_PaymentTransactions_Purpose).</summary>
public static class PaymentPurposes
{
    public const string RentalFee = "RENTAL_FEE";
    public const string Penalty = "PENALTY";
    public const string Order = "ORDER";

    /// <summary>Bước 4: the household-business registration fee, paid into the ward's payOS account before filing.</summary>
    public const string RegistrationFee = "REGISTRATION_FEE";

    public static bool IsValid(string value) => value is RentalFee or Penalty or Order or RegistrationFee;

    /// <summary>True for the purposes owned by the finance module (fee, penalty, registration fee).</summary>
    public static bool IsFinance(string? value) => value is RentalFee or Penalty or RegistrationFee;
}

/// <summary>
/// FeeScheduleItems.item_status values (DB CHECK CK_FeeScheduleItems_Status).
/// <see cref="DebtStatuses"/> holds the subset the SIDE module already needed.
/// </summary>
public static class FeeItemStatuses
{
    public const string Pending = "PENDING";
    public const string Paid = "PAID";
    public const string Overdue = "OVERDUE";

    /// <summary>
    /// The contract ended early (slot returned, permit revoked) before this instalment's period
    /// began, so it is not owed. Closed like PAID: never payable, swept or counted as debt.
    /// </summary>
    public const string Cancelled = "CANCELLED";

    /// <summary>A fee instalment still owed: PENDING or OVERDUE.</summary>
    public static bool IsOutstanding(string value) => value is Pending or Overdue;

    public static bool IsValid(string value) => value is Pending or Paid or Overdue or Cancelled;
}

/// <summary>Penalties.penalty_status values (DB CHECK CK_Penalties_Status).</summary>
public static class PenaltyStatuses
{
    public const string Unpaid = "UNPAID";
    public const string Paid = "PAID";
    public const string Waived = "WAIVED";
    public const string Cancelled = "CANCELLED";

    /// <summary>A decision whose main sanction is a warning: nothing is owed (CK_Penalties_FormCoherent).</summary>
    public const string Warned = "WARNED";

    /// <summary>Only an UNPAID penalty can be paid; WAIVED, CANCELLED and WARNED are closed.</summary>
    public static bool IsPayable(string value) => value == Unpaid;

    public static bool IsValid(string value) => value is Unpaid or Paid or Waived or Cancelled or Warned;
}

/// <summary>Penalties.sanction_form: the main sanction of a decision (Điều 21-22 Luật XLVPHC).</summary>
public static class SanctionForms
{
    public const string Warning = "WARNING";
    public const string Fine = "FINE";

    public static bool IsValid(string? value) => value is Warning or Fine;
}

/// <summary>
/// Bounds of a timed permit suspension, 1 to 24 months: the outer limits of a tước-giấy-phép
/// frame (Điều 25 Luật XLVPHC) and of the ward's own suspension of the permit it issued.
/// </summary>
public static class PermitSuspensionTerms
{
    public const int MinMonths = 1;
    public const int MaxMonths = 24;

    /// <summary>The last day of a suspension of <paramref name="months"/> months starting on <paramref name="from"/>.</summary>
    public static DateOnly LastDay(DateOnly from, int months) => from.AddMonths(months).AddDays(-1);

    /// <summary>
    /// Điều 25 khoản 2: the term is the middle of the frame. A frame with no whole middle
    /// (e.g. 1-2 months) is rounded down, in the violator's favour.
    /// </summary>
    public static int Midpoint(int minMonths, int maxMonths) => (minMonths + maxMonths) / 2;
}

/// <summary>Điều 22 Luật XLVPHC: anyone aged 14 to under 16 at the violation may be warned for any violation.</summary>
public static class MinorWarningAge
{
    public static bool Applies(DateOnly? dateOfBirth, DateOnly violationDate) =>
        dateOfBirth is { } dob && dob.AddYears(14) <= violationDate && violationDate < dob.AddYears(16);
}

/// <summary>ViolationExhibits.exhibit_status (Điều 125-126 Luật XLVPHC).</summary>
public static class ExhibitStatuses
{
    public const string Held = "HELD";
    public const string Confiscated = "CONFISCATED";
    public const string Returned = "RETURNED";
}

/// <summary>ViolationExhibits.hold_ground: why the things are held (Điều 125 khoản 1 Luật XLVPHC).</summary>
public static class ExhibitHoldGrounds
{
    /// <summary>Điểm a: to verify facts the decision rests on.</summary>
    public const string Verify = "VERIFY";
    /// <summary>Điểm b: to stop the violation at once.</summary>
    public const string Prevent = "PREVENT";
    /// <summary>Điểm c: to secure the carrying out of the sanction decision.</summary>
    public const string Enforce = "ENFORCE";

    public static bool IsValid(string? value) => value is Verify or Prevent or Enforce;
}

/// <summary>Time limits of a hold (Điều 125 khoản 2 and 8 Luật XLVPHC).</summary>
public static class ExhibitHoldTerms
{
    /// <summary>Working days a hold lasts without an extension.</summary>
    public const int WorkingDays = 7;

    /// <summary>Hours within which a hold made without a decision must be reported and decided.</summary>
    public const int DecisionHours = 24;

    /// <summary>Extension for a case that needs giải trình or further verification: up to 1 month from the day held.</summary>
    public const string ExplanationOrVerification = "EXPLANATION_OR_VERIFICATION";
    /// <summary>Extension for a particularly serious, complex case: up to 2 months from the day held.</summary>
    public const string Complex = "COMPLEX";

    public static bool IsValidExtension(string? value) => value is ExplanationOrVerification or Complex;

    /// <summary>The last day an extension on <paramref name="ground"/> may reach for a thing held on <paramref name="heldOn"/>.</summary>
    public static DateOnly ExtensionLimit(DateOnly heldOn, string ground) =>
        heldOn.AddMonths(ground == Complex ? 2 : 1);
}

/// <summary>PaymentTransactions.transaction_status values (DB CHECK CK_PaymentTransactions_Status).</summary>
public static class PaymentStatuses
{
    public const string Pending = "PENDING";
    public const string Success = "SUCCESS";
    public const string Failed = "FAILED";

    /// <summary>
    /// The provider took the money but there was nothing left to apply it to: the instalment or
    /// penalty had already been paid by another attempt, or was closed meanwhile. Nothing is
    /// invoiced for it; the vendor and the ward see it as owed back.
    /// </summary>
    public const string RefundRequired = "REFUND_REQUIRED";

    /// <summary>A <see cref="RefundRequired"/> payment the ward has paid back outside StreetBiz.</summary>
    public const string Refunded = "REFUNDED";

    /// <summary>
    /// Final for a provider's report: the money was applied or is owed back. FAILED is not final —
    /// a payment page left open can still be paid after StreetBiz gave up on it.
    /// </summary>
    public static bool IsTerminal(string value) => value is Success or RefundRequired or Refunded;
}

/// <summary>PaymentCallbackEvents.processing_result values (DB CHECK CK_PaymentCallbackEvents_Result).</summary>
public static class CallbackResults
{
    public const string Applied = "APPLIED";
    public const string Duplicate = "DUPLICATE";
    public const string Unmatched = "UNMATCHED";
    public const string Rejected = "REJECTED";
}

/// <summary>Violations.source values (DB CHECK CK_Violations_Source).</summary>
public static class ViolationSources
{
    public const string OnSite = "ON_SITE";
    public const string CustomerReport = "CUSTOMER_REPORT";
}

/// <summary>ReportExports.export_status values (DB CHECK CK_ReportExports_Status).</summary>
public static class ReportExportStatuses
{
    public const string Pending = "PENDING";
    public const string Ready = "READY";
    public const string Failed = "FAILED";
}

/// <summary>Notifications.notification_type values raised by the finance module (free text column).</summary>
public static class FinanceNotificationTypes
{
    public const string Fee = "FEE";
    public const string Penalty = "PENALTY";
    public const string Invoice = "INVOICE";
    /// <summary>Phase A: an UNPAID penalty past the ward's configured grace period.</summary>
    public const string PenaltyOverdue = "PENALTY_OVERDUE";
}

/// <summary>FEE-02: how many days ahead of the due date a reminder goes out.</summary>
public static class FeeReminderPolicy
{
    public const int ReminderWindowDays = 3;
}

/// <summary>
/// FEE-01: how long an unsettled fee/penalty payment is left alone. After
/// <see cref="CheckAfter"/> the provider is asked for its state; a sandbox payment (no provider
/// page to pay on) is closed then. A MoMo order the provider still reports in flight is closed
/// after <see cref="CloseAfter"/>; if it is paid later anyway, the late callback is still applied.
/// </summary>
public static class StalePaymentPolicy
{
    public static readonly TimeSpan CheckAfter = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan CloseAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// ORD: an order is closed once its provider page/QR has been dead this long (the provider's own
    /// <see cref="StreetBiz.Application.Common.Interfaces.IPaymentGateway.CheckoutLifetime"/> plus this
    /// grace) and the provider still reports no final result. The grace covers the provider's clock,
    /// a payer who scanned at the last second and the delay before the bank reports the transfer.
    /// </summary>
    public static readonly TimeSpan OrderExpiryGrace = TimeSpan.FromMinutes(15);
}

/// <summary>Messages for the Fee, Payment, Invoice and Reporting workflow (SRS MSG27-MSG32).</summary>
public static class FinanceMessages
{
    public const string ContractNotFound = "Không tìm thấy hợp đồng thuê.";
    public const string ContractNotActive = "Hợp đồng không ở trạng thái còn hiệu lực.";
    public const string ZoneMissingPrice = "Khu vực của ô chưa được cấu hình giá thuê.";
    public const string FeeScheduleNotFound = "Không tìm thấy lịch phí của hợp đồng.";

    /// <summary>
    /// Regenerating a schedule the vendor has already paid into would strand those payments on a
    /// superseded revision; reworking a part-paid contract needs a proration decision BR-18 does
    /// not make.
    /// </summary>
    public const string ScheduleAlreadyPaidInto =
        "Hợp đồng đã có kỳ phí được thanh toán nên không thể sinh lại lịch phí.";
    public const string FeeItemNotFound = "Không tìm thấy kỳ phí.";
    public const string FeeItemNotPayable = "Kỳ phí này đã được thanh toán.";
    public const string PenaltyNotFound = "Không tìm thấy biên bản phạt.";
    public const string PenaltyNotPayable = "Biên bản phạt này không ở trạng thái chờ thanh toán.";
    public const string InvoiceNotFound = "Không tìm thấy hoá đơn.";

    /// <summary>
    /// The Idempotency-Key already opened a different checkout (another instalment/penalty, or
    /// another provider). A genuine retry of the same checkout replays it instead.
    /// </summary>
    public const string IdempotencyKeyReused =
        "Mã yêu cầu thanh toán này đã được dùng cho một giao dịch khác. Vui lòng thử lại.";
    /// <summary>The Idempotency-Key belongs to an attempt that already ended (expired, failed or closed).</summary>
    public const string CheckoutAttemptEnded =
        "Lần thanh toán trước của khoản này đã hết hạn hoặc đã đóng. Hãy bấm thanh toán lại để tạo lần mới.";
    public const string TransactionNotFound = "Không tìm thấy giao dịch thanh toán.";
    public const string TransactionAlreadyProcessed = "Giao dịch này đã được xử lý.";

    /// <summary>FEE-01/04: the chosen provider has neither merchant keys nor the Development sandbox.</summary>
    public const string ProviderForOrdersOnly =
        "Ví điện tử này chỉ dùng để khách thanh toán đơn hàng. Vui lòng trả phí thuê ô bằng chuyển khoản VietQR.";
    public const string ProviderNotConfigured =
        "Cổng thanh toán này chưa được cấu hình. Vui lòng chọn phương thức khác.";

    /// <summary>PAYOS: the ward of the slot has no ACTIVE receiving account, so a fee cannot go straight to it.</summary>
    public const string WardNotAcceptingTransfers =
        "Phường chưa mở nhận phí thuê ô qua chuyển khoản. Hãy nộp trực tiếp tại phường hoặc thử lại sau.";

    /// <summary>Sandbox-confirm refused for a MoMo transaction once MoMo's merchant keys are configured.</summary>
    public const string SandboxNotAvailableForRealProvider =
        "Cổng MoMo đang được cấu hình để thanh toán thật; không thể xác nhận giả lập giao dịch này.";

    /// <summary>FEE-01: the instalment moved on (paid by another attempt, or gone OVERDUE/PAID) between the read and the checkout write.</summary>
    public const string FeeItemNoLongerPayable = "Kỳ phí này vừa thay đổi trạng thái. Vui lòng tải lại.";

    /// <summary>FEE-04: same race, for a penalty.</summary>
    public const string PenaltyNoLongerPayable = "Biên bản phạt này vừa thay đổi trạng thái. Vui lòng tải lại.";
    public const string RegistrationFeeNoLongerPayable = "Lệ phí của hồ sơ này đã được ghi nhận hoặc hồ sơ đã thay đổi. Vui lòng tải lại.";

    /// <summary>
    /// FEE-01: instalments are paid in order, so an overdue one can never be skipped while a later
    /// one is settled (the renewal and slot-return debt checks look at the oldest).
    /// </summary>
    public static string EarlierInstalmentFirst(int ordinal, DateOnly dueDate) =>
        $"Vui lòng thanh toán kỳ {ordinal} (hạn {dueDate:dd/MM/yyyy}) trước.";

    /// <summary>WARD-14: marking a payment refunded that is not waiting for a refund.</summary>
    public const string RefundNotRequired = "Khoản thanh toán này không ở trạng thái chờ hoàn tiền.";

    /// <summary>MSG27.</summary>
    public const string FeePaid = "Đã thanh toán phí thuê ô. Hoá đơn đã được phát hành.";

    /// <summary>MSG29.</summary>
    public const string FeePaymentFailed = "Thanh toán phí thuê ô không thành công. Vui lòng thử lại.";

    /// <summary>MSG32.</summary>
    public const string PenaltyPaid = "Đã thanh toán tiền phạt.";
}
