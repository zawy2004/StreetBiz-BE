namespace StreetBiz.Application.Common.Security;

/// <summary>
/// Notifications that tell somebody there is work waiting for them, or that something was started
/// against them. The web and the app pick the icon, the group and the page to open from the type
/// and the entity, so both are part of the contract.
/// </summary>
public static class WorkNotificationTypes
{
    /// <summary>A file waits for the ward (to the ward), or the ward decided one (to the vendor).</summary>
    public const string WardReview = "WARD_REVIEW";

    /// <summary>A violation record was made: to the ward (a decision is due) and to the household.</summary>
    public const string ViolationRecorded = "VIOLATION_RECORDED";

    /// <summary>To the ward's sanction authorities: exhibits were held without a hold decision,
    /// which must issue within 24 hours or the things go back (Điều 125 khoản 2 Luật XLVPHC).</summary>
    public const string ExhibitHeld = "VIOLATION_EXHIBIT_HELD";

    /// <summary>To the ward: a household gave a slot back.</summary>
    public const string SlotReturned = "SLOT_RETURNED";

    /// <summary>To the receiving household: somebody wants to hand them a slot.</summary>
    public const string TransferRequested = "SLOT_TRANSFER_REQUEST";

    /// <summary>To the household that started the transfer: the other side answered.</summary>
    public const string TransferAnswered = "SLOT_TRANSFER_ANSWERED";

    /// <summary>To the platform administrators: reported content waits for a moderator.</summary>
    public const string ContentReportNew = "CONTENT_REPORT_NEW";

    /// <summary>To the platform administrators and the seller: a buyer complained about an order.</summary>
    public const string ComplaintNew = "ORDER_COMPLAINT_NEW";
}
