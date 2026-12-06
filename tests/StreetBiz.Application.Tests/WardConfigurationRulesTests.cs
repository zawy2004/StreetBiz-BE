using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardConfiguration;

namespace StreetBiz.Application.Tests;

public sealed class WardConfigurationRulesTests
{
    [Fact]
    public void Legal_basis_bracket_round_trips_through_its_text_form()
    {
        var text = LegalBasisText.Format("Nghị định 168/2024/NĐ-CP", "12", "5", null, "kinh doanh trái phép trên vỉa hè", 2_000_000, 3_000_000);

        Assert.Equal("Nghị định 168/2024/NĐ-CP, Điều 12, khoản 5: kinh doanh trái phép trên vỉa hè (khung 2.000.000 - 3.000.000đ)", text);
        Assert.Equal((2_000_000L, 3_000_000L), LegalBasisText.TryParseBracket(text));
    }

    [Fact]
    public void Brackets_written_by_the_demo_seed_before_WARD_03_still_parse()
    {
        const string seed = "Nghị định 168/2024/NĐ-CP: bán hàng rong tại tuyến phố cấm (khung 200.000 - 250.000đ)";
        Assert.Equal((200_000L, 250_000L), LegalBasisText.TryParseBracket(seed));
        Assert.Null(LegalBasisText.TryParseBracket("Nghị định 168/2024/NĐ-CP"));
        Assert.Null(LegalBasisText.TryParseBracket(null));
    }

    [Theory]
    [InlineData(2_000_000, 3_000_000, 2_500_000)]
    [InlineData(200_000, 250_000, 225_000)]
    [InlineData(100_001, 100_002, 100_001)]
    public void Default_fine_is_the_bracket_midpoint_rounded_down(long min, long max, long expected) =>
        Assert.Equal(expected, LegalBasisText.Midpoint(min, max));

    [Fact]
    public void Penalty_brackets_outside_the_statutory_range_are_rejected()
    {
        var validator = new SetWardPenaltyRateCommandValidator();
        Assert.False(validator.Validate(Penalty(10_000, 20_000)).IsValid);
        Assert.False(validator.Validate(Penalty(3_000_000, 2_000_000)).IsValid);
        Assert.True(validator.Validate(Penalty(2_000_000, 3_000_000)).IsValid);
    }

    [Fact]
    public void Overnight_hours_are_valid_but_identical_or_half_set_hours_are_not()
    {
        var validator = new CreateWardZoneCommandValidator();
        Assert.True(validator.Validate(Zone(new TimeOnly(18, 0), new TimeOnly(2, 0))).IsValid);
        Assert.True(ZoneHours.IsOvernight(new TimeOnly(18, 0), new TimeOnly(2, 0)));
        Assert.False(validator.Validate(Zone(new TimeOnly(8, 0), new TimeOnly(8, 0))).IsValid);
        Assert.False(validator.Validate(Zone(new TimeOnly(8, 0), null)).IsValid);
    }

    [Fact]
    public void A_new_zone_may_go_without_a_permitting_document_but_not_with_half_of_one()
    {
        var validator = new CreateWardZoneCommandValidator();
        var missingIssuer = Zone(null, null) with
        {
            Request = Zone(null, null).Request with { RegulationIssuer = null },
        };
        Assert.False(validator.Validate(missingIssuer).IsValid);

        var noDocument = Zone(null, null) with
        {
            Request = Zone(null, null).Request with { RegulationNumber = null, RegulationIssuedOn = null, RegulationIssuer = null },
        };
        Assert.True(validator.Validate(noDocument).IsValid);
    }

    [Fact]
    public void Updating_a_zone_requires_a_reason_and_a_version_token()
    {
        var request = Zone(null, null).Request;
        var validator = new UpdateWardZoneCommandValidator();
        Assert.False(validator.Validate(new UpdateWardZoneCommand(1, request)).IsValid);
        Assert.True(validator.Validate(new UpdateWardZoneCommand(1, request with { ChangeReason = "Điều chỉnh giá", VersionToken = "abc" })).IsValid);
    }

