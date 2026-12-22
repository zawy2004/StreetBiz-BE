using System.Globalization;
using System.Text.RegularExpressions;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.WardConfiguration;

#region WARD-03 Penalty schedule
public sealed record PenaltyRateDto(
    int ScheduleId,
    decimal Amount,
    long? BracketMin,
    long? BracketMax,
    string? LegalBasis,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    DateTime CreatedAt,
    bool IsInUse,
    /// <summary>The officer who set this rate (PenaltyFeeSchedules.created_by), for BR-46 traceability.</summary>
    string ActorName,
    /// <summary>What the cited provision allows besides the fine (see <see cref="SetPenaltyRateRequest"/>).</summary>
    bool AllowsWarning = false,
    int? PermitSuspensionMinMonths = null,
    int? PermitSuspensionMaxMonths = null,
    bool AllowsConfiscation = false);

public sealed record WardPenaltyTypeDto(
    string ViolationType,
    string Description,
    bool IsActive,
    bool HasLegalBasis,
    PenaltyRateDto? Current,
    PenaltyRateDto? Scheduled);

public sealed record SetPenaltyRateRequest(
    string ViolationType,
    string DocumentRef,
    string Article,
    string Clause,
    string? Point,
    string Behavior,
    long BracketMin,
    long BracketMax,
    DateOnly EffectiveFrom,
    int? ExpectedCurrentScheduleId,
    /// <summary>The cited provision provides a warning for this behaviour (Điều 22 Luật XLVPHC).</summary>
    bool AllowsWarning = false,
    /// <summary>The provision's tước-giấy-phép frame in months (Điều 25): both or neither, 1-24.</summary>
    int? PermitSuspensionMinMonths = null,
    int? PermitSuspensionMaxMonths = null,
    /// <summary>The provision provides confiscation of exhibits (Điều 26).</summary>
    bool AllowsConfiscation = false);
#endregion

#region WARD-02 Pricing zones
public sealed record ZoneFeeComponentInput(string ComponentName, string CalcBasis, long UnitAmount, string? LegalBasis = null);

public sealed record ZoneFeeComponentView(int ComponentId, string ComponentName, string CalcBasis, decimal UnitAmount, int SortOrder, string? LegalBasis = null);

public sealed record WardZoneDto(
    int ZoneId,
    string ZoneName,
    string? ZoneCode,
    decimal PricePerDay,
    TimeOnly? AvailableFrom,
    TimeOnly? AvailableTo,
    bool IsOvernight,
    string? RegulationRef,
    string? SegmentFrom,
    string? SegmentTo,
    DateOnly? ApplicationDeadline,
    int SlotCount,
    int ActiveSlotCount,
    int FeatureCount,
    IReadOnlyList<ZoneFeeComponentView> FeeComponents,
    string VersionToken,
    string PriceDisplayUnit,
    decimal? PricePerMonth,
    string RentalMode,
    DateOnly? EventStartDate,
    DateOnly? EventEndDate,
    decimal? QuarterDiscountPercent = null,
    IReadOnlyList<ZoneStreetSegmentDto>? StreetSegments = null,
    string? FeeLegalBasis = null,
    decimal AreaHalfWidthMeters = ZoneLimits.DefaultAreaHalfWidthMeters,
    /// <summary>The zone's own centre line: its area, drawn as soon as the zone exists. Null on a
    /// zone made before it existed.</summary>
    ZoneStreetAxisDto? AreaAxis = null);

/// <summary>A street's centre line, start to end. Side A of the slot plan is on the left of
/// start -> end. Slots and features stay stored as plain coordinates; this is only the frame the
/// ward's slot-plan editor lays them out along.</summary>
public sealed record ZoneStreetAxisDto(
    decimal StartLatitude,
    decimal StartLongitude,
    decimal EndLatitude,
    decimal EndLongitude);

/// <summary>One stretch of a zone's street, drawn as its own slot plan (a zone on a street that
/// bends, or in two places, has several). Each slot and feature is drawn on the stretch nearest to
/// it. PlannedSlotsA/B: how many positions each side shows, spread evenly; null = not planned.</summary>
public sealed record ZoneStreetSegmentDto(int SegmentId, ZoneStreetAxisDto Axis, int? PlannedSlotsA, int? PlannedSlotsB);

public sealed record AddZoneStreetSegmentRequest(ZoneStreetAxisDto Axis, string VersionToken);

/// <summary>
/// Several stretches saved at once, in order: the straight pieces of one line picked along a street
/// that bends. All are saved or none.
/// </summary>
public sealed record AddZoneStreetSegmentsRequest(IReadOnlyList<ZoneStreetAxisDto> Axes, string VersionToken);

