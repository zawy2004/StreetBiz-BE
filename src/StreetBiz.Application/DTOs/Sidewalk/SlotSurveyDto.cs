using StreetBiz.Application.Common.Geo;

namespace StreetBiz.Application.DTOs.Sidewalk;

/// <summary>
/// What an officer or a household needs to check a slot's ground with a tape: its size and
/// orientation, how far the neighbouring slots stand from its sides, and how far it is from fixed
/// things on the pavement. Distances come from the ward's plan, not from a phone's GPS.
/// </summary>
/// <param name="Source">CONTRACT: the figures recorded when the contract was signed.
/// SLOT: the slot's current figures, when the contract recorded none.</param>
/// <param name="BearingDegrees">Compass bearing of the length side, [0, 180); null = unknown.</param>
public sealed record SlotSurveyDto(
    string Source,
    decimal Latitude,
    decimal Longitude,
    decimal? WidthMeters,
    decimal? LengthMeters,
    decimal? AreaSquareMeters,
    decimal? BearingDegrees,
    IReadOnlyList<SlotNeighborDto> Neighbors,
    IReadOnlyList<SlotLandmarkDto> Landmarks);

/// <param name="EdgeGapMeters">From this slot's side to the neighbour's; 0 = touching.</param>
/// <param name="DirectionDegrees">Compass direction from this slot's centre to the neighbour's.</param>
public sealed record SlotNeighborDto(string SlotCode, double EdgeGapMeters, int DirectionDegrees);

/// <param name="AlongMeters">Along the pavement, from the slot's nearer end; 0 = level with the slot.</param>
/// <param name="CrossMeters">Across the pavement, from the slot's nearer side; 0 = in line with it.</param>
public sealed record SlotLandmarkDto(
    string Label, string FeatureType, double AlongMeters, double CrossMeters, int DirectionDegrees);

public static class SlotSurveySources
{
    public const string Contract = "CONTRACT";
    public const string Slot = "SLOT";
}

public sealed record SurveyNeighbor(string SlotCode, SlotFootprint Footprint);

public sealed record SurveyLandmark(string Label, string FeatureType, double Latitude, double Longitude);

public static class SlotSurvey
{
    private const int Shown = 2;
    private const double NeighborReachMeters = 50;
    private const double LandmarkReachMeters = 100;

    /// <summary>
    /// Neighbours and landmarks are measured from the slot's sides, so they are only given when
    /// its size and orientation are known.
    /// </summary>
    public static SlotSurveyDto Build(
        string source, decimal latitude, decimal longitude, decimal? width, decimal? length, double? bearing,
        IEnumerable<SurveyNeighbor> neighbors, IEnumerable<SurveyLandmark> landmarks)
    {
        var slot = new SlotFootprint((double)latitude, (double)longitude, (double)(width ?? 0), (double)(length ?? 0), bearing);

        var near = !slot.IsMeasured ? [] : neighbors
            .Where(n => n.Footprint.IsMeasured)
            .Select(n => new SlotNeighborDto(n.SlotCode,
                Math.Round(SlotFootprint.EdgeGap(slot, n.Footprint), 2),
                Direction(slot, n.Footprint.Latitude, n.Footprint.Longitude)))
            .Where(n => n.EdgeGapMeters <= NeighborReachMeters)
            .OrderBy(n => n.EdgeGapMeters).ThenBy(n => n.SlotCode, StringComparer.Ordinal)
            .Take(Shown)
            .ToList();

        var marks = !slot.IsMeasured ? [] : landmarks
            .Select(mark => Measure(slot, mark))
            .Where(x => x.Distance <= LandmarkReachMeters)
            .OrderBy(x => x.Distance)
            .Take(Shown)
            .Select(x => x.Landmark)
            .ToList();

        return new SlotSurveyDto(source, latitude, longitude, width, length,
            width * length is { } area ? Math.Round(area, 2) : null,
            bearing is { } b ? Math.Round((decimal)b, 2) : null,
            near, marks);
    }

    private static (SlotLandmarkDto Landmark, double Distance) Measure(SlotFootprint slot, SurveyLandmark mark)
    {
        var (east, north) = SlotFootprint.Local(mark.Latitude, mark.Longitude, slot.Latitude, slot.Longitude);
        var t = slot.BearingDegrees!.Value * Math.PI / 180;
        var along = Math.Max(0, Math.Abs(east * Math.Sin(t) + north * Math.Cos(t)) - slot.LengthMeters / 2);
        var cross = Math.Max(0, Math.Abs(east * Math.Cos(t) - north * Math.Sin(t)) - slot.WidthMeters / 2);
        return (new SlotLandmarkDto(mark.Label, mark.FeatureType, Math.Round(along, 1), Math.Round(cross, 1),
                Direction(slot, mark.Latitude, mark.Longitude)),
            Math.Sqrt(east * east + north * north));
    }

    private static int Direction(SlotFootprint from, double latitude, double longitude)
    {
        var (east, north) = SlotFootprint.Local(latitude, longitude, from.Latitude, from.Longitude);
        var degrees = (int)Math.Round(Math.Atan2(east, north) * 180 / Math.PI);
        return (degrees + 360) % 360;
    }
}
