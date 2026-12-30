using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.DTOs.Sidewalk;

public sealed record SidewalkSlotDto(
    long SlotId,
    string SlotCode,
    int ZoneId,
    string ZoneName,
    int WardUnitId,
    decimal Latitude,
    decimal Longitude,
    decimal? WidthMeters,
    decimal? LengthMeters,
    string SlotStatus,
    string Source,
    decimal PricePerDay,
    TimeOnly? AvailableFrom,
    TimeOnly? AvailableTo,
    double? DistanceMeters,
    IReadOnlyList<string> ImageUrls,
    bool HasPower,
    bool HasWater,
    bool HasTrashBin,
    string? BusinessCategory,
    string? TenantName,
    DateTime? HoldExpiresAt,
    string PriceDisplayUnit,
    decimal? PricePerMonth,
    string RentalMode,
    DateOnly? EventEndDate,
    /// <summary>The rent of a whole-month STANDARD term: what the slot card shows "/tháng".</summary>
    decimal MonthlyPrice,
    decimal? QuarterDiscountPercent,
    /// <summary>True when the ward priced this one slot by hand rather than at the zone's price.</summary>
    bool PriceOverridden = false,
    /// <summary>
    /// Compass bearing (0 = north, clockwise, [0, 180)) of the slot's length side, the side along
    /// the street; null when the ward has not set one (maps then follow the zone's street).
    /// </summary>
    decimal? BearingDegrees = null,
    /// <summary>
    /// How the vendor viewing the map stands to this slot: RENTING, APPLIED or HOLDING
    /// (<see cref="Common.Security.SlotViewerRelations"/>); null when it is not theirs, and always
    /// null for anyone who is not a vendor.
    /// </summary>
    string? ViewerRelation = null);

/// <summary>Maps domain records to DTOs for the Sidewalk Slot API.</summary>
public static class SlotMapper
{
    public static SidewalkSlotDto ToDto(this SlotRow r, double? distanceMeters, string? viewerRelation = null) => new(
        r.SlotId, r.SlotCode, r.ZoneId, r.ZoneName, r.WardUnitId,
        r.Latitude, r.Longitude, r.WidthMeters, r.LengthMeters,
        r.SlotStatus, r.Source, r.Pricing.PricePerDay, r.AvailableFrom, r.AvailableTo,
        distanceMeters,
        r.ImageUrls, r.HasPower, r.HasWater, r.HasTrashBin, r.BusinessCategory, r.TenantName,
        r.HoldExpiresAt is { } holdExpiresAt ? DateTime.SpecifyKind(holdExpiresAt, DateTimeKind.Utc) : null,
        r.PriceDisplayUnit, r.Pricing.BillsByMonth ? r.Pricing.PricePerMonth : r.PricePerMonth, r.RentalMode, r.EventEndDate,
        r.Pricing.MonthlyPrice, r.QuarterDiscountPercent, r.IsPriceOverridden, r.BearingDegrees, viewerRelation);
}

public sealed record SlotProposalDto(
    long SlotId,
    string SlotCode,
    decimal Latitude,
    decimal Longitude,
    string ProposalReviewStatus,
    string ProposalPhotoUrl,
    string? ProposalReviewReason,
    DateTime CreatedAt);

/// <summary>Maps domain records to DTOs for the Slot Proposal API (SIDE-11).</summary>
public static class SlotProposalMapper
{
    public static SlotProposalDto ToDto(this SlotProposalRow r) => new(
        r.SlotId, r.SlotCode, r.Latitude, r.Longitude,
        r.ProposalReviewStatus, r.ProposalPhotoUrl, r.ProposalReviewReason, r.CreatedAt);
}
