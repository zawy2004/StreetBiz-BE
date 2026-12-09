using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Interfaces;

/// <summary>
/// The lookups behind the household-registration rules (Mẫu số 1, HKD-xx): the ward's pilot
/// parameters, the business-line catalogue, duplicate names in the ward and whether OCR filled
/// the owner's fields.
/// </summary>
public interface IRegistrationRulesData
{
    /// <summary>The ward's policy, or <see cref="WardRegistrationPolicy.Default"/> when it has none.</summary>
    Task<WardRegistrationPolicy> GetPolicyAsync(int wardUnitId, CancellationToken cancellationToken);

    /// <summary>The catalogue entries for the given codes; unknown codes are simply absent.</summary>
    Task<IReadOnlyList<BusinessLineCatalogEntry>> FindBusinessLinesAsync(
        IReadOnlyCollection<string> codes, CancellationToken cancellationToken);

    /// <summary>Catalogue entries whose code starts with, or whose name contains, the query (accents and case ignored).</summary>
    Task<IReadOnlyList<BusinessLineCatalogEntry>> SearchBusinessLinesAsync(
        string? query, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// HKD-04: true when another registration in the ward, not rejected or withdrawn, carries the
    /// same name (prefix, accents and case ignored).
    /// </summary>
    Task<bool> IsNameTakenInWardAsync(
        int wardUnitId, string displayName, long excludeRegistrationId, CancellationToken cancellationToken);

    /// <summary>HKD-01: true when the registration's CCCD photo was read by OCR.</summary>
    Task<bool> HasIdentityOcrDataAsync(long registrationId, CancellationToken cancellationToken);
}
