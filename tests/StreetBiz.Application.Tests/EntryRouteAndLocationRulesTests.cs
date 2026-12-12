using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.BusinessLocations;
using StreetBiz.Application.Features.VendorRegistration;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Tests;

/// <summary>
/// Bước 2: the filing rules per entry route (HKD-16..19), the papers each route asks for, and the
/// business-location use cases (a further point of sale, decided by the ward it lies in).
/// </summary>
public sealed class EntryRouteAndLocationRulesTests
{
    private static readonly DateOnly FilingDay = new(2026, 12, 9);
    private static readonly DateTime Ticked = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly WardRegistrationPolicy Enforced = WardRegistrationPolicy.Default with { EnforceForm68 = true };

    private static readonly Dictionary<string, BusinessLineCatalogEntry> Catalog = new()
    {
        ["5610"] = new("5610", "Nhà hàng và các dịch vụ ăn uống phục vụ lưu động", false, true),
        ["4724"] = new("4724", "Bán lẻ sản phẩm thuốc lá, thuốc lào trong các cửa hàng chuyên doanh", true, false),
    };

    /// <summary>The person checks every route shares, all satisfied.</summary>
    private static BizRegistration Person(string vendorType, string route) => new(
        1, 1, vendorType, "HỘ KINH DOANH BÚN BÒ CÔ BA",
        vendorType == VendorTypes.FixedStorefront ? "12 Trần Phú, Phường Hải Châu, Đà Nẵng" : null,
        null, null, 10, RegistrationStatuses.Draft, false, null, null, Ticked, null,
        OwnerDateOfBirth: new DateOnly(1970, 1, 1), OwnerGender: OwnerGenders.Female, OwnerNationality: "Việt Nam",
        IdType: OwnerIdTypes.CitizenId, PermanentAddress: "9 Lê Lợi, Phường Hải Châu, Đà Nẵng",
        Form: RegistrationFormData.Empty with
        {
            EntryRoute = route,
            CurrentAddress = "9 Lê Lợi, Phường Hải Châu, Đà Nẵng",
            IdExpiryDate = new DateOnly(2040, 1, 1),
            OcrConfirmedAt = Ticked,
            IdNumber = "048190000001",
        });

    private static BizRegistration Existing(string? code = "40A8012345", DateOnly? issuedOn = null, string? issuer = "UBND Phường Hải Châu")
    {
        var r = Person(VendorTypes.FixedStorefront, EntryRoutes.ExistingCertificate);
        return r with
        {
            Form = r.FormOrDefault with
            {
                HouseholdBusinessCode = code,
                ExistingCertificateIssuedOn = issuedOn ?? new DateOnly(2024, 5, 2),
                ExistingCertificateIssuer = issuer,
            },
        };
    }

    private static BizRegistration Exempt(string vendorType = VendorTypes.Itinerant, string lineCode = "5610",
        bool declared = true, bool foodSafety = true)
    {
        var r = Person(vendorType, EntryRoutes.ExemptItinerant) with
        {
            BusinessLine = "Bán bún gánh", BusinessLineCode = lineCode,
            FoodSafetyCommitmentAt = foodSafety ? Ticked : null,
        };
        return r with
        {
            Form = r.FormOrDefault with
            {
                LowIncomeDeclaredAt = declared ? Ticked : null,
                BusinessLines = [new RegistrationBusinessLine(lineCode, "Bán bún gánh", true)],
            },
        };
    }

    private static IReadOnlyList<RegistrationIssue> Check(BizRegistration registration, WardRegistrationPolicy? policy = null) =>
        RegistrationFilingRules.Check(new RegistrationFilingFacts(
            registration, policy ?? Enforced, true, Catalog, false, true, FilingDay));

    // ---------------------------------------------------------------- A. existing certificate

    [Fact]
    public void Route_A_only_asks_for_the_certificate_it_already_holds() =>
        Check(Existing()).Should().BeEmpty("no name, lines, scale or commitments are asked of an existing household");

    [Theory]
    [InlineData(null, "UBND Phường Hải Châu")]
    [InlineData("40A8012345", null)]
    [InlineData("  ", "UBND Phường Hải Châu")]
    public void HKD16_the_code_date_and_issuer_are_all_needed_and_it_blocks_even_unenforced(string? code, string? issuer)
    {
        var issue = Check(Existing(code: code, issuer: issuer), WardRegistrationPolicy.Default).Should().ContainSingle().Subject;
        issue.Code.Should().Be(RegistrationMessages.HKD16);
        issue.Message.Should().Be(RegistrationMessages.CertificateDetailsMissing);
        issue.Blocking.Should().BeTrue();
    }

