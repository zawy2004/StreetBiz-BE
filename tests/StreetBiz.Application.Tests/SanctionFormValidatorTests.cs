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

        Valid(validator, With(new ViolationExhibitInput("Bàn nhựa", 2, "cái"))).Should().BeTrue();
        Valid(validator, With(new ViolationExhibitInput("", 2, "cái"))).Should().BeFalse();
        Valid(validator, With(new ViolationExhibitInput("Bàn nhựa", 0, "cái"))).Should().BeFalse();
        Valid(validator, With(new ViolationExhibitInput("Bàn nhựa", 1, ""))).Should().BeFalse();
        Valid(validator, With(Enumerable.Range(0, ViolationExhibitRules.MaxPerRecord + 1)
            .Select(i => new ViolationExhibitInput($"Ghế {i}", 1, "cái")).ToArray())).Should().BeFalse();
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
