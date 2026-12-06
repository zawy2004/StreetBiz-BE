using FluentAssertions;
using StreetBiz.Application.Common.Geo;

namespace StreetBiz.Application.Tests;

public sealed class GeoMathTests
{
    // Hoa Quy pilot ward, Da Nang: two of the seeded slots (HQ-DH-01, HQ-TC-01), roughly
    // 480m apart in a straight line per a map measurement of the seed coordinates.
    private const double HqDh01Lat = 16.0132;
    private const double HqDh01Lon = 108.2398;
    private const double HqTc01Lat = 16.0155;
    private const double HqTc01Lon = 108.2437;

    [Fact]
    public void DistanceMeters_matches_a_known_two_point_measurement()
    {
        var distance = GeoMath.DistanceMeters(HqDh01Lat, HqDh01Lon, HqTc01Lat, HqTc01Lon);

        // Independently computed (great-circle) reference distance for these coordinates.
        distance.Should().BeApproximately(489, 1);
    }

    [Fact]
    public void DistanceMeters_from_a_point_to_itself_is_zero()
    {
        GeoMath.DistanceMeters(HqDh01Lat, HqDh01Lon, HqDh01Lat, HqDh01Lon).Should().Be(0);
    }

    [Fact]
    public void BoundingBox_contains_every_point_within_the_radius()
    {
        const double radiusMeters = 500;
        var box = GeoMath.BoundingBox(HqDh01Lat, HqDh01Lon, radiusMeters);

        // A point exactly at the known distance below the radius must fall inside the box.
        box.MinLat.Should().BeLessThan(HqTc01Lat);
        box.MaxLat.Should().BeGreaterThan(HqTc01Lat);
        box.MinLon.Should().BeLessThan(HqTc01Lon);
        box.MaxLon.Should().BeGreaterThan(HqTc01Lon);
    }

    [Fact]
    public void BoundingBox_alone_over_includes_a_point_outside_the_circle()
    {
        // The whole point of GeoMath: a bbox is a coarse SQL pre-filter, not the final answer.
        // A point on the bbox's diagonal corner is inside the box but outside the circle.
        const double radiusMeters = 100;
        var box = GeoMath.BoundingBox(HqDh01Lat, HqDh01Lon, radiusMeters);

        var cornerLat = box.MaxLat;
        var cornerLon = box.MaxLon;
        var distance = GeoMath.DistanceMeters(HqDh01Lat, HqDh01Lon, cornerLat, cornerLon);

        distance.Should().BeGreaterThan(radiusMeters);
    }

    // An eastbound centre line ~107 m long at Đà Nẵng's latitude (0.001° of longitude).
    private const double LineLat = 16.06, LineStartLon = 108.22, LineEndLon = 108.221;

    [Fact]
    public void StretchOffset_reads_a_point_along_and_across_an_eastbound_line()
    {
        var mid = GeoMath.StretchOffset(LineLat, LineStartLon, LineLat, LineEndLon, LineLat, 108.2205);
        mid.LengthMeters.Should().BeApproximately(107, 0.5);
        mid.AlongMeters.Should().BeApproximately(53.5, 0.5);
        mid.CrossMeters.Should().BeApproximately(0, 0.01);

        // 10 m north of an eastbound line is on its left: side A of the slot plan.
        var north = GeoMath.StretchOffset(LineLat, LineStartLon, LineLat, LineEndLon, LineLat + 10 / 110_540d, 108.2205);
        north.CrossMeters.Should().BeApproximately(10, 0.01);
        north.Within(15).Should().BeTrue();
        north.Within(9).Should().BeFalse();
    }

    [Fact]
    public void StretchOffset_puts_a_point_past_the_end_outside_the_rectangle()
    {
        var past = GeoMath.StretchOffset(LineLat, LineStartLon, LineLat, LineEndLon, LineLat, 108.2212);
        past.AlongMeters.Should().BeGreaterThan(past.LengthMeters + 10);
        past.Within(15).Should().BeFalse();

        var before = GeoMath.StretchOffset(LineLat, LineStartLon, LineLat, LineEndLon, LineLat, 108.2199);
        before.AlongMeters.Should().BeNegative();
        before.Within(15).Should().BeFalse();
    }

    [Fact]
    public void StretchOffset_on_a_northbound_line_puts_the_west_on_the_left()
    {
        var west = GeoMath.StretchOffset(16.06, 108.22, 16.061, 108.22, 16.0605, 108.22 - 0.0001);
        west.AlongMeters.Should().BeApproximately(55.3, 0.5);
        west.CrossMeters.Should().BeGreaterThan(0);
    }
}
