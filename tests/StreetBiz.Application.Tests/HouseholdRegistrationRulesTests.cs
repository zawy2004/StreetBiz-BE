using FluentAssertions;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.VendorRegistration;
using StreetBiz.Application.Features.VendorRegistration.SubmitRegistration;

namespace StreetBiz.Application.Tests;

/// <summary>The Mẫu số 1 filing rules (HKD-xx): one test per code, plus the enforce/warn switch.</summary>
public sealed class HouseholdRegistrationRulesTests
{
    private static readonly DateOnly FilingDay = new(2026, 12, 9);
    private static readonly DateTime Ticked = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly WardRegistrationPolicy Enforced = WardRegistrationPolicy.Default with { EnforceForm68 = true };

    private static readonly Dictionary<string, BusinessLineCatalogEntry> Catalog = new()
    {
        ["5610"] = new("5610", "Nhà hàng và các dịch vụ ăn uống phục vụ lưu động", false, true),
        ["4724"] = new("4724", "Bán lẻ sản phẩm thuốc lá, thuốc lào trong các cửa hàng chuyên doanh", true, false),
    };

    /// <summary>A registration that passes every rule, so each test breaks exactly one thing.</summary>
    private static BizRegistration Valid() => new(
        1, 1, VendorTypes.FixedStorefront, "HỘ KINH DOANH BÚN BÒ CÔ BA", "12 Trần Phú, Phường Hải Châu, Đà Nẵng",
        16.07m, 108.22m, 10, RegistrationStatuses.Draft, false, null, null, Ticked, null,
        OwnerDateOfBirth: new DateOnly(1990, 1, 1), OwnerGender: OwnerGenders.Female, OwnerNationality: "Việt Nam",
        IdType: OwnerIdTypes.CitizenId, PermanentAddress: "9 Lê Lợi, Phường Hải Châu, Đà Nẵng",
        BusinessLine: "Bán bún bò", BusinessLineCode: "5610", CapitalAmount: 10_000_000, LaborCount: 2,
        Form: RegistrationFormData.Empty with
        {
            CurrentAddress = "9 Lê Lợi, Phường Hải Châu, Đà Nẵng",
            IdExpiryDate = new DateOnly(2040, 1, 1),
            CommitDataSharingAt = Ticked,
            CommitEligibilityAt = Ticked,
            CommitPremisesAt = Ticked,
            CommitTruthfulAt = Ticked,
            OcrConfirmedAt = Ticked,
            IdNumber = "048190000001",
            BusinessLines = [new RegistrationBusinessLine("5610", "Bán bún bò", true)],
        });

    private static IReadOnlyList<RegistrationIssue> Check(
        BizRegistration registration, WardRegistrationPolicy? policy = null, bool nameTaken = false,
        bool hasOcr = true, bool wardInEffect = true) =>
        RegistrationFilingRules.Check(new RegistrationFilingFacts(
            registration, policy ?? Enforced, wardInEffect, Catalog, nameTaken, hasOcr, FilingDay));

    private static BizRegistration WithForm(Func<RegistrationFormData, RegistrationFormData> change)
    {
        var valid = Valid();
        return valid with { Form = change(valid.FormOrDefault) };
    }

    [Fact]
    public void A_complete_form_has_no_findings() => Check(Valid()).Should().BeEmpty();

