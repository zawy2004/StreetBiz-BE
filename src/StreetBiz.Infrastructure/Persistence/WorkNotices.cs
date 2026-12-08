using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>What a notice says and what opening it leads to.</summary>
internal sealed record WorkNotice(string Type, string Title, string Body, string EntityType, long EntityId);

/// <summary>
/// Adds "there is work for you" notifications. Nothing is saved here: the caller saves them, in its
/// own transaction when it has one, so a notice never outlives a change that was rolled back.
/// </summary>
internal static class WorkNotices
{
    private const int MaxBody = 1000; // Notifications.body

    public static void Add(StreetBizDbContext db, long userId, WorkNotice notice, DateTime nowUtc) =>
        db.Notifications.Add(new Notification
        {
            user_id = userId,
            notification_type = notice.Type,
            title = notice.Title,
            body = notice.Body.Length <= MaxBody ? notice.Body : notice.Body[..(MaxBody - 1)] + "…",
            related_entity_type = notice.EntityType,
            related_entity_id = notice.EntityId,
            is_read = false,
            sent_at = nowUtc,
        });

    /// <summary>
    /// Every active officer of the ward (with <paramref name="authorityOnly"/>, only those holding a
    /// sanction authority title). The officer who did it is left out when a colleague is there to
    /// act, but not when they are the only one: the work is still theirs.
    /// </summary>
    public static async Task AddForWardAsync(
        StreetBizDbContext db, int wardId, WorkNotice notice, DateTime nowUtc, CancellationToken cancellationToken,
        long? actingOfficerId = null, bool authorityOnly = false)
    {
        var officers = await db.UserAccounts.AsNoTracking()
            .Where(u => u.role_code == RoleCodes.WardAuthority
                && u.ward_unit_id == wardId
                && u.account_status == AccountStatuses.Active
                && (!authorityOnly || u.sanction_authority_title != null))
            .Select(u => u.user_id)
            .ToListAsync(cancellationToken);
        var others = officers.Where(id => id != actingOfficerId).ToList();
        foreach (var officer in others.Count > 0 ? others : officers)
        {
            Add(db, officer, notice, nowUtc);
        }
    }

    public static async Task AddForAdminsAsync(
        StreetBizDbContext db, WorkNotice notice, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var admins = await db.UserAccounts.AsNoTracking()
            .Where(u => u.role_code == RoleCodes.PlatformAdmin && u.account_status == AccountStatuses.Active)
            .Select(u => u.user_id)
            .ToListAsync(cancellationToken);
        foreach (var admin in admins)
        {
            Add(db, admin, notice, nowUtc);
        }
    }

    public static async Task AddForVendorAsync(
        StreetBizDbContext db, long vendorId, WorkNotice notice, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (await db.Vendors.AsNoTracking().Where(v => v.vendor_id == vendorId)
                .Select(v => (long?)v.user_id).SingleOrDefaultAsync(cancellationToken) is { } userId)
        {
            Add(db, userId, notice, nowUtc);
        }
    }
}