    private static SetWardPenaltyRateCommand Penalty(long min, long max) =>
        new(new SetPenaltyRateRequest("UNAUTHORIZED_BUSINESS_USE", "Nghị định 168/2024/NĐ-CP", "12", "5", null,
            "kinh doanh trái phép", min, max, new DateOnly(2026, 10, 1), null));

    private static CreateWardZoneCommand Zone(TimeOnly? from, TimeOnly? to) =>
        new(new UpsertZoneRequest("Đường Bạch Đằng", "HC1-BD", 40_000, from, to, "QĐ 15/QĐ-UBND", new DateOnly(2026, 9, 1),
            "UBND phường Hải Châu", null, null, null, [], null, null));

    [Fact]
    public void A_monthly_priced_zone_needs_a_positive_monthly_price_not_a_daily_one()
    {
        var validator = new CreateWardZoneCommandValidator();
        var monthly = Zone(null, null) with
        {
            Request = Zone(null, null).Request with { PriceDisplayUnit = PriceDisplayUnits.Month, PricePerDay = 0, PricePerMonth = 900_000 },
        };
        Assert.True(validator.Validate(monthly).IsValid);

        var missingMonthlyPrice = Zone(null, null) with
        {
            Request = Zone(null, null).Request with { PriceDisplayUnit = PriceDisplayUnits.Month, PricePerDay = 0, PricePerMonth = null },
        };
        Assert.False(validator.Validate(missingMonthlyPrice).IsValid);
    }

    [Fact]
    public void An_event_zone_cannot_be_priced_monthly_and_needs_coherent_event_dates()
    {
        var validator = new CreateWardZoneCommandValidator();
        var eventZone = Zone(null, null) with
        {
            Request = Zone(null, null).Request with
            {
                RentalMode = RentalModes.Event,
                EventStartDate = new DateOnly(2026, 12, 1),
                EventEndDate = new DateOnly(2026, 12, 10),
            },
        };
        Assert.True(validator.Validate(eventZone).IsValid);

        var eventZoneMonthlyPriced = eventZone with
        {
            Request = eventZone.Request with { PriceDisplayUnit = PriceDisplayUnits.Month, PricePerMonth = 900_000 },
        };
        Assert.False(validator.Validate(eventZoneMonthlyPriced).IsValid);

        var eventZoneNoDates = eventZone with
        {
            Request = eventZone.Request with { EventStartDate = null, EventEndDate = null },
        };
        Assert.False(validator.Validate(eventZoneNoDates).IsValid);

        var eventZoneBackwardsDates = eventZone with
        {
            Request = eventZone.Request with { EventStartDate = new DateOnly(2026, 12, 10), EventEndDate = new DateOnly(2026, 12, 1) },
        };
        Assert.False(validator.Validate(eventZoneBackwardsDates).IsValid);
    }

    // 2026-12-05 10:00 in Đà Nẵng.
    private static readonly TimeProvider Today = new FixedClock(new DateTimeOffset(2026, 12, 5, 3, 0, 0, TimeSpan.Zero));

    private static CreateWardZoneCommand With(Func<UpsertZoneRequest, UpsertZoneRequest> change) =>
        new(change(Zone(null, null).Request));

    [Theory]
    [InlineData(1_000, true)]
    [InlineData(200_000, true)]
    [InlineData(999, false)]
    [InlineData(30, false)]
    [InlineData(201_000, false)]
    [InlineData(30_500, false)]
    public void A_daily_price_is_a_round_thousand_from_1_000_to_200_000(long price, bool valid) =>
        Assert.Equal(valid, new CreateWardZoneCommandValidator(Today).Validate(With(r => r with { PricePerDay = price })).IsValid);

    [Theory]
    [InlineData(30_000, true)]
    [InlineData(6_000_000, true)]
    [InlineData(29_000, false)]
    [InlineData(6_001_000, false)]
    [InlineData(900_500, false)]
    public void A_monthly_price_is_a_round_thousand_from_30_000_to_6_000_000(long price, bool valid) =>
        Assert.Equal(valid, new CreateWardZoneCommandValidator(Today).Validate(With(r => r with
        {
            PriceDisplayUnit = PriceDisplayUnits.Month,
            PricePerDay = 0,
            PricePerMonth = price,
        })).IsValid);