    [Fact]
    public void HKD01_OCR_prefilled_fields_must_be_confirmed()
    {
        var issues = Check(WithForm(f => f with { OcrConfirmedAt = null }));
        issues.Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD01);
        Check(WithForm(f => f with { OcrConfirmedAt = null }), hasOcr: false).Should().BeEmpty("nothing was read by OCR");
    }

    [Fact]
    public void HKD02_owner_must_be_eighteen_on_the_filing_day_and_it_always_blocks()
    {
        var issue = Check(Valid() with { OwnerDateOfBirth = FilingDay.AddYears(-18).AddDays(1) },
            policy: WardRegistrationPolicy.Default).Should().ContainSingle().Subject;
        issue.Code.Should().Be(RegistrationMessages.HKD02);
        issue.Blocking.Should().BeTrue();
        Check(Valid() with { OwnerDateOfBirth = FilingDay.AddYears(-18) }).Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("04819000001")]
    [InlineData("0481900000012")]
    [InlineData("04819000000A")]
    public void HKD02_the_identification_number_is_exactly_twelve_digits(string? idNumber) =>
        Check(WithForm(f => f with { IdNumber = idNumber })).Should().ContainSingle()
            .Which.Message.Should().Be(RegistrationMessages.IdNumberInvalid);

    [Fact]
    public void HKD02_a_passport_and_a_gender_not_printed_on_the_card_are_refused()
    {
        Check(Valid() with { IdType = OwnerIdTypes.Passport }).Should().ContainSingle()
            .Which.Message.Should().Be(RegistrationMessages.CitizenIdOnly);
        Check(Valid() with { OwnerGender = OwnerGenders.Other }).Should().ContainSingle()
            .Which.Message.Should().Be(RegistrationMessages.GenderNotOnCard);
    }

    [Theory]
    [InlineData("HỘ KINH DOANH CÔNG TY BÚN BÒ", "CÔNG TY")]
    [InlineData("HỘ KINH DOANH DOANH NGHIỆP CÔ BA", "DOANH NGHIỆP")]
    [InlineData("HỘ KINH DOANH CONG-TY CÔ BA", "CÔNG TY")]
    public void HKD04_a_name_with_a_word_reserved_for_enterprises_is_refused(string name, string word) =>
        Check(Valid() with { DisplayName = name }).Should().ContainSingle()
            .Which.Message.Should().Be(string.Format(RegistrationMessages.NameHasForbiddenWord, word));

    [Fact]
    public void HKD04_the_ward_can_forbid_more_words()
    {
        var policy = Enforced with { ForbiddenNameWords = ["Tập đoàn"] };
        Check(Valid() with { DisplayName = "HỘ KINH DOANH TẬP ĐOÀN BÚN BÒ" }, policy).Should().ContainSingle()
            .Which.Code.Should().Be(RegistrationMessages.HKD04);
    }

    [Fact]
    public void HKD04_a_name_taken_in_the_ward_is_refused() =>
        Check(Valid(), nameTaken: true).Should().ContainSingle().Which.Message.Should().Be(RegistrationMessages.NameTaken);

    [Theory]
    [InlineData("12 Lê Duẩn, Quận Hải Châu, Đà Nẵng")]
    [InlineData("Thôn 1, huyện Hòa Vang, Đà Nẵng")]
    [InlineData("5 Hùng Vương, Thị xã Điện Bàn, Quảng Nam")]
    [InlineData("12 Lê Duẩn, Quan 1, TP HCM")]
    public void HKD05_an_address_naming_a_district_level_unit_is_refused(string address) =>
        Check(Valid() with { DeclaredAddress = address }).Should().ContainSingle()
            .Which.Code.Should().Be(RegistrationMessages.HKD05);

    [Theory]
    [InlineData("12 Trần Phú, Phường Hải Châu, Đà Nẵng")]
    [InlineData("Thôn Phú Sơn, Xã Hòa Vang, Đà Nẵng")]
    [InlineData("Kiệt 45 Quang Trung, Phường Hải Châu, Đà Nẵng")]
    public void HKD05_a_two_level_address_passes(string address) =>
        RegistrationFilingRules.NamesOldAdministrativeLevel(address).Should().BeFalse();

    [Fact]
    public void HKD05_a_ward_not_in_effect_always_blocks()
    {
        var issue = Check(Valid(), policy: WardRegistrationPolicy.Default, wardInEffect: false).Should().ContainSingle().Subject;
        issue.Code.Should().Be(RegistrationMessages.HKD05);
        issue.Blocking.Should().BeTrue();
    }

    [Fact]
    public void HKD06_needs_at_least_one_line_and_exactly_one_coded_main_line()
    {
        Check(WithForm(f => f with { BusinessLines = [] })).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD06);
        Check(WithForm(f => f with { BusinessLines = [new RegistrationBusinessLine(null, "Bán bún", false)] }))
            .Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD06);
        Check(WithForm(f => f with
        {
            BusinessLines = [new RegistrationBusinessLine("5610", "A", true), new RegistrationBusinessLine("5610", "B", true)],
        })).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD06);
    }

    [Fact]
    public void HKD06_a_code_outside_the_catalogue_is_refused() =>
        Check(WithForm(f => f with
        {
            BusinessLines = [new RegistrationBusinessLine("5610", "A", true), new RegistrationBusinessLine("9999", "B", false)],
        })).Should().ContainSingle().Which.Message.Should().Be(string.Format(RegistrationMessages.LineCodeInvalid, "9999"));

    [Fact]
    public void HKD07_a_conditional_line_warns_but_never_blocks()
    {
        var issue = Check(WithForm(f => f with
        {
            BusinessLines = [new RegistrationBusinessLine("5610", "A", true), new RegistrationBusinessLine("4724", "Thuốc lá", false)],
        })).Should().ContainSingle().Subject;
        issue.Code.Should().Be(RegistrationMessages.HKD07);
        issue.Blocking.Should().BeFalse();
    }

    [Fact]
    public void HKD08_negative_scale_is_refused_and_presumptive_tax_needs_the_ward_to_offer_it()
    {
        Check(Valid() with { CapitalAmount = -1 }).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD08);
        Check(Valid() with { LaborCount = -1 }).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD08);

        var presumptive = WithForm(f => f with { VatMethod = VatMethods.Presumptive });
        Check(presumptive).Should().ContainSingle().Which.Message.Should().Be(RegistrationMessages.PresumptiveNotOffered);
        Check(presumptive, Enforced with { AllowPresumptiveVat = true }).Should().BeEmpty();
    }

    [Fact]
    public void HKD09_a_household_lists_two_or_more_members_with_exactly_one_head()
    {
        static BizHouseholdMember Member(bool owner) => new(0, "A", null, "048190000002", null, null, IsOwner: owner);
        BizRegistration Household(params BizHouseholdMember[] members) =>
            WithForm(f => f with { RegistrationForm = RegistrationForms.Household }) with { HouseholdMembers = members };

        Check(Household(Member(true))).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD09);
        Check(Household(Member(false), Member(false))).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD09);
        Check(Household(Member(true), Member(true))).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD09);
        Check(Household(Member(true), Member(false))).Should().BeEmpty();
    }

    [Fact]
    public void HKD13_three_commitments_always_and_the_premises_one_only_when_trading_at_the_address()
    {
        var issue = Check(WithForm(f => f with { CommitTruthfulAt = null, CommitPremisesAt = null }))
            .Should().ContainSingle().Subject;
        issue.Code.Should().Be(RegistrationMessages.HKD13);
        issue.Message.Should().Contain(RegistrationMessages.CommitTruthful).And.Contain(RegistrationMessages.CommitPremises);

        Check(WithForm(f => f with { CommitPremisesAt = null, NoFixedLocation = true })).Should().BeEmpty();
    }

    [Fact]
    public void HKD15_the_card_must_still_be_valid_after_the_filing_day()
    {
        Check(WithForm(f => f with { IdExpiryDate = null })).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD15);
        Check(WithForm(f => f with { IdExpiryDate = FilingDay })).Should().ContainSingle().Which.Code.Should().Be(RegistrationMessages.HKD15);
        Check(WithForm(f => f with { IdExpiryDate = FilingDay.AddDays(1) })).Should().BeEmpty();
    }

    [Fact]
    public void Every_finding_is_reported_at_once()
    {
        var broken = WithForm(f => f with
        {
            IdNumber = null, IdExpiryDate = null, CommitTruthfulAt = null, OcrConfirmedAt = null, BusinessLines = [],
        });

        Check(broken).Select(i => i.Code).Should().BeEquivalentTo(
            [RegistrationMessages.HKD01, RegistrationMessages.HKD02, RegistrationMessages.HKD06,
             RegistrationMessages.HKD13, RegistrationMessages.HKD15]);
        RegistrationFilingRules.AsValidationErrors(Check(broken)).Keys.Should()
            .BeEquivalentTo(["OcrConfirmed", "IdNumber", "BusinessLines", "Commitments", "IdExpiryDate"]);
    }

    [Fact]
    public void Where_the_ward_does_not_enforce_the_form_the_new_rules_only_warn()
    {
        var broken = WithForm(f => f with { IdExpiryDate = null, CommitTruthfulAt = null });

        Check(broken, WardRegistrationPolicy.Default).Should().HaveCount(2).And.OnlyContain(i => !i.Blocking);
        Check(broken, Enforced).Should().HaveCount(2).And.OnlyContain(i => i.Blocking);
    }
}

