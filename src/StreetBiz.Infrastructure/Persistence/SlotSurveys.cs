using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Sidewalk;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>Loads what <see cref="SlotSurvey"/> measures for the slot a contract lets.</summary>
internal static class SlotSurveys
{
    public static async Task<SlotSurveyDto?> ForContractAsync(
        StreetBizDbContext db, long contractId, CancellationToken ct)
    {
        var let = await db.RentalContracts.AsNoTracking()
            .Where(c => c.contract_id == contractId)
            .Select(c => new
            {
                c.slot_id,
                c.slot.zone_id,
                c.slot.latitude,
                c.slot.longitude,
                c.slot.width_meters,
                c.slot.length_meters,
                c.slot.bearing_degrees,
                c.slot_latitude,
                c.slot_longitude,
                c.slot_width_meters,
                c.slot_length_meters,
                c.slot_bearing_degrees,
            })
            .SingleOrDefaultAsync(ct);
        if (let is null) return null;

        var stretches = (await db.ZoneStreetSegments.AsNoTracking().Where(z => z.zone_id == let.zone_id).ToListAsync(ct))
            .Select(z => new StreetStretch(
                (double)z.start_latitude, (double)z.start_longitude, (double)z.end_latitude, (double)z.end_longitude))
            .ToList();
        double? Bearing(decimal? stored, decimal lat, decimal lng) =>
            SlotFootprint.EffectiveBearing((double?)stored, (double)lat, (double)lng, stretches);

        var others = await db.SidewalkSlots.AsNoTracking()
            .Where(s => s.zone_id == let.zone_id && s.slot_id != let.slot_id)
            .Where(s => s.proposal_review_status == null || s.proposal_review_status != ProposalReviewStatuses.Rejected)
            .Select(s => new { s.slot_code, s.latitude, s.longitude, s.width_meters, s.length_meters, s.bearing_degrees })
            .ToListAsync(ct);
        var features = await db.StreetFeatures.AsNoTracking().Where(f => f.zone_id == let.zone_id).ToListAsync(ct);

        var recorded = let.slot_latitude is not null && let.slot_longitude is not null;
        var latitude = recorded ? let.slot_latitude!.Value : let.latitude;
        var longitude = recorded ? let.slot_longitude!.Value : let.longitude;

        return SlotSurvey.Build(
            recorded ? SlotSurveySources.Contract : SlotSurveySources.Slot,
            latitude, longitude,
            recorded ? let.slot_width_meters : let.width_meters,
            recorded ? let.slot_length_meters : let.length_meters,
            Bearing(recorded ? let.slot_bearing_degrees : let.bearing_degrees, latitude, longitude),
            others.Select(s => new SurveyNeighbor(s.slot_code, new SlotFootprint(
                (double)s.latitude, (double)s.longitude, (double)(s.width_meters ?? 0), (double)(s.length_meters ?? 0),
                Bearing(s.bearing_degrees, s.latitude, s.longitude)))),
            features.Select(f => new SurveyLandmark(f.label, f.feature_type, (double)f.latitude, (double)f.longitude)));
    }
}