/// <summary>Redraws a stretch and sets its positions per side (send the current ones to keep them).</summary>
public sealed record UpdateZoneStreetSegmentRequest(
    ZoneStreetAxisDto Axis, int? PlannedSlotsA, int? PlannedSlotsB, string VersionToken);

/// <summary>One piece of a stretch that is being split, with the positions each side of it shows.</summary>
public sealed record ZoneStreetPieceDto(ZoneStreetAxisDto Axis, int? PlannedSlotsA, int? PlannedSlotsB);

/// <summary>
/// Replaces one stretch with the pieces it is cut into, in order. The pieces must follow on from
/// each other and together run from the old stretch's start to its end. All saved or none.
/// </summary>
public sealed record SplitZoneStreetSegmentRequest(IReadOnlyList<ZoneStreetPieceDto> Pieces, string VersionToken);

/// <summary>
/// Regulation parts are composed server-side into regulation_ref. On update, leaving all three
/// null keeps the stored reference unchanged.
/// </summary>
public sealed record UpsertZoneRequest(
    string ZoneName,
    string ZoneCode,
    long PricePerDay,
    TimeOnly? AvailableFrom,
    TimeOnly? AvailableTo,
    string? RegulationNumber,
    DateOnly? RegulationIssuedOn,
    string? RegulationIssuer,
    string? SegmentFrom,
    string? SegmentTo,
    DateOnly? ApplicationDeadline,
    IReadOnlyList<ZoneFeeComponentInput> FeeComponents,
    string? ChangeReason,
    string? VersionToken,
    /// <summary>"DAY" (default) or "MONTH". When MONTH, PricePerMonth is required, whole-month
    /// terms are billed at it, and PricePerDay is derived from it (ROUND(PricePerMonth / 30, 0))
    /// for EVENT and part-month terms rather than taken as-is.</summary>
    string PriceDisplayUnit = "DAY",
    long? PricePerMonth = null,
    /// <summary>"STANDARD" (default, long-term) or "EVENT" (short-term/pop-up, keeps the
    /// existing day-by-day rental flow). EVENT requires EventStartDate/EventEndDate and may
    /// not use PriceDisplayUnit MONTH.</summary>
    string RentalMode = "STANDARD",
    DateOnly? EventStartDate = null,
    DateOnly? EventEndDate = null,
    /// <summary>STANDARD only: % taken off the rent of a 3/6/12-month term; null = no discount.</summary>
    decimal? QuarterDiscountPercent = null,
    /// <summary>The HĐND resolution behind the zone's fee rate. Null keeps what is stored.</summary>
    string? FeeLegalBasis = null,
    /// <summary>How far either side of the zone's centre lines a slot may stand. Null keeps what
    /// is stored (the default on a new zone).</summary>
    decimal? AreaHalfWidthMeters = null,
    /// <summary>The zone's own centre line, the two points picked on the map. Its area is this
    /// line plus or minus the half width, and its stretches lie inside it. On an update a new line
    /// redraws the area (every stretch, and every slot that was inside, must stay inside); null
    /// keeps the stored one.</summary>
    ZoneStreetAxisDto? AreaAxis = null);

/// <summary>The pricing fields default to "unchanged" so older clients that only send a day
/// price keep previewing exactly what they did before.</summary>
public sealed record ZoneImpactPreviewRequest(
    long PricePerDay,
    TimeOnly? AvailableFrom,
    TimeOnly? AvailableTo,
    IReadOnlyList<ZoneFeeComponentInput> FeeComponents,
    string? PriceDisplayUnit = null,
    long? PricePerMonth = null,
    decimal? QuarterDiscountPercent = null);

public sealed record ZoneImpactItem(string Kind, long Id, string SlotCode, string VendorName, int TermDays, decimal CurrentTotal, decimal NewTotal);

public sealed record ZoneImpactPreviewDto(
    /// <summary>True when the price-per-day OR the fee components changed -- either one changes
    /// the total a pending application or renewal will be charged once approved.</summary>
    bool AmountChanged,
    bool HoursChanged,
    IReadOnlyList<ZoneImpactItem> PendingApplications,
    IReadOnlyList<ZoneImpactItem> OpenRenewals,
    int ActiveContractsAffectedByHours,
    decimal TotalDelta,
    int VendorsToNotify);

public sealed record ConfigHistoryEntryDto(long AuditId, string Action, string ActorName, DateTime CreatedAt, string? Details);

