using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.SidewalkSlots.GetSlotQuote;
using ZonePricing = StreetBiz.Application.Common.Models.ZonePricing;
using StreetBiz.Application.Features.WardConfiguration;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Sidewalk;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Ward Configuration (WARD-01 slot grid, WARD-02 zone pricing/hours, WARD-03 penalty schedule).
/// Every write runs in one serializable transaction and leaves exactly one AuditLogs row.
/// </summary>
public sealed class WardConfigurationService(
    StreetBizDbContext db,
    IGeolocation geolocation,
    IOptions<SidewalkSettings> sidewalkOptions,
    TimeProvider clock)
    : IWardConfigurationService
{
    private static readonly TimeZoneInfo VietnamTimeZone = TimeZoneInfo.CreateCustomTimeZone(
        "Asia/Ho_Chi_Minh", TimeSpan.FromHours(7), "Asia/Ho_Chi_Minh", "Asia/Ho_Chi_Minh");

    private static readonly JsonSerializerOptions AuditJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private const string ZoneEntity = "PricingZone";
    private const string SlotEntity = "SidewalkSlot";
    private const string FeatureEntity = "StreetFeature";
    private const string PenaltyEntity = "PenaltyFeeSchedule";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private DateOnly TodayVn => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), VietnamTimeZone).DateTime);

    private SidewalkSettings Settings => sidewalkOptions.Value;

    #region WARD-03 Penalty schedule
    public async Task<IReadOnlyList<WardPenaltyTypeDto>> ListPenaltyOverviewAsync(WardActor actor, CancellationToken ct)
    {
        var types = await db.ViolationTypes.AsNoTracking()
            .OrderByDescending(t => t.is_active).ThenBy(t => t.violation_type_code)
            .ToListAsync(ct);
        var rows = await db.PenaltyFeeSchedules.AsNoTracking().Include(s => s.UserAccount)
            .Where(s => s.ward_unit_id == actor.WardId)
            .ToListAsync(ct);
        var inUse = await InUseScheduleIdsAsync(rows.Select(r => r.penalty_schedule_id).ToList(), ct);
        var today = TodayVn;
        return types.Select(t => BuildPenaltyType(t, rows.Where(r => r.violation_type == t.violation_type_code).ToList(), inUse, today)).ToList();
    }

    public async Task<IReadOnlyList<PenaltyRateDto>> ListPenaltyHistoryAsync(WardActor actor, string violationType, CancellationToken ct)
    {
        var rows = await db.PenaltyFeeSchedules.AsNoTracking().Include(s => s.UserAccount)
            .Where(s => s.ward_unit_id == actor.WardId && s.violation_type == violationType)
            .OrderByDescending(s => s.effective_from).ThenByDescending(s => s.penalty_schedule_id)
            .ToListAsync(ct);
        var inUse = await InUseScheduleIdsAsync(rows.Select(r => r.penalty_schedule_id).ToList(), ct);
        return rows.Select(r => ToRate(r, inUse)).ToList();
    }

    public async Task<WardPenaltyTypeDto> SetPenaltyRateAsync(WardActor actor, SetPenaltyRateRequest request, CancellationToken ct)
    {
        var type = await db.ViolationTypes.AsNoTracking()
            .SingleOrDefaultAsync(t => t.violation_type_code == request.ViolationType, ct)
            ?? throw new NotFoundException("Không tìm thấy loại vi phạm.");
        if (!type.is_active)
            throw new WardException(400, "violation_type_inactive", "Loại vi phạm này đã ngừng sử dụng, không thể đặt mức phạt mới.");

        var today = TodayVn;
        if (request.EffectiveFrom < today)
            throw new WardException(400, "effective_date_in_past", "Ngày áp dụng không được trước ngày hôm nay.");

        var legalBasis = LegalBasisText.Format(request.DocumentRef, request.Article, request.Clause, request.Point,
            request.Behavior, request.BracketMin, request.BracketMax);
        var amount = LegalBasisText.Midpoint(request.BracketMin, request.BracketMax);

        await Write(async () =>
        {
            var open = await db.PenaltyFeeSchedules
                .SingleOrDefaultAsync(s => s.ward_unit_id == actor.WardId
                                           && s.violation_type == request.ViolationType
                                           && s.effective_to == null, ct);

            if (open?.penalty_schedule_id != request.ExpectedCurrentScheduleId)
                throw new ConflictException("Biểu mức phạt vừa được cán bộ khác cập nhật. Vui lòng tải lại trước khi lưu.");

            if (open is not null && open.effective_from > today)
                throw new WardException(400, "rate_already_scheduled",
                    $"Đã có mức phạt hẹn áp dụng từ {open.effective_from:dd/MM/yyyy}. Hãy hủy mức đó trước khi đặt mức mới.");

            var before = open is null ? null : RateSnapshot(open);

            if (open is not null && open.effective_from == request.EffectiveFrom)
            {
                // CK_PenaltyFeeSchedules_DateOrder forbids closing a row on the day it opened, so a
                // same-day correction edits the row -- allowed only while no penalty uses it.
                if (await db.Penalties.AnyAsync(p => p.penalty_schedule_id == open.penalty_schedule_id, ct))
                    throw new WardException(400, "rate_same_day_in_use",
                        "Mức phạt áp dụng từ ngày này đã được dùng cho quyết định xử phạt, không thể sửa trong ngày. Hãy hẹn áp dụng từ ngày mai.");

                open.penalty_amount = amount;
                open.legal_basis = legalBasis;
                ApplySanctionOptions(open, request);
                Audit(actor, "PENALTY_RATE_REVISED", PenaltyEntity, open.penalty_schedule_id, new { before, after = RateSnapshot(open) });
                return;
            }

            if (open is not null)
            {
                open.effective_to = request.EffectiveFrom;
                // Close first: UQ_PenaltyFeeSchedules_CurrentRate allows one open row at a time.
                await db.SaveChangesAsync(ct);
            }

            var row = new PenaltyFeeSchedule
            {
                ward_unit_id = actor.WardId,
                ward_unit_type = "WARD",
                violation_type = request.ViolationType,
                penalty_amount = amount,
                legal_basis = legalBasis,
                effective_from = request.EffectiveFrom,
                created_by = actor.UserId,
                creator_role = RoleCodes.WardAuthority,
                created_at = Now,
            };
            ApplySanctionOptions(row, request);
            db.PenaltyFeeSchedules.Add(row);
            await db.SaveChangesAsync(ct);
            Audit(actor, "PENALTY_RATE_SET", PenaltyEntity, row.penalty_schedule_id, new { before, after = RateSnapshot(row) });
        }, ct);

        return await GetPenaltyTypeAsync(actor, request.ViolationType, ct);
    }

    public async Task<WardPenaltyTypeDto> CancelScheduledPenaltyRateAsync(WardActor actor, int scheduleId, CancellationToken ct)
    {
        var today = TodayVn;
        string violationType = "";

        await Write(async () =>
        {
            var row = await db.PenaltyFeeSchedules
                .SingleOrDefaultAsync(s => s.penalty_schedule_id == scheduleId && s.ward_unit_id == actor.WardId, ct)
                ?? throw new NotFoundException("Không tìm thấy mức phạt tại địa bàn phường của bạn.");
            violationType = row.violation_type;

            if (row.effective_to is not null || row.effective_from <= today)
                throw new WardException(400, "rate_not_scheduled", "Chỉ hủy được mức phạt đã hẹn và chưa đến ngày áp dụng.");
            if (await db.Penalties.AnyAsync(p => p.penalty_schedule_id == row.penalty_schedule_id, ct))
                throw new WardException(400, "rate_in_use", "Mức phạt đã được dùng cho quyết định xử phạt, không thể hủy.");

            var previous = await db.PenaltyFeeSchedules
                .Where(s => s.ward_unit_id == actor.WardId && s.violation_type == row.violation_type
                            && s.effective_to == row.effective_from)
                .OrderByDescending(s => s.effective_from)
                .FirstOrDefaultAsync(ct);

            var snapshot = RateSnapshot(row);
            db.PenaltyFeeSchedules.Remove(row);
            await db.SaveChangesAsync(ct);

            if (previous is not null)
                previous.effective_to = null;

            Audit(actor, "PENALTY_RATE_CANCELLED", PenaltyEntity, scheduleId,
                new { before = snapshot, after = (object?)null, reopenedScheduleId = previous?.penalty_schedule_id });
        }, ct);

        return await GetPenaltyTypeAsync(actor, violationType, ct);
    }

    private async Task<WardPenaltyTypeDto> GetPenaltyTypeAsync(WardActor actor, string violationType, CancellationToken ct)
    {
        var type = await db.ViolationTypes.AsNoTracking().SingleAsync(t => t.violation_type_code == violationType, ct);
        var rows = await db.PenaltyFeeSchedules.AsNoTracking().Include(s => s.UserAccount)
            .Where(s => s.ward_unit_id == actor.WardId && s.violation_type == violationType)
            .ToListAsync(ct);
        var inUse = await InUseScheduleIdsAsync(rows.Select(r => r.penalty_schedule_id).ToList(), ct);
        return BuildPenaltyType(type, rows, inUse, TodayVn);
    }

    private async Task<HashSet<int>> InUseScheduleIdsAsync(List<int> scheduleIds, CancellationToken ct) =>
        (await db.Penalties.AsNoTracking()
            .Where(p => scheduleIds.Contains(p.penalty_schedule_id))
            .Select(p => p.penalty_schedule_id)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

    private static WardPenaltyTypeDto BuildPenaltyType(ViolationType type, List<PenaltyFeeSchedule> rows, HashSet<int> inUse, DateOnly today)
    {
        var current = rows.FirstOrDefault(r => PenaltyRates.IsInForce(r.effective_from, r.effective_to, today));
        var scheduled = rows.FirstOrDefault(r => r.effective_to is null && r.effective_from > today);
        return new WardPenaltyTypeDto(
            type.violation_type_code,
            type.description,
            type.is_active,
            !string.IsNullOrWhiteSpace(current?.legal_basis),
            current is null ? null : ToRate(current, inUse),
            scheduled is null ? null : ToRate(scheduled, inUse));
    }

    private static PenaltyRateDto ToRate(PenaltyFeeSchedule r, HashSet<int> inUse)
    {
        var bracket = LegalBasisText.TryParseBracket(r.legal_basis);
        return new PenaltyRateDto(r.penalty_schedule_id, r.penalty_amount, bracket?.Min, bracket?.Max, r.legal_basis,
            r.effective_from, r.effective_to, DateTime.SpecifyKind(r.created_at, DateTimeKind.Utc), inUse.Contains(r.penalty_schedule_id),
            r.UserAccount?.full_name ?? "Cán bộ phường",
            r.allows_warning, r.permit_suspension_min_months, r.permit_suspension_max_months, r.allows_confiscation);
    }

    /// <summary>What the cited provision allows besides the fine, as the officer read it from the decree.</summary>
    private static void ApplySanctionOptions(PenaltyFeeSchedule row, SetPenaltyRateRequest request)
    {
        row.allows_warning = request.AllowsWarning;
        row.permit_suspension_min_months = request.PermitSuspensionMinMonths;
        row.permit_suspension_max_months = request.PermitSuspensionMaxMonths;
        row.allows_confiscation = request.AllowsConfiscation;
    }

    private static object RateSnapshot(PenaltyFeeSchedule r) => new
    {
        scheduleId = r.penalty_schedule_id,
        amount = r.penalty_amount,
        legalBasis = r.legal_basis,
        effectiveFrom = r.effective_from,
        effectiveTo = r.effective_to,
        allowsWarning = r.allows_warning,
        permitSuspensionMinMonths = r.permit_suspension_min_months,
        permitSuspensionMaxMonths = r.permit_suspension_max_months,
        allowsConfiscation = r.allows_confiscation,
    };
    #endregion

    #region WARD-02 Pricing zones
    public async Task<IReadOnlyList<WardZoneDto>> ListZonesAsync(WardActor actor, CancellationToken ct)
    {
        var zones = await ZonesQuery(actor).OrderBy(z => z.zone_name).ToListAsync(ct);
        return await ToZoneDtosAsync(zones, ct);
    }

    public async Task<WardZoneDto> GetZoneAsync(WardActor actor, int zoneId, CancellationToken ct)
    {
        var zone = await ZonesQuery(actor).SingleOrDefaultAsync(z => z.zone_id == zoneId, ct)
            ?? throw ZoneNotFound();
        return (await ToZoneDtosAsync([zone], ct))[0];
    }

    public async Task<WardZoneDto> CreateZoneAsync(WardActor actor, UpsertZoneRequest request, CancellationToken ct)
    {
        var zoneId = 0;
        await Write(async () =>
        {
            await EnsureZoneNamesFreeAsync(actor, request, null, ct);
            if (request.AreaAxis is { } area) EnsureStreetAxis(actor, area);
            var zone = new PricingZone
            {
                ward_unit_id = actor.WardId,
                ward_unit_type = "WARD",
                created_by = actor.UserId,
                creator_role = RoleCodes.WardAuthority,
                created_at = Now,
            };
            ApplyZoneFields(zone, request);
            if (request.AreaAxis is { } areaAxis)
            {
                zone.area_start_latitude = areaAxis.StartLatitude;
                zone.area_start_longitude = areaAxis.StartLongitude;
                zone.area_end_latitude = areaAxis.EndLatitude;
                zone.area_end_longitude = areaAxis.EndLongitude;
            }
            // The permitting document is optional for now (validated as all-or-nothing).
            if (request.RegulationNumber is not null)
                zone.regulation_ref = ZoneRegulationText.Compose(request.RegulationNumber, request.RegulationIssuedOn!.Value, request.RegulationIssuer!);
            db.PricingZones.Add(zone);
            await db.SaveChangesAsync(ct);
            AddFeeComponents(zone.zone_id, request.FeeComponents);
            zoneId = zone.zone_id;
            Audit(actor, "ZONE_CREATED", ZoneEntity, zone.zone_id,
                new { before = (object?)null, after = ZoneSnapshot(zone, request.FeeComponents), reason = request.ChangeReason });
        }, ct);
        return await GetZoneAsync(actor, zoneId, ct);
    }

    public async Task<WardZoneDto> UpdateZoneAsync(WardActor actor, int zoneId, UpsertZoneRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var zone = await db.PricingZones.Include(z => z.ZoneFeeComponents).Include(z => z.ZoneStreetSegments)
                .SingleOrDefaultAsync(z => z.zone_id == zoneId && z.ward_unit_id == actor.WardId, ct)
                ?? throw ZoneNotFound();
            EnsureToken(ZoneToken(zone, zone.ZoneFeeComponents), request.VersionToken);
            await EnsureZoneNamesFreeAsync(actor, request, zoneId, ct);

            var oldFeeComponents = zone.ZoneFeeComponents.OrderBy(c => c.sort_order).ThenBy(c => c.component_id)
                .Select(c => new ZoneFeeComponentInput(c.component_name, c.calc_basis, (long)c.unit_amount, c.legal_basis)).ToList();
            var before = ZoneSnapshot(zone, oldFeeComponents);
            var oldPricing = PricingOf(zone);
            var oldFrom = zone.available_from;
            var oldTo = zone.available_to;
            // Component ids are server-assigned and irrelevant to "did this change" -- compare only
            // what the vendor is actually charged: name, calc basis and amount, in order.
            var feeComponentsChanged = !oldFeeComponents
                .Select(c => (c.ComponentName, c.CalcBasis, c.UnitAmount))
                .SequenceEqual(request.FeeComponents.Select(c => (c.ComponentName.Trim(), c.CalcBasis, c.UnitAmount)));

            var oldHalfWidth = (double)zone.area_half_width_meters;
            var oldAxis = ZoneAreaAxis(zone);
            ApplyZoneFields(zone, request);
            if (request.AreaAxis is { } newAxis && newAxis != oldAxis)
            {
                // The zone redrawn (made longer, moved, or given a line at last) on the map.
                EnsureStreetAxis(actor, newAxis);
                await EnsureRedrawnAreaHoldsAsync(zone, oldAxis, oldHalfWidth, newAxis, ct);
                zone.area_start_latitude = newAxis.StartLatitude;
                zone.area_start_longitude = newAxis.StartLongitude;
                zone.area_end_latitude = newAxis.EndLatitude;
                zone.area_end_longitude = newAxis.EndLongitude;
            }
            else if ((double)zone.area_half_width_meters < oldHalfWidth)
                await EnsureNarrowerAreaHoldsAsync(zone, oldHalfWidth, ct);
            if (request.RegulationNumber is not null)
                zone.regulation_ref = ZoneRegulationText.Compose(request.RegulationNumber, request.RegulationIssuedOn!.Value, request.RegulationIssuer!);

            db.ZoneFeeComponents.RemoveRange(zone.ZoneFeeComponents);
            AddFeeComponents(zone.zone_id, request.FeeComponents);

            var newPricing = PricingOf(zone);
            var priceChanged = oldPricing.PricePerDay != newPricing.PricePerDay || oldPricing.MonthlyPrice != newPricing.MonthlyPrice;
            var discountChanged = oldPricing.QuarterDiscountPercent != newPricing.QuarterDiscountPercent;
            var hoursChanged = oldFrom != zone.available_from || oldTo != zone.available_to;
            var notified = await NotifyZoneChangeAsync(
                zone, priceChanged, oldPricing, feeComponentsChanged, discountChanged, hoursChanged, ct);

            Audit(actor, "ZONE_UPDATED", ZoneEntity, zone.zone_id,
                new { before, after = ZoneSnapshot(zone, request.FeeComponents), reason = request.ChangeReason, vendorsNotified = notified });
        }, ct);
        return await GetZoneAsync(actor, zoneId, ct);
    }

    /// <summary>
    /// A narrower area may not leave behind what the wider one held: every stretch of a zone with a
    /// centre line of its own stays inside its square, and every slot that stood inside the area
    /// stays inside it. A slot that was already outside (placed before areas existed) is not held
    /// against the change.
    /// </summary>
    private async Task EnsureNarrowerAreaHoldsAsync(PricingZone zone, double oldHalfWidth, CancellationToken ct)
    {
        var halfWidth = (double)zone.area_half_width_meters;
        var stretches = zone.ZoneStreetSegments.OrderBy(s => s.sort_order).ThenBy(s => s.segment_id).ToList();
        if (ZoneAreaAxis(zone) is { } own)
        {
            for (var n = 0; n < stretches.Count; n++)
            {
                var s = stretches[n];
                foreach (var (lat, lng) in new[] { (s.start_latitude, s.start_longitude), (s.end_latitude, s.end_longitude) })
                {
                    var at = GeoMath.StretchOffset((double)own.StartLatitude, (double)own.StartLongitude,
                        (double)own.EndLatitude, (double)own.EndLongitude, (double)lat, (double)lng);
                    if (!at.Within(halfWidth))
                        throw new WardException(400, "zone_area_too_narrow",
                            $"Không thu hẹp được: đoạn {n + 1} sẽ nằm ngoài vùng khu khi chỉ còn {halfWidth:0.#} m mỗi bên tim. " +
                            "Vẽ lại hoặc xóa đoạn đó trước.");
                }
            }
        }

        if (stretches.Count == 0) return;
        bool Inside(double lat, double lng, double width) => stretches.Any(s => GeoMath.StretchOffset(
            (double)s.start_latitude, (double)s.start_longitude, (double)s.end_latitude, (double)s.end_longitude, lat, lng).Within(width));
        var slots = await db.SidewalkSlots.AsNoTracking()
            .Where(s => s.zone_id == zone.zone_id)
            .Select(s => new { s.slot_code, s.latitude, s.longitude })
            .ToListAsync(ct);
        var leftOut = slots
            .Where(s => Inside((double)s.latitude, (double)s.longitude, oldHalfWidth)
                        && !Inside((double)s.latitude, (double)s.longitude, halfWidth))
            .Select(s => s.slot_code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        if (leftOut.Count > 0)
            throw new WardException(400, "zone_area_too_narrow",
                $"Không thu hẹp được: {leftOut.Count} ô sẽ nằm ngoài vùng khu khi chỉ còn {halfWidth:0.#} m mỗi bên tim " +
                $"({string.Join(", ", leftOut.Take(5))}{(leftOut.Count > 5 ? ", …" : "")}). Dời các ô đó vào trước.");
    }

    /// <summary>
    /// A zone's centre line redrawn: every stretch of the zone lies inside the new area (checked
    /// every few metres), and every slot that stood inside the old area stays inside the new one.
    /// A slot already outside (placed before areas existed) is not held against the change; on a
    /// zone with no area at all every slot counts.
    /// </summary>
    private async Task EnsureRedrawnAreaHoldsAsync(
        PricingZone zone, ZoneStreetAxisDto? oldAxis, double oldHalfWidth, ZoneStreetAxisDto newAxis, CancellationToken ct)
    {
        var halfWidth = (double)zone.area_half_width_meters;
        bool InNew(double lat, double lng) => GeoMath.StretchOffset(
            (double)newAxis.StartLatitude, (double)newAxis.StartLongitude,
            (double)newAxis.EndLatitude, (double)newAxis.EndLongitude, lat, lng).Within(halfWidth);
        var stretches = zone.ZoneStreetSegments.OrderBy(s => s.sort_order).ThenBy(s => s.segment_id).ToList();
        for (var n = 0; n < stretches.Count; n++)
        {
            var s = stretches[n];
            double startLat = (double)s.start_latitude, startLng = (double)s.start_longitude;
            double endLat = (double)s.end_latitude, endLng = (double)s.end_longitude;
            var steps = Math.Max(1, (int)Math.Ceiling(GeoMath.DistanceMeters(startLat, startLng, endLat, endLng) / InsideStepMeters));
            for (var i = 0; i <= steps; i++)
            {
                var t = (double)i / steps;
                if (!InNew(startLat + (endLat - startLat) * t, startLng + (endLng - startLng) * t))
                    throw new WardException(400, "zone_area_leaves_out",
                        $"Không đổi được vùng khu: đoạn {n + 1} sẽ nằm ngoài vùng mới. " +
                        "Vẽ vùng bao trọn các đoạn của khu, hoặc vẽ lại/xóa đoạn đó ở Sơ đồ trước.");
            }
        }

        bool InOld(double lat, double lng) => oldAxis is { } a
            ? GeoMath.StretchOffset((double)a.StartLatitude, (double)a.StartLongitude,
                (double)a.EndLatitude, (double)a.EndLongitude, lat, lng).Within(oldHalfWidth)
            : stretches.Count == 0 || stretches.Any(s => GeoMath.StretchOffset(
                (double)s.start_latitude, (double)s.start_longitude, (double)s.end_latitude, (double)s.end_longitude, lat, lng)
                .Within(oldHalfWidth));
        var slots = await db.SidewalkSlots.AsNoTracking()
            .Where(s => s.zone_id == zone.zone_id)
            .Select(s => new { s.slot_code, s.latitude, s.longitude })
            .ToListAsync(ct);
        var leftOut = slots
            .Where(s => InOld((double)s.latitude, (double)s.longitude) && !InNew((double)s.latitude, (double)s.longitude))
            .Select(s => s.slot_code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        if (leftOut.Count > 0)
            throw new WardException(400, "zone_area_leaves_out",
                $"Không đổi được vùng khu: {leftOut.Count} ô sẽ nằm ngoài vùng mới " +
                $"({string.Join(", ", leftOut.Take(5))}{(leftOut.Count > 5 ? ", …" : "")}). Vẽ vùng bao trọn các ô, hoặc dời các ô đó trước.");
    }

    public async Task DeleteZoneAsync(WardActor actor, int zoneId, string versionToken, CancellationToken ct)
    {
        await Write(async () =>
        {
            var zone = await db.PricingZones.Include(z => z.ZoneFeeComponents).Include(z => z.ZoneStreetSegments)
                .SingleOrDefaultAsync(z => z.zone_id == zoneId && z.ward_unit_id == actor.WardId, ct)
                ?? throw ZoneNotFound();
            EnsureToken(ZoneToken(zone, zone.ZoneFeeComponents), versionToken);
            // The grid lists only the ward's own slots and approved proposals; a proposal still waiting
            // or turned down also stands in the zone, so the refusal says how many of each there are.
            var standing = await db.SidewalkSlots.AsNoTracking()
                .Where(s => s.zone_id == zoneId)
                .Select(s => new { Listed = s.source == SlotSources.WardDefined || s.proposal_review_status == ProposalReviewStatuses.Approved })
                .ToListAsync(ct);
            if (standing.Count > 0)
            {
                var listed = standing.Count(s => s.Listed);
                var proposals = standing.Count - listed;
                var parts = new List<string>();
                if (listed > 0) parts.Add($"{listed} ô sạp");
                if (proposals > 0) parts.Add($"{proposals} đề xuất ô của hộ kinh doanh đang chờ duyệt hoặc đã bị từ chối");
                throw new WardException(400, "zone_has_slots",
                    $"Khu vực còn {string.Join(" và ", parts)}, không thể xóa." +
                    (proposals > 0 ? " Xem các đề xuất ở mục Hồ sơ vị trí." : ""));
            }
            if (await db.StreetFeatures.AnyAsync(f => f.zone_id == zoneId, ct))
                throw new WardException(400, "zone_has_features", "Khu vực còn chướng ngại vật đã khai báo, hãy xóa chúng trước.");

            var before = ZoneSnapshot(zone, zone.ZoneFeeComponents
                .Select(c => new ZoneFeeComponentInput(c.component_name, c.calc_basis, (long)c.unit_amount, c.legal_basis)).ToList());
            db.ZoneFeeComponents.RemoveRange(zone.ZoneFeeComponents);
            db.ZoneStreetSegments.RemoveRange(zone.ZoneStreetSegments);
            db.PricingZones.Remove(zone);
            Audit(actor, "ZONE_DELETED", ZoneEntity, zoneId, new { before, after = (object?)null });
        }, ct);
    }

    private const double MinStreetAxisMeters = 10;
    private const double MaxStreetAxisMeters = 2_000;
    private const int MaxStreetSegments = 20;

    public async Task<WardZoneDto> AddZoneStreetSegmentAsync(
        WardActor actor, int zoneId, AddZoneStreetSegmentRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var zone = await ZoneForSegmentsAsync(actor, zoneId, request.VersionToken, ct);
            if (zone.ZoneStreetSegments.Count >= MaxStreetSegments)
                throw new WardException(400, "street_segments_full", $"Mỗi khu có tối đa {MaxStreetSegments} đoạn đường.");
            EnsureStreetAxis(actor, request.Axis);
            ZoneStreetAxisDto[] axes = [request.Axis];
            EnsureInsideOwnArea(zone, axes);
            var atHead = zone.ZoneStreetSegments.Count > 0 && JoinsHeadOfZone(zone, axes);
            EnsureNoOverlap(axes, await WardStretchesAsync(actor, ct), exceptSegmentId: null);

            var segment = new ZoneStreetSegment
            {
                zone_id = zone.zone_id,
                start_latitude = request.Axis.StartLatitude,
                start_longitude = request.Axis.StartLongitude,
                end_latitude = request.Axis.EndLatitude,
                end_longitude = request.Axis.EndLongitude,
                sort_order = MakeRoomForStretches(zone, 1, atHead) + 1,
            };
            db.ZoneStreetSegments.Add(segment);
            await db.SaveChangesAsync(ct);
            Audit(actor, "ZONE_STREET_SEGMENT_ADDED", ZoneEntity, zone.zone_id,
                new { before = (object?)null, after = SegmentOf(segment) });
        }, ct);
        return await GetZoneAsync(actor, zoneId, ct);
    }

    /// <summary>
    /// The pieces of one picked line, saved together. The pieces must follow on from each other, and
    /// the line may lie anywhere in the ward, as long as it does not lie along a stretch of any zone.
    /// One that finishes where the zone starts goes in front of its stretches, any other behind.
    /// </summary>
    public async Task<WardZoneDto> AddZoneStreetSegmentsAsync(
        WardActor actor, int zoneId, AddZoneStreetSegmentsRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var zone = await ZoneForSegmentsAsync(actor, zoneId, request.VersionToken, ct);
            if (zone.ZoneStreetSegments.Count + request.Axes.Count > MaxStreetSegments)
                throw new WardException(400, "street_segments_full", $"Mỗi khu có tối đa {MaxStreetSegments} đoạn đường.");
            foreach (var axis in request.Axes) EnsureStreetAxis(actor, axis);
            EnsureOneLine(request.Axes);
            EnsureInsideOwnArea(zone, request.Axes);
            var atHead = zone.ZoneStreetSegments.Count > 0 && JoinsHeadOfZone(zone, request.Axes);
            EnsureNoOverlap(request.Axes, await WardStretchesAsync(actor, ct), exceptSegmentId: null);

            var order = MakeRoomForStretches(zone, request.Axes.Count, atHead);
            var added = request.Axes.Select(axis => new ZoneStreetSegment
            {
                zone_id = zone.zone_id,
                start_latitude = axis.StartLatitude,
                start_longitude = axis.StartLongitude,
                end_latitude = axis.EndLatitude,
                end_longitude = axis.EndLongitude,
                sort_order = ++order,
            }).ToList();
            db.ZoneStreetSegments.AddRange(added);
            await db.SaveChangesAsync(ct);
            foreach (var segment in added)
                Audit(actor, "ZONE_STREET_SEGMENT_ADDED", ZoneEntity, zone.zone_id,
                    new { before = (object?)null, after = SegmentOf(segment) });
        }, ct);
        return await GetZoneAsync(actor, zoneId, ct);
    }

    /// <summary>How far apart one piece's end and the next one's start may be and still be one line.</summary>
    private const double LineJoinMeters = 1;

    /// <summary>The pieces of a new zone's line must follow on from each other: each starts where the last ended.</summary>
    private static void EnsureOneLine(IReadOnlyList<ZoneStreetAxisDto> axes)
    {
        for (var i = 1; i < axes.Count; i++)
        {
            var gap = GeoMath.DistanceMeters(
                (double)axes[i - 1].EndLatitude, (double)axes[i - 1].EndLongitude,
                (double)axes[i].StartLatitude, (double)axes[i].StartLongitude);
            if (gap > LineJoinMeters)
                throw new WardException(400, "street_axes_not_one_line",
                    "Các đoạn của khu mới phải nối liền nhau: mỗi đoạn bắt đầu ở cuối đoạn trước.");
        }
    }

    public async Task<WardZoneDto> UpdateZoneStreetSegmentAsync(
        WardActor actor, int zoneId, int segmentId, UpdateZoneStreetSegmentRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var zone = await ZoneForSegmentsAsync(actor, zoneId, request.VersionToken, ct);
            var segment = zone.ZoneStreetSegments.SingleOrDefault(s => s.segment_id == segmentId) ?? throw SegmentNotFound();
            var before = SegmentOf(segment);
            if (!SegmentOf(segment).Axis.Equals(request.Axis))
            {
                EnsureStreetAxis(actor, request.Axis);
                EnsureInsideZone(zone, request.Axis, segmentId);
                EnsureNoOverlap([request.Axis], await WardStretchesAsync(actor, ct), exceptSegmentId: segmentId);
            }

            segment.start_latitude = request.Axis.StartLatitude;
            segment.start_longitude = request.Axis.StartLongitude;
            segment.end_latitude = request.Axis.EndLatitude;
            segment.end_longitude = request.Axis.EndLongitude;
            segment.planned_slots_a = request.PlannedSlotsA;
            segment.planned_slots_b = request.PlannedSlotsB;
            Audit(actor, "ZONE_STREET_SEGMENT_UPDATED", ZoneEntity, zone.zone_id, new { before, after = SegmentOf(segment) });
        }, ct);
        return await GetZoneAsync(actor, zoneId, ct);
    }

    /// <summary>
    /// Cuts one stretch into pieces along its own line, so the plan shows a row per cluster instead
    /// of one row with gaps. The first piece keeps the old stretch's row (and id); the others follow
    /// it in order. The zone's area is unchanged, since the pieces lie on the old line.
    /// </summary>
    public async Task<WardZoneDto> SplitZoneStreetSegmentAsync(
        WardActor actor, int zoneId, int segmentId, SplitZoneStreetSegmentRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var zone = await ZoneForSegmentsAsync(actor, zoneId, request.VersionToken, ct);
            var segment = zone.ZoneStreetSegments.SingleOrDefault(s => s.segment_id == segmentId) ?? throw SegmentNotFound();
            var pieces = request.Pieces;
            if (pieces.Count < 2)
                throw new WardException(400, "street_split_pieces", "Tách một đoạn cần ít nhất hai phần.");
            if (zone.ZoneStreetSegments.Count - 1 + pieces.Count > MaxStreetSegments)
                throw new WardException(400, "street_segments_full", $"Mỗi khu có tối đa {MaxStreetSegments} đoạn đường.");

            foreach (var piece in pieces) EnsureStreetAxis(actor, piece.Axis);
            EnsureOneLine(pieces.Select(p => p.Axis).ToList());
            EnsureSplitFollowsStretch(segment, pieces);

            var before = SegmentOf(segment);
            var first = pieces[0];
            segment.start_latitude = first.Axis.StartLatitude;
            segment.start_longitude = first.Axis.StartLongitude;
            segment.end_latitude = first.Axis.EndLatitude;
            segment.end_longitude = first.Axis.EndLongitude;
            segment.planned_slots_a = first.PlannedSlotsA;
            segment.planned_slots_b = first.PlannedSlotsB;

            // Room for the new pieces right after the old one; the stretches behind it move up.
            foreach (var later in zone.ZoneStreetSegments.Where(s => s.sort_order > segment.sort_order))
                later.sort_order += pieces.Count - 1;
            var order = segment.sort_order;
            var added = pieces.Skip(1).Select(piece => new ZoneStreetSegment
            {
                zone_id = zone.zone_id,
                start_latitude = piece.Axis.StartLatitude,
                start_longitude = piece.Axis.StartLongitude,
                end_latitude = piece.Axis.EndLatitude,
                end_longitude = piece.Axis.EndLongitude,
                planned_slots_a = piece.PlannedSlotsA,
                planned_slots_b = piece.PlannedSlotsB,
                sort_order = ++order,
            }).ToList();
            db.ZoneStreetSegments.AddRange(added);
            await db.SaveChangesAsync(ct);
            Audit(actor, "ZONE_STREET_SEGMENT_SPLIT", ZoneEntity, zone.zone_id,
                new { before, after = new[] { SegmentOf(segment) }.Concat(added.Select(SegmentOf)).ToList() });
        }, ct);
        return await GetZoneAsync(actor, zoneId, ct);
    }

    /// <summary>
    /// A split only cuts the line, it does not move it: the pieces start and end where the stretch
    /// does, and every cut lies on it.
    /// </summary>
    private static void EnsureSplitFollowsStretch(ZoneStreetSegment segment, IReadOnlyList<ZoneStreetPieceDto> pieces)
    {
        double sLat = (double)segment.start_latitude, sLng = (double)segment.start_longitude;
        double eLat = (double)segment.end_latitude, eLng = (double)segment.end_longitude;
        var first = pieces[0].Axis;
        var last = pieces[^1].Axis;
        if (GeoMath.DistanceMeters(sLat, sLng, (double)first.StartLatitude, (double)first.StartLongitude) > LineJoinMeters
            || GeoMath.DistanceMeters(eLat, eLng, (double)last.EndLatitude, (double)last.EndLongitude) > LineJoinMeters)
            throw new WardException(400, "street_split_ends",
                "Các phần phải chạy từ đầu đến cuối của đoạn đang tách.");

        foreach (var piece in pieces.Take(pieces.Count - 1))
        {
            var cut = GeoMath.StretchOffset(
                sLat, sLng, eLat, eLng, (double)piece.Axis.EndLatitude, (double)piece.Axis.EndLongitude);
            if (Math.Abs(cut.CrossMeters) > LineJoinMeters || cut.AlongMeters < 0 || cut.AlongMeters > cut.LengthMeters)
                throw new WardException(400, "street_split_off_line", "Chỗ cắt phải nằm trên đường của đoạn đang tách.");
        }
    }

    public async Task<WardZoneDto> DeleteZoneStreetSegmentAsync(
        WardActor actor, int zoneId, int segmentId, string versionToken, CancellationToken ct)
    {
        await Write(async () =>
        {
            var zone = await ZoneForSegmentsAsync(actor, zoneId, versionToken, ct);
            var segment = zone.ZoneStreetSegments.SingleOrDefault(s => s.segment_id == segmentId) ?? throw SegmentNotFound();
            db.ZoneStreetSegments.Remove(segment);
            Audit(actor, "ZONE_STREET_SEGMENT_DELETED", ZoneEntity, zone.zone_id,
                new { before = SegmentOf(segment), after = (object?)null });
        }, ct);
        return await GetZoneAsync(actor, zoneId, ct);
    }

    private async Task<PricingZone> ZoneForSegmentsAsync(WardActor actor, int zoneId, string versionToken, CancellationToken ct)
    {
        var zone = await db.PricingZones.Include(z => z.ZoneFeeComponents).Include(z => z.ZoneStreetSegments)
            .SingleOrDefaultAsync(z => z.zone_id == zoneId && z.ward_unit_id == actor.WardId, ct)
            ?? throw ZoneNotFound();
        EnsureToken(ZoneToken(zone, zone.ZoneFeeComponents), versionToken);
        return zone;
    }

    /// <summary>A stretch is 10 m to 2 km long and, once the ward's boundary is configured, inside it.</summary>
    private void EnsureStreetAxis(WardActor actor, ZoneStreetAxisDto axis)
    {
        var length = GeoMath.DistanceMeters(
            (double)axis.StartLatitude, (double)axis.StartLongitude, (double)axis.EndLatitude, (double)axis.EndLongitude);
        if (length < MinStreetAxisMeters || length > MaxStreetAxisMeters)
            throw new WardException(400, "street_axis_length",
                $"Đoạn đường phải dài từ {MinStreetAxisMeters:0} m đến {MaxStreetAxisMeters:0} m (đang là {length:0} m).");
        foreach (var (lat, lng) in new[] { (axis.StartLatitude, axis.StartLongitude), (axis.EndLatitude, axis.EndLongitude) })
        {
            try
            {
                if (!geolocation.Verify(actor.WardId, new GeoPoint((double)lat, (double)lng)).Inside)
                    throw new WardException(400, "street_axis_outside_boundary", "Đầu đoạn đường nằm ngoài ranh giới phường.");
            }
            catch (WardException ex) when (ex.Code == "boundary_unavailable")
            {
                // No boundary configured for this ward: nothing to check against.
            }
        }
    }

    /// <summary>Spacing of the points checked along a new stretch.</summary>
    private const double InsideStepMeters = 5;

    /// <summary>The zone's own centre line, or null on a zone made before it had one.</summary>
    private static ZoneStreetAxisDto? ZoneAreaAxis(PricingZone zone) =>
        zone.area_start_latitude is { } sLat && zone.area_start_longitude is { } sLng
            && zone.area_end_latitude is { } eLat && zone.area_end_longitude is { } eLng
            ? new ZoneStreetAxisDto(sLat, sLng, eLat, eLng)
            : null;

    /// <summary>
    /// Stretches are only drawn inside the zone they belong to: every point of each one (checked
    /// every few metres) within the zone's own rectangle. A zone made before it had one keeps the old
    /// rule: anywhere in the ward, not along a stretch.
    /// </summary>
    private static void EnsureInsideOwnArea(PricingZone zone, IReadOnlyList<ZoneStreetAxisDto> axes)
    {
        if (ZoneAreaAxis(zone) is not { } area) return;
        var halfWidth = (double)zone.area_half_width_meters;
        foreach (var axis in axes)
        {
            double startLat = (double)axis.StartLatitude, startLng = (double)axis.StartLongitude;
            double endLat = (double)axis.EndLatitude, endLng = (double)axis.EndLongitude;
            var steps = Math.Max(1, (int)Math.Ceiling(GeoMath.DistanceMeters(startLat, startLng, endLat, endLng) / InsideStepMeters));
            for (var i = 0; i <= steps; i++)
            {
                var t = (double)i / steps;
                var inside = GeoMath.StretchOffset(
                    (double)area.StartLatitude, (double)area.StartLongitude, (double)area.EndLatitude, (double)area.EndLongitude,
                    startLat + (endLat - startLat) * t, startLng + (endLng - startLng) * t).Within(halfWidth);
                if (!inside)
                    throw new WardException(400, "street_axis_outside_zone_area",
                        $"Đoạn phải nằm trọn trong hình chữ nhật của khu {zone.zone_name} " +
                        $"(cách tim khu tối đa {halfWidth:0.#} m, trong khoảng giữa hai đầu khu).");
            }
        }
    }

    /// <summary>
    /// A zone's redrawn stretch must lie inside the zone's area as it is: every point of it within
    /// the rectangle of one of the zone's stretches (the one being redrawn counts with its old
    /// line). A zone with no other stretch has no area yet, so a redraw of its only one goes
    /// anywhere in the ward.
    /// </summary>
    private static void EnsureInsideZone(PricingZone zone, ZoneStreetAxisDto axis, int? redrawnSegmentId)
    {
        var halfWidth = (double)zone.area_half_width_meters;
        // A zone with a centre line of its own keeps every stretch inside that one rectangle.
        if (ZoneAreaAxis(zone) is { } own)
        {
            EnsureInsideOwnArea(zone, [axis]);
            return;
        }
        var stretches = zone.ZoneStreetSegments.ToList();
        if (stretches.All(s => s.segment_id == redrawnSegmentId)) return;
        double startLat = (double)axis.StartLatitude, startLng = (double)axis.StartLongitude;
        double endLat = (double)axis.EndLatitude, endLng = (double)axis.EndLongitude;
        var steps = Math.Max(1, (int)Math.Ceiling(GeoMath.DistanceMeters(startLat, startLng, endLat, endLng) / InsideStepMeters));
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            double lat = startLat + (endLat - startLat) * t, lng = startLng + (endLng - startLng) * t;
            var inside = stretches.Any(s => GeoMath.StretchOffset(
                (double)s.start_latitude, (double)s.start_longitude, (double)s.end_latitude, (double)s.end_longitude,
                lat, lng).Within(halfWidth));
            if (!inside)
                throw new WardException(400, "street_axis_outside_zone_area",
                    $"Đoạn phải nằm trọn trong vùng của khu {zone.zone_name} (hình chữ nhật trên bản đồ, " +
                    $"cách tim đường tối đa {halfWidth:0.#} m). Muốn mở rộng khu, tăng bề rộng vùng hoặc vẽ lại đoạn.");
        }
    }

    /// <summary>
    /// Whether a new line of stretches finishes where the zone's first stretch starts, so it goes in
    /// front of the old ones. A line that starts where the last one ends, or touches neither end,
    /// simply follows them: a zone may hold stretches in several places along its street.
    /// </summary>
    private static bool JoinsHeadOfZone(PricingZone zone, IReadOnlyList<ZoneStreetAxisDto> axes)
    {
        var ordered = zone.ZoneStreetSegments.OrderBy(s => s.sort_order).ThenBy(s => s.segment_id).ToList();
        var head = ordered[0];
        var tail = ordered[^1];
        var atTail = GeoMath.DistanceMeters(
            (double)axes[0].StartLatitude, (double)axes[0].StartLongitude,
            (double)tail.end_latitude, (double)tail.end_longitude) <= LineJoinMeters;
        var atHead = GeoMath.DistanceMeters(
            (double)axes[^1].EndLatitude, (double)axes[^1].EndLongitude,
            (double)head.start_latitude, (double)head.start_longitude) <= LineJoinMeters;
        return atHead && !atTail;
    }

    /// <summary>
    /// Makes room in the zone's order for <paramref name="count"/> new stretches and returns the
    /// order just before the first of them. Joining the head moves the old stretches up behind the
    /// new ones; otherwise the new ones follow the last.
    /// </summary>
    private static int MakeRoomForStretches(PricingZone zone, int count, bool atHead)
    {
        if (!atHead) return zone.ZoneStreetSegments.Select(s => s.sort_order).DefaultIfEmpty(0).Max();
        var first = zone.ZoneStreetSegments.Min(s => s.sort_order);
        foreach (var stretch in zone.ZoneStreetSegments) stretch.sort_order += count;
        return first - 1;
    }

    /// <summary>One stretch of one of the ward's zones, numbered as the zone lists it (from 1).</summary>
    private sealed record WardStretch(
        int ZoneId, int SegmentId, string ZoneName, int Number,
        double StartLat, double StartLng, double EndLat, double EndLng, double HalfWidthMeters);

    private async Task<List<WardStretch>> WardStretchesAsync(WardActor actor, CancellationToken ct)
    {
        var rows = await db.ZoneStreetSegments.AsNoTracking()
            .Where(s => s.zone.ward_unit_id == actor.WardId)
            .Select(s => new
            {
                s.zone_id, s.zone.zone_name, s.zone.area_half_width_meters, s.sort_order, s.segment_id,
                s.start_latitude, s.start_longitude, s.end_latitude, s.end_longitude,
            })
            .ToListAsync(ct);
        return rows
            .GroupBy(r => r.zone_id)
            .SelectMany(zone => zone.OrderBy(r => r.sort_order).ThenBy(r => r.segment_id)
                .Select((r, i) => new WardStretch(
                    r.zone_id, r.segment_id, r.zone_name, i + 1,
                    (double)r.start_latitude, (double)r.start_longitude, (double)r.end_latitude, (double)r.end_longitude,
                    (double)r.area_half_width_meters)))
            .ToList();
    }

    /// <summary>A piece runs along a stretch when it leaves it by under this much per metre (about 30 degrees).</summary>
    private static readonly double AlongSlope = Math.Tan(30 * Math.PI / 180);

    /// <summary>Within this far of a stretch's ends, a point is on the join, not on the stretch.</summary>
    private const double StretchEndMeters = 1;

    /// <summary>
    /// A new line may not lie along a stretch of the ward: some point of one of its pieces (every few
    /// metres) falls between the ends of a stretch, within its zone's half width, while the piece runs
    /// the same way. A piece that crosses a stretch, or runs on from its end, is fine. Only the
    /// stretch being redrawn (<paramref name="exceptSegmentId"/>) is left out: the zone's other
    /// stretches count, so a redraw cannot lay one stretch over another of the same zone.
    /// </summary>
    private static void EnsureNoOverlap(
        IReadOnlyList<ZoneStreetAxisDto> axes, IReadOnlyList<WardStretch> stretches, int? exceptSegmentId)
    {
        foreach (var axis in axes)
        {
            double aLat = (double)axis.StartLatitude, aLng = (double)axis.StartLongitude;
            double bLat = (double)axis.EndLatitude, bLng = (double)axis.EndLongitude;
            var steps = Math.Max(1, (int)Math.Ceiling(GeoMath.DistanceMeters(aLat, aLng, bLat, bLng) / InsideStepMeters));
            foreach (var s in stretches.Where(s => s.SegmentId != exceptSegmentId))
            {
                var from = GeoMath.StretchOffset(s.StartLat, s.StartLng, s.EndLat, s.EndLng, aLat, aLng);
                var to = GeoMath.StretchOffset(s.StartLat, s.StartLng, s.EndLat, s.EndLng, bLat, bLng);
                if (Math.Abs(to.CrossMeters - from.CrossMeters) >= AlongSlope * Math.Abs(to.AlongMeters - from.AlongMeters))
                    continue;
                for (var i = 0; i <= steps; i++)
                {
                    var t = (double)i / steps;
                    var at = GeoMath.StretchOffset(s.StartLat, s.StartLng, s.EndLat, s.EndLng,
                        aLat + (bLat - aLat) * t, aLng + (bLng - aLng) * t);
                    if (at.AlongMeters > StretchEndMeters && at.AlongMeters < at.LengthMeters - StretchEndMeters
                        && Math.Abs(at.CrossMeters) <= s.HalfWidthMeters)
                        throw new WardException(400, "street_axis_overlap",
                            $"Đoạn này đè lên đoạn {s.Number} của khu {s.ZoneName}. Chọn đoạn đường khác.");
                }
            }
        }
    }

    private static ZoneStreetSegmentDto SegmentOf(ZoneStreetSegment s) =>
        new(s.segment_id, new ZoneStreetAxisDto(s.start_latitude, s.start_longitude, s.end_latitude, s.end_longitude),
            s.planned_slots_a, s.planned_slots_b);

    private static List<ZoneStreetSegmentDto> SegmentsOf(PricingZone z) =>
        z.ZoneStreetSegments.OrderBy(s => s.sort_order).ThenBy(s => s.segment_id).Select(SegmentOf).ToList();

    private static NotFoundException SegmentNotFound() => new("Không tìm thấy đoạn đường này của khu vực.");

    public async Task<ZoneImpactPreviewDto> PreviewZoneImpactAsync(WardActor actor, int zoneId, ZoneImpactPreviewRequest request, CancellationToken ct)
    {
        var zone = await ZonesQuery(actor).SingleOrDefaultAsync(z => z.zone_id == zoneId, ct) ?? throw ZoneNotFound();
        var hoursChanged = zone.available_from != request.AvailableFrom || zone.available_to != request.AvailableTo;

        // The real total a pending application or renewal will be charged (once WARD-08/WARD-09
        // approves it) is price-per-day PLUS every fee component -- the same formula
        // GenerateFeeScheduleCommand uses for the real fee schedule. Comparing only price_per_day
        // here would miss a fee-only edit entirely and under-report every price edit's delta.
        var currentComponents = ToFeeComponentRows(zone.ZoneFeeComponents
            .OrderBy(c => c.sort_order).ThenBy(c => c.component_id));
        var newComponents = ToFeeComponentRows(request.FeeComponents);
        // Component ids are server-assigned and meaningless for "did this change" -- compare only
        // what the vendor is actually charged: name, calc basis and amount, in order.
        var feeComponentsChanged = !currentComponents
            .Select(c => (c.ComponentName, c.CalcBasis, c.UnitAmount))
            .SequenceEqual(newComponents.Select(c => (c.ComponentName, c.CalcBasis, c.UnitAmount)));
        var currentPricing = PricingOf(zone);
        // A client that sends no display unit only knows about the day price: keep the zone's
        // monthly figure and discount as they are rather than reading them as removed.
        var newPricing = request.PriceDisplayUnit is null
            ? currentPricing with { PricePerDay = request.PricePerDay }
            : request.PriceDisplayUnit == PriceDisplayUnits.Month
                ? currentPricing with
                {
                    PricePerDay = DayPriceFromMonth(request.PricePerMonth),
                    PricePerMonth = request.PricePerMonth,
                    QuarterDiscountPercent = request.QuarterDiscountPercent,
                }
                : currentPricing with
                {
                    PricePerDay = request.PricePerDay,
                    PricePerMonth = null,
                    QuarterDiscountPercent = request.QuarterDiscountPercent,
                };
        var amountChanged = currentPricing != newPricing || feeComponentsChanged;

        var impact = await LoadZoneImpactAsync(zoneId, ct);

        // Renewals are priced as renewals: no one-time fee or deposit, exactly as WARD-09 bills them.
        decimal TotalFor(ZonePricing pricing, IReadOnlyList<Application.Common.Models.FeeComponentRow> components, int termDays, bool isRenewal) =>
            FeeQuoteCalculator.Calculate(0, pricing, termDays, components, isRenewal).Total;

        var apps = impact.Applications.Select(a => new ZoneImpactItem("RENTAL_APPLICATION", a.Id, a.SlotCode, a.VendorName, a.TermDays,
            TotalFor(currentPricing, currentComponents, a.TermDays, false), TotalFor(newPricing, newComponents, a.TermDays, false))).ToList();
        var renewals = impact.Renewals.Select(r => new ZoneImpactItem("RENEWAL", r.Id, r.SlotCode, r.VendorName, r.TermDays,
            TotalFor(currentPricing, currentComponents, r.TermDays, true), TotalFor(newPricing, newComponents, r.TermDays, true))).ToList();

        var recipients = RecipientsFor(impact, amountChanged, hoursChanged);
        return new ZoneImpactPreviewDto(
            amountChanged,
            hoursChanged,
            apps,
            renewals,
            hoursChanged ? impact.ActiveContractUserIds.Count : 0,
            apps.Sum(a => a.NewTotal - a.CurrentTotal) + renewals.Sum(r => r.NewTotal - r.CurrentTotal),
            recipients.Count);
    }

    private static List<Application.Common.Models.FeeComponentRow> ToFeeComponentRows(IEnumerable<ZoneFeeComponent> components) =>
        components.Select((c, i) => new Application.Common.Models.FeeComponentRow(c.component_id, c.component_name, c.calc_basis, c.unit_amount, i)).ToList();

    private static List<Application.Common.Models.FeeComponentRow> ToFeeComponentRows(IEnumerable<ZoneFeeComponentInput> components) =>
        components.Select((c, i) => new Application.Common.Models.FeeComponentRow(0, c.ComponentName, c.CalcBasis, c.UnitAmount, i)).ToList();

    public async Task<IReadOnlyList<ConfigHistoryEntryDto>> ListZoneHistoryAsync(WardActor actor, int zoneId, CancellationToken ct)
    {
        // A deleted zone no longer exists, so ownership is checked against the zone row while it lives.
        if (!await ZonesQuery(actor).AnyAsync(z => z.zone_id == zoneId, ct))
            throw ZoneNotFound();

        var entries = await db.AuditLogs.AsNoTracking()
            .Where(a => a.entity_type == ZoneEntity && a.entity_id == zoneId)
            .OrderByDescending(a => a.created_at).ThenByDescending(a => a.audit_id)
            .Select(a => new { a.audit_id, a.action, a.actor_user.full_name, a.created_at, a.details })
            .ToListAsync(ct);
        return entries.Select(a => new ConfigHistoryEntryDto(a.audit_id, a.action, a.full_name ?? "Cán bộ phường",
            DateTime.SpecifyKind(a.created_at, DateTimeKind.Utc), a.details)).ToList();
    }

    private IQueryable<PricingZone> ZonesQuery(WardActor actor) =>
        db.PricingZones.AsNoTracking().Include(z => z.ZoneFeeComponents).Include(z => z.ZoneStreetSegments)
            .Where(z => z.ward_unit_id == actor.WardId);

    private async Task<List<WardZoneDto>> ToZoneDtosAsync(IReadOnlyList<PricingZone> zones, CancellationToken ct)
    {
        var ids = zones.Select(z => z.zone_id).ToList();
        var slotCounts = await db.SidewalkSlots.AsNoTracking()
            .Where(s => ids.Contains(s.zone_id) && s.source == SlotSources.WardDefined
                        || ids.Contains(s.zone_id) && s.proposal_review_status == ProposalReviewStatuses.Approved)
            .GroupBy(s => s.zone_id)
            .Select(g => new { ZoneId = g.Key, Total = g.Count(), Active = g.Count(s => s.slot_status == SlotStatuses.Active) })
            .ToListAsync(ct);
        var featureCounts = await db.StreetFeatures.AsNoTracking()
            .Where(f => ids.Contains(f.zone_id))
            .GroupBy(f => f.zone_id)
            .Select(g => new { ZoneId = g.Key, Total = g.Count() })
            .ToListAsync(ct);

        return zones.Select(z =>
        {
            var slots = slotCounts.FirstOrDefault(s => s.ZoneId == z.zone_id);
            var components = z.ZoneFeeComponents.OrderBy(c => c.sort_order).ThenBy(c => c.component_id).ToList();
            return new WardZoneDto(
                z.zone_id, z.zone_name, z.zone_code, z.price_per_day, z.available_from, z.available_to,
                ZoneHours.IsOvernight(z.available_from, z.available_to), z.regulation_ref, z.segment_from, z.segment_to,
                z.application_deadline, slots?.Total ?? 0, slots?.Active ?? 0,
                featureCounts.FirstOrDefault(f => f.ZoneId == z.zone_id)?.Total ?? 0,
                components.Select(c => new ZoneFeeComponentView(c.component_id, c.component_name, c.calc_basis, c.unit_amount, c.sort_order, c.legal_basis)).ToList(),
                ZoneToken(z, components),
                z.price_display_unit, z.price_per_month, z.rental_mode, z.event_start_date, z.event_end_date,
                z.quarter_discount_percent, SegmentsOf(z), z.fee_legal_basis, z.area_half_width_meters, ZoneAreaAxis(z));
        }).ToList();
    }

    private async Task EnsureZoneNamesFreeAsync(WardActor actor, UpsertZoneRequest request, int? selfId, CancellationToken ct)
    {
        var name = request.ZoneName.Trim();
        var code = request.ZoneCode.Trim();
        if (await db.PricingZones.AnyAsync(z => z.ward_unit_id == actor.WardId && z.zone_name == name && z.zone_id != selfId, ct))
            throw new WardException(400, "zone_name_taken", "Tên khu vực đã tồn tại trong phường.");
        if (await db.PricingZones.AnyAsync(z => z.ward_unit_id == actor.WardId && z.zone_code == code && z.zone_id != selfId, ct))
            throw new WardException(400, "zone_code_taken", "Mã khu vực đã tồn tại trong phường.");
    }

    private static void ApplyZoneFields(PricingZone zone, UpsertZoneRequest r)
    {
        zone.zone_name = r.ZoneName.Trim();
        zone.zone_code = r.ZoneCode.Trim();
        zone.available_from = r.AvailableFrom;
        zone.available_to = r.AvailableTo;
        zone.segment_from = NullIfBlank(r.SegmentFrom);
        zone.segment_to = NullIfBlank(r.SegmentTo);
        zone.application_deadline = r.ApplicationDeadline;
        // Null means "unchanged" so a client that does not know the field keeps what is stored.
        if (r.FeeLegalBasis is not null)
        {
            zone.fee_legal_basis = NullIfBlank(r.FeeLegalBasis);
        }

        // price_per_day stays the only value FeeQuoteCalculator/FeeInstalmentPlanner read.
        // Entering a monthly price derives it instead of taking the submitted PricePerDay
        // as-is, so the two can never silently disagree.
        zone.price_display_unit = r.PriceDisplayUnit;
        if (r.PriceDisplayUnit == PriceDisplayUnits.Month)
        {
            zone.price_per_month = r.PricePerMonth;
            zone.price_per_day = DayPriceFromMonth(r.PricePerMonth);
        }
        else
        {
            zone.price_per_month = null;
            zone.price_per_day = r.PricePerDay;
        }

        zone.rental_mode = r.RentalMode;
        zone.event_start_date = r.RentalMode == RentalModes.Event ? r.EventStartDate : null;
        zone.event_end_date = r.RentalMode == RentalModes.Event ? r.EventEndDate : null;
        // Rounded as the DECIMAL(5,2) column stores it, so saving the same value again is no change.
        zone.quarter_discount_percent = r.RentalMode == RentalModes.Standard && r.QuarterDiscountPercent is { } discount
            ? decimal.Round(discount, 2, MidpointRounding.AwayFromZero)
            : null;
        if (r.AreaHalfWidthMeters is { } halfWidth)
            zone.area_half_width_meters = halfWidth;
        else if (zone.area_half_width_meters == 0)
            zone.area_half_width_meters = ZoneLimits.DefaultAreaHalfWidthMeters;
    }

    /// <summary>An EVENT term or a part-month term is still billed by the day, so a monthly price
    /// keeps a derived day rate; a whole-month STANDARD term bills price_per_month itself.</summary>
    private static decimal DayPriceFromMonth(long? pricePerMonth) =>
        decimal.Round((pricePerMonth ?? 0) / (decimal)RentalTerms.MonthDays, 0, MidpointRounding.AwayFromZero);

    private void AddFeeComponents(int zoneId, IReadOnlyList<ZoneFeeComponentInput> components)
    {
        for (var i = 0; i < components.Count; i++)
        {
            db.ZoneFeeComponents.Add(new ZoneFeeComponent
            {
                zone_id = zoneId,
                component_name = components[i].ComponentName.Trim(),
                calc_basis = components[i].CalcBasis,
                unit_amount = components[i].UnitAmount,
                legal_basis = string.IsNullOrWhiteSpace(components[i].LegalBasis) ? null : components[i].LegalBasis!.Trim(),
                sort_order = i,
            });
        }
    }

    private sealed record ImpactRow(long Id, string SlotCode, string VendorName, int TermDays, long UserId);

    private sealed record ZoneImpact(List<ImpactRow> Applications, List<ImpactRow> Renewals, HashSet<long> ActiveContractUserIds);

    private async Task<ZoneImpact> LoadZoneImpactAsync(int zoneId, CancellationToken ct)
    {
        var apps = await db.RentalApplications.AsNoTracking()
            .Where(a => a.slot.zone_id == zoneId && ApplicationStatuses.Open.Contains(a.application_status))
            .Select(a => new ImpactRow(a.application_id, a.slot.slot_code, a.registration.display_name, a.requested_term_days, a.registration.vendor.user_id))
            .ToListAsync(ct);
        var renewals = await db.RenewalRequests.AsNoTracking()
            .Where(r => r.contract.slot.zone_id == zoneId && RenewalStatuses.Open.Contains(r.renewal_status))
            .Select(r => new ImpactRow(r.renewal_id, r.contract.slot.slot_code, r.contract.application.registration.display_name,
                r.requested_term_days, r.contract.vendor.user_id))
            .ToListAsync(ct);
        var activeUsers = await db.RentalContracts.AsNoTracking()
            .Where(c => c.slot.zone_id == zoneId && c.contract_status == ContractStatuses.Active)
            .Select(c => c.vendor.user_id)
            .Distinct()
            .ToListAsync(ct);
        return new ZoneImpact(apps, renewals, activeUsers.ToHashSet());
    }

    private static HashSet<long> RecipientsFor(ZoneImpact impact, bool priceChanged, bool hoursChanged)
    {
        var users = new HashSet<long>();
        if (priceChanged)
        {
            users.UnionWith(impact.Applications.Select(a => a.UserId));
            users.UnionWith(impact.Renewals.Select(r => r.UserId));
        }
        if (hoursChanged)
        {
            users.UnionWith(impact.ActiveContractUserIds);
            users.UnionWith(impact.Applications.Select(a => a.UserId));
        }
        return users;
    }

    private async Task<int> NotifyZoneChangeAsync(
        PricingZone zone, bool priceChanged, ZonePricing oldPricing, bool feeComponentsChanged, bool discountChanged,
        bool hoursChanged, CancellationToken ct)
    {
        var amountChanged = priceChanged || feeComponentsChanged || discountChanged;
        if (!amountChanged && !hoursChanged) return 0;
        var impact = await LoadZoneImpactAsync(zone.zone_id, ct);
        var vi = CultureInfo.GetCultureInfo("vi-VN");

        void Send(IEnumerable<long> users, string type, string title, string body)
        {
            foreach (var user in users.Distinct())
            {
                db.Notifications.Add(new Notification
                {
                    user_id = user,
                    notification_type = type,
                    title = title,
                    body = body,
                    related_entity_type = ZoneEntity,
                    related_entity_id = zone.zone_id,
                    is_read = false,
                    sent_at = Now,
                });
            }
        }

        if (priceChanged)
        {
            Send(impact.Applications.Select(a => a.UserId).Concat(impact.Renewals.Select(r => r.UserId)),
                "ZONE_PRICE_CHANGED",
                $"Khu vực {zone.zone_name} thay đổi giá thuê",
                $"Giá thuê khu vực {zone.zone_name} đổi từ {PriceText(oldPricing)} thành {PriceText(PricingOf(zone))}. " +
                "Giá mới áp dụng cho đơn thuê và đơn gia hạn được duyệt từ nay; hợp đồng và biểu phí đã phát hành không thay đổi.");
        }
        else if (discountChanged)
        {
            var discount = zone.quarter_discount_percent is { } percent
                ? $"giảm {percent.ToString("0.##", vi)}% tiền thuê cho thời hạn 3, 6 hoặc 12 tháng"
                : "không còn khuyến mãi khi thuê theo quý";
            Send(impact.Applications.Select(a => a.UserId).Concat(impact.Renewals.Select(r => r.UserId)),
                "ZONE_FEES_CHANGED",
                $"Khu vực {zone.zone_name} thay đổi khuyến mãi thuê theo quý",
                $"Khu vực {zone.zone_name} từ nay {discount}. " +
                "Áp dụng cho đơn thuê và đơn gia hạn được duyệt từ nay; hợp đồng và biểu phí đã phát hành không thay đổi.");
        }
        else if (feeComponentsChanged)
        {
            Send(impact.Applications.Select(a => a.UserId).Concat(impact.Renewals.Select(r => r.UserId)),
                "ZONE_FEES_CHANGED",
                $"Khu vực {zone.zone_name} thay đổi phụ phí",
                $"Phụ phí cố định tại khu vực {zone.zone_name} vừa được cập nhật, làm thay đổi tổng số tiền phải nộp. " +
                "Phụ phí mới áp dụng cho đơn thuê và đơn gia hạn được duyệt từ nay; hợp đồng và biểu phí đã phát hành không thay đổi.");
        }

        if (hoursChanged)
        {
            var window = zone.available_from is null
                ? "không giới hạn khung giờ"
                : $"{zone.available_from:HH\\:mm} - {zone.available_to:HH\\:mm}" +
                  (ZoneHours.IsOvernight(zone.available_from, zone.available_to) ? " (qua đêm)" : "");
            Send(impact.ActiveContractUserIds.Concat(impact.Applications.Select(a => a.UserId)),
                "ZONE_HOURS_CHANGED",
                $"Khu vực {zone.zone_name} thay đổi khung giờ kinh doanh",
                $"Khung giờ kinh doanh tại khu vực {zone.zone_name} từ nay là {window}.");
        }

        return RecipientsFor(impact, amountChanged, hoursChanged).Count;

        string PriceText(ZonePricing p) => p.BillsByMonth
            ? $"{p.MonthlyPrice.ToString("N0", vi)}đ/tháng"
            : $"{p.PricePerDay.ToString("N0", vi)}đ/ngày";
    }

    private static object ZoneSnapshot(PricingZone z, IReadOnlyList<ZoneFeeComponentInput> components) => new
    {
        zoneName = z.zone_name,
        zoneCode = z.zone_code,
        pricePerDay = z.price_per_day,
        availableFrom = z.available_from,
        availableTo = z.available_to,
        regulationRef = z.regulation_ref,
        segmentFrom = z.segment_from,
        segmentTo = z.segment_to,
        applicationDeadline = z.application_deadline,
        pricePerMonth = z.price_per_month,
        priceDisplayUnit = z.price_display_unit,
        rentalMode = z.rental_mode,
        eventStartDate = z.event_start_date,
        eventEndDate = z.event_end_date,
        quarterDiscountPercent = z.quarter_discount_percent,
        feeLegalBasis = z.fee_legal_basis,
        areaHalfWidthMeters = z.area_half_width_meters,
        feeComponents = components,
    };

    private static ZonePricing PricingOf(PricingZone z) =>
        new(z.price_per_day, z.price_per_month, z.rental_mode, z.quarter_discount_percent);

    private static string ZoneToken(PricingZone z, IEnumerable<ZoneFeeComponent> components) =>
        VersionToken.Compute(
            z.zone_name, z.zone_code, z.price_per_day, z.available_from, z.available_to, z.regulation_ref,
            z.segment_from, z.segment_to, z.application_deadline, z.price_per_month, z.quarter_discount_percent,
            z.price_display_unit, z.rental_mode, z.event_start_date, z.event_end_date, z.fee_legal_basis,
            z.area_half_width_meters, z.area_start_latitude, z.area_start_longitude, z.area_end_latitude, z.area_end_longitude,
            string.Join(";", z.ZoneStreetSegments.OrderBy(s => s.sort_order).ThenBy(s => s.segment_id)
                .Select(s => VersionToken.Compute(s.segment_id, s.start_latitude, s.start_longitude,
                    s.end_latitude, s.end_longitude, s.planned_slots_a, s.planned_slots_b))),
            string.Join(";", components.OrderBy(c => c.sort_order).ThenBy(c => c.component_id)
                .Select(c => VersionToken.Compute(c.component_name, c.calc_basis, c.unit_amount, c.legal_basis))));

    private static NotFoundException ZoneNotFound() => new("Không tìm thấy khu vực tại địa bàn phường của bạn.");
    #endregion

    #region WARD-01 Slot grid & street features
    public async Task<WardSlotGridDto> GetSlotGridAsync(WardActor actor, int? zoneId, CancellationToken ct)
    {
        var slots = await GridSlotsQuery(actor)
            .Where(s => zoneId == null || s.zone_id == zoneId)
            .OrderBy(s => s.slot_code)
            .ToListAsync(ct);
        var features = await db.StreetFeatures.AsNoTracking()
            .Where(f => f.zone.ward_unit_id == actor.WardId && (zoneId == null || f.zone_id == zoneId))
            .OrderBy(f => f.feature_id)
            .ToListAsync(ct);

        return new WardSlotGridDto(
            await ToSlotDtosAsync(slots, ct),
            features.Select(ToFeatureDto).ToList(),
            BoundaryConfigured(actor.WardId),
            Settings.FeatureClearanceEnabled);
    }

    public async Task<PlacementCheckDto> CheckPlacementAsync(WardActor actor, SlotPlacementInput input, long? ignoreSlotId, CancellationToken ct)
    {
        await RequireZoneAsync(actor, input.ZoneId, ct);
        var context = await LoadPlacementContextAsync(actor, ct);
        var standing = ignoreSlotId is { } id
            ? await db.SidewalkSlots.AsNoTracking().Where(s => s.slot_id == id)
                .Select(s => new { s.zone_id, s.latitude, s.longitude, s.bearing_degrees }).SingleOrDefaultAsync(ct)
            : null;
        var moved = standing is null || standing.zone_id != input.ZoneId
                    || standing.latitude != input.Latitude || standing.longitude != input.Longitude;
        return Evaluate(actor, input with { BearingDegrees = input.BearingDegrees ?? standing?.bearing_degrees },
            ignoreSlotId, context, checkZoneArea: moved);
    }

    public async Task<SlotMutationResultDto> CreateSlotAsync(WardActor actor, CreateSlotRequest request, CancellationToken ct)
    {
        var input = new SlotPlacementInput(request.ZoneId, request.Latitude, request.Longitude, request.WidthMeters, request.LengthMeters,
            SlotBearing.Normalize(request.BearingDegrees));
        var imageUrls = NormalizeImageUrls(request.ImageUrls);
        long slotId = 0;
        PlacementCheckDto check = null!;

        await Write(async () =>
        {
            var zone = await RequireZoneAsync(actor, request.ZoneId, ct);
            check = Evaluate(actor, input, null, await LoadPlacementContextAsync(actor, ct));
            EnsurePlacementAccepted(check, request.AcknowledgeWarnings);

            var code = string.IsNullOrWhiteSpace(request.SlotCode)
                ? (await NextSlotCodesAsync(zone, 1, ct))[0]
                : await RequireFreeSlotCodeAsync(request.SlotCode.Trim(), null, ct);

            var slot = new SidewalkSlot
            {
                slot_code = code,
                zone_id = zone.zone_id,
                latitude = request.Latitude,
                longitude = request.Longitude,
                width_meters = request.WidthMeters,
                length_meters = request.LengthMeters,
                bearing_degrees = SlotBearing.Normalize(request.BearingDegrees),
                slot_status = SlotStatuses.Available,
                source = SlotSources.WardDefined,
                has_power = request.HasPower,
                has_water = request.HasWater,
                has_trash_bin = request.HasTrashBin,
                business_category = request.BusinessCategory,
                created_at = Now,
            };
            foreach (var image in NewSlotImages(imageUrls ?? [])) slot.SlotImages.Add(image);
            db.SidewalkSlots.Add(slot);
            await db.SaveChangesAsync(ct);
            slotId = slot.slot_id;
            Audit(actor, "SLOT_CREATED", SlotEntity, slot.slot_id, new
            {
                before = (object?)null,
                after = SlotSnapshot(slot),
                boundaryVerified = check.BoundaryVerified,
                warningsAcknowledged = AcknowledgedWarnings(check),
                reason = request.WarningReason,
            });
        }, ct);

        return new SlotMutationResultDto(await GetSlotDtoAsync(actor, slotId, ct), check);
    }

    public async Task<SlotMutationResultDto> UpdateSlotAsync(WardActor actor, long slotId, UpdateSlotRequest request, CancellationToken ct)
    {
        PlacementCheckDto check = new(true, []);
        var imageUrls = NormalizeImageUrls(request.ImageUrls);

        await Write(async () =>
        {
            var slot = await RequireSlotAsync(actor, slotId, ct);
            if (slot.source == SlotSources.VendorProposed)
                throw new WardException(400, "vendor_proposed_readonly", "Ô do hộ kinh doanh đề xuất được xử lý ở luồng duyệt đề xuất (WARD-16), không sửa tại đây.");
            EnsureToken(SlotToken(slot), request.VersionToken);

            // A turned slot covers different ground, so the bearing is geometry like the position.
            var bearing = request.BearingDegrees is null ? slot.bearing_degrees : SlotBearing.Normalize(request.BearingDegrees);
            var geometryChanged = slot.zone_id != request.ZoneId || slot.latitude != request.Latitude
                                  || slot.longitude != request.Longitude || slot.width_meters != request.WidthMeters
                                  || slot.length_meters != request.LengthMeters || slot.slot_code != request.SlotCode.Trim()
                                  || slot.bearing_degrees != bearing;
            if (geometryChanged && slot.slot_status != SlotStatuses.Available)
                throw new WardException(400, "slot_in_use", "Chỉ sửa mã, vị trí, hướng, kích thước hoặc khu vực khi ô đang trống (AVAILABLE).");

            if (geometryChanged)
            {
                await RequireZoneAsync(actor, request.ZoneId, ct);
                // An old slot outside its zone's area may still be renamed, resized or turned.
                var moved = slot.zone_id != request.ZoneId || slot.latitude != request.Latitude
                            || slot.longitude != request.Longitude;
                check = Evaluate(actor,
                    new SlotPlacementInput(request.ZoneId, request.Latitude, request.Longitude, request.WidthMeters, request.LengthMeters, bearing),
                    slot.slot_id, await LoadPlacementContextAsync(actor, ct), checkZoneArea: moved);
                EnsurePlacementAccepted(check, request.AcknowledgeWarnings);
                if (slot.slot_code != request.SlotCode.Trim())
                    slot.slot_code = await RequireFreeSlotCodeAsync(request.SlotCode.Trim(), slot.slot_id, ct);
            }

            var before = SlotSnapshot(slot);
            slot.zone_id = request.ZoneId;
            slot.latitude = request.Latitude;
            slot.longitude = request.Longitude;
            slot.width_meters = request.WidthMeters;
            slot.length_meters = request.LengthMeters;
            slot.bearing_degrees = bearing;
            slot.has_power = request.HasPower;
            slot.has_water = request.HasWater;
            slot.has_trash_bin = request.HasTrashBin;
            slot.business_category = request.BusinessCategory;
            if (imageUrls is not null && !imageUrls.SequenceEqual(OrderedImageUrls(slot)))
            {
                db.SlotImages.RemoveRange(slot.SlotImages);
                foreach (var image in NewSlotImages(imageUrls)) slot.SlotImages.Add(image);
            }
            Audit(actor, "SLOT_UPDATED", SlotEntity, slot.slot_id, new
            {
                before,
                after = SlotSnapshot(slot),
                warningsAcknowledged = AcknowledgedWarnings(check),
                reason = request.WarningReason,
            });
        }, ct);

        return new SlotMutationResultDto(await GetSlotDtoAsync(actor, slotId, ct), check);
    }

    public async Task<WardSlotDto> SetSlotStatusAsync(WardActor actor, long slotId, SetSlotStatusRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var slot = await RequireSlotAsync(actor, slotId, ct);
            EnsureToken(SlotToken(slot), request.VersionToken);
            if (slot.slot_status is not (SlotStatuses.Available or SlotStatuses.Suspended) || slot.slot_status == request.Status)
                throw new WardException(400, "invalid_status_transition", "Chỉ chuyển được giữa trạng thái Trống (AVAILABLE) và Tạm ngưng (SUSPENDED).");

            // A slot suspended by a permit action (WARD-11) still has its contract: reopening or
            // re-suspending it here would bypass that decision.
            if (await db.RentalContracts.AnyAsync(c => c.slot_id == slotId
                    && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended), ct))
                throw new WardException(400, "slot_has_contract", "Ô đang có hợp đồng, trạng thái được xử lý qua đình chỉ/thu hồi giấy phép (WARD-11).");
            if (await db.RentalApplications.AnyAsync(a => a.slot_id == slotId && ApplicationStatuses.Open.Contains(a.application_status), ct))
                throw new WardException(400, "slot_has_open_application", "Ô đang có đơn thuê chờ xử lý, hãy xử lý đơn trước.");

            var before = slot.slot_status;
            slot.slot_status = request.Status;
            Audit(actor, "SLOT_STATUS_CHANGED", SlotEntity, slot.slot_id,
                new { before = new { status = before }, after = new { status = slot.slot_status }, reason = request.Reason.Trim() });
        }, ct);
        return await GetSlotDtoAsync(actor, slotId, ct);
    }

    public async Task DeleteSlotAsync(WardActor actor, long slotId, string versionToken, CancellationToken ct)
    {
        await Write(async () =>
        {
            var slot = await RequireSlotAsync(actor, slotId, ct);
            EnsureToken(SlotToken(slot), versionToken);
            if (slot.source != SlotSources.WardDefined || slot.slot_status != SlotStatuses.Available
                || await SlotsWithHistory([slotId]).AnyAsync(ct))
                throw new WardException(400, "slot_has_history",
                    "Chỉ xóa được ô trống chưa từng phát sinh đơn, hợp đồng, vi phạm hay phản ánh. Hãy chuyển ô sang Tạm ngưng thay vì xóa.");

            var before = SlotSnapshot(slot);
            db.SidewalkSlots.Remove(slot);
            Audit(actor, "SLOT_DELETED", SlotEntity, slotId, new { before, after = (object?)null });
        }, ct);
    }

    public async Task<BatchPreviewDto> PreviewBatchAsync(WardActor actor, BatchPreviewRequest request, CancellationToken ct)
    {
        var zone = await RequireZoneAsync(actor, request.ZoneId, ct);
        var positions = SlotLine.Positions(request);
        var codes = await NextSlotCodesAsync(zone, positions.Count, ct);
        var context = await LoadPlacementContextAsync(actor, ct);
        var verified = true;
        var lineBearing = SlotBearing.OfLine(positions);

        var candidates = positions.Select((p, i) =>
        {
            var check = Evaluate(actor, new SlotPlacementInput(zone.zone_id, p.Latitude, p.Longitude, request.WidthMeters, request.LengthMeters, lineBearing), null, context);
            verified &= check.BoundaryVerified;
            return new BatchCandidateDto(i, codes[i], p.Latitude, p.Longitude, check.Issues);
        }).ToList();
        return new BatchPreviewDto(verified, candidates);
    }

    public async Task<IReadOnlyList<WardSlotDto>> CreateBatchAsync(WardActor actor, BatchCreateRequest request, CancellationToken ct)
    {
        var ids = new List<long>();
        await Write(async () =>
        {
            var zone = await RequireZoneAsync(actor, request.ZoneId, ct);
            var context = await LoadPlacementContextAsync(actor, ct);
            // The batch lays slots end to end along one segment: that segment is their street.
            var lineBearing = SlotBearing.OfLine(request.Positions);
            var checks = request.Positions
                .Select(p => Evaluate(actor, new SlotPlacementInput(zone.zone_id, p.Latitude, p.Longitude, request.WidthMeters, request.LengthMeters, lineBearing), null, context))
                .ToList();
            EnsureBatchSlotsApart(request, lineBearing, context.Areas[zone.zone_id]);

            var blocked = checks.Select((c, i) => (c, i)).Where(x => x.c.Issues.Any(IsBlock)).Select(x => x.i + 1).ToList();
            if (blocked.Count > 0)
                throw new WardException(400, "placement_blocked", $"Các vị trí số {string.Join(", ", blocked)} bị chặn, hãy bỏ chúng khỏi danh sách.");
            if (!request.AcknowledgeWarnings && checks.Any(c => c.Issues.Count > 0))
                throw new WardException(400, "placement_warnings", "Có vị trí đang có cảnh báo. Hãy xem lại và xác nhận kèm lý do.");

            var codes = await NextSlotCodesAsync(zone, request.Positions.Count, ct);
            var slots = request.Positions.Select((p, i) => new SidewalkSlot
            {
                slot_code = codes[i],
                zone_id = zone.zone_id,
                latitude = p.Latitude,
                longitude = p.Longitude,
                width_meters = request.WidthMeters,
                length_meters = request.LengthMeters,
                bearing_degrees = lineBearing,
                slot_status = SlotStatuses.Available,
                source = SlotSources.WardDefined,
                has_power = request.HasPower,
                has_water = request.HasWater,
                has_trash_bin = request.HasTrashBin,
                business_category = request.BusinessCategory,
                created_at = Now,
            }).ToList();
            db.SidewalkSlots.AddRange(slots);
            await db.SaveChangesAsync(ct);
            ids = slots.Select(s => s.slot_id).ToList();

            Audit(actor, "SLOT_BATCH_CREATED", ZoneEntity, zone.zone_id, new
            {
                before = (object?)null,
                after = slots.Select(SlotSnapshot).ToList(),
                boundaryVerified = checks.All(c => c.BoundaryVerified),
                warningsAcknowledged = checks.SelectMany(AcknowledgedWarnings).Distinct().ToList(),
                reason = request.WarningReason,
            });
        }, ct);

        var created = await GridSlotsQuery(actor).Where(s => ids.Contains(s.slot_id)).OrderBy(s => s.slot_code).ToListAsync(ct);
        return await ToSlotDtosAsync(created, ct);
    }

    public async Task<IReadOnlyList<ConfigHistoryEntryDto>> ListSlotHistoryAsync(WardActor actor, long slotId, CancellationToken ct)
    {
        // A deleted slot no longer exists, so ownership is checked against the slot row while it
        // lives. A slot created via "rải hàng loạt" is audited once for the whole batch under its
        // zone (SLOT_BATCH_CREATED, see CreateBatchAsync) rather than per slot, so that creation
        // event surfaces on the zone's history, not here.
        if (!await GridSlotsQuery(actor).AnyAsync(s => s.slot_id == slotId, ct))
            throw SlotNotFound();

        var entries = await db.AuditLogs.AsNoTracking()
            .Where(a => a.entity_type == SlotEntity && a.entity_id == slotId)
            .OrderByDescending(a => a.created_at).ThenByDescending(a => a.audit_id)
            .Select(a => new { a.audit_id, a.action, a.actor_user.full_name, a.created_at, a.details })
            .ToListAsync(ct);
        return entries.Select(a => new ConfigHistoryEntryDto(a.audit_id, a.action, a.full_name ?? "Cán bộ phường",
            DateTime.SpecifyKind(a.created_at, DateTimeKind.Utc), a.details)).ToList();
    }

    public async Task<WardSlotTenancyDto> GetSlotTenancyAsync(WardActor actor, long slotId, CancellationToken ct)
    {
        if (!await GridSlotsQuery(actor).AnyAsync(s => s.slot_id == slotId, ct))
            throw SlotNotFound();

        var contracts = await db.RentalContracts.AsNoTracking()
            .Where(c => c.slot_id == slotId)
            .OrderByDescending(c => c.start_date).ThenByDescending(c => c.contract_id)
            .Select(c => new
            {
                c.contract_id,
                VendorName = c.application.registration.display_name,
                Phone = c.vendor.user.phone_number,
                StorefrontName = c.Storefront != null ? c.Storefront.storefront_name : null,
                c.contract_status,
                c.start_date,
                c.end_date,
            })
            .Take(PastTenantsShown + 1)
            .ToListAsync(ct);
        var contractIds = contracts.Select(c => c.contract_id).ToList();
        var renewals = await db.RenewalRequests.AsNoTracking()
            .Where(r => contractIds.Contains(r.contract_id))
            .Select(r => new { r.renewal_id, r.contract_id, r.renewal_status, r.requested_term_days, r.created_at })
            .ToListAsync(ct);

        WardSlotContractDto ToDto(int i)
        {
            var c = contracts[i];
            return new WardSlotContractDto(c.contract_id, c.VendorName, c.Phone, c.StorefrontName, c.contract_status,
                c.start_date, c.end_date,
                renewals.Count(r => r.contract_id == c.contract_id && r.renewal_status == RenewalStatuses.Approved));
        }

        // The running contract: an active one, or one on hold (its permit suspended).
        var currentIndex = contracts.FindIndex(c =>
            c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended);
        var current = currentIndex < 0 ? null : ToDto(currentIndex);
        var past = Enumerable.Range(0, contracts.Count).Where(i => i != currentIndex)
            .Take(PastTenantsShown).Select(ToDto).ToList();

        WardSlotRenewalDto? openRenewal = null;
        if (current is not null)
        {
            var r = renewals
                .Where(x => x.contract_id == current.ContractId && RenewalStatuses.Open.Contains(x.renewal_status))
                .OrderByDescending(x => x.created_at).FirstOrDefault();
            if (r is not null)
                openRenewal = new WardSlotRenewalDto(r.renewal_id, r.renewal_status, r.requested_term_days,
                    current.EndDate, current.EndDate.AddDays(r.requested_term_days),
                    DateTime.SpecifyKind(r.created_at, DateTimeKind.Utc));
        }

        var application = await db.RentalApplications.AsNoTracking()
            .Where(a => a.slot_id == slotId && ApplicationStatuses.Open.Contains(a.application_status))
            .OrderByDescending(a => a.created_at).ThenByDescending(a => a.application_id)
            .Select(a => new { a.application_id, a.registration.display_name, a.application_status, a.requested_term_days, a.created_at })
            .FirstOrDefaultAsync(ct);

        return new WardSlotTenancyDto(
            current,
            openRenewal,
            application is null ? null : new WardSlotApplicationDto(application.application_id, application.display_name,
                application.application_status, application.requested_term_days,
                DateTime.SpecifyKind(application.created_at, DateTimeKind.Utc)),
            past);
    }

    /// <summary>Earlier tenants listed on a slot's page.</summary>
    private const int PastTenantsShown = 5;

    public async Task<StreetFeatureMutationResultDto> CreateFeatureAsync(WardActor actor, UpsertStreetFeatureRequest request, CancellationToken ct)
    {
        var featureId = 0;
        await Write(async () =>
        {
            await RequireZoneAsync(actor, request.ZoneId, ct);
            var feature = new StreetFeature();
            ApplyFeatureFields(feature, request);
            db.StreetFeatures.Add(feature);
            await db.SaveChangesAsync(ct);
            featureId = feature.feature_id;
            Audit(actor, "STREET_FEATURE_CREATED", FeatureEntity, feature.feature_id,
                new { before = (object?)null, after = FeatureSnapshot(feature) });
        }, ct);
        return await FeatureResultAsync(actor, featureId, ct);
    }

    public async Task<StreetFeatureMutationResultDto> UpdateFeatureAsync(WardActor actor, int featureId, UpsertStreetFeatureRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var feature = await RequireFeatureAsync(actor, featureId, ct);
            EnsureToken(FeatureToken(feature), request.VersionToken);
            await RequireZoneAsync(actor, request.ZoneId, ct);
            var before = FeatureSnapshot(feature);
            ApplyFeatureFields(feature, request);
            Audit(actor, "STREET_FEATURE_UPDATED", FeatureEntity, feature.feature_id, new { before, after = FeatureSnapshot(feature) });
        }, ct);
        return await FeatureResultAsync(actor, featureId, ct);
    }

    public async Task DeleteFeatureAsync(WardActor actor, int featureId, string versionToken, CancellationToken ct)
    {
        await Write(async () =>
        {
            var feature = await RequireFeatureAsync(actor, featureId, ct);
            EnsureToken(FeatureToken(feature), versionToken);
            var before = FeatureSnapshot(feature);
            db.StreetFeatures.Remove(feature);
            Audit(actor, "STREET_FEATURE_DELETED", FeatureEntity, featureId, new { before, after = (object?)null });
        }, ct);
    }

    private IQueryable<SidewalkSlot> GridSlotsQuery(WardActor actor) =>
        db.SidewalkSlots.AsNoTracking()
            .Include(s => s.zone)
            .Include(s => s.SlotImages)
            .Where(s => s.zone.ward_unit_id == actor.WardId
                        && (s.source == SlotSources.WardDefined || s.proposal_review_status == ProposalReviewStatuses.Approved));

    private IQueryable<long> SlotsWithHistory(List<long> slotIds) =>
        db.SidewalkSlots.AsNoTracking()
            .Where(s => slotIds.Contains(s.slot_id)
                        && (s.RentalApplications.Any() || s.RentalContracts.Any() || s.Violations.Any()
                            || s.SlotHold != null || s.VendorReports.Any() || s.AddressChangeRequests.Any()))
            .Select(s => s.slot_id);

    private async Task<List<WardSlotDto>> ToSlotDtosAsync(List<SidewalkSlot> slots, CancellationToken ct)
    {
        var ids = slots.Select(s => s.slot_id).ToList();
        var withHistory = (await SlotsWithHistory(ids).ToListAsync(ct)).ToHashSet();
        return slots.Select(s => ToSlotDto(s, withHistory.Contains(s.slot_id))).ToList();
    }

    private async Task<WardSlotDto> GetSlotDtoAsync(WardActor actor, long slotId, CancellationToken ct)
    {
        var slot = await GridSlotsQuery(actor).SingleOrDefaultAsync(s => s.slot_id == slotId, ct) ?? throw SlotNotFound();
        return (await ToSlotDtosAsync([slot], ct))[0];
    }

    private static WardSlotDto ToSlotDto(SidewalkSlot s, bool hasHistory)
    {
        var editable = s.source == SlotSources.WardDefined && s.slot_status == SlotStatuses.Available;
        return new WardSlotDto(
            s.slot_id, s.slot_code, s.zone_id, s.zone.zone_name, s.latitude, s.longitude, s.width_meters, s.length_meters,
            s.slot_status, s.source, s.has_power, s.has_water, s.has_trash_bin, s.business_category,
            editable && !hasHistory, editable, SlotToken(s), OrderedImageUrls(s), s.bearing_degrees);
    }

    private WardStreetFeatureDto ToFeatureDto(StreetFeature f) =>
        new(f.feature_id, f.zone_id, f.feature_type, f.label, f.latitude, f.longitude, f.blocks_business, f.note,
            Settings.FeatureClearanceEnabled && Settings.FeatureClearanceMeters.TryGetValue(f.feature_type, out var c) ? c : null,
            FeatureToken(f));

    private async Task<PricingZone> RequireZoneAsync(WardActor actor, int zoneId, CancellationToken ct) =>
        await db.PricingZones.AsNoTracking().SingleOrDefaultAsync(z => z.zone_id == zoneId && z.ward_unit_id == actor.WardId, ct)
        ?? throw ZoneNotFound();

    private async Task<SidewalkSlot> RequireSlotAsync(WardActor actor, long slotId, CancellationToken ct) =>
        await db.SidewalkSlots.Include(s => s.SlotImages).SingleOrDefaultAsync(s => s.slot_id == slotId && s.zone.ward_unit_id == actor.WardId
                                                          && (s.source == SlotSources.WardDefined
                                                              || s.proposal_review_status == ProposalReviewStatuses.Approved), ct)
        ?? throw SlotNotFound();

    private async Task<StreetFeature> RequireFeatureAsync(WardActor actor, int featureId, CancellationToken ct) =>
        await db.StreetFeatures.SingleOrDefaultAsync(f => f.feature_id == featureId && f.zone.ward_unit_id == actor.WardId, ct)
        ?? throw new NotFoundException("Không tìm thấy chướng ngại vật tại địa bàn phường của bạn.");

    private async Task<StreetFeatureMutationResultDto> FeatureResultAsync(WardActor actor, int featureId, CancellationToken ct)
    {
        var feature = await db.StreetFeatures.AsNoTracking().SingleAsync(f => f.feature_id == featureId, ct);
        var context = await LoadPlacementContextAsync(actor, ct);
        var affected = new List<PlacementIssue>();
        foreach (var slot in context.Slots)
        {
            var issue = FeatureIssue(feature, slot.Latitude, slot.Longitude, slot.HalfDiagonal)
                .FirstOrDefault();
            if (issue is not null)
                affected.Add(issue with { SlotId = slot.SlotId, Message = $"Ô {slot.Code}: {issue.Message}" });
        }
        return new StreetFeatureMutationResultDto(ToFeatureDto(feature), affected);
    }

    private static void ApplyFeatureFields(StreetFeature f, UpsertStreetFeatureRequest r)
    {
        f.zone_id = r.ZoneId;
        f.feature_type = r.FeatureType;
        f.label = r.Label.Trim();
        f.latitude = r.Latitude;
        f.longitude = r.Longitude;
        f.blocks_business = r.BlocksBusiness;
        f.note = NullIfBlank(r.Note);
    }

    private sealed record PlacedSlot(long SlotId, string Code, double Latitude, double Longitude, double Radius, double HalfDiagonal,
        SlotFootprint Footprint);

    private sealed record PlacementContext(List<PlacedSlot> Slots, List<StreetFeature> Features, Dictionary<int, ZoneArea> Areas);

    /// <summary>A zone's area: a rectangle along each of its centre lines, HalfWidth either side.</summary>
    private sealed record ZoneArea(string ZoneName, double HalfWidth, List<ZoneStreetSegment> Stretches);

    private static SlotFootprint Footprint(double lat, double lng, double width, double length, decimal? bearing, ZoneArea? area) =>
        new(lat, lng, width, length, SlotFootprint.EffectiveBearing((double?)bearing, lat, lng,
            (area?.Stretches ?? []).Select(s => new StreetStretch(
                (double)s.start_latitude, (double)s.start_longitude, (double)s.end_latitude, (double)s.end_longitude))));

    /// <summary>The positions of one batch are not saved yet, so they are checked against each other here.</summary>
    private static void EnsureBatchSlotsApart(BatchCreateRequest request, decimal? bearing, ZoneArea area)
    {
        var footprints = request.Positions.Select(p => Footprint((double)p.Latitude, (double)p.Longitude,
            (double)request.WidthMeters, (double)request.LengthMeters, bearing, area)).ToList();
        for (var i = 0; i < footprints.Count; i++)
        {
            for (var j = i + 1; j < footprints.Count; j++)
            {
                if (footprints[i].IsMeasured && footprints[j].IsMeasured
                    && SlotFootprint.Penetration(footprints[i], footprints[j]) > SlotFootprint.OverlapToleranceMeters)
                    throw new WardException(400, "placement_blocked", $"Các vị trí số {i + 1} và {j + 1} chồng lên nhau.");
            }
        }
    }

    private async Task<PlacementContext> LoadPlacementContextAsync(WardActor actor, CancellationToken ct)
    {
        var slots = await GridSlotsQuery(actor)
            .Select(s => new { s.slot_id, s.slot_code, s.zone_id, s.latitude, s.longitude, s.width_meters, s.length_meters, s.bearing_degrees })
            .ToListAsync(ct);
        var features = await db.StreetFeatures.AsNoTracking()
            .Where(f => f.zone.ward_unit_id == actor.WardId)
            .ToListAsync(ct);
        var zones = await db.PricingZones.AsNoTracking()
            .Where(z => z.ward_unit_id == actor.WardId)
            .Select(z => new { z.zone_id, z.zone_name, z.area_half_width_meters, z.ZoneStreetSegments })
            .ToListAsync(ct);
        var areas = zones.ToDictionary(z => z.zone_id,
            z => new ZoneArea(z.zone_name, (double)z.area_half_width_meters, z.ZoneStreetSegments.ToList()));
        return new PlacementContext(
            slots.Select(s =>
            {
                var w = (double)(s.width_meters ?? 0);
                var l = (double)(s.length_meters ?? 0);
                return new PlacedSlot(s.slot_id, s.slot_code, (double)s.latitude, (double)s.longitude,
                    Math.Max(w, l) / 2, Math.Sqrt(w * w + l * l) / 2,
                    Footprint((double)s.latitude, (double)s.longitude, w, l, s.bearing_degrees, areas.GetValueOrDefault(s.zone_id)));
            }).ToList(),
            features,
            areas);
    }

    /// <summary>
    /// Slots are compared as turned rectangles (<see cref="SlotFootprint"/>): a real overlap blocks.
    /// Where a size or an orientation is unknown there is only a guess (circles of half the longer
    /// side), which warns. Features are points, checked against the half-diagonal (conservative).
    /// </summary>
    private PlacementCheckDto Evaluate(WardActor actor, SlotPlacementInput input, long? ignoreSlotId, PlacementContext context,
        bool checkZoneArea = true)
    {
        var issues = new List<PlacementIssue>();
        var lat = (double)input.Latitude;
        var lng = (double)input.Longitude;
        var w = (double)input.WidthMeters;
        var l = (double)input.LengthMeters;
        var halfDiagonal = Math.Sqrt(w * w + l * l) / 2;
        var radius = Math.Max(w, l) / 2;

        var boundaryVerified = true;
        try
        {
            if (!geolocation.Verify(actor.WardId, new GeoPoint(lat, lng)).Inside)
                issues.Add(new PlacementIssue(PlacementSeverities.Block, "outside_boundary",
                    "Vị trí nằm ngoài ranh giới quản lý của phường.", null, null, null));
        }
        catch (WardException ex) when (ex.Code == "boundary_unavailable")
        {
            boundaryVerified = false;
        }

        if (checkZoneArea && ZoneAreaIssue(context, input.ZoneId, lat, lng) is { } outside)
            issues.Add(outside);

        foreach (var feature in context.Features)
            issues.AddRange(FeatureIssue(feature, lat, lng, halfDiagonal));

        var footprint = Footprint(lat, lng, w, l, input.BearingDegrees, context.Areas.GetValueOrDefault(input.ZoneId));
        foreach (var other in context.Slots.Where(s => s.SlotId != ignoreSlotId))
        {
            var d = GeoMath.DistanceMeters(lat, lng, other.Latitude, other.Longitude);
            if (footprint.IsMeasured && other.Footprint.IsMeasured)
            {
                // Centres farther apart than both half-diagonals cannot touch.
                if (d > halfDiagonal + other.HalfDiagonal + 1) continue;
                var depth = SlotFootprint.Penetration(footprint, other.Footprint);
                if (depth > SlotFootprint.OverlapToleranceMeters)
                    issues.Add(new PlacementIssue(PlacementSeverities.Block, "slot_overlap",
                        $"Chồng lấn ô {other.Code}: hai ô đè lên nhau {depth:0.0} m.", null, other.SlotId, Math.Round(d, 1)));
            }
            else if (d < radius + other.Radius)
            {
                issues.Add(new PlacementIssue(PlacementSeverities.Warn, "slot_overlap",
                    $"Có thể chồng lấn ô {other.Code} (cách {d:0.0} m).", null, other.SlotId, Math.Round(d, 1)));
            }
        }

        return new PlacementCheckDto(boundaryVerified, issues);
    }

    private IEnumerable<PlacementIssue> FeatureIssue(StreetFeature feature, double lat, double lng, double halfDiagonal)
    {
        var d = GeoMath.DistanceMeters(lat, lng, (double)feature.latitude, (double)feature.longitude);
        var rounded = Math.Round(d, 1);
        if (d < halfDiagonal)
        {
            yield return feature.blocks_business
                ? new PlacementIssue(PlacementSeverities.Block, "feature_blocks_business",
                    $"Ô đè lên {feature.label} — vị trí phường đã đánh dấu cấm kinh doanh.", feature.feature_id, null, rounded)
                : new PlacementIssue(PlacementSeverities.Warn, "feature_overlap",
                    $"Ô đè lên {feature.label}.", feature.feature_id, null, rounded);
            yield break;
        }

        if (Settings.FeatureClearanceEnabled
            && Settings.FeatureClearanceMeters.TryGetValue(feature.feature_type, out var clearance)
            && d < halfDiagonal + clearance)
        {
            yield return new PlacementIssue(PlacementSeverities.Warn, "feature_clearance",
                $"Cách {feature.label} khoảng {Math.Max(0, d - halfDiagonal):0.0} m, dưới khoảng cách cấu hình {clearance:0.#} m.",
                feature.feature_id, null, rounded);
        }
    }

    /// <summary>
    /// A slot stands inside its zone's area: within the rectangle of one of the zone's centre
    /// lines, the zone's half width either side. A zone with no centre line has no area yet.
    /// </summary>
    private static PlacementIssue? ZoneAreaIssue(PlacementContext context, int zoneId, double lat, double lng)
    {
        if (!context.Areas.TryGetValue(zoneId, out var area))
            return null; // RequireZoneAsync has already refused a zone of another ward
        if (area.Stretches.Count == 0)
            return new PlacementIssue(PlacementSeverities.Block, "zone_without_stretch",
                $"Khu {area.ZoneName} chưa có đoạn đường: chọn đoạn vỉa hè trên bản đồ và thêm vào khu trước khi đặt ô.",
                null, null, null);
        var inside = area.Stretches.Any(s => GeoMath.StretchOffset(
                (double)s.start_latitude, (double)s.start_longitude, (double)s.end_latitude, (double)s.end_longitude, lat, lng)
            .Within(area.HalfWidth));
        return inside
            ? null
            : new PlacementIssue(PlacementSeverities.Block, "outside_zone_area",
                $"Vị trí nằm ngoài vùng của khu {area.ZoneName}: chỉ đặt ô trong hình chữ nhật của khu trên bản đồ " +
                $"(cách tim đường tối đa {area.HalfWidth:0.#} m, trong hai đầu đoạn).",
                null, null, null);
    }

    private static bool IsBlock(PlacementIssue issue) => issue.Severity == PlacementSeverities.Block;

    private static void EnsurePlacementAccepted(PlacementCheckDto check, bool acknowledgeWarnings)
    {
        var blocks = check.Issues.Where(IsBlock).ToList();
        if (blocks.Count > 0)
            throw new WardException(400, "placement_blocked", string.Join(" ", blocks.Select(b => b.Message)));
        if (!acknowledgeWarnings && check.Issues.Count > 0)
            throw new WardException(400, "placement_warnings", "Vị trí có cảnh báo. Hãy xem lại và xác nhận kèm lý do.");
    }

    private static List<string> AcknowledgedWarnings(PlacementCheckDto check) =>
        check.Issues.Where(i => !IsBlock(i)).Select(i => i.Code).Distinct().ToList();

    private bool BoundaryConfigured(int wardId)
    {
        try
        {
            geolocation.Verify(wardId, new GeoPoint(0, 0));
            return true;
        }
        catch (WardException ex) when (ex.Code == "boundary_unavailable")
        {
            return false;
        }
        catch (WardException)
        {
            return true;
        }
    }

    private async Task<string> RequireFreeSlotCodeAsync(string code, long? selfId, CancellationToken ct)
    {
        if (await db.SidewalkSlots.AnyAsync(s => s.slot_code == code && s.slot_id != selfId, ct))
            throw new WardException(400, "slot_code_taken", $"Mã ô {code} đã tồn tại.");
        return code;
    }

    private async Task<List<string>> NextSlotCodesAsync(PricingZone zone, int count, CancellationToken ct)
    {
        var prefix = (string.IsNullOrWhiteSpace(zone.zone_code) ? $"Z{zone.zone_id}" : zone.zone_code) + "-";
        var existing = await db.SidewalkSlots.AsNoTracking()
            .Where(s => s.slot_code.StartsWith(prefix))
            .Select(s => s.slot_code)
            .ToListAsync(ct);
        var taken = existing.ToHashSet(StringComparer.Ordinal);
        var next = existing
            .Select(c => int.TryParse(c[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;

        var codes = new List<string>(count);
        while (codes.Count < count)
        {
            var code = prefix + next.ToString("D3", CultureInfo.InvariantCulture);
            if (!taken.Contains(code)) codes.Add(code);
            next++;
        }
        return codes;
    }

    private static object SlotSnapshot(SidewalkSlot s) => new
    {
        slotCode = s.slot_code,
        zoneId = s.zone_id,
        latitude = s.latitude,
        longitude = s.longitude,
        widthMeters = s.width_meters,
        lengthMeters = s.length_meters,
        bearingDegrees = s.bearing_degrees,
        status = s.slot_status,
        hasPower = s.has_power,
        hasWater = s.has_water,
        hasTrashBin = s.has_trash_bin,
        businessCategory = s.business_category,
        imageUrls = OrderedImageUrls(s),
    };

    private static object FeatureSnapshot(StreetFeature f) => new
    {
        zoneId = f.zone_id,
        featureType = f.feature_type,
        label = f.label,
        latitude = f.latitude,
        longitude = f.longitude,
        blocksBusiness = f.blocks_business,
        note = f.note,
    };

    private static string SlotToken(SidewalkSlot s) =>
        VersionToken.Compute(s.slot_code, s.zone_id, s.latitude, s.longitude, s.width_meters, s.length_meters, s.slot_status,
            s.has_power, s.has_water, s.has_trash_bin, s.business_category, string.Join('|', OrderedImageUrls(s)), s.bearing_degrees);

    private static List<string> OrderedImageUrls(SidewalkSlot s) =>
        s.SlotImages.OrderBy(i => i.sort_order).ThenBy(i => i.image_id).Select(i => i.image_url).ToList();

    private IEnumerable<SlotImage> NewSlotImages(IReadOnlyList<string> urls) =>
        urls.Select((url, index) => new SlotImage { image_url = url, sort_order = index, created_at = Now });

    /// <summary>null = leave the photos alone; otherwise trimmed, de-duplicated, at most six, all issued by our upload endpoint.</summary>
    private static List<string>? NormalizeImageUrls(IReadOnlyList<string>? urls)
    {
        if (urls is null) return null;
        var clean = urls.Select(u => u?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        if (clean.Count > SlotImageFiles.MaxPerSlot)
            throw new WardException(400, "too_many_images", SlotImageFiles.TooMany);
        if (clean.Any(u => !SlotImageFiles.TryParseUrl(u, out _, out _)))
            throw new WardException(400, "invalid_image", SlotImageFiles.InvalidUrl);
        return clean;
    }

    private static string FeatureToken(StreetFeature f) =>
        VersionToken.Compute(f.zone_id, f.feature_type, f.label, f.latitude, f.longitude, f.blocks_business, f.note);

    private static NotFoundException SlotNotFound() => new("Không tìm thấy ô sạp tại địa bàn phường của bạn.");
    #endregion

    #region WardCompliancePolicy (Phase A)
    public async Task<WardCompliancePolicyDto> GetCompliancePolicyAsync(WardActor actor, CancellationToken ct)
    {
        var policy = await db.WardCompliancePolicies.AsNoTracking()
            .Include(p => p.UserAccount)
            .SingleOrDefaultAsync(p => p.ward_unit_id == actor.WardId, ct);
        return ToCompliancePolicyDto(policy);
    }

    public async Task<WardCompliancePolicyDto> UpsertCompliancePolicyAsync(
        WardActor actor, UpsertWardCompliancePolicyRequest request, CancellationToken ct)
    {
        await Write(async () =>
        {
            var policy = await db.WardCompliancePolicies.SingleOrDefaultAsync(p => p.ward_unit_id == actor.WardId, ct);
            var before = policy is null ? null : ToCompliancePolicyDto(policy);
            if (policy is null)
            {
                policy = new WardCompliancePolicy { ward_unit_id = actor.WardId, ward_unit_type = "WARD" };
                db.WardCompliancePolicies.Add(policy);
            }

            policy.violation_threshold_count = request.ViolationThresholdCount;
            policy.violation_window_days = request.ViolationWindowDays;
            policy.unpaid_penalty_grace_days = request.UnpaidPenaltyGraceDays;
            policy.updated_by = actor.UserId;
            policy.updated_at = Now;

            Audit(actor, "COMPLIANCE_POLICY_UPDATED", "WardCompliancePolicy", actor.WardId,
                new { before, after = request });
        }, ct);
        return await GetCompliancePolicyAsync(actor, ct);
    }

    private static WardCompliancePolicyDto ToCompliancePolicyDto(WardCompliancePolicy? policy) =>
        policy is null
            ? new WardCompliancePolicyDto(null, null, null, null, null)
            : new WardCompliancePolicyDto(
                policy.violation_threshold_count, policy.violation_window_days, policy.unpaid_penalty_grace_days,
                policy.updated_at, policy.UserAccount?.full_name);
    #endregion

    #region Shared
    private async Task Write(Func<Task> action, CancellationToken ct)
    {
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            await action();
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.Serializable, ct);
        db.ChangeTracker.Clear();
    }

    private void Audit(WardActor actor, string action, string entityType, long entityId, object details) =>
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = action,
            entity_type = entityType,
            entity_id = entityId,
            details = JsonSerializer.Serialize(details, AuditJson),
            created_at = Now,
        });

    private static void EnsureToken(string current, string? expected)
    {
        if (!string.Equals(current, expected, StringComparison.Ordinal))
            throw new ConflictException("Dữ liệu vừa được cán bộ khác cập nhật. Vui lòng tải lại trước khi lưu.");
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    #endregion
}

/// <summary>Optimistic-concurrency token over every field a write may change -- no rowversion column needed.</summary>
internal static class VersionToken
{
    public static string Compute(params object?[] parts)
    {
        var canonical = string.Join('\u001f', parts.Select(p => p switch
        {
            null => "␀",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => p.ToString(),
        }));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

/// <summary>Evenly spaced slot centres along a straight kerb segment.</summary>
internal static class SlotLine
{
    public const int MaxSlots = 50;

    public static List<BatchSlotPosition> Positions(BatchPreviewRequest r)
    {
        var sLat = (double)r.StartLatitude;
        var sLng = (double)r.StartLongitude;
        var eLat = (double)r.EndLatitude;
        var eLng = (double)r.EndLongitude;
        var distance = GeoMath.DistanceMeters(sLat, sLng, eLat, eLng);
        var length = (double)r.LengthMeters;
        var step = length + (double)r.GapMeters;
        if (distance < length)
            throw new WardException(400, "segment_too_short", "Đoạn đã chọn ngắn hơn chiều dài một ô.");

        var count = Math.Min(MaxSlots, (int)Math.Floor((distance - length) / step) + 1);
        return Enumerable.Range(0, count).Select(i =>
        {
            var t = (length / 2 + i * step) / distance;
            return new BatchSlotPosition(
                Math.Round((decimal)(sLat + (eLat - sLat) * t), 6),
                Math.Round((decimal)(sLng + (eLng - sLng) * t), 6));
        }).ToList();
    }
}

/// <summary>
/// A slot's orientation: the compass bearing (0 = north, clockwise) of its length side, folded
/// into [0, 180) since a rectangle turned half a circle covers the same ground.
/// </summary>
public static class SlotBearing
{
    public static decimal? Normalize(decimal? bearing)
    {
        if (bearing is null) return null;
        var folded = Math.Round(bearing.Value, 2) % 180m;
        if (folded < 0) folded += 180m;
        return folded == 180m ? 0m : folded;
    }

    /// <summary>The bearing from the first position to the last; null for a single slot (no line).</summary>
    public static decimal? OfLine(IReadOnlyList<BatchSlotPosition> positions)
    {
        if (positions.Count < 2) return null;
        var (a, b) = (positions[0], positions[^1]);
        if (a.Latitude == b.Latitude && a.Longitude == b.Longitude) return null;
        var lat1 = (double)a.Latitude * Math.PI / 180;
        var lat2 = (double)b.Latitude * Math.PI / 180;
        var dLng = ((double)b.Longitude - (double)a.Longitude) * Math.PI / 180;
        var y = Math.Sin(dLng) * Math.Cos(lat2);
        var x = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLng);
        return Normalize((decimal)(Math.Atan2(y, x) * 180 / Math.PI));
    }
}

/// <summary>A rate is in force on a day when effective_from &lt;= day &lt; effective_to.</summary>
public static class PenaltyRates
{
    public static bool IsInForce(DateOnly from, DateOnly? to, DateOnly day) => from <= day && (to is null || to > day);
}
