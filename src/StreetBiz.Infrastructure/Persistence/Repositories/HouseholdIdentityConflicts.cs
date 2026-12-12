using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// One household business per person: the household head or any household member may stand in
/// only one hộ kinh doanh nationwide (a breach is an administrative offence). A CCCD that already
/// appears, as owner or as member, on ANOTHER live registration blocks this one -- whichever account
/// filed it (BR-06, Bước 2: a household that sells at several places adds business locations
/// instead of filing again). The race-proof guard is <see cref="IdentityClaims"/>; this query also
/// finds older files that were never claimed.
/// </summary>
internal static class HouseholdIdentityConflicts
{
    private const int MaxReported = 10;

    /// <summary>Registrations that hold a person's single household-business slot: every live one, drafts included.</summary>
    public static readonly string[] Live = RegistrationStatuses.Live;

    /// <summary>
    /// At approval only an already APPROVED household counts: two files waiting side by side (from
    /// before this rule) must not block each other, otherwise neither could ever be approved.
    /// </summary>
    public static readonly string[] ApprovedOnly = [RegistrationStatuses.Approved];

    /// <summary>Who filed a registration and the identity numbers on it.</summary>
    public sealed record Identities(long VendorId, string? OwnerIdNumber, IReadOnlyList<string?> MemberIdNumbers)
    {
        public IEnumerable<string?> All => MemberIdNumbers.Prepend(OwnerIdNumber);
    }

    public static async Task<Identities?> IdentitiesOfAsync(
        StreetBizDbContext db, long registrationId, CancellationToken cancellationToken)
    {
        var registration = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.registration_id == registrationId)
            .Select(r => new
            {
                r.vendor_id,
                r.id_number,
                Members = r.HouseholdMembers.Select(m => m.id_number).ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);
        return registration is null
            ? null
            : new Identities(registration.vendor_id, registration.id_number, registration.Members);
    }

    /// <summary>
    /// Registrations other than <paramref name="registrationId"/>, in one of
    /// <paramref name="statuses"/>, whose owner or a member carries one of <paramref name="idNumbers"/>.
    /// </summary>
    public static async Task<IReadOnlyList<long>> FindAsync(
        StreetBizDbContext db,
        long registrationId,
        IEnumerable<string?> idNumbers,
        IReadOnlyCollection<string> statuses,
        CancellationToken cancellationToken)
    {
        var ids = Normalize(idNumbers);
        if (ids.Count == 0)
        {
            return [];
        }

        var asOwner = db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.registration_id != registrationId
                && statuses.Contains(r.registration_status)
                && r.id_number != null
                && ids.Contains(r.id_number))
            .Select(r => r.registration_id);
        var asMember = db.BusinessRegistrationHouseholdMembers.AsNoTracking()
            .Where(m => m.id_number != null
                && ids.Contains(m.id_number)
                && m.registration_id != registrationId
                && statuses.Contains(m.registration.registration_status))
            .Select(m => m.registration_id);

        var owners = await asOwner.Take(MaxReported).ToListAsync(cancellationToken);
        var members = await asMember.Take(MaxReported).ToListAsync(cancellationToken);
        return owners.Concat(members).Distinct().Order().Take(MaxReported).ToList();
    }

    private static List<string> Normalize(IEnumerable<string?> idNumbers) =>
        idNumbers
            .Select(id => id?.Trim())
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
}
