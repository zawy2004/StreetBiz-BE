using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

public sealed class SidewalkSlotRepository(StreetBizDbContext dbContext, IDateTimeProvider clock) : ISidewalkSlotRepository
{
    public async Task<IReadOnlyList<SlotRow>> SearchAsync(SlotSearchArea area, CancellationToken cancellationToken)
    {
        var query = dbContext.SidewalkSlots.AsNoTracking()
            // A vendor-proposed slot is invisible until WARD-16 approves it. This rule is
            // unconditional: IncludeUnavailable widens slot_status only, never this.
            .Where(s => s.source == SlotSources.WardDefined
                     || s.proposal_review_status == ProposalReviewStatuses.Approved);

        if (!area.IncludeUnavailable)
        {
            // Same meaning as the PENDING_APPLICATION shown by ToRowExpression: a slot with an
            // application under review is not open to others.
            query = query.Where(s => s.slot_status == SlotStatuses.Available
                                  && !s.RentalApplications.Any(a => ApplicationStatuses.Open.Contains(a.application_status)));
        }

        if (area.MinLatitude is { } minLat) query = query.Where(s => s.latitude >= minLat);
        if (area.MaxLatitude is { } maxLat) query = query.Where(s => s.latitude <= maxLat);
        if (area.MinLongitude is { } minLng) query = query.Where(s => s.longitude >= minLng);
        if (area.MaxLongitude is { } maxLng) query = query.Where(s => s.longitude <= maxLng);

        if (area.ZoneId is { } zoneId)
        {
            query = query.Where(s => s.zone_id == zoneId);
        }

        // SidewalkSlots has no ward column of its own — its ward is PricingZones.ward_unit_id,
        // reached through zone_id, so a ward filter is always a join.
        if (area.WardUnitId is { } wardUnitId)
        {
            query = query.Where(s => s.zone.ward_unit_id == wardUnitId);
        }

        return await query.Select(ToRowExpression(clock.UtcNow)).ToListAsync(cancellationToken);
    }

    public Task<SlotRow?> GetByIdAsync(long slotId, CancellationToken cancellationToken) =>
        dbContext.SidewalkSlots.AsNoTracking()
            .Where(s => s.slot_id == slotId)
            .Select(ToRowExpression(clock.UtcNow))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<long, string>> GetViewerRelationsAsync(
        long vendorId, IReadOnlyCollection<long> slotIds, CancellationToken cancellationToken)
    {
        var relations = new Dictionary<long, string>();
        if (slotIds.Count == 0) return relations;
        var ids = slotIds.Distinct().ToList();
        var now = clock.UtcNow;

        // A transferred contract is in its new owner's name (vendor_id), whoever applied for it.
        var renting = await dbContext.RentalContracts.AsNoTracking()
            .Where(c => ids.Contains(c.slot_id) && c.vendor_id == vendorId
                     && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended))
            .Select(c => c.slot_id)
            .ToListAsync(cancellationToken);
        var applied = await dbContext.RentalApplications.AsNoTracking()
            .Where(a => ids.Contains(a.slot_id) && a.registration.vendor_id == vendorId
                     && ApplicationStatuses.Open.Contains(a.application_status))
            .Select(a => a.slot_id)
            .ToListAsync(cancellationToken);
        var holding = await dbContext.SlotHolds.AsNoTracking()
            .Where(h => ids.Contains(h.slot_id) && h.registration.vendor_id == vendorId && h.expires_at > now)
            .Select(h => h.slot_id)
            .ToListAsync(cancellationToken);

