using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.DTOs.BusinessLocations;

/// <summary>A business location as the vendor and the ward see it.</summary>
public sealed record BusinessLocationDto(
    long LocationId,
    long RegistrationId,
    string RegistrationName,
    string Address,
    int WardUnitId,
    decimal? Latitude,
    decimal? Longitude,
    string Status,
    bool IsHeadOffice,
    string? ReviewDecisionReason,
    DateTime? ReviewedAt,
    DateTime CreatedAt);

public static class BusinessLocationMapper
{
    public static BusinessLocationDto ToDto(this BusinessLocationRow r) => new(
        r.LocationId, r.RegistrationId, r.RegistrationName, r.Address, r.WardUnitId, r.Latitude, r.Longitude,
        r.Status, r.IsHeadOffice, r.ReviewDecisionReason, r.ReviewedAt, r.CreatedAt);
}
