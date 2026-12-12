namespace StreetBiz.Application.Common.Models;

/// <summary>A business location of a household (BusinessLocations).</summary>
public sealed record BusinessLocationRow(
    long LocationId,
    long RegistrationId,
    string RegistrationName,
    long VendorId,
    string Address,
    int WardUnitId,
    decimal? Latitude,
    decimal? Longitude,
    string Status,
    bool IsHeadOffice,
    string? ReviewDecisionReason,
    DateTime? ReviewedAt,
    DateTime CreatedAt);

/// <summary>A point of sale the vendor adds to their household.</summary>
public sealed record NewBusinessLocation(string Address, int WardUnitId, decimal? Latitude, decimal? Longitude);