public sealed class HouseholdBusinessNameTests
{
    [Theory]
    [InlineData("Bún bò cô Ba", "HỘ KINH DOANH BÚN BÒ CÔ BA")]
    [InlineData("  bún   bò  ", "HỘ KINH DOANH BÚN BÒ")]
    [InlineData("hộ kinh doanh Bún Bò", "HỘ KINH DOANH BÚN BÒ")]
    [InlineData("Ho kinh doanh Bun Bo", "HỘ KINH DOANH BUN BO")]
    [InlineData("HKD Bún bò", "HỘ KINH DOANH BÚN BÒ")]
    [InlineData("Đỗ Mai", "HỘ KINH DOANH ĐỖ MAI")]
    public void The_stored_name_has_the_prefix_in_capitals(string typed, string stored) =>
        HouseholdBusinessName.Normalize(typed).Should().Be(stored);

    [Fact]
    public void Names_compare_without_prefix_accents_or_case() =>
        HouseholdBusinessName.LooseKey("HỘ KINH DOANH BÁNH XÈO BÀ BA").Should()
            .Be(HouseholdBusinessName.LooseKey("banh xeo ba ba"));

    [Fact]
    public void A_word_inside_another_word_is_not_a_forbidden_word() =>
        HouseholdBusinessName.ForbiddenWordIn("HỘ KINH DOANH CÔNG TYÊN", []).Should().BeNull();
}