    [Fact]
    public void HKD16_a_malformed_code_and_a_future_issue_date_are_refused_together()
    {
        var issues = Check(Existing(code: "40A 801/2345", issuedOn: FilingDay.AddDays(1)));

        issues.Select(i => i.Message).Should().BeEquivalentTo(
            [RegistrationMessages.HouseholdCodeInvalid, RegistrationMessages.CertificateIssuedInFuture]);
        issues.Should().OnlyContain(i => i.Code == RegistrationMessages.HKD16 && i.Blocking);
    }

    // ---------------------------------------------------------------- C. exempt itinerant seller

    [Fact]
    public void Route_C_needs_only_the_person_a_line_the_declaration_and_the_food_safety_commitment() =>
        Check(Exempt()).Should().BeEmpty();

    [Fact]
    public void HKD17_route_C_is_only_for_an_itinerant_seller() =>
        Check(Exempt(vendorType: VendorTypes.FixedStorefront)).Should().ContainSingle()
            .Which.Should().Match<RegistrationIssue>(i =>
                i.Code == RegistrationMessages.HKD17 && i.Message == RegistrationMessages.ExemptOnlyItinerant && i.Blocking);

    [Fact]
    public void HKD17_an_unknown_route_is_refused_before_anything_else()
    {
        var r = Exempt();
        Check(r with { Form = r.FormOrDefault with { EntryRoute = "SOMETHING_ELSE" } }).Should().ContainSingle()
            .Which.Message.Should().Be(RegistrationMessages.EntryRouteInvalid);
    }

    [Fact]
    public void HKD18_a_conditional_line_blocks_route_C_and_names_the_line()
    {
        var issue = Check(Exempt(lineCode: "4724"), WardRegistrationPolicy.Default).Should().ContainSingle().Subject;

        issue.Code.Should().Be(RegistrationMessages.HKD18);
        issue.Blocking.Should().BeTrue("on route B the same line only warns (HKD-07); here it rules the exemption out");
        issue.Message.Should().Contain("4724");
    }

    [Fact]
    public void HKD19_the_self_declaration_and_the_food_safety_commitment_are_both_required()
    {
        var issues = Check(Exempt(declared: false, foodSafety: false));

        issues.Select(i => i.Message).Should().BeEquivalentTo(
            [RegistrationMessages.ExemptDeclarationMissing, RegistrationMessages.FoodSafetyCommitmentMissing]);
        issues.Should().OnlyContain(i => i.Code == RegistrationMessages.HKD19);
    }

