using FluentAssertions;
using StreetBiz.Application.Common.Geo;

namespace StreetBiz.Application.Tests;

public sealed class SlotFootprintTests
{
    private const double Lat = 16.0130;
    private const double Lng = 108.2400;

    /// <summary>A 1.5 m wide, 2 m long slot, moved east/north metres from the origin.</summary>
    private static SlotFootprint Slot(double east = 0, double north = 0, double? bearing = 0) =>
        new(Lat + north / 110_540d, Lng + east / (111_320d * Math.Cos(Lat * Math.PI / 180)), 1.5, 2, bearing);

    [Fact]
    public void Slots_laid_end_to_end_touch_without_overlapping()
    {
        SlotFootprint.Penetration(Slot(), Slot(north: 2)).Should().BeLessThan(SlotFootprint.OverlapToleranceMeters);
        SlotFootprint.Penetration(Slot(), Slot(east: 1.5)).Should().BeLessThan(SlotFootprint.OverlapToleranceMeters);
    }

    [Fact]
    public void Half_a_metre_into_a_neighbour_is_an_overlap_of_half_a_metre()
    {
        SlotFootprint.Penetration(Slot(), Slot(north: 1.5)).Should().BeApproximately(0.5, 0.01);
    }

    [Fact]
    public void Side_by_side_across_the_width_is_clear_although_circles_of_the_long_side_would_meet()
    {
        // Centres 1.7 m apart: closer than the 2 m of two circles of half the length, but each
        // slot is only 1.5 m wide, so 0.2 m of pavement lies between them.
        SlotFootprint.Penetration(Slot(), Slot(east: 1.7)).Should().Be(0);
        SlotFootprint.EdgeGap(Slot(), Slot(east: 1.7)).Should().BeApproximately(0.2, 0.01);
    }

    [Fact]
    public void The_orientation_decides_whether_two_slots_meet()
    {
        SlotFootprint.Penetration(Slot(), Slot(east: 1.7)).Should().Be(0);
        SlotFootprint.Penetration(Slot(bearing: 90), Slot(east: 1.7, bearing: 90)).Should().BeApproximately(0.3, 0.01);
        SlotFootprint.Penetration(Slot(bearing: 45), Slot(east: 1.2, north: 1.2, bearing: 45))
            .Should().BeGreaterThan(SlotFootprint.OverlapToleranceMeters);
    }

    [Fact]
    public void The_gap_is_measured_between_the_sides()
    {
        SlotFootprint.EdgeGap(Slot(), Slot(north: 5)).Should().BeApproximately(3, 0.01);
        SlotFootprint.EdgeGap(Slot(), Slot(north: 1)).Should().Be(0);
    }

    [Fact]
    public void A_slot_with_no_bearing_takes_that_of_the_nearest_street_stretch()
    {
        var northSouth = new StreetStretch(Lat - 0.001, Lng, Lat + 0.001, Lng);
        var eastWestFarAway = new StreetStretch(Lat + 0.01, Lng - 0.001, Lat + 0.01, Lng + 0.001);

        SlotFootprint.EffectiveBearing(null, Lat, Lng, [eastWestFarAway, northSouth]).Should().BeApproximately(0, 0.01);
        SlotFootprint.EffectiveBearing(null, Lat + 0.01, Lng, [northSouth, eastWestFarAway]).Should().BeApproximately(90, 0.01);
        SlotFootprint.EffectiveBearing(30, Lat, Lng, [northSouth]).Should().Be(30);
        SlotFootprint.EffectiveBearing(null, Lat, Lng, []).Should().BeNull();
    }

    [Fact]
    public void Without_a_size_or_an_orientation_there_is_no_rectangle_to_compare()
    {
        Slot(bearing: null).IsMeasured.Should().BeFalse();
        new SlotFootprint(Lat, Lng, 0, 2, 0).IsMeasured.Should().BeFalse();
        Slot().IsMeasured.Should().BeTrue();
    }
}
