using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Interfaces;

public interface IPlatformAdministrationRepository
{
    Task<IReadOnlyList<FoodCategoryRow>> ListFoodCategoriesAsync(CancellationToken cancellationToken);

    Task<bool> FoodCategoryNameExistsAsync(
        string name,
        int? exceptCategoryId,
        CancellationToken cancellationToken);

    Task<FoodCategoryRow?> CreateFoodCategoryAsync(
        string name,
        long actorUserId,
        CancellationToken cancellationToken);

    Task<FoodCategoryRow?> RenameFoodCategoryAsync(
        int categoryId,
        string name,
        long actorUserId,
        CancellationToken cancellationToken);

    Task<CategoryDeleteOutcome> DeleteFoodCategoryAsync(
        int categoryId,
        long actorUserId,
        CancellationToken cancellationToken);

    Task<PlatformPage<ReportedContentRow>> ListReportedContentAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<ReportedContentRow?> GetReportedContentAsync(
        long reportId,
        CancellationToken cancellationToken);

    Task<ContentDecisionResult> DecideReportedContentAsync(
        long reportId,
        string expectedStatus,
        string decision,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>Undoes a HIDE: the report that hid the content (and any duplicate hidden with it)
    /// is closed as DISMISSED and the content is handed back to its owner.</summary>
    Task<ContentDecisionResult> RestoreReportedContentAsync(
        long reportId,
        string expectedStatus,
        long actorUserId,
        CancellationToken cancellationToken);

    Task<PlatformPage<OrderComplaintRow>> ListOrderComplaintsAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<OrderComplaintRow?> GetOrderComplaintAsync(
        long complaintId,
        CancellationToken cancellationToken);

    Task<ComplaintDecisionResult> DecideOrderComplaintAsync(
        long complaintId,
        ComplaintResolution resolution,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>ADM-02: Customer and Vendor accounts only; officers and admins are never listed.</summary>
    Task<PlatformPage<PlatformAccountRow>> ListAccountsAsync(
        string? role,
        string? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<PlatformAccountDetailRow?> GetAccountAsync(long userId, CancellationToken cancellationToken);

    /// <summary>
    /// ADM-02: moves a Customer/Vendor account between ACTIVE and SUSPENDED in one serializable
    /// transaction together with the audit row and the notification. Suspending also revokes every
    /// session and pauses the vendor's open storefronts; reactivating reopens nothing.
    /// </summary>
    /// <summary>ADM-06: every figure for the period and the one before it, counted in a handful of grouped queries.</summary>
    Task<PlatformDashboardFacts> GetDashboardFactsAsync(
        DashboardRange range,
        CancellationToken cancellationToken);

    Task<AccountStatusChangeResult> ChangeAccountStatusAsync(
        long userId,
        string targetStatus,
        string expectedStatus,
        string? reason,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>Ward officer accounts (WARD_AUTHORITY), provisioned by the platform administrator.</summary>
    Task<PlatformPage<PlatformOfficerRow>> ListOfficersAsync(
        int? wardUnitId,
        string? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<PlatformOfficerRow?> GetOfficerAsync(long userId, CancellationToken cancellationToken);

    Task<OfficerChangeResult> CreateOfficerAsync(
        NewOfficer officer,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>ACTIVE ⇄ SUSPENDED; suspending signs the officer out everywhere.</summary>
    Task<OfficerChangeResult> ChangeOfficerStatusAsync(
        long userId,
        string targetStatus,
        string expectedStatus,
        string? reason,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>WARD-13: the title printed under a sanction decision; null withdraws the authority.</summary>
    Task<OfficerChangeResult> SetSanctionAuthorityAsync(
        long userId,
        string? title,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>Bước 5: replaces the officer's functions (RECEPTION/SPECIALIST/APPROVER) in the registration procedure.</summary>
    Task<OfficerChangeResult> SetOfficerFunctionsAsync(
        long userId,
        IReadOnlyList<string> functions,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>Replaces the password with an already-hashed temporary one, clears any lockout and revokes every session.</summary>
    Task<OfficerChangeResult> ResetOfficerPasswordAsync(
        long userId,
        string passwordHash,
        long actorUserId,
        CancellationToken cancellationToken);

    Task<PlatformPage<PlatformRefundRow>> ListRefundsAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Records a PENDING refund as paid back (SUCCESS) with the transfer reference, notifying the customer and the vendor.</summary>
    Task<RefundMarkResult> MarkRefundCompletedAsync(
        long refundId,
        string expectedStatus,
        string reference,
        long actorUserId,
        CancellationToken cancellationToken);

    /// <summary>The audit trail, newest first. Sign-in events (LOGIN_*, sessions) are left out unless asked for.</summary>
    Task<PlatformPage<AuditLogRow>> ListAuditLogsAsync(
        AuditLogFilter filter,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<AuditLogFacets> GetAuditLogFacetsAsync(bool includeSignIns, CancellationToken cancellationToken);
}
