using FluentAssertions;
using StreetBiz.Application.Features.VendorLevels;

namespace StreetBiz.Application.Tests;

/// <summary>Bước 8: the ladder judged level by level, the 403's to-do list and the demotion reasons.</summary>
public sealed class VendorLevelRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 3, 0, 0, DateTimeKind.Utc);
    private static readonly VendorLevelOptions Options = new();

    /// <summary>Everything a level 5 vendor has; each test takes something away.</summary>
    private static readonly VendorLevelFacts Top = new(
        AccountActive: true, IdentityVerified: true, IdExpiry: new DateOnly(2040, 1, 1), RegistrationStatus: "APPROVED",
        FoodSafetyOk: true, OverduePenalties: 0, ViolationsInWindow: 0, ViolationsInReputationWindow: 0,
        SiteInspectionPassed: true, NoticeEndsAt: Now.AddDays(-80), NoticeObjections: 0, ApprovedAt: Now.AddDays(-120));

    private static int Level(VendorLevelFacts facts) =>
        VendorLevelRules.Evaluate(1, facts, VendorLevelRules.Defaults, Options, Now).CurrentLevel;

    [Fact]
    public void Level_5_needs_every_check() => Level(Top).Should().Be(5);

    [Fact]
    public void Level_4_until_the_vendor_has_traded_long_enough_or_with_a_recent_violation()
    {
        Level(Top with { ApprovedAt = Now.AddDays(-30) }).Should().Be(4);
        Level(Top with { ViolationsInReputationWindow = 1 }).Should().Be(4);
    }

    [Fact]
    public void Level_3_until_the_inspection_passes_and_the_notice_ends_without_objection()
    {
        Level(Top with { SiteInspectionPassed = false }).Should().Be(3);
        Level(Top with { NoticeEndsAt = Now.AddDays(2) }).Should().Be(3, "the notice is still running");
        Level(Top with { NoticeObjections = 1 }).Should().Be(3);
        Level(Top with { NoticeEndsAt = null, NoticeObjections = null }).Should().Be(3);
    }

    [Fact]
    public void Level_2_with_an_overdue_penalty_or_violations_at_the_threshold()
    {
        Level(Top with { OverduePenalties = 1 }).Should().Be(2);
        Level(Top with { ViolationsInWindow = Options.ViolationDemotionThreshold }).Should().Be(2);
        Level(Top with { ViolationsInWindow = Options.ViolationDemotionThreshold - 1, ViolationsInReputationWindow = 2 }).Should().Be(4);
    }

    [Fact]
    public void Level_1_without_an_approved_file_or_without_food_safety()
    {
        Level(Top with { RegistrationStatus = "UNDER_REVIEW" }).Should().Be(1);
        Level(Top with { RegistrationStatus = "SUSPENDED" }).Should().Be(1);
        Level(Top with { FoodSafetyOk = false }).Should().Be(1);
    }

    [Fact]
    public void Level_0_without_a_verified_or_valid_CCCD()
    {
        Level(Top with { IdentityVerified = false }).Should().Be(0);
        Level(Top with { IdExpiry = new DateOnly(2026, 12, 9) }).Should().Be(0);
        Level(Top with { IdExpiry = null }).Should().Be(5, "a CCCD without an expiry date (over 60) never lapses");
    }

    [Fact]
    public void Levels_are_a_chain_a_higher_level_never_counts_over_a_missing_lower_one()
    {
        // Inspected and posted, but the CCCD was never confirmed: still level 0.
        Level(Top with { IdentityVerified = false }).Should().Be(0);
    }

    [Fact]
    public void The_403_lists_every_unmet_check_up_to_the_required_level()
    {
        var evaluation = VendorLevelRules.Evaluate(1, Top with { IdentityVerified = false, RegistrationStatus = "SUBMITTED" },
            VendorLevelRules.Defaults, Options, Now);
        VendorLevelRules.MissingFor(evaluation, 2).Select(c => c.Code)
            .Should().Equal(LevelChecks.IdentityVerified, LevelChecks.RegistrationApproved);
        evaluation.NextMissing.Select(c => c.Code).Should().Equal(LevelChecks.IdentityVerified);
        evaluation.Levels.Should().HaveCount(6);
        evaluation.Levels[0].Reached.Should().BeTrue();
        evaluation.Levels[1].Reached.Should().BeFalse();
    }

    [Fact]
    public void A_definition_with_an_unknown_or_malformed_check_keeps_its_level_shut()
    {
        var defs = VendorLevelRules.Defaults
            .Select(d => d.Level == 2 ? d with { RequiredChecks = VendorLevelDefinition.ParseChecks("not json") } : d)
            .ToList();
        VendorLevelRules.Evaluate(1, Top, defs, Options, Now).CurrentLevel.Should().Be(1);
    }

    [Theory]
    [InlineData(LevelChecks.IdNotExpired, "ID_EXPIRED")]
    [InlineData(LevelChecks.FoodSafetyOk, "FOOD_SAFETY_LAPSED")]
    [InlineData(LevelChecks.RegistrationApproved, "REGISTRATION_NOT_ACTIVE")]
    [InlineData(LevelChecks.ViolationsBelowThreshold, "VIOLATIONS_OVER_THRESHOLD")]
    public void A_demotion_is_named_after_the_first_failed_check(string check, string reason) =>
        LevelChecks.DemotionReason(check).Should().Be(reason);

    [Fact]
    public void Feature_thresholds_come_from_configuration()
    {
        Options.LevelFor(VendorFeatures.MenuPublish).Should().Be(2);
        Options.LevelFor(VendorFeatures.OpenSales).Should().Be(2);
        Options.LevelFor(VendorFeatures.RentalApplication).Should().Be(3);
        Options.LevelFor(VendorFeatures.PrimeSlot).Should().Be(4);
        Options.LevelFor("Unknown").Should().Be(VendorLevelRules.MaxLevel);
        new VendorLevelOptions { FeatureLevels = new() { [VendorFeatures.PrimeSlot] = 5 } }.LevelFor(VendorFeatures.PrimeSlot).Should().Be(5);
    }
}