    [Fact]
    public void HKD06_route_C_still_needs_a_line_of_goods_from_the_catalogue()
    {
        var none = Exempt();
        Check(none with { Form = none.FormOrDefault with { BusinessLines = [] } }).Should().ContainSingle()
            .Which.Message.Should().Be(RegistrationMessages.ExemptLineRequired);
        Check(Exempt(lineCode: "9999")).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD06);
    }

    [Fact]
    public void The_person_checks_apply_on_every_route()
    {
        var minor = Exempt() with { OwnerDateOfBirth = FilingDay.AddYears(-17) };
        Check(minor).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD02);
        var expired = Existing();
        Check(expired with { Form = expired.FormOrDefault with { IdExpiryDate = FilingDay } })
            .Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD15);
    }

    // ---------------------------------------------------------------- papers per route

    [Fact]
    public void Each_route_asks_for_its_own_papers()
    {
        EvidenceTypes.RequiredFor(0, EntryRoutes.ExistingCertificate).Should().Equal(
            EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack, EvidenceTypes.BusinessCertificate);
        EvidenceTypes.RequiredFor(3, EntryRoutes.ExemptItinerant).Should().Equal(
            EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack);
        // Bước 7 (HKD-10): the authorisation OR the meeting minutes, checked by LacksHouseholdAuthorization.
        EvidenceTypes.RequiredFor(2, EntryRoutes.NewRegistration).Should().Contain(EvidenceTypes.HouseholdMemberId)
            .And.NotContain(EvidenceTypes.HouseholdMeetingMinutes);
        EvidenceTypes.RequiredFor(0).Should().Equal(EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack);
    }

    [Fact]
    public void A_missing_certificate_photo_is_named_in_Vietnamese() =>
        EvidenceTypes.Missing(0, [EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack], EntryRoutes.ExistingCertificate)
            .Should().ContainSingle().Which.Should().Contain("Giấy chứng nhận đăng ký hộ kinh doanh");

    // ---------------------------------------------------------------- business locations

    private const long RegistrationId = 1;
    private readonly Mock<IVendorContext> vendorContext = new();
    private readonly Mock<IBusinessLocationRepository> locations = new();
    private readonly Mock<IAdministrativeUnitRepository> units = new();
    private readonly Mock<IWardActorContext> actor = new();

    private static BusinessLocationRow Row(long id, string address, int ward = 10, string status = LocationStatuses.Pending, bool head = false) =>
        new(id, RegistrationId, "HỘ KINH DOANH BÚN BÒ CÔ BA", 1, address, ward, null, null, status, head, null, null, Ticked);

    private void Own(BizRegistration registration) =>
        vendorContext.Setup(v => v.RequireOwnedRegistrationAsync(RegistrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(registration);

    private AddBusinessLocationCommandHandler AddHandler() => new(vendorContext.Object, locations.Object, units.Object);

    private static AddBusinessLocationCommand Add(string address = "77 Hàm Nghi, Phường Thạc Gián, Đà Nẵng", int ward = 20) =>
        new(RegistrationId, address, ward, 16.0617m, 108.2108m);

    private static BizRegistration ApprovedHousehold() =>
        Existing() with { RegistrationStatus = RegistrationStatuses.Approved };

    [Fact]
    public async Task A_further_point_of_sale_waits_for_the_ward_it_lies_in()
    {
        Own(ApprovedHousehold());
        units.Setup(u => u.IsWardAsync(20, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        locations.Setup(l => l.ListByRegistrationAsync(RegistrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Row(1, "12 Trần Phú, Phường Hải Châu, Đà Nẵng", status: LocationStatuses.Active, head: true)]);
        locations.Setup(l => l.AddAsync(RegistrationId, It.IsAny<NewBusinessLocation>(), It.IsAny<CancellationToken>())).ReturnsAsync(2);
        locations.Setup(l => l.GetAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Row(2, "77 Hàm Nghi, Phường Thạc Gián, Đà Nẵng", ward: 20));

        var result = await AddHandler().Handle(Add("  77 Hàm Nghi, Phường Thạc Gián, Đà Nẵng "), CancellationToken.None);

        result.Status.Should().Be(LocationStatuses.Pending);
        result.WardUnitId.Should().Be(20);
        locations.Verify(l => l.AddAsync(RegistrationId,
            new NewBusinessLocation("77 Hàm Nghi, Phường Thạc Gián, Đà Nẵng", 20, 16.0617m, 108.2108m),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_sellers_file_has_no_business_locations()
    {
        Own(Exempt() with { RegistrationStatus = RegistrationStatuses.Approved });

        var act = () => AddHandler().Handle(Add(), CancellationToken.None);

        (await act.Should().ThrowAsync<DomainRuleException>()).WithMessage(RegistrationMessages.LocationNotForSeller);
        locations.Verify(l => l.AddAsync(It.IsAny<long>(), It.IsAny<NewBusinessLocation>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Only_an_approved_household_adds_locations()
    {
        Own(Existing() with { RegistrationStatus = RegistrationStatuses.Submitted });

        var act = () => AddHandler().Handle(Add(), CancellationToken.None);

        (await act.Should().ThrowAsync<DomainRuleException>()).WithMessage(RegistrationMessages.LocationNeedsApprovedHousehold);
    }

    [Fact]
    public async Task HKD05_an_unknown_ward_and_an_old_district_level_are_reported_together()
    {
        Own(ApprovedHousehold());
        units.Setup(u => u.IsWardAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var act = () => AddHandler().Handle(Add("77 Hàm Nghi, Quận Thanh Khê, Đà Nẵng", ward: 99), CancellationToken.None);

        var errors = (await act.Should().ThrowAsync<ValidationAppException>()).Which.Errors;
        errors.Keys.Should().BeEquivalentTo(["WardUnitId", "Address"]);
    }

    [Fact]
    public async Task The_same_address_twice_is_a_conflict_ignoring_accents_and_case()
    {
        Own(ApprovedHousehold());
        units.Setup(u => u.IsWardAsync(20, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        locations.Setup(l => l.ListByRegistrationAsync(RegistrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Row(2, "77 Hàm Nghi, Phường Thạc Gián, Đà Nẵng", ward: 20)]);

        var act = () => AddHandler().Handle(Add("77 ham nghi, phuong thac gian, da nang"), CancellationToken.None);

        (await act.Should().ThrowAsync<ConflictException>()).WithMessage(RegistrationMessages.LocationAlreadyListed);
    }

    [Fact]
    public async Task A_rejected_or_closed_address_may_be_proposed_again()
    {
        Own(ApprovedHousehold());
        units.Setup(u => u.IsWardAsync(20, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        locations.Setup(l => l.ListByRegistrationAsync(RegistrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Row(2, "77 Hàm Nghi, Phường Thạc Gián, Đà Nẵng", ward: 20, status: LocationStatuses.Rejected)]);
        locations.Setup(l => l.AddAsync(RegistrationId, It.IsAny<NewBusinessLocation>(), It.IsAny<CancellationToken>())).ReturnsAsync(3);
        locations.Setup(l => l.GetAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(Row(3, "77 Hàm Nghi, Phường Thạc Gián, Đà Nẵng", ward: 20));

        var result = await AddHandler().Handle(Add(), CancellationToken.None);

        result.LocationId.Should().Be(3);
    }

    [Fact]
    public void A_location_without_an_address_or_with_bad_coordinates_is_refused_on_input()
    {
        var result = new AddBusinessLocationCommandValidator().Validate(new AddBusinessLocationCommand(RegistrationId, "", 0, 91m, 200m));

        result.Errors.Select(e => e.PropertyName).Should().BeEquivalentTo(["Address", "WardUnitId", "Latitude", "Longitude"]);
    }

    [Fact]
    public async Task Another_wards_officer_cannot_see_or_decide_the_location()
    {
        actor.Setup(a => a.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new WardActor(7, 10, "Cán bộ"));
        locations.Setup(l => l.GetAsync(2, It.IsAny<CancellationToken>())).ReturnsAsync(Row(2, "77 Hàm Nghi", ward: 20));

        var act = () => new DecideWardLocationCommandHandler(actor.Object, locations.Object)
            .Handle(new DecideWardLocationCommand(2, true, "Đủ điều kiện."), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
        locations.Verify(l => l.DecideAsync(It.IsAny<long>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_wards_officer_decides_once()
    {
        actor.Setup(a => a.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new WardActor(7, 20, "Cán bộ"));
        locations.Setup(l => l.GetAsync(2, It.IsAny<CancellationToken>())).ReturnsAsync(Row(2, "77 Hàm Nghi", ward: 20));
        locations.SetupSequence(l => l.DecideAsync(2, true, "Đủ điều kiện.", 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true).ReturnsAsync(false);
        var handler = new DecideWardLocationCommandHandler(actor.Object, locations.Object);

        await handler.Handle(new DecideWardLocationCommand(2, true, " Đủ điều kiện. "), CancellationToken.None);
        var again = () => handler.Handle(new DecideWardLocationCommand(2, true, "Đủ điều kiện."), CancellationToken.None);

        (await again.Should().ThrowAsync<ConflictException>()).WithMessage(RegistrationMessages.LocationNotPending);
    }

    [Theory]
    [InlineData(null, LocationStatuses.Pending)]
    [InlineData("ALL", null)]
    [InlineData(LocationStatuses.Active, LocationStatuses.Active)]
    public async Task The_ward_list_shows_pending_by_default(string? asked, string? expected)
    {
        actor.Setup(a => a.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new WardActor(7, 20, "Cán bộ"));
        locations.Setup(l => l.ListForWardAsync(20, expected, It.IsAny<CancellationToken>())).ReturnsAsync([]);

        await new ListWardLocationsQueryHandler(actor.Object, locations.Object).Handle(new ListWardLocationsQuery(asked), CancellationToken.None);

        locations.Verify(l => l.ListForWardAsync(20, expected, It.IsAny<CancellationToken>()), Times.Once);
    }
}
