using FluentAssertions;
using FluentValidation;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Features.VendorReports;
using StreetBiz.Application.Features.WardCompliance;

namespace StreetBiz.Application.Tests;

/// <summary>
/// The time limits and the money of complaints, refunds and revocations: Luật Khiếu nại 2011 (Điều 9,
/// 27, 28), Luật XLVPHC (Điều 6, 15, 66, 78), the contract's revocation procedure (Điều 6, 7), and the
/// rule that a citizen's report is a lead, not the basis of a record.
/// </summary>
public sealed class SanctionComplaintRulesTests
{
    // Monday 02/11/2026: no holiday in the weeks the tests count over.
    private static readonly DateOnly Monday = new(2026, 11, 2);

    private static bool Valid<T>(AbstractValidator<T> validator, T request) => validator.Validate(request).IsValid;

    // ------------------------------------------------------------------ deadlines

    [Fact]
    public void A_complaint_runs_on_the_deadlines_of_the_law_on_complaints()
    {
        ComplaintDeadlines.LastDayToComplain(Monday).Should().Be(new DateOnly(2027, 1, 31));
        // 7 working days: 3, 4, 5, 6, 9, 10, 11 November.
        ComplaintDeadlines.AcceptanceDue(Monday).Should().Be(new DateOnly(2026, 11, 11));
        ComplaintDeadlines.ResolutionDue(Monday, isComplex: false).Should().Be(new DateOnly(2026, 12, 2));
        ComplaintDeadlines.ResolutionDue(Monday, isComplex: true).Should().Be(new DateOnly(2026, 12, 17));
        ComplaintDeadlines.RefundOrderDue(Monday).Should().Be(new DateOnly(2026, 11, 9));
        ComplaintDeadlines.DaysLeft(new DateOnly(2026, 11, 9), Monday).Should().Be(7);
        ComplaintDeadlines.DaysLeft(Monday, new DateOnly(2026, 11, 4)).Should().Be(-2);
    }

    [Fact]
    public void A_revocation_gives_time_to_explain_then_three_days_to_hand_over_and_fifteen_more_for_the_deposit()
    {
        RevocationTerms.ExplanationDue(Monday, RevocationTerms.Direct).Should().Be(new DateOnly(2026, 11, 4));
        RevocationTerms.ExplanationDue(Monday, RevocationTerms.Written).Should().Be(new DateOnly(2026, 11, 9));
        RevocationTerms.HandoverDue(new DateOnly(2026, 11, 10)).Should().Be(new DateOnly(2026, 11, 13));
        RevocationTerms.DepositRefundDue(new DateOnly(2026, 11, 10)).Should().Be(new DateOnly(2026, 11, 28));
    }

    [Fact]
    public void A_revocation_is_decided_only_after_the_explanation_and_a_public_interest_one_after_thirty_days_unless_urgent()
    {
        var due = new DateOnly(2026, 11, 9);
        RevocationTerms.DecideBlockedReason(RevocationKinds.Violation, Monday, due, explained: false, new DateOnly(2026, 11, 9), urgent: false)
            .Should().Contain("còn hạn giải trình");
        RevocationTerms.DecideBlockedReason(RevocationKinds.Violation, Monday, due, explained: true, new DateOnly(2026, 11, 3), urgent: false)
            .Should().BeNull();
        RevocationTerms.DecideBlockedReason(RevocationKinds.Violation, Monday, due, explained: false, new DateOnly(2026, 11, 10), urgent: false)
            .Should().BeNull();

        RevocationTerms.DecideBlockedReason(RevocationKinds.PublicInterest, Monday, due, explained: true, new DateOnly(2026, 11, 20), urgent: false)
            .Should().Contain("30 ngày");
        RevocationTerms.DecideBlockedReason(RevocationKinds.PublicInterest, Monday, due, explained: true, new DateOnly(2026, 11, 20), urgent: true)
            .Should().BeNull();
        RevocationTerms.DecideBlockedReason(RevocationKinds.PublicInterest, Monday, due, explained: true, new DateOnly(2026, 12, 2), urgent: false)
            .Should().BeNull();
    }