public sealed class RegistrationFormatValidatorTests
{
    private static SubmitRegistrationCommand Draft() => new(
        VendorTypes.Itinerant, "Bún bò", null, null, null, 10,
        OwnerDateOfBirth: new DateOnly(1990, 1, 1), OwnerGender: OwnerGenders.Male, OwnerNationality: "Việt Nam",
        IdType: OwnerIdTypes.CitizenId, PermanentAddress: "1 Lê Lợi", BusinessLine: "Bán bún",
        CapitalAmount: 1000, LaborCount: 1, PlannedStartDate: new DateOnly(2027, 1, 1), FoodSafetyCommitment: true);

    private static IEnumerable<string> Errors(SubmitRegistrationCommand command) =>
        new SubmitRegistrationCommandValidator().Validate(command).Errors.Select(e => e.ErrorMessage);

    [Fact]
    public void A_draft_without_the_Mau_so_1_additions_is_still_valid() => Errors(Draft()).Should().BeEmpty();

    [Fact]
    public void Issue_date_and_place_are_no_longer_required() =>
        Errors(Draft() with { IdIssuedDate = null, IdIssuedPlace = null }).Should().BeEmpty();

    [Fact]
    public void Unknown_form_and_tax_method_values_are_refused_on_save()
    {
        Errors(Draft() with { RegistrationForm = "COMPANY" }).Should().Contain(RegistrationMessages.RegistrationFormInvalid);
        Errors(Draft() with { VatMethod = "FLAT" }).Should().Contain(RegistrationMessages.ScaleOrVatInvalid);
        Errors(Draft() with { CapitalAmount = -5 }).Should().Contain(RegistrationMessages.ScaleOrVatInvalid);
    }

