using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// BR-06 lock (RegistrationIdentityClaims, Bước 2). A live registration holds the identification
/// numbers of its owner and its members; an ended one (REJECTED, WITHDRAWN, TERMINATED) holds none.
/// The number is the primary key, so two requests putting one person into two households cannot
/// both commit: the second insert fails, and the caller reports HKD-03.
/// </summary>
internal static class IdentityClaims
{
    /// <summary>
    /// Brings the registration's claims in line with what it holds now, saving the change. Returns
    /// the other registrations that already hold one of its numbers -- empty when every number is
    /// its own. Numbers it could not claim are left unclaimed; the rest are saved.
    /// </summary>
    public static async Task<IReadOnlyList<long>> SyncAsync(
        StreetBizDbContext db, long registrationId, CancellationToken cancellationToken)
    {
        var registration = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.registration_id == registrationId)
            .Select(r => new
            {
                r.registration_status,
                r.id_number,
                Members = r.HouseholdMembers.Select(m => m.id_number).ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (registration is null)
        {
            return [];
        }

        var wanted = RegistrationStatuses.IsLive(registration.registration_status)
            ? registration.Members.Prepend(registration.id_number)
                .Select(id => id?.Trim())
                .Where(id => !string.IsNullOrEmpty(id))
                .Select(id => id!)
                .ToHashSet(StringComparer.Ordinal)
            : [];

        var held = await db.RegistrationIdentityClaims
            .Where(c => c.registration_id == registrationId)
            .ToListAsync(cancellationToken);
        db.RegistrationIdentityClaims.RemoveRange(held.Where(c => !wanted.Contains(c.id_number)));

        var missing = wanted.Except(held.Select(c => c.id_number)).ToList();
        var taken = missing.Count == 0
            ? []
            : await db.RegistrationIdentityClaims.AsNoTracking()
                .Where(c => missing.Contains(c.id_number) && c.registration_id != registrationId)
                .Select(c => c.registration_id)
                .Distinct()
                .ToListAsync(cancellationToken);

        var added = taken.Count > 0
            ? []
            : missing.Select(id => new RegistrationIdentityClaim { id_number = id, registration_id = registrationId }).ToList();
        db.RegistrationIdentityClaims.AddRange(added);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Lost the race: another request claimed a number between the read above and this insert.
            foreach (var claim in added)
            {
                db.Entry(claim).State = EntityState.Detached;
            }

            // The winner may still be committing when this request fails on the lock rather than the
            // key (SQLite reports a busy file before the row is visible), so look again briefly.
            for (var look = 0; look < 10; look++)
            {
                var winners = await db.RegistrationIdentityClaims.AsNoTracking()
                    .Where(c => missing.Contains(c.id_number) && c.registration_id != registrationId)
                    .Select(c => c.registration_id)
                    .Distinct()
                    .ToListAsync(cancellationToken);
                if (winners.Count > 0)
                {
                    return winners;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
            }

            throw;
        }

        return taken;
    }
}