    // ------------------------------------------------------------------ settlement

    // 90 days from 01/10/2026 in three 30-day periods: 01/10-30/10, 31/10-29/11, 30/11-29/12.
    private static readonly DateOnly Start = new(2026, 10, 1);
    private static readonly DateOnly End = new(2026, 12, 29);
    private static readonly DateOnly MidSecondPeriod = new(2026, 11, 9);

    private static SettlementInstalment[] Paid(string third = FeeItemStatuses.Paid, string second = FeeItemStatuses.Paid) =>
    [
        new(1, Start, 1_500_000m, 500_000m, FeeItemStatuses.Paid),
        new(2, new DateOnly(2026, 10, 31), 1_000_000m, 0m, second),
        new(3, new DateOnly(2026, 11, 30), 1_000_000m, 0m, third),
    ];

    [Fact]
    public void A_revocation_for_a_violation_keeps_the_current_period_and_refunds_a_period_paid_ahead_and_the_deposit()
    {
        var s = RevocationSettlementCalculator.Compute(Start, End, MidSecondPeriod, Paid(), refundCurrentPeriod: false);

        s.UnusedDays.Should().Be(20);
        s.RentRefund.Should().Be(1_000_000m);
        (s.DepositPaid, s.OutstandingFees, s.DepositRefundEstimate).Should().Be((500_000m, 0m, 500_000m));
        s.DepositRefundDueOn.Should().Be(new DateOnly(2026, 11, 27));
        s.Notes.Should().Contain(n => n.Contains("không hoàn (hợp đồng Điều 6 khoản 7)"));
    }

    [Fact]
    public void A_revocation_for_the_public_interest_also_refunds_the_unused_days_of_the_current_period()
    {
        var s = RevocationSettlementCalculator.Compute(Start, End, MidSecondPeriod, Paid(), refundCurrentPeriod: true);

        // 1 000 000 paid ahead + 20/30 of 1 000 000.
        s.RentRefund.Should().Be(1_666_667m);
    }

    [Fact]
    public void Fees_still_owed_come_off_the_deposit_and_a_period_not_begun_is_simply_not_owed()
    {
        var s = RevocationSettlementCalculator.Compute(
            Start, End, MidSecondPeriod, Paid(third: FeeItemStatuses.Pending, second: FeeItemStatuses.Overdue), refundCurrentPeriod: false);

        (s.RentRefund, s.OutstandingFees, s.DepositRefundEstimate).Should().Be((0m, 1_000_000m, 0m));
        s.Notes.Should().Contain(n => n.Contains("Tiền phạt không trừ vào tiền cọc"));
    }

    [Fact]
    public void A_revocation_on_the_last_day_of_a_period_leaves_nothing_unused()
    {
        var s = RevocationSettlementCalculator.Compute(Start, End, new DateOnly(2026, 11, 29), Paid(), refundCurrentPeriod: true);

        (s.UnusedDays, s.RentRefund).Should().Be((0, 1_000_000m));
    }

    // ------------------------------------------------------------------ fine refunds