/// <summary>Who rents a slot: the running contract and what waits on it, an application waiting
/// on the slot, and who rented it before (latest first).</summary>
public sealed record WardSlotTenancyDto(
    WardSlotContractDto? Current,
    WardSlotRenewalDto? OpenRenewal,
    WardSlotApplicationDto? OpenApplication,
    IReadOnlyList<WardSlotContractDto> Past);

/// <summary>One rental contract of a slot. <c>RenewalCount</c>: renewals approved on it.</summary>
public sealed record WardSlotContractDto(
    long ContractId,
    string VendorName,
    string? VendorPhone,
    string? StorefrontName,
    string ContractStatus,
    DateOnly StartDate,
    DateOnly EndDate,
    int RenewalCount);

/// <summary>A renewal waiting on the running contract: it would move the end date from
/// <c>CurrentEndDate</c> to <c>ProposedEndDate</c>.</summary>
public sealed record WardSlotRenewalDto(
    long RenewalId,
    string Status,
    int RequestedTermDays,
    DateOnly CurrentEndDate,
    DateOnly ProposedEndDate,
    DateTime CreatedAt);

/// <summary>A rental application waiting on the slot.</summary>
public sealed record WardSlotApplicationDto(
    long ApplicationId,
    string VendorName,
    string Status,
    int RequestedTermDays,
    DateTime CreatedAt);
#endregion

#region WARD-01 Slot grid & street features
public sealed record PlacementIssue(
    string Severity,
    string Code,
    string Message,
    int? FeatureId,
    long? SlotId,
    double? DistanceMeters);

public static class PlacementSeverities
{
    public const string Block = "BLOCK";
    public const string Warn = "WARN";
}

public sealed record WardSlotDto(
    long SlotId,
    string SlotCode,
    int ZoneId,
    string ZoneName,
    decimal Latitude,
    decimal Longitude,
    decimal? WidthMeters,
    decimal? LengthMeters,
    string Status,
    string Source,
    bool HasPower,
    bool HasWater,
    bool HasTrashBin,
    string? BusinessCategory,
    bool CanHardDelete,
    bool CanEditGeometry,
    string VersionToken,
    IReadOnlyList<string>? ImageUrls = null,
    /// <summary>
    /// Compass bearing (0 = north, clockwise, [0, 180)) of the slot's length side, the side that runs
    /// along the street. null = not set: maps lay the slot along the street fitted through its zone.
    /// </summary>
    decimal? BearingDegrees = null);

public sealed record WardStreetFeatureDto(
    int FeatureId,
    int ZoneId,
    string FeatureType,
    string Label,
    decimal Latitude,
    decimal Longitude,
    bool BlocksBusiness,
    string? Note,
    double? ClearanceMeters,
    string VersionToken);

public sealed record WardSlotGridDto(
    IReadOnlyList<WardSlotDto> Slots,
    IReadOnlyList<WardStreetFeatureDto> Features,
    bool BoundaryConfigured,
    bool ClearanceCheckEnabled);

public sealed record SlotPlacementInput(
    int ZoneId,
    decimal Latitude,
    decimal Longitude,
    decimal WidthMeters,
    decimal LengthMeters,
    /// <summary>See <see cref="WardSlotDto.BearingDegrees"/>. null = the standing slot's, else the street's.</summary>
    decimal? BearingDegrees = null);

public sealed record PlacementCheckDto(bool BoundaryVerified, IReadOnlyList<PlacementIssue> Issues);

public sealed record CreateSlotRequest(
    int ZoneId,
    string? SlotCode,
    decimal Latitude,
    decimal Longitude,
    decimal WidthMeters,
    decimal LengthMeters,
    bool HasPower,
    bool HasWater,
    bool HasTrashBin,
    string? BusinessCategory,
    bool AcknowledgeWarnings,
    string? WarningReason,
    IReadOnlyList<string>? ImageUrls = null,
    /// <summary>See <see cref="WardSlotDto.BearingDegrees"/>; null = follow the street.</summary>
    decimal? BearingDegrees = null);

public sealed record UpdateSlotRequest(
    int ZoneId,
    string SlotCode,
    decimal Latitude,
    decimal Longitude,
    decimal WidthMeters,
    decimal LengthMeters,
    bool HasPower,
    bool HasWater,
    bool HasTrashBin,
    string? BusinessCategory,
    string VersionToken,
    bool AcknowledgeWarnings,
    string? WarningReason,
    /// <summary>null keeps the current photos; a list replaces them all (first = cover, max 6).</summary>
    IReadOnlyList<string>? ImageUrls = null,
    /// <summary>
    /// null keeps the current bearing (a client that does not know about bearings never clears one);
    /// a value sets it. See <see cref="WardSlotDto.BearingDegrees"/>.
    /// </summary>
    decimal? BearingDegrees = null);

