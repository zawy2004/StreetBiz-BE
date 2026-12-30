using StreetBiz.Domain.RentalContracts;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Security;

/// <summary>SidewalkSlots.slot_status values (DB CHECK).</summary>
public static class SlotStatuses
{
    public const string Available = "AVAILABLE";
    public const string PendingApplication = "PENDING_APPLICATION";
    public const string Active = "ACTIVE";
    public const string Suspended = "SUSPENDED";
}

/// <summary>SidewalkSlots.business_category values (DB CHECK). Advisory, not enforced on applications.</summary>
public static class BusinessCategories
{
    public const string FoodBeverage = "FOOD_BEVERAGE";
    public const string Retail = "RETAIL";
    public const string Services = "SERVICES";
    public const string Crafts = "CRAFTS";
    public const string General = "GENERAL";
}

/// <summary>PricingZones.price_display_unit values (DB CHECK). MONTH means the officer entered
/// price_per_month, which a STANDARD zone's whole-month terms are billed at (ZonePricing);
/// price_per_day is derived from it for EVENT and part-month terms.</summary>
public static class PriceDisplayUnits
{
    public const string Day = "DAY";
    public const string Month = "MONTH";
}

/// <summary>PricingZones.rental_mode values (DB CHECK). EVENT keeps the existing day-by-day
/// rental flow and requires event_start_date/event_end_date; STANDARD is the default
/// long-term zone, eligible for PriceDisplayUnits.Month.</summary>
public static class RentalModes
{
    public const string Standard = "STANDARD";
    public const string Event = "EVENT";
}

/// <summary>ZoneFeeComponents.calc_basis values (DB CHECK), plus PER_MONTH, which only ever
/// appears on a quote's RENT/DISCOUNT line of a STANDARD zone.</summary>
public static class FeeBases
{
    /// <summary>Multiplied by the term in days.</summary>
    public const string PerDay = "PER_DAY";

    /// <summary>Charged once per term -- again on every renewal.</summary>
    public const string PerTerm = "PER_TERM";

    /// <summary>Charged once, on the first contract only; a renewal does not charge it again.</summary>
    public const string OneTime = "ONE_TIME";

    /// <summary>A refundable deposit: taken on the first contract only, never counted as a fee.</summary>
    public const string Deposit = "DEPOSIT";

    /// <summary>Quote lines only: the rent of a STANDARD zone, billed by the month.</summary>
    public const string PerMonth = "PER_MONTH";

    public static readonly string[] ComponentBases = [PerDay, PerTerm, OneTime, Deposit];

    /// <summary>Lines charged in full on the first instalment rather than spread over the term.</summary>
    public static bool IsOneOff(string basis) => basis is PerTerm or OneTime or Deposit;
}

/// <summary>Term arithmetic shared by the quote, the apply form and the fee schedule.</summary>
public static class RentalTerms
{
    /// <summary>A STANDARD zone rents by whole months of this many days (1/3/6/12 months).</summary>
    public const int MonthDays = 30;

    /// <summary>Terms that are a whole number of quarters earn the zone's quarterly discount.</summary>
    public const int QuarterDays = 90;
}

/// <summary>SidewalkSlots.source values (DB CHECK).</summary>
public static class SlotSources
{
    public const string WardDefined = "WARD_DEFINED";
    public const string VendorProposed = "VENDOR_PROPOSED";
}

/// <summary>SidewalkSlots.proposal_review_status values (DB CHECK, SIDE-11/WARD-16).</summary>
public static class ProposalReviewStatuses
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
}

/// <summary>RentalApplications.application_method values (DB CHECK).</summary>
public static class ApplicationMethods
{
    public const string AutoAdjacent = "AUTO_ADJACENT";
    public const string ManualSelected = "MANUAL_SELECTED";
}

/// <summary>RentalApplications.application_status values (DB CHECK).</summary>
public static class ApplicationStatuses
{
    public const string Pending = "PENDING";
    public const string UnderReview = "UNDER_REVIEW";
    public const string MoreInformationRequired = "MORE_INFORMATION_REQUIRED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";