        // Weakest first, so the strongest relation of a slot is the one left standing.
        foreach (var id in holding) relations[id] = SlotViewerRelations.Holding;
        foreach (var id in applied) relations[id] = SlotViewerRelations.Applied;
        foreach (var id in renting) relations[id] = SlotViewerRelations.Renting;
        return relations;
    }

    public Task<bool> ZoneExistsAsync(int zoneId, CancellationToken cancellationToken) =>
        dbContext.PricingZones.AsNoTracking().AnyAsync(z => z.zone_id == zoneId, cancellationToken);

    public async Task<long> ProposeAsync(
        long registrationId, NewSlotProposal proposal, string slotCode, CancellationToken cancellationToken)
    {
        var entity = new ScaffoldedModels.SidewalkSlot
        {
            slot_code = slotCode,
            zone_id = proposal.ZoneId,
            latitude = proposal.Latitude,
            longitude = proposal.Longitude,
            width_meters = proposal.WidthMeters,
            length_meters = proposal.LengthMeters,
            source = SlotSources.VendorProposed,
            proposed_by_registration_id = registrationId,
            proposal_review_status = ProposalReviewStatuses.Pending,
            proposal_photo_url = proposal.ProposalPhotoUrl,
            // slot_status keeps its AVAILABLE default: WARD-16's proposal_review_status is what
            // gates visibility on SIDE-01 (already filtered to APPROVED proposals there).
        };

        dbContext.SidewalkSlots.Add(entity);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            var translated = SqlErrorTranslator.TryTranslate(ex);
            if (translated is not null)
            {
                throw translated;
            }

            throw;
        }

        var about = await dbContext.SidewalkSlots.AsNoTracking()
            .Where(s => s.slot_id == entity.slot_id)
            .Select(s => new { s.zone.ward_unit_id, s.zone.zone_name, s.proposed_by_registration!.display_name })
            .SingleAsync(cancellationToken);
        await WorkNotices.AddForWardAsync(
            dbContext, about.ward_unit_id,
            new(WorkNotificationTypes.WardReview, "Có đề xuất ô mới cần duyệt",
                $"\"{about.display_name}\" đề xuất mở một ô mới tại {about.zone_name}.",
                "proposals", entity.slot_id),
            clock.UtcNow, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return entity.slot_id;
    }

    public async Task<IReadOnlyList<SlotFootprintRow>> ListFootprintsInAsync(SlotSearchArea area, CancellationToken cancellationToken)
    {
        var rows = await dbContext.SidewalkSlots.AsNoTracking()
            .Where(s => s.proposal_review_status == null || s.proposal_review_status != ProposalReviewStatuses.Rejected)
            .Where(s => s.latitude >= area.MinLatitude && s.latitude <= area.MaxLatitude
                     && s.longitude >= area.MinLongitude && s.longitude <= area.MaxLongitude)
            .Select(s => new { s.slot_code, s.zone_id, s.latitude, s.longitude, s.width_meters, s.length_meters, s.bearing_degrees })
            .ToListAsync(cancellationToken);

        var zoneIds = rows.Select(r => r.zone_id).Distinct().ToList();
        var segments = await dbContext.ZoneStreetSegments.AsNoTracking()
            .Where(z => zoneIds.Contains(z.zone_id))
            .ToListAsync(cancellationToken);
        var stretches = segments.ToLookup(z => z.zone_id, ToStretch);

        return rows.Select(r => new SlotFootprintRow(r.slot_code, r.latitude, r.longitude, r.width_meters, r.length_meters,
                SlotFootprint.EffectiveBearing((double?)r.bearing_degrees, (double)r.latitude, (double)r.longitude, stretches[r.zone_id])))
            .ToList();
    }

    public async Task<IReadOnlyList<StreetStretch>> ListZoneStretchesAsync(int zoneId, CancellationToken cancellationToken) =>
        (await dbContext.ZoneStreetSegments.AsNoTracking().Where(z => z.zone_id == zoneId).ToListAsync(cancellationToken))
        .Select(ToStretch).ToList();

    private static StreetStretch ToStretch(ScaffoldedModels.ZoneStreetSegment z) =>
        new((double)z.start_latitude, (double)z.start_longitude, (double)z.end_latitude, (double)z.end_longitude);

    public Task<SlotProposalRow?> GetProposalByIdAsync(long slotId, CancellationToken cancellationToken) =>
        dbContext.SidewalkSlots.AsNoTracking()
            .Where(s => s.slot_id == slotId)
            .Select(ToProposalRowExpression)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<SlotProposalRow>> ListProposalsByVendorAsync(long vendorId, CancellationToken cancellationToken) =>
        await dbContext.SidewalkSlots.AsNoTracking()
            .Where(s => s.proposed_by_registration != null && s.proposed_by_registration.vendor_id == vendorId)
            .OrderByDescending(s => s.created_at)
            .Select(ToProposalRowExpression)
            .ToListAsync(cancellationToken);

    // nowUtc decides which hold rows still count: holds are never swept, an expired row is
    // simply ignored here. The tenant is shown only for a slot with an ACTIVE contract whose
    // current owner is the registration that applied (a transferred contract shows nobody
    // rather than the previous owner -- same guard CommunityVendorRepository uses).
    private static System.Linq.Expressions.Expression<Func<ScaffoldedModels.SidewalkSlot, SlotRow>> ToRowExpression(DateTime nowUtc) =>
        s => new SlotRow(
            s.slot_id, s.slot_code, s.zone_id, s.zone.zone_name, s.zone.ward_unit_id,
            s.latitude, s.longitude, s.width_meters, s.length_meters,
            // Submitting an application does not touch SidewalkSlots.slot_status, so an AVAILABLE slot
            // with an open application is reported as PENDING_APPLICATION: the map then shows it as
            // taken and the apply form is replaced by "đang có đơn chờ duyệt".
            s.slot_status == SlotStatuses.Available
                && s.RentalApplications.Any(a => ApplicationStatuses.Open.Contains(a.application_status))
                ? SlotStatuses.PendingApplication
                : s.slot_status,
            s.source, s.zone.price_per_day, s.zone.available_from, s.zone.available_to,
            s.zone.application_deadline,
            s.SlotImages.OrderBy(i => i.sort_order).ThenBy(i => i.image_id).Select(i => i.image_url).ToList(),
            s.has_power, s.has_water, s.has_trash_bin, s.business_category,
            s.RentalContracts
                .Where(c => c.contract_status == ContractStatuses.Active
                         && c.application.registration.vendor_id == c.vendor_id)
                .Select(c => c.application.registration.display_name)
                .FirstOrDefault(),
            s.SlotHold != null && s.SlotHold.expires_at > nowUtc ? s.SlotHold.expires_at : (DateTime?)null,
            s.zone.price_display_unit, s.zone.price_per_month, s.zone.rental_mode, s.zone.event_end_date,
            s.zone.quarter_discount_percent, s.price_override, s.bearing_degrees);

    // proposal_review_status/proposal_photo_url are nullable in the scaffolded model (null for
    // ward-defined slots) but guaranteed set for VENDOR_PROPOSED rows by CK_SidewalkSlots_ProposalCoherent.
    private static readonly System.Linq.Expressions.Expression<Func<ScaffoldedModels.SidewalkSlot, SlotProposalRow>> ToProposalRowExpression =
        s => new SlotProposalRow(
            s.slot_id, s.slot_code, s.latitude, s.longitude,
            s.proposal_review_status!, s.proposal_photo_url!, s.proposal_review_reason, s.created_at);
}
