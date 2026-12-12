using FluentAssertions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.RegistrationIntegrity;
using StreetBiz.Application.Features.VendorRegistration;

namespace StreetBiz.Application.Tests;

/// <summary>Bước 7: household authorisation (HKD-10), food safety mode and its notices (ATTP-01/02), integrity.</summary>
public sealed class RegistrationPartiesRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    // ---------------------------------------------------------------- food_safety_mode

    [Fact]
    public void Street_food_signs_the_commitment()
    {
        FoodSafetyModes.Resolve(true, VendorTypes.Itinerant, null).Should().Be(FoodSafetyModes.Commitment);
        FoodSafetyModes.Resolve(true, VendorTypes.FixedStorefront, 2).Should().Be(FoodSafetyModes.Commitment);
    }

    [Fact]
    public void A_bigger_food_storefront_needs_the_certificate()
    {
        FoodSafetyModes.Resolve(true, VendorTypes.FixedStorefront, 8).Should().Be(FoodSafetyModes.Certificate);
        // The ward's threshold decides what "small" is.
        FoodSafetyModes.Resolve(true, VendorTypes.FixedStorefront, 3, streetFoodMaxLabor: 2).Should().Be(FoodSafetyModes.Certificate);
    }

    [Fact]
    public void A_business_that_is_not_food_has_nothing_to_show()
    {
        FoodSafetyModes.Resolve(false, VendorTypes.Itinerant, null).Should().Be(FoodSafetyModes.NotApplicable);
        FoodSafetyModes.Resolve(false, VendorTypes.FixedStorefront, 20).Should().Be(FoodSafetyModes.NotApplicable);
    }

    // ---------------------------------------------------------------- ATTP notices

    private static RegistrationFilingParty Party(string mode, DateTime? commitment = null, string? number = null, DateOnly? expires = null) =>
        new(null, null, null, mode, commitment, number, expires);

    [Fact]
    public void Street_food_without_the_commitment_is_ATTP01_and_never_blocks()
    {
        var notice = FoodSafetyNotices.Of(Party(FoodSafetyModes.Commitment), Today).Should().ContainSingle().Subject;
        notice.Code.Should().Be(RegistrationMessages.ATTP01);
        notice.Blocking.Should().BeFalse("food safety is a condition for selling, not for the certificate");
        FoodSafetyNotices.Of(Party(FoodSafetyModes.Commitment, commitment: DateTime.UtcNow), Today).Should().BeEmpty();
    }

    [Fact]
    public void A_missing_or_expired_certificate_is_ATTP02()
    {
        FoodSafetyNotices.Of(Party(FoodSafetyModes.Certificate), Today).Single().Code.Should().Be(RegistrationMessages.ATTP02);
        var expired = FoodSafetyNotices.Of(Party(FoodSafetyModes.Certificate, number: "12/ATTP", expires: Today.AddDays(-1)), Today).Single();
        expired.Code.Should().Be(RegistrationMessages.ATTP02);
        expired.Message.Should().Contain("hết hạn");
        FoodSafetyNotices.Satisfied(Party(FoodSafetyModes.Certificate, number: "12/ATTP", expires: Today.AddYears(1)), Today).Should().BeTrue();
        FoodSafetyNotices.Satisfied(Party(FoodSafetyModes.NotApplicable), Today).Should().BeTrue();
    }

    // ---------------------------------------------------------------- HKD-10

    [Fact]
    public void Household_members_need_the_authorisation_or_the_meeting_minutes()
    {
        string[] ids = [EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack, EvidenceTypes.HouseholdMemberId];

        EvidenceTypes.LacksHouseholdAuthorization(1, ids).Should().BeTrue();
        EvidenceTypes.LacksHouseholdAuthorization(1, [.. ids, EvidenceTypes.HouseholdAuthorization]).Should().BeFalse();
        EvidenceTypes.LacksHouseholdAuthorization(1, [.. ids, EvidenceTypes.HouseholdMeetingMinutes]).Should().BeFalse();
        EvidenceTypes.LacksHouseholdAuthorization(0, ids).Should().BeFalse("an individual has no members to authorise anyone");
        EvidenceTypes.LacksHouseholdAuthorization(2, ids, EntryRoutes.ExistingCertificate).Should().BeFalse();
    }

    // ---------------------------------------------------------------- integrity

    [Fact]
    public void The_member_table_is_checked_against_the_papers()
    {
        var facts = new RegistrationIntegrityFacts(1, "048190000001", null, [], [], 1, 0, [],
            new HouseholdIntegrityFacts(Members: 2, MemberIdFiles: 1, MembersWithoutIdNumber: 0, DuplicateIdNumbers: 1, AuthorizationOrMinutesOnFile: false));

        var result = RegistrationIntegrityRules.Evaluate(facts, officerWardId: 1);

        result.Flags.Select(f => f.Code).Should().BeEquivalentTo([
            IntegrityFlagCodes.HouseholdDuplicateId,
            IntegrityFlagCodes.HouseholdMemberIdsMismatch,
            IntegrityFlagCodes.HouseholdAuthorizationMissing,
        ]);
        result.Level.Should().Be(IntegritySeverities.High);
    }
}