    /// <summary>Statuses a vendor may still withdraw (SIDE-04).</summary>
    public static readonly string[] Withdrawable = [Pending, UnderReview, MoreInformationRequired];

    /// <summary>Statuses that count as an open, in-flight application for a slot (same set as <see cref="Withdrawable"/>).</summary>
    public static readonly string[] Open = Withdrawable;
}

/// <summary>
/// How the vendor browsing the slot map stands to a slot (SidewalkSlotDto.ViewerRelation); null when
/// it is not theirs. A slot that is several at once reports the first: renting, applied, holding.
/// </summary>
public static class SlotViewerRelations
{
    /// <summary>An ACTIVE or SUSPENDED contract in the vendor's name.</summary>
    public const string Renting = "RENTING";
    /// <summary>An open application from one of the vendor's registrations.</summary>
    public const string Applied = "APPLIED";
    /// <summary>A hold of one of the vendor's registrations that has not lapsed.</summary>
    public const string Holding = "HOLDING";
}

/// <summary>RentalContracts.contract_status values; the Domain owns them (<see cref="ContractLifecycle"/>).</summary>
public static class ContractStatuses
{
    public const string Active = ContractStatus.Active;
    public const string Expired = ContractStatus.Expired;
    public const string Cancelled = ContractStatus.Cancelled;
    public const string Suspended = ContractStatus.Suspended;
    public const string Revoked = ContractStatus.Revoked;
}

/// <summary>RenewalRequests.renewal_status values (DB CHECK).</summary>
public static class RenewalStatuses
{
    public const string Pending = "PENDING";
    public const string UnderReview = "UNDER_REVIEW";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";

    /// <summary>Statuses that count as an open, in-flight renewal (UQ_RenewalRequests_OpenPerContract).</summary>
    public static readonly string[] Open = [Pending, UnderReview];

    /// <summary>NĐ 241/2026 Điều 21 (sửa NĐ 165/2024): hạn xử lý hồ sơ gia hạn 3 ngày làm việc,
    /// đếm theo lịch ngày làm việc của cơ quan nhà nước (BusinessCalendar, có ngày nghỉ lễ).</summary>
    public const int DecisionSlaDays = 3;

    /// <summary>Trần số ngày được phép xin gia hạn 1 lần, khớp trần của đơn thuê ô lần đầu
    /// (GetSlotQuoteQuery: 1-365 ngày) để nhất quán trong toàn hệ thống.</summary>
    public const int MaxRequestedTermDays = 365;
}

/// <summary>AddressChangeRequests.change_status values (DB CHECK).</summary>
public static class AddressChangeStatuses
{
    public const string Pending = "PENDING";
    public const string UnderReview = "UNDER_REVIEW";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";

    /// <summary>Statuses that count as open (UQ_AddressChangeRequests_OpenPerLocation).</summary>
    public static readonly string[] Open = [Pending, UnderReview];
}

/// <summary>
/// SIDE-10 / BR-22: the previous adjacent slot named in an address change is given back after a grace
/// period, and only once nothing is owed on it. The SRS fixes no number of days (it says "the defined
/// grace period"), so the default lives here until the ward / supervisor confirms it; it matches the
/// project's other grace constant (<c>FeeInstalmentPlanner.GraceDays</c>). The ward can extend it.
/// </summary>
public static class AdjacentSlotRelease
{
    public const int GraceDays = 7;
    public const int ExtensionDays = 7;

    /// <summary>Ward decisions on an address-change case while the old slot is waiting to be released.</summary>
    public const string ExtendGrace = "EXTEND_GRACE";
    public const string CancelRelease = "CANCEL_RELEASE";