    [Theory]
    [InlineData("PER_DAY", 200_000, true)]
    [InlineData("ONE_TIME", 200_001, false)]
    [InlineData("DEPOSIT", 6_000_000, true)]
    [InlineData("DEPOSIT", 6_000_001, false)]
    public void A_fee_line_stays_under_its_cap(string basis, long amount, bool valid) =>
        Assert.Equal(valid, new CreateWardZoneCommandValidator(Today).Validate(With(r => r with
        {
            FeeComponents = [new ZoneFeeComponentInput("Phụ phí", basis, amount)],
        })).IsValid);

    [Theory]
    [InlineData(50, true)]
    [InlineData(50.5, false)]
    public void The_quarterly_discount_is_at_most_half(double percent, bool valid) =>
        Assert.Equal(valid, new CreateWardZoneCommandValidator(Today).Validate(With(r => r with
        {
            QuarterDiscountPercent = (decimal)percent,
        })).IsValid);

    [Theory]
    [InlineData(5, true)]
    [InlineData(22.5, true)]
    [InlineData(40, true)]
    [InlineData(4.9, false)]
    [InlineData(40.5, false)]
    [InlineData(15.25, false)] // one decimal at most, as DECIMAL(4,1) keeps it
    public void A_zone_area_reaches_5_to_40_metres_either_side(double halfWidth, bool valid)
    {
        var validator = new CreateWardZoneCommandValidator(Today);
        Assert.Equal(valid, validator.Validate(With(r => r with { AreaHalfWidthMeters = (decimal)halfWidth })).IsValid);
        Assert.True(validator.Validate(With(r => r with { AreaHalfWidthMeters = null })).IsValid);
    }

    [Fact]
    public void Dates_make_sense_for_today()
    {
        var validator = new CreateWardZoneCommandValidator(Today);
        Assert.True(validator.Validate(With(r => r with { RegulationIssuedOn = new DateOnly(2026, 12, 5) })).IsValid);
        Assert.False(validator.Validate(With(r => r with { RegulationIssuedOn = new DateOnly(2026, 12, 6) })).IsValid);
        Assert.True(validator.Validate(With(r => r with { ApplicationDeadline = new DateOnly(2026, 12, 5) })).IsValid);
        Assert.False(validator.Validate(With(r => r with { ApplicationDeadline = new DateOnly(2026, 12, 4) })).IsValid);

        // An existing zone keeps a deadline that has since passed.
        var update = new UpdateWardZoneCommand(1, Zone(null, null).Request with
        {
            ApplicationDeadline = new DateOnly(2026, 11, 1),
            ChangeReason = "Điều chỉnh giá",
            VersionToken = "abc",
        });
        Assert.True(new UpdateWardZoneCommandValidator(Today).Validate(update).IsValid);
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(91, false)]
    public void An_event_runs_at_most_90_days(int days, bool valid) =>
        Assert.Equal(valid, new CreateWardZoneCommandValidator(Today).Validate(With(r => r with
        {
            RentalMode = RentalModes.Event,
            EventStartDate = new DateOnly(2026, 12, 10),
            EventEndDate = new DateOnly(2026, 12, 10).AddDays(days - 1),
        })).IsValid);

    [Theory]
    [InlineData(8, 0, 9, 0, true)]
    [InlineData(8, 0, 8, 30, false)]
    [InlineData(23, 30, 0, 30, true)]
    [InlineData(23, 30, 0, 15, false)]
    public void The_selling_window_is_open_at_least_an_hour(int fromH, int fromM, int toH, int toM, bool valid) =>
        Assert.Equal(valid, new CreateWardZoneCommandValidator(Today).Validate(
            Zone(new TimeOnly(fromH, fromM), new TimeOnly(toH, toM))).IsValid);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
