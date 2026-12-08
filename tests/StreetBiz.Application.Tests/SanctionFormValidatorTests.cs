using FluentAssertions;
using FluentValidation;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardCompliance;

namespace StreetBiz.Application.Tests;

/// <summary>
/// Input rules of the sanction forms (Điều 21-26 Luật XLVPHC): a warning needs its reason and takes
/// no amount, a permit suspension runs 1 to 24 months, and the exhibits on a record are described.
/// </summary>
public sealed class SanctionFormValidatorTests
{
    private static bool Valid<T>(AbstractValidator<T> validator, T request) => validator.Validate(request).IsValid;

    private static SanctionWardViolationCommand Sanction(
        string form = "FINE", string? reason = null, long? amount = null, int? months = null) =>
        new(1, new SanctionWardViolationRequest(1, "QD-01", null, AmountOverride: amount, AmountReason: amount is null ? null : "Giảm nhẹ",
            SanctionForm: form, WarningReason: reason, PermitSuspensionMonths: months));

    [Theory]
    [InlineData("FINE", null, null, true)]
    [InlineData("WARNING", "Vi phạm lần đầu", null, true)]
    [InlineData("WARNING", null, null, false)]
    [InlineData("WARNING", "  ", null, false)]
    [InlineData("WARNING", "Vi phạm lần đầu", 500_000L, false)]
    [InlineData("REPRIMAND", "x", null, false)]
    public void A_warning_needs_a_reason_and_takes_no_amount(string form, string? reason, long? amount, bool valid) =>
        Valid(new SanctionWardViolationCommandValidator(), Sanction(form, reason, amount)).Should().Be(valid);

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(24, true)]
    [InlineData(0, false)]
    [InlineData(25, false)]
    public void A_suspension_in_a_decision_runs_one_to_twenty_four_months(int? months, bool valid) =>
        Valid(new SanctionWardViolationCommandValidator(), Sanction(months: months)).Should().Be(valid);

    [Theory]
    [InlineData("SUSPEND", null, true)]
    [InlineData("SUSPEND", 12, true)]
    [InlineData("SUSPEND", 25, false)]
    [InlineData("REVOKE", 3, false)]
    [InlineData("REINSTATE", 3, false)]
    public void Only_a_suspension_of_a_permit_carries_a_term(string action, int? months, bool valid) =>
        Valid(new ExecuteWardPermitActionCommandValidator(),
            new ExecuteWardPermitActionCommand(5, new WardPermitActionRequest(action, "Tái phạm", SuspensionMonths: months)))
            .Should().Be(valid);

    [Fact]
    public void Exhibits_are_described_counted_and_capped()
    {
        var validator = new RecordWardViolationCommandValidator();
        RecordWardViolationCommand With(params ViolationExhibitInput[] exhibits) =>
            new(new RecordWardViolationRequest(null, 1, 1, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null, Exhibits: exhibits));

        Valid(validator, With(Exhibit("Bàn nhựa", 2, "cái"))).Should().BeTrue();
        Valid(validator, With(Exhibit("", 2, "cái"))).Should().BeFalse();
        Valid(validator, With(Exhibit("Bàn nhựa", 0, "cái"))).Should().BeFalse();
        Valid(validator, With(Exhibit("Bàn nhựa", 1, ""))).Should().BeFalse();
        Valid(validator, With(Enumerable.Range(0, ViolationExhibitRules.MaxPerRecord + 1)
            .Select(i => Exhibit($"Ghế {i}", 1, "cái")).ToArray())).Should().BeFalse();
    }

    private static ViolationExhibitInput Exhibit(
        string description = "Bàn nhựa", decimal quantity = 1, string unit = "cái", string? condition = "Còn nguyên",
        string? ground = ExhibitHoldGrounds.Verify, bool sealed_ = true, string? unsealedReason = null,
        bool? signed = null, string? witness = null) =>
        new(description, quantity, unit, null, condition, ground, sealed_, unsealedReason, signed, witness);

    [Fact]
    public void A_held_exhibit_states_its_condition_its_ground_and_its_sealing()
    {
        var validator = new ViolationExhibitInputValidator();
        Valid(validator, Exhibit()).Should().BeTrue();
        Valid(validator, Exhibit(condition: " ")).Should().BeFalse();
        Valid(validator, Exhibit(ground: null)).Should().BeFalse();
        Valid(validator, Exhibit(ground: "CONVENIENCE")).Should().BeFalse();
        Valid(validator, Exhibit(sealed_: false)).Should().BeFalse();
        Valid(validator, Exhibit(sealed_: false, unsealedReason: "Cồng kềnh")).Should().BeTrue();
    }

    [Fact]
    public void An_exhibit_held_after_the_record_is_signed_by_the_violator_or_a_witness()
    {
        var validator = new AddViolationExhibitCommandValidator();
        Valid(validator, new AddViolationExhibitCommand(1, Exhibit(signed: true))).Should().BeTrue();
        Valid(validator, new AddViolationExhibitCommand(1, Exhibit(signed: false, witness: "Trần Văn Bảy"))).Should().BeTrue();
        Valid(validator, new AddViolationExhibitCommand(1, Exhibit(signed: false))).Should().BeFalse();
        Valid(validator, new AddViolationExhibitCommand(1, Exhibit(signed: null))).Should().BeFalse();
        Valid(validator, new AddViolationExhibitCommand(1, Exhibit(condition: null, signed: true))).Should().BeFalse();
    }

    [Fact]
    public void Confiscating_needs_the_officer_to_confirm_a_serious_intentional_violation()
    {
        var validator = new SanctionWardViolationCommandValidator();
        SanctionWardViolationCommand With(bool intentional, IReadOnlyList<long>? ids) =>
            new(1, new SanctionWardViolationRequest(1, "QD-01", null, ConfiscatedExhibitIds: ids, ConfiscationIntentional: intentional));
        Valid(validator, With(false, null)).Should().BeTrue();
        Valid(validator, With(false, [])).Should().BeTrue();
        Valid(validator, With(false, [5])).Should().BeFalse();
        Valid(validator, With(true, [5])).Should().BeTrue();
    }

    [Theory]
    [InlineData("EXPLANATION_OR_VERIFICATION", "QD-KD", "Xác minh", true)]
    [InlineData("COMPLEX", "QD-KD", "Phức tạp", true)]
    [InlineData("FOREVER", "QD-KD", "x", false)]
    [InlineData("COMPLEX", " ", "x", false)]
    [InlineData("COMPLEX", "QD-KD", "", false)]
    public void Extending_a_hold_names_its_ground_decision_and_reason(string ground, string number, string reason, bool valid) =>
        Valid(new ExtendExhibitHoldCommandValidator(),
            new ExtendExhibitHoldCommand(1, new ExtendExhibitHoldRequest([3], ground, new DateOnly(2027, 1, 8), number, reason)))
            .Should().Be(valid);

    [Fact]
    public void A_hold_decision_names_its_number_and_exhibits()
    {
        var validator = new DecideExhibitHoldCommandValidator();
        Valid(validator, new DecideExhibitHoldCommand(1, new ExhibitHoldDecisionRequest("QD-TG", [3]))).Should().BeTrue();
        Valid(validator, new DecideExhibitHoldCommand(1, new ExhibitHoldDecisionRequest("", [3]))).Should().BeFalse();
        Valid(validator, new DecideExhibitHoldCommand(1, new ExhibitHoldDecisionRequest("QD-TG", []))).Should().BeFalse();
    }

    [Theory]
    [InlineData("2012-12-08", "2026-12-08", true)]   // 14 on the day
    [InlineData("2010-12-09", "2026-12-08", true)]   // a day short of 16
    [InlineData("2010-12-08", "2026-12-08", false)]  // 16 on the day
    [InlineData("2012-12-09", "2026-12-08", false)]  // a day short of 14
    public void A_violator_aged_14_to_under_16_may_be_warned(string dob, string onDay, bool applies)
    {
        MinorWarningAge.Applies(DateOnly.Parse(dob), DateOnly.Parse(onDay)).Should().Be(applies);
        MinorWarningAge.Applies(null, DateOnly.Parse(onDay)).Should().BeFalse();
    }

    [Fact]
    public void A_hold_extends_to_one_month_or_two_from_the_day_held()
    {
        ExhibitHoldTerms.ExtensionLimit(new DateOnly(2026, 12, 8), ExhibitHoldTerms.ExplanationOrVerification)
            .Should().Be(new DateOnly(2027, 1, 8));
        ExhibitHoldTerms.ExtensionLimit(new DateOnly(2026, 12, 8), ExhibitHoldTerms.Complex)
            .Should().Be(new DateOnly(2027, 2, 8));
    }

    [Theory]
    [InlineData("WARNED", true)]
    [InlineData("UNPAID,PAID,WARNED,WAIVED,CANCELLED", true)]
    [InlineData("REPRIMANDED", false)]
    public void The_violation_log_filters_on_warnings(string status, bool valid) =>
        Valid(new ListWardViolationsQueryValidator(), new ListWardViolationsQuery(status)).Should().Be(valid);

    [Fact]
    public void Giving_an_exhibit_back_needs_a_reason()
    {
        var validator = new ReturnViolationExhibitCommandValidator();
        Valid(validator, new ReturnViolationExhibitCommand(1, 2, new ReturnViolationExhibitRequest("Giữ nhầm"))).Should().BeTrue();
        Valid(validator, new ReturnViolationExhibitCommand(1, 2, new ReturnViolationExhibitRequest(" "))).Should().BeFalse();
    }

    [Fact]
    public void A_warning_is_never_payable_and_a_suspension_ends_on_the_eve_of_its_anniversary()
    {
        PenaltyStatuses.IsValid(PenaltyStatuses.Warned).Should().BeTrue();
        PenaltyStatuses.IsPayable(PenaltyStatuses.Warned).Should().BeFalse();
        PermitSuspensionTerms.LastDay(new DateOnly(2026, 12, 8), 3).Should().Be(new DateOnly(2027, 3, 7));
        PermitSuspensionTerms.LastDay(new DateOnly(2027, 1, 31), 1).Should().Be(new DateOnly(2027, 2, 27));
    }
}