    /// <summary>The audit row WARD_EXTEND_GRACE (the ward service prefixes its decisions with WARD_).</summary>
    public const string ExtendAuditAction = "WARD_EXTEND_GRACE";
    public const string ReleaseAuditAction = "SIDE10_RELEASE";
    public const string BlockedNotificationType = "SLOT_RELEASE_BLOCKED";
    public const string ReleasedNotificationType = "SLOT_RELEASED";
    public const string NotificationEntityType = "AddressChange";

    /// <summary>Release states shown to the vendor.</summary>
    public const string PendingRelease = "PENDING_RELEASE";
    public const string Released = "RELEASED";

    /// <summary>The last day of the grace period (Vietnamese calendar), counted from the day the change was requested.</summary>
    public static DateOnly GraceEndsOn(DateTime requestedAtUtc, int extensionDays) =>
        BusinessCalendar.DateOf(requestedAtUtc).AddDays(GraceDays + extensionDays);

    /// <summary>The slot goes back on the day after the grace period ends, not on its last day.</summary>
    public static bool IsDue(DateOnly graceEndsOn, DateOnly today) => today > graceEndsOn;
}

/// <summary>SlotTransferRequests.transfer_status values (DB CHECK).</summary>
public static class TransferStatuses
{
    public const string Pending = "PENDING";
    public const string AcceptedByReceiver = "ACCEPTED_BY_RECEIVER";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";

    /// <summary>Statuses that count as an open transfer for a contract.</summary>
    public static readonly string[] Open = [Pending, AcceptedByReceiver];
}

/// <summary>Direction filter for listing a vendor's slot transfer requests (SIDE-12/13).</summary>
public static class TransferDirections
{
    public const string Outgoing = "outgoing";
    public const string Incoming = "incoming";
    public static readonly string[] All = [Outgoing, Incoming];
}

/// <summary>DigitalPermits.permit_status values (DB CHECK).</summary>
public static class PermitStatuses
{
    public const string Active = "ACTIVE";
    public const string Suspended = "SUSPENDED";
    public const string Revoked = "REVOKED";
}

/// <summary>vw_PermitValidity.effective_status computed values (SIDE-08, WARD-11, BUY-02).</summary>
public static class PermitEffectiveStatuses
{
    public const string Valid = "VALID";
    public const string NotYetValid = "NOT_YET_VALID";
    public const string Suspended = "SUSPENDED";
    public const string Expired = "EXPIRED";
    public const string Revoked = "REVOKED";
}

/// <summary>FeeScheduleItems.item_status / Penalties.penalty_status values relevant to SIDE-07's debt check.</summary>
public static class DebtStatuses
{
    public const string FeeItemPending = "PENDING";
    public const string FeeItemPaid = "PAID";
    public const string FeeItemOverdue = "OVERDUE";
    /// <summary>Phase D: a future instalment dropped by a voluntary contract cancellation
    /// (SIDE-07) -- never refunded (it was never paid), never collected.</summary>
    public const string FeeItemCancelled = "CANCELLED";
    public const string PenaltyUnpaid = "UNPAID";
}