public sealed record SetSlotStatusRequest(string Status, string Reason, string VersionToken);

public sealed record SlotMutationResultDto(WardSlotDto Slot, PlacementCheckDto Check);

public sealed record BatchPreviewRequest(
    int ZoneId,
    decimal StartLatitude,
    decimal StartLongitude,
    decimal EndLatitude,
    decimal EndLongitude,
    decimal WidthMeters,
    decimal LengthMeters,
    decimal GapMeters);

public sealed record BatchCandidateDto(int Index, string ProposedCode, decimal Latitude, decimal Longitude, IReadOnlyList<PlacementIssue> Issues);

public sealed record BatchPreviewDto(bool BoundaryVerified, IReadOnlyList<BatchCandidateDto> Candidates);

public sealed record BatchSlotPosition(decimal Latitude, decimal Longitude);

public sealed record BatchCreateRequest(
    int ZoneId,
    IReadOnlyList<BatchSlotPosition> Positions,
    decimal WidthMeters,
    decimal LengthMeters,
    bool HasPower,
    bool HasWater,
    bool HasTrashBin,
    string? BusinessCategory,
    bool AcknowledgeWarnings,
    string? WarningReason);

public sealed record UpsertStreetFeatureRequest(
    int ZoneId,
    string FeatureType,
    string Label,
    decimal Latitude,
    decimal Longitude,
    bool BlocksBusiness,
    string? Note,
    string? VersionToken);

public sealed record StreetFeatureMutationResultDto(WardStreetFeatureDto Feature, IReadOnlyList<PlacementIssue> AffectedSlots);
#endregion

#region WardCompliancePolicy (Phase A)
/// <summary>Null fields mean the feature is off for this ward -- no "consider revoking" banner,
/// no overdue-penalty reminder sweep. A ward opts in explicitly.</summary>
public sealed record WardCompliancePolicyDto(
    int? ViolationThresholdCount,
    int? ViolationWindowDays,
    int? UnpaidPenaltyGraceDays,
    DateTime? UpdatedAt,
    string? UpdatedByName);

public sealed record UpsertWardCompliancePolicyRequest(
    int? ViolationThresholdCount,
    int? ViolationWindowDays,
    int? UnpaidPenaltyGraceDays);
#endregion

public static class StreetFeatureTypes
{
    public static readonly string[] All = ["TRANSFORMER", "HYDRANT", "TREE", "LIGHT_POLE", "BUS_STOP", "PARKING"];
}

public static class ZoneRegulationText
{
    /// <summary>PricingZones.regulation_ref is NVARCHAR(120).</summary>
    public const int MaxLength = 120;

    public static string Compose(string number, DateOnly issuedOn, string issuer) =>
        $"{number.Trim()} ngày {issuedOn.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} của {issuer.Trim()}";
}

public static class ZoneHours
{
    public static bool IsOvernight(TimeOnly? from, TimeOnly? to) => from is not null && to is not null && from > to;
}

