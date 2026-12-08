namespace StreetBiz.Application.Common.Geo;

/// <summary>A street centre line a zone's slots stand along.</summary>
public sealed record StreetStretch(double StartLatitude, double StartLongitude, double EndLatitude, double EndLongitude);

/// <summary>
/// The ground a slot covers: a rectangle centred on its point, the length side turned to
/// <c>BearingDegrees</c> (compass, 0 = north, clockwise) and the width across it. Same convention
/// and projection as the web slot plan (slot-3d.ts), so what is drawn there is what is checked here.
/// </summary>
public sealed record SlotFootprint(
    double Latitude, double Longitude, double WidthMeters, double LengthMeters, double? BearingDegrees)
{
    /// <summary>
    /// How deep two slots may run into each other before they overlap. Coordinates are stored to
    /// 6 decimals (~0.1 m), so slots laid edge to edge can read a few centimetres into each other.
    /// </summary>
    public const double OverlapToleranceMeters = 0.2;

    private const double MetersPerDegreeLatitude = 110_540d;
    private const double MetersPerDegreeLongitude = 111_320d;

    /// <summary>Size and orientation are both known. Without them there is no rectangle to compare.</summary>
    public bool IsMeasured => WidthMeters > 0 && LengthMeters > 0 && BearingDegrees is not null;

    /// <summary>
    /// The slot's own bearing; else that of the zone's centre line nearest to it; else null.
    /// </summary>
    public static double? EffectiveBearing(
        double? storedBearing, double latitude, double longitude, IEnumerable<StreetStretch> stretches)
    {
        if (storedBearing is not null) return storedBearing;

        double? bearing = null;
        var nearest = double.MaxValue;
        foreach (var s in stretches)
        {
            var offset = GeoMath.StretchOffset(
                s.StartLatitude, s.StartLongitude, s.EndLatitude, s.EndLongitude, latitude, longitude);
            if (offset.LengthMeters == 0) continue;
            var past = offset.AlongMeters - Math.Clamp(offset.AlongMeters, 0, offset.LengthMeters);
            var distance = Math.Sqrt(past * past + offset.CrossMeters * offset.CrossMeters);
            if (distance >= nearest) continue;

            nearest = distance;
            var (east, north) = Local(s.EndLatitude, s.EndLongitude, s.StartLatitude, s.StartLongitude);
            var degrees = Math.Atan2(east, north) * 180 / Math.PI;
            bearing = (degrees % 180 + 180) % 180;
        }
        return bearing;
    }

    /// <summary>
    /// How far two measured rectangles run into each other, in metres; 0 when apart or only
    /// touching. Separating-axis test: two rectangles are apart when their projections on one of
    /// the four side directions do not meet.
    /// </summary>
    public static double Penetration(SlotFootprint a, SlotFootprint b)
    {
        var cornersA = a.Corners(a);
        var cornersB = b.Corners(a);
        var depth = double.MaxValue;
        foreach (var axis in new[] { a.Along(), a.Across(), b.Along(), b.Across() })
        {
            var (minA, maxA) = Project(cornersA, axis);
            var (minB, maxB) = Project(cornersB, axis);
            var shared = Math.Min(maxA, maxB) - Math.Max(minA, minB);
            if (shared <= 0) return 0;
            depth = Math.Min(depth, shared);
        }
        return depth;
    }

    /// <summary>Shortest distance between the sides of two measured rectangles; 0 when they overlap.</summary>
    public static double EdgeGap(SlotFootprint a, SlotFootprint b)
    {
        if (Penetration(a, b) > 0) return 0;
        var cornersA = a.Corners(a);
        var cornersB = b.Corners(a);
        return Math.Min(CornersToSides(cornersA, cornersB), CornersToSides(cornersB, cornersA));
    }

    /// <summary>Metres east and north of <paramref name="originLatitude"/>/<paramref name="originLongitude"/>.</summary>
    public static (double East, double North) Local(
        double latitude, double longitude, double originLatitude, double originLongitude) =>
        ((longitude - originLongitude) * MetersPerDegreeLongitude * Math.Cos(originLatitude * Math.PI / 180),
         (latitude - originLatitude) * MetersPerDegreeLatitude);

    private (double East, double North) Along()
    {
        var t = BearingDegrees!.Value * Math.PI / 180;
        return (Math.Sin(t), Math.Cos(t));
    }

    private (double East, double North) Across()
    {
        var (east, north) = Along();
        return (north, -east);
    }

    private (double East, double North)[] Corners(SlotFootprint origin)
    {
        var (x, y) = Local(Latitude, Longitude, origin.Latitude, origin.Longitude);
        var along = Along();
        var across = Across();
        var l = LengthMeters / 2;
        var w = WidthMeters / 2;
        (double, double) Corner(double a, double c) =>
            (x + along.East * a + across.East * c, y + along.North * a + across.North * c);
        return [Corner(-l, -w), Corner(l, -w), Corner(l, w), Corner(-l, w)];
    }

    private static (double Min, double Max) Project((double East, double North)[] corners, (double East, double North) axis)
    {
        var values = corners.Select(c => c.East * axis.East + c.North * axis.North).ToArray();
        return (values.Min(), values.Max());
    }

    private static double CornersToSides((double East, double North)[] corners, (double East, double North)[] sides)
    {
        var shortest = double.MaxValue;
        foreach (var p in corners)
        {
            for (var i = 0; i < sides.Length; i++)
            {
                var from = sides[i];
                var to = sides[(i + 1) % sides.Length];
                var (dx, dy) = (to.East - from.East, to.North - from.North);
                var t = Math.Clamp(((p.East - from.East) * dx + (p.North - from.North) * dy) / (dx * dx + dy * dy), 0, 1);
                var (ex, ey) = (p.East - from.East - t * dx, p.North - from.North - t * dy);
                shortest = Math.Min(shortest, Math.Sqrt(ex * ex + ey * ey));
            }
        }
        return shortest;
    }
}