    [Fact]
    public void An_annulled_fine_comes_back_whole_with_the_late_money_paid_on_it()
    {
        // Due 01/11, paid 11/11: 10 days late at 0,05% a day.
        PenaltyRefundCalculator.Refund(1_000_000m, 0m, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 11))
            .Should().Be((1_000_000m, 5_000m));
    }

    [Fact]
    public void An_amended_fine_gives_back_the_difference_and_the_late_money_on_it()
    {
        PenaltyRefundCalculator.Refund(1_000_000m, 600_000m, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 11))
            .Should().Be((400_000m, 2_000m));
        PenaltyRefundCalculator.Refund(1_000_000m, 600_000m, new DateOnly(2026, 11, 1), new DateOnly(2026, 10, 30))
            .Should().Be((400_000m, 0m));
        PenaltyRefundCalculator.Refund(1_000_000m, 1_000_000m, null, Monday).Should().Be((0m, 0m));
    }

    [Fact]
    public void The_days_execution_was_suspended_move_the_due_date()
    {
        PenaltyRefundCalculator.ResumedDueDate(new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 15))
            .Should().Be(new DateOnly(2026, 11, 20));
        // Already past due when suspended: the days late before stay late.
        PenaltyRefundCalculator.ResumedDueDate(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 15))
            .Should().Be(new DateOnly(2026, 11, 1));
        PenaltyRefundCalculator.ResumedDueDate(null, Monday, new DateOnly(2026, 11, 15)).Should().BeNull();
    }

    // ------------------------------------------------------------------ evidence

    [Fact]
    public void The_limitation_runs_a_year_and_the_decision_is_due_in_seven_working_days_or_a_month()
    {
        EvidenceRules.LimitationEndsOn(new DateOnly(2026, 1, 10)).Should().Be(new DateOnly(2027, 1, 9));
        EvidenceRules.DecisionDueOn(Monday, explainedOrVerified: false).Should().Be(new DateOnly(2026, 11, 11));
        EvidenceRules.DecisionDueOn(Monday, explainedOrVerified: true).Should().Be(new DateOnly(2026, 12, 2));
        EvidenceRules.ShortHash("0a1b2c3d4e5f" + new string('0', 52)).Should().Be("0A1B-2C3D-4E5F");
    }

    [Fact]
    public void The_case_file_warns_of_a_limitation_or_a_decision_running_out_and_of_a_record_resting_on_a_report_alone()
    {
        var limitation = new DateOnly(2026, 11, 20);
        var decision = new DateOnly(2026, 11, 3);

        EvidenceRules.Warnings(Monday, limitation, decision, decided: false, fromReport: true, hasInspection: false, hasVerification: false)
            .Should().HaveCount(3);
        EvidenceRules.Warnings(new DateOnly(2026, 11, 21), limitation, decision, decided: false, fromReport: false, hasInspection: false, hasVerification: false)
            .Should().Contain(EvidenceRules.LimitationPassed).And.Contain(w => w.Contains("quá hạn ra quyết định"));
        EvidenceRules.Warnings(new DateOnly(2026, 11, 21), limitation, decision, decided: true, fromReport: true, hasInspection: true, hasVerification: false)
            .Should().BeEmpty();
    }

    // ------------------------------------------------------------------ input

    private static FileComplaintCommand File(
        string outcome = ComplaintOutcomes.Annul, decimal? amount = null, bool declaration = true, int attachments = 0) =>
        new(new FileComplaintRequest(ComplaintTargets.Penalty, 1, "Tôi không lấn vỉa hè; ảnh chụp lúc 9 giờ cho thấy quầy trong ô.",
            outcome, amount, Enumerable.Range(0, attachments).Select(i => $"/api/uploads/evidence/7/{i:x32}.jpg").ToList(), declaration));

    [Fact]
    public void A_complaint_says_what_it_asks_signs_the_declaration_and_attaches_at_most_five_files()
    {
        Valid(new FileComplaintCommandValidator(), File()).Should().BeTrue();
        Valid(new FileComplaintCommandValidator(), File(ComplaintOutcomes.Amend, 200_000m)).Should().BeTrue();
        Valid(new FileComplaintCommandValidator(), File(ComplaintOutcomes.Annul, 200_000m)).Should().BeFalse();
        Valid(new FileComplaintCommandValidator(), File(declaration: false)).Should().BeFalse();
        Valid(new FileComplaintCommandValidator(), File(attachments: 6)).Should().BeFalse();
        Valid(new FileComplaintCommandValidator(), File("REFUND")).Should().BeFalse();
    }

    [Theory]
    [InlineData("0123456789", true)]
    [InlineData("0123 4567 89", false)]
    [InlineData("12345", false)]
    [InlineData("ABC123456", false)]
    public void A_refund_goes_to_a_plain_account_number(string number, bool valid) =>
        Valid(new SubmitRefundAccountCommandValidator(),
            new SubmitRefundAccountCommand(1, new RefundAccountRequest("Trần Thị Ba", number, "Vietcombank"))).Should().Be(valid);

    [Fact]
    public void A_resolution_or_a_correction_names_a_new_amount_only_when_it_amends()
    {
        Valid(new ResolveComplaintCommandValidator(), new ResolveComplaintCommand(1,
            new ResolveComplaintRequest(ComplaintOutcomes.Amended, "QĐ-GQKN/01", "Giảm vì tình tiết giảm nhẹ", null))).Should().BeFalse();
        Valid(new ResolveComplaintCommandValidator(), new ResolveComplaintCommand(1,
            new ResolveComplaintRequest(ComplaintOutcomes.Upheld, "QĐ-GQKN/01", "Hồ sơ đủ", 100_000m))).Should().BeFalse();
        Valid(new ResolveComplaintCommandValidator(), new ResolveComplaintCommand(1,
            new ResolveComplaintRequest(ComplaintOutcomes.Annulled, "QĐ-GQKN/01", "Không có ảnh chụp tại chỗ", null))).Should().BeTrue();

        Valid(new CorrectPenaltyDecisionCommandValidator(), new CorrectPenaltyDecisionCommand(1,
            new CorrectPenaltyRequest(ComplaintOutcomes.Annul, 100_000m, "QĐ-HB/01", "Nhầm người vi phạm"))).Should().BeFalse();
        Valid(new CorrectPenaltyDecisionCommandValidator(), new CorrectPenaltyDecisionCommand(1,
            new CorrectPenaltyRequest(ComplaintOutcomes.Amend, 300_000m, "QĐ-SĐ/01", "Áp sai khung"))).Should().BeTrue();
    }

    [Fact]
    public void A_revocation_notice_names_its_grounds_basis_and_how_to_explain()
    {
        NoticeRevocationCommand Notice(string kind, string method) =>
            new(new NoticeRevocationRequest(5, kind, "3 quyết định xử phạt trong 12 tháng", "Điều 6 khoản 2 điểm c hợp đồng", method, true));

        Valid(new NoticeRevocationCommandValidator(), Notice(RevocationKinds.Violation, RevocationTerms.Written)).Should().BeTrue();
        Valid(new NoticeRevocationCommandValidator(), Notice("PUNISHMENT", RevocationTerms.Written)).Should().BeFalse();
        Valid(new NoticeRevocationCommandValidator(), Notice(RevocationKinds.Violation, "PHONE")).Should().BeFalse();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Đã mời hộ kinh doanh làm việc, hộ thừa nhận bày hàng ra ngoài ô.", true)]
    [InlineData("Đã xác minh", false)]
    public void A_written_verification_names_its_sources(string? note, bool valid) =>
        Valid(new RecordWardViolationCommandValidator(), new RecordWardViolationCommand(
            new RecordWardViolationRequest(null, 1, 1, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null, VerificationNote: note))).Should().Be(valid);

    [Theory]
    [InlineData(VendorReportResolutions.NotConfirmed, null, true)]
    [InlineData(VendorReportResolutions.NotConfirmed, 14, true)]
    [InlineData(VendorReportResolutions.NotConfirmed, 31, false)]
    [InlineData(VendorReportResolutions.Mediated, 7, false)]
    [InlineData(VendorReportResolutions.ViolationRecorded, null, false)]
    public void A_report_the_officer_could_not_confirm_closes_with_a_follow_up_of_at_most_thirty_days(string outcome, int? days, bool valid) =>
        Valid(new ResolveWardVendorReportCommandValidator(), new ResolveWardVendorReportCommand(1,
            new ResolveVendorReportRequest(VendorReportStatuses.Pending, outcome, "Đến nơi lúc 10 giờ, quầy đã dọn.", FollowUpDays: days))).Should().Be(valid);
}
