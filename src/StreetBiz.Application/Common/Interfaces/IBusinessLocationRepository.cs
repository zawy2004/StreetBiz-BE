using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Interfaces;

/// <summary>
/// A household's business locations (BR-06, Bước 2): the head office, created when the household
/// is confirmed, and every further point of sale, which the ward of that point approves.
/// </summary>
public interface IBusinessLocationRepository
{
    Task<IReadOnlyList<BusinessLocationRow>> ListByRegistrationAsync(long registrationId, CancellationToken cancellationToken);

    Task<BusinessLocationRow?> GetAsync(long locationId, CancellationToken cancellationToken);

    /// <summary>The registration's head office (trụ sở), if it has one.</summary>
    Task<BusinessLocationRow?> FindHeadOfficeAsync(long registrationId, CancellationToken cancellationToken);

    /// <summary>Adds a PENDING location for the ward of <see cref="NewBusinessLocation.WardUnitId"/> to review.</summary>
    Task<long> AddAsync(long registrationId, NewBusinessLocation data, CancellationToken cancellationToken);

    /// <summary>Locations in a ward, in <paramref name="status"/> (all statuses when null), newest first.</summary>
    Task<IReadOnlyList<BusinessLocationRow>> ListForWardAsync(int wardUnitId, string? status, CancellationToken cancellationToken);

    /// <summary>
    /// Approves (ACTIVE) or rejects a PENDING location in one conditional write, records the
    /// officer and tells the vendor. False when the location is no longer pending.
    /// </summary>
    Task<bool> DecideAsync(long locationId, bool approve, string reason, long officerUserId, CancellationToken cancellationToken);
}