/// <summary>Messages for the Sidewalk Slot & Rental workflow (SIDE).</summary>
public static class SideMessages
{
    public const string SlotNotFound = "Sidewalk slot not found.";
    public const string SlotNotAvailable = "This slot is not available for rent.";
    public const string SlotAlreadyBooked = "This slot already has an active contract for the requested period.";
    public const string ApplicationSubmitted = "Your rental application has been submitted successfully.";
    public const string ApplicationNotFound = "Rental application not found.";
    public const string ApplicationAlreadyOpenForSlot = "This slot already has an application under review.";
    public const string ZoneApplicationDeadlinePassed = "This zone's application deadline has passed; it is no longer accepting new rental applications.";
    public const string ApplicationNotWithdrawable = "This application can no longer be withdrawn because it has already been decided.";
    public const string ApplicationWithdrawn = "Your rental application has been withdrawn.";
    public const string NotEligibleForAdjacent = "Only fixed-storefront vendors may apply for a storefront-adjacent slot."; // BR pre-check
    public const string RegistrationMissingAddress = "This registration has no address on file to measure adjacency from.";
    public const string OutsideAdjacentRadius = "The selected slot is too far from the registered business address."; // BR-11
    public const string AlreadyHasActiveAdjacentContract = "This registration already has an active storefront-adjacent contract."; // BR-12
    public const string ContractNotFound = "Rental contract not found.";
    public const string CannotReturnWithDebt = "Cannot return a slot while fees are overdue or penalties unpaid."; // mirrors TR_RentalContracts_NoCancelWithDebt
    public const string RenewalAlreadyOpen = "A renewal request is already pending for this contract.";
    public const string RenewalRequested = "Your renewal request has been submitted successfully.";
    public const string RenewalNotFound = "Renewal request not found.";
    public const string RenewalNotWithdrawable = "This renewal request can no longer be withdrawn because it has already been decided.";
    public const string RenewalWithdrawn = "Your renewal request has been withdrawn.";
    public const string ContractNotActive = "This action requires an active rental contract.";
    public const string ContractCancelled = "Your rental slot has been returned successfully.";
    public const string PermitNotFound = "No digital permit has been issued for this contract yet.";
    public const string ProposalPhotoRequired = "A photo of the proposed location is required."; // WARD-16 evidence
    public const string ProposalPhotoInvalid = "Ảnh vị trí đề xuất không hợp lệ; vui lòng tải ảnh lên lại.";
    public const string ZoneNotFound = "Please select a valid pricing zone.";
    public const string ProposalDimensionInvalid = "Kích thước ô phải lớn hơn 0 và không quá 999,99 m.";
    public const string SlotCodeGenerationFailed = "Could not generate a unique slot code. Please try again.";
    public const string SlotProposed = "Your proposed slot has been submitted for review.";
    public const string AddressChangeNotEligible = "Only fixed-storefront registrations may request an address change.";
    public const string AddressChangeAlreadyOpen = "An address change request is already pending for this registration.";
    public const string AddressChangeNotFound = "Address change request not found.";
    public const string AddressChangeRequested = "Your address change request has been submitted successfully.";
    public const string ReleasedContractNotOwned = "The slot to release does not belong to this registration.";
    public const string TransferSameVendor = "Không thể chuyển nhượng ô cho chính mình.";
    public const string TransferAlreadyOpen = "Hợp đồng này đang có một yêu cầu chuyển nhượng chờ xử lý.";
    public const string ReceiverNotFound = "Không tìm thấy tài khoản hộ kinh doanh với số điện thoại này.";
    public const string ReceiverNotApproved = "Hộ nhận chưa có hồ sơ đăng ký kinh doanh được duyệt."; // BR-26
    public const string TransferBlockedByDebt = "Không thể chuyển nhượng ô khi còn phí quá hạn hoặc tiền phạt chưa nộp."; // BR-27
    public const string TransferNotFound = "Không tìm thấy yêu cầu chuyển nhượng ô.";
    public const string TransferNotPending = "Yêu cầu chuyển nhượng này không còn chờ xử lý.";
    public const string NotTheReceivingVendor = "Chỉ hộ nhận mới được đồng ý hoặc từ chối yêu cầu chuyển nhượng này.";
    public const string TransferRequested = "Đã gửi yêu cầu chuyển nhượng ô.";
    public const string TransferAccepted = "Bạn đã đồng ý nhận chuyển nhượng ô.";
    public const string TransferDeclined = "Bạn đã từ chối yêu cầu chuyển nhượng ô.";
    public const string ZoneDetailNotFound = "Pricing zone not found.";
    public const string SlotHeldByAnother = "This slot is being held by another vendor. Please try again later.";
    public const string SlotHoldLimitReached = "You have reached the maximum number of held slots. Release one to hold another.";
    public const string SlotHoldNotFound = "You have no active hold on this slot.";
    public const string SlotHeld = "The slot is held for you.";
    public const string SlotHoldReleased = "The slot hold has been released.";
    public const string CommitmentsRequired = "You must accept the commitments before submitting an application.";
}