/// <summary>
/// Formats and reads the legal_basis text. The bracket is embedded as "(khung A - Bđ)" -- the
/// same shape the demo seed already uses -- so rows written before WARD-03 existed still parse.
/// </summary>
public static partial class LegalBasisText
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public const int MaxLength = 500;

    public static string Format(string documentRef, string article, string clause, string? point, string behavior, long min, long max)
    {
        var location = $"Điều {article.Trim()}, khoản {clause.Trim()}";
        if (!string.IsNullOrWhiteSpace(point))
            location += $", điểm {point.Trim()}";
        return $"{documentRef.Trim()}, {location}: {behavior.Trim()} (khung {min.ToString("N0", Vi)} - {max.ToString("N0", Vi)}đ)";
    }

    public static (long Min, long Max)? TryParseBracket(string? legalBasis)
    {
        if (string.IsNullOrWhiteSpace(legalBasis)) return null;
        var match = BracketPattern().Match(legalBasis);
        if (!match.Success) return null;
        var min = long.Parse(match.Groups[1].Value.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        var max = long.Parse(match.Groups[2].Value.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
        return (min, max);
    }

    /// <summary>
    /// Luật XLVPHC Điều 23 khoản 4: without mitigating/aggravating circumstances the specific
    /// fine is the average of the bracket. Rounded down to whole VND, in the violator's favour.
    /// </summary>
    public static long Midpoint(long min, long max) => (min + max) / 2;

    [GeneratedRegex(@"\(khung\s+([\d.]+)\s*-\s*([\d.]+)\s*đ\)")]
    private static partial Regex BracketPattern();
}

public interface IWardConfigurationService
{
    // WARD-03
    Task<IReadOnlyList<WardPenaltyTypeDto>> ListPenaltyOverviewAsync(WardActor actor, CancellationToken ct);
    Task<IReadOnlyList<PenaltyRateDto>> ListPenaltyHistoryAsync(WardActor actor, string violationType, CancellationToken ct);
    Task<WardPenaltyTypeDto> SetPenaltyRateAsync(WardActor actor, SetPenaltyRateRequest request, CancellationToken ct);
    Task<WardPenaltyTypeDto> CancelScheduledPenaltyRateAsync(WardActor actor, int scheduleId, CancellationToken ct);

    // WARD-02
    Task<IReadOnlyList<WardZoneDto>> ListZonesAsync(WardActor actor, CancellationToken ct);
    Task<WardZoneDto> GetZoneAsync(WardActor actor, int zoneId, CancellationToken ct);
    Task<WardZoneDto> CreateZoneAsync(WardActor actor, UpsertZoneRequest request, CancellationToken ct);
    Task<WardZoneDto> UpdateZoneAsync(WardActor actor, int zoneId, UpsertZoneRequest request, CancellationToken ct);
    Task DeleteZoneAsync(WardActor actor, int zoneId, string versionToken, CancellationToken ct);
    Task<ZoneImpactPreviewDto> PreviewZoneImpactAsync(WardActor actor, int zoneId, ZoneImpactPreviewRequest request, CancellationToken ct);
    Task<IReadOnlyList<ConfigHistoryEntryDto>> ListZoneHistoryAsync(WardActor actor, int zoneId, CancellationToken ct);
    Task<WardZoneDto> AddZoneStreetSegmentAsync(WardActor actor, int zoneId, AddZoneStreetSegmentRequest request, CancellationToken ct);
    Task<WardZoneDto> AddZoneStreetSegmentsAsync(WardActor actor, int zoneId, AddZoneStreetSegmentsRequest request, CancellationToken ct);
    Task<WardZoneDto> UpdateZoneStreetSegmentAsync(WardActor actor, int zoneId, int segmentId, UpdateZoneStreetSegmentRequest request, CancellationToken ct);
    Task<WardZoneDto> SplitZoneStreetSegmentAsync(WardActor actor, int zoneId, int segmentId, SplitZoneStreetSegmentRequest request, CancellationToken ct);
    Task<WardZoneDto> DeleteZoneStreetSegmentAsync(WardActor actor, int zoneId, int segmentId, string versionToken, CancellationToken ct);

    // WARD-01
    Task<WardSlotGridDto> GetSlotGridAsync(WardActor actor, int? zoneId, CancellationToken ct);
    Task<PlacementCheckDto> CheckPlacementAsync(WardActor actor, SlotPlacementInput input, long? ignoreSlotId, CancellationToken ct);
    Task<SlotMutationResultDto> CreateSlotAsync(WardActor actor, CreateSlotRequest request, CancellationToken ct);
    Task<SlotMutationResultDto> UpdateSlotAsync(WardActor actor, long slotId, UpdateSlotRequest request, CancellationToken ct);
    Task<WardSlotDto> SetSlotStatusAsync(WardActor actor, long slotId, SetSlotStatusRequest request, CancellationToken ct);
    Task DeleteSlotAsync(WardActor actor, long slotId, string versionToken, CancellationToken ct);
    Task<BatchPreviewDto> PreviewBatchAsync(WardActor actor, BatchPreviewRequest request, CancellationToken ct);
    Task<IReadOnlyList<WardSlotDto>> CreateBatchAsync(WardActor actor, BatchCreateRequest request, CancellationToken ct);
    Task<IReadOnlyList<ConfigHistoryEntryDto>> ListSlotHistoryAsync(WardActor actor, long slotId, CancellationToken ct);
    Task<WardSlotTenancyDto> GetSlotTenancyAsync(WardActor actor, long slotId, CancellationToken ct);
    Task<StreetFeatureMutationResultDto> CreateFeatureAsync(WardActor actor, UpsertStreetFeatureRequest request, CancellationToken ct);
    Task<StreetFeatureMutationResultDto> UpdateFeatureAsync(WardActor actor, int featureId, UpsertStreetFeatureRequest request, CancellationToken ct);
    Task DeleteFeatureAsync(WardActor actor, int featureId, string versionToken, CancellationToken ct);

    // Phase A
    Task<WardCompliancePolicyDto> GetCompliancePolicyAsync(WardActor actor, CancellationToken ct);
    Task<WardCompliancePolicyDto> UpsertCompliancePolicyAsync(WardActor actor, UpsertWardCompliancePolicyRequest request, CancellationToken ct);
}