    [Fact]
    public void Business_lines_the_database_would_refuse_are_refused_on_save()
    {
        Errors(Draft() with { BusinessLines = [new("5610", "A", true), new("5630", "B", true)] })
            .Should().Contain(RegistrationMessages.MainLineRequired);
        Errors(Draft() with { BusinessLines = [new(null, "A", true)] }).Should().Contain(RegistrationMessages.MainLineRequired);
        Errors(Draft() with { BusinessLines = [new("561", "A", true)] })
            .Should().Contain(string.Format(RegistrationMessages.LineCodeInvalid, "561"));
        Errors(Draft() with { BusinessLines = [new("5610", "", true)] }).Should().Contain(RegistrationMessages.LineNameRequired);
    }

    [Fact]
    public void A_member_gender_off_the_card_and_a_malformed_member_number_are_refused()
    {
        var members = new[] { new NewHouseholdMember("A", null, "04819000000X", null, null, Gender: OwnerGenders.Other) };
        var errors = Errors(Draft() with { HouseholdMembers = members }).ToList();
        errors.Should().Contain(RegistrationMessages.GenderNotOnCard).And.Contain(RegistrationMessages.IdNumberInvalid);
    }

    [Fact]
    public void A_name_too_long_once_prefixed_is_refused() =>
        Errors(Draft() with { DisplayName = new string('A', 170) }).Should().Contain(RegMessages.DisplayNameTooLong);
}

public sealed class RegistrationInputTests
{
    private static readonly BusinessLineCatalogEntry Food = new("5610", "Ăn uống", false, true);

    private static SubmitRegistrationCommand Command() => new(VendorTypes.Itinerant, "bún bò", null, null, null, 10,
        BusinessLine: "Bán bún bò", BusinessLineCode: "5610");

    [Fact]
    public async Task An_old_client_line_with_a_catalogue_code_becomes_the_main_line()
    {
        var data = await RegistrationInput.BuildAsync(Command(), RulesDataFakes.Lenient(Food).Object, default);

        // The name is kept as typed; the official "HỘ KINH DOANH …" form is derived when it is saved.
        data.DisplayName.Should().Be("bún bò");
        data.Form!.BusinessLines.Should().Equal(new RegistrationBusinessLine("5610", "Bán bún bò", true));
        data.Form.NoFixedLocation.Should().BeTrue();
        data.Form.RegistrationForm.Should().Be(RegistrationForms.Individual);
    }

    [Fact]
    public async Task An_old_client_line_with_an_unknown_code_is_kept_without_it()
    {
        var data = await RegistrationInput.BuildAsync(
            Command() with { BusinessLineCode = "56101" }, RulesDataFakes.Lenient(Food).Object, default);

        data.Form!.BusinessLines.Should().Equal(new RegistrationBusinessLine(null, "Bán bún bò", false));
    }

    [Fact]
    public async Task Members_on_an_old_client_form_mean_the_household_registers_together()
    {
        var data = await RegistrationInput.BuildAsync(
            Command() with { HouseholdMembers = [new NewHouseholdMember("A", null, null, null, null)] },
            RulesDataFakes.Lenient(Food).Object, default);

        data.Form!.RegistrationForm.Should().Be(RegistrationForms.Household);
    }

    [Fact]
    public async Task New_lines_mirror_their_main_line_into_the_old_columns()
    {
        var command = Command() with
        {
            BusinessLines = [new(null, "Bán nước", false), new("5610", "Bán bún bò", true)],
        };
        var data = await RegistrationInput.BuildAsync(command, RulesDataFakes.Lenient(Food).Object, default);

        data.BusinessLine.Should().Be("Bán bún bò");
        data.BusinessLineCode.Should().Be("5610");
    }

    [Fact]
    public async Task An_unknown_code_sent_as_a_new_line_is_a_400_HKD06()
    {
        var act = () => RegistrationInput.BuildAsync(
            Command() with { BusinessLines = [new("9999", "X", true)] }, RulesDataFakes.Lenient(Food).Object, default);

        (await act.Should().ThrowAsync<ValidationAppException>()).Which.Errors["BusinessLines"].Should()
            .ContainSingle().Which.Should().StartWith(RegistrationMessages.HKD06);
    }
}
