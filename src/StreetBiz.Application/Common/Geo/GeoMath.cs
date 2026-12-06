namespace StreetBiz.Application.Common.Geo;

/// <summary>
/// Pure distance/bounding-box math for slot coordinates. The database stores
/// latitude/longitude as plain DECIMAL(9,6) (no spatial type), so proximity queries
/// filter coarsely in SQL by bounding box, then refine in memory with Haversine —
/// EF Core cannot translate Math.Atan2/Math.Asin to T-SQL.
/// </summary>
public static class GeoMath
{
    private const double EarthRadiusMeters = 6_371_000d;
    private const double MetersPerDegreeLatitude = 111_320d;

    /// <summary>Great-circle distance between two points, in meters.</summary>
    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        var dLat = ToRadians(lat2 - lat1);
        var dLon = ToRadians(lon2 - lon1);
        var a =
            Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
            Math.Cos(ToRadians(lat1)) * Math.Cos(ToRadians(lat2)) *
            Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return EarthRadiusMeters * c;
    }

    /// <summary>
    /// A bounding box guaranteed to contain every point within <paramref name="radiusMeters"/>
    /// of the center. It over-includes near the poles/date line on purpose — callers must
    /// still apply <see cref="DistanceMeters"/> to exclude points outside the actual circle.
    /// </summary>
    public static GeoBoundingBox BoundingBox(double lat, double lon, double radiusMeters)
    {
        var latDelta = radiusMeters / MetersPerDegreeLatitude;
        var metersPerDegreeLongitude = MetersPerDegreeLatitude * Math.Cos(ToRadians(lat));
        // Near the poles cos(lat) approaches 0, which would blow the longitude delta up
        // to +-180. Slots only ever exist in inhabited latitudes, so clamp defensively.
        var lonDelta = metersPerDegreeLongitude > 1
            ? radiusMeters / metersPerDegreeLongitude
            : 180d;

        return new GeoBoundingBox(
            MinLat: lat - latDelta,
            MaxLat: lat + latDelta,
            MinLon: lon - lonDelta,
            MaxLon: lon + lonDelta);
    }

    /// <summary>
    /// Where a point stands against a street centre line from start to end, in local metres
    /// around the start (flat over a street's length, as the web slot plan computes it): how far
    /// along it, and how far across (positive = left of start -> end). Length is the line's own.
    /// </summary>
    public static StretchOffset StretchOffset(
        double startLat, double startLon, double endLat, double endLon, double lat, double lon)
    {
        var metersPerDegreeLongitude = WebMetersPerDegreeLongitude * Math.Cos(ToRadians(startLat));
        var ex = (endLon - startLon) * metersPerDegreeLongitude;
        var ey = (endLat - startLat) * WebMetersPerDegreeLatitude;
        var x = (lon - startLon) * metersPerDegreeLongitude;
        var y = (lat - startLat) * WebMetersPerDegreeLatitude;
        var length = Math.Sqrt(ex * ex + ey * ey);
        if (length == 0)
            return new StretchOffset(0, Math.Sqrt(x * x + y * y), 0);
        return new StretchOffset((x * ex + y * ey) / length, (-x * ey + y * ex) / length, length);
    }

    // The web slot plan's projection (street-axis.ts), so an area drawn there is the area checked here.
    private const double WebMetersPerDegreeLatitude = 110_540d;
    private const double WebMetersPerDegreeLongitude = 111_320d;

    private static double ToRadians(double degrees) => degrees * Math.PI / 180d;
}

/// <summary>A rectangular search area in latitude/longitude degrees.</summary>
public sealed record GeoBoundingBox(double MinLat, double MaxLat, double MinLon, double MaxLon);

/// <summary>A point against a centre line: metres along it from its start, and across it
/// (positive = left of start -> end); LengthMeters is the line's length.</summary>
public sealed record StretchOffset(double AlongMeters, double CrossMeters, double LengthMeters)
{
    /// <summary>Coordinates are stored to 6 decimals (~0.1 m): a spot placed exactly on an edge
    /// may read a few centimetres outside it.</summary>
    public const double EdgeToleranceMeters = 0.5;

    /// <summary>Inside the rectangle the line spans, <paramref name="halfWidthMeters"/> either side.</summary>
    public bool Within(double halfWidthMeters) =>
        AlongMeters >= -EdgeToleranceMeters
        && AlongMeters <= LengthMeters + EdgeToleranceMeters
        && Math.Abs(CrossMeters) <= halfWidthMeters + EdgeToleranceMeters;
}
