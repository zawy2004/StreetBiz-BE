using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// Khiếu nại lần đầu (Luật Khiếu nại 2011), the return of an annulled or lowered fine through the State
/// Treasury, and the two-step revocation of contract Điều 6 khoản 4: the money each step settles, who may
/// sign it, and what a complaint decision that annuls a revocation gives back.
/// </summary>
public sealed partial class WardComplianceServiceTests
{
    private const long FinedViolation = 500;
    private const long Fine = 600;
    private const long RunningPermit = 970;

    private static SanctionComplaintService Complaints(Fixture f, TimeProvider? clock = null) =>
        new(f.NewDb(), clock ?? TimeProvider.System);

    private static PermitRevocationService Revocations(Fixture f, TimeProvider? clock = null) =>
        new(f.NewDb(), clock ?? TimeProvider.System);

    private static FileComplaintRequest AnnulFine() => new(ComplaintTargets.Penalty, Fine,
        "Tôi không lấn vỉa hè: quầy hàng đặt trong ô, ảnh chụp lúc 9 giờ cùng ngày đính kèm.", ComplaintOutcomes.Annul, null, null, true);

    private static readonly DecideRevocationRequest RevocationDecision =
        new("QĐ-TH/07", "Giải trình không có căn cứ để giữ giấy phép.", null);

    /// <summary>
    /// A 1 000 000 fine on household 10 at slot A-01 (ward 1). When paid, it was paid 1 day late
    /// through payOS, so 500 đ of late-payment money went to the budget with it.
    /// </summary>
    private static async Task SeedFine(Fixture f, string status = PenaltyStatuses.Paid, DateTime? decidedAt = null, DateOnly? dueDate = null)
    {
        var now = DateTime.UtcNow;
        var today = BusinessCalendar.Today(TimeProvider.System);
        var at = decidedAt ?? now.AddDays(-10);
        var paid = status == PenaltyStatuses.Paid;
        using var seed = f.NewDb();
        seed.Violations.Add(new Violation
        {
            violation_id = FinedViolation, slot_id = 100, vendor_id = 10, violation_type = "UNAUTHORIZED_BUSINESS_USE",
            description = "Bày hàng ra lối đi", recorded_by = 1, source = "ON_SITE", recorded_at = at, occurred_at = at,
        });
        seed.Penalties.Add(new Penalty
        {
            penalty_id = Fine, violation_id = FinedViolation, penalty_schedule_id = 1, amount = 1_000_000m,
            penalty_status = status, sanction_form = SanctionForms.Fine, decision_number = "01/QĐ-XPHC",
            signer_name = "Cán bộ phường", signer_title = "Chủ tịch UBND Phường", created_at = at,
            payment_due_date = dueDate ?? today.AddDays(-4), paid_at = paid ? now.AddDays(-3) : null,
        });
        if (paid)
        {
            seed.PaymentTransactions.Add(new PaymentTransaction
            {
                transaction_id = 700, penalty_id = Fine, idempotency_key = "IDEM-FINE-600", payment_purpose = PaymentPurposes.Penalty,
                provider = "PAYOS", amount = 1_000_500m, transaction_status = PaymentStatuses.Success, created_at = now.AddDays(-3),
            });
        }

        await seed.SaveChangesAsync();
    }

    /// <summary>
    /// Contract 920 on slot A-01 for household 10: 90 days from 40 days ago, three 30-day periods (the first
    /// with a 500 000 deposit), and its permit. Today is day 11 of the second period: 19 days are unused.
    /// </summary>
    private static async Task<DateOnly> SeedRunningContract(Fixture f, string thirdStatus = FeeItemStatuses.Paid)
    {
        var today = BusinessCalendar.Today(TimeProvider.System);
        var start = today.AddDays(-40);
        var signed = DateTime.UtcNow.AddDays(-41);
        using var seed = f.NewDb();
        (await seed.SidewalkSlots.SingleAsync(s => s.slot_id == 100)).slot_status = SlotStatuses.Active;
        seed.RentalContracts.Add(new RentalContract
        {
            contract_id = 920, application_id = 2, slot_id = 100, vendor_id = 10, start_date = start,
            end_date = start.AddDays(89), contract_status = ContractStatuses.Active, created_at = signed,
        });
        await seed.SaveChangesAsync();
        seed.DigitalPermits.Add(new DigitalPermit
        {
            permit_id = RunningPermit, contract_id = 920, qr_payload = "permit-970", permit_status = PermitStatuses.Active, issued_at = signed,
        });
        seed.FeeSchedules.Add(new FeeSchedule { fee_schedule_id = 30, contract_id = 920, revision = 1, total_amount = 3_500_000m, generated_at = signed });
        await seed.SaveChangesAsync();
        seed.FeeScheduleItems.AddRange(
            new FeeScheduleItem { fee_item_id = 31, fee_schedule_id = 30, due_date = start, amount = 1_500_000m, deposit_amount = 500_000m, item_status = FeeItemStatuses.Paid, paid_at = signed },
            new FeeScheduleItem { fee_item_id = 32, fee_schedule_id = 30, due_date = start.AddDays(30), amount = 1_000_000m, item_status = FeeItemStatuses.Paid, paid_at = signed },
            new FeeScheduleItem
            {
                fee_item_id = 33, fee_schedule_id = 30, due_date = start.AddDays(60), amount = 1_000_000m, item_status = thirdStatus,
                paid_at = thirdStatus == FeeItemStatuses.Paid ? signed : null,
            });
        await seed.SaveChangesAsync();
        return today;
    }

    // ================================================================ complaints and refunds

    [Fact]
    public async Task A_complaint_that_annuls_a_paid_fine_returns_the_fine_and_its_late_money_through_the_treasury()
    {
        using var f = await Fixture.Create();
        await SeedFine(f);
        var today = BusinessCalendar.Today(TimeProvider.System);

        var id = (await Complaints(f).FileAsync(10, 10, AnnulFine(), default)).Id!.Value;
        await Complaints(f).DecideAcceptanceAsync(f.Actor, id, new ComplaintAcceptanceRequest(true, false, null), default);
        await Complaints(f).ResolveAsync(f.Actor, id,
            new ResolveComplaintRequest(ComplaintOutcomes.Annulled, "02/QĐ-GQKN", "Ảnh trong biên bản không chụp tại ô A-01.", null), default);

        long refundId;
        using (var read = f.NewDb())
        {
            var penalty = await read.Penalties.SingleAsync();
            Assert.Equal(PenaltyStatuses.Cancelled, penalty.penalty_status);
            Assert.Equal("02/QĐ-GQKN", penalty.relief_decision_number);
            var refund = await read.PenaltyRefunds.SingleAsync();
            Assert.Equal(1_000_000m, refund.fine_amount);
            Assert.Equal(500m, refund.late_amount);
            Assert.Equal(id, refund.complaint_id);
            Assert.Equal(PenaltyRefundStatuses.AwaitingAccount, refund.refund_status);
            Assert.Equal(PaymentStatuses.RefundRequired, (await read.PaymentTransactions.SingleAsync()).transaction_status);
            refundId = refund.refund_id;
        }

        await Complaints(f).SubmitRefundAccountAsync(10, 10, refundId, new RefundAccountRequest("Chủ hộ A", "0123456789", "Vietcombank"), default);
        await Complaints(f).RecordRefundOrderAsync(f.Actor, refundId, new RefundOrderRequest("LHT-01/2026", today), default);
        await Assert.ThrowsAsync<ConflictException>(() => Complaints(f).SubmitRefundAccountAsync(
            10, 10, refundId, new RefundAccountRequest("Chủ hộ A", "999999999", "ACB"), default));
        await Complaints(f).RecordTreasuryRefundAsync(f.Actor, refundId, new TreasuryRefundRequest("KB-0001", today), default);
        await Complaints(f).ConfirmRefundAsync(10, 10, refundId, default);

        using var verify = f.NewDb();
        var done = await verify.PenaltyRefunds.SingleAsync();
        Assert.Equal(PenaltyRefundStatuses.Confirmed, done.refund_status);
        Assert.Equal(ComplaintDeadlines.RefundOrderDue(today), done.order_due_on);
        Assert.Equal("0123456789", done.account_number);
        Assert.Equal(PaymentStatuses.Refunded, (await verify.PaymentTransactions.SingleAsync()).transaction_status);
        var actions = await verify.AuditLogs.Select(a => a.action).ToListAsync();
        Assert.Subset(actions.ToHashSet(), new HashSet<string>
        {
            "SANCTION_COMPLAINT_FILED", "SANCTION_COMPLAINT_ACCEPTED", "PENALTY_DECISION_ANNULLED", "SANCTION_COMPLAINT_RESOLVED",
            "PENALTY_REFUND_ACCOUNT_SUBMITTED", "PENALTY_REFUND_ORDER_ISSUED", "PENALTY_REFUNDED_BY_TREASURY", "PENALTY_REFUND_CONFIRMED",
        });
        var complaint = await Complaints(f).GetForVendorAsync(10, id, default);
        Assert.Equal(SanctionComplaintStatuses.Resolved, complaint.Status);
        Assert.Equal(PenaltyRefundStatuses.Confirmed, complaint.Refund!.Status);
    }

    [Theory]
    [InlineData(ContractStatuses.Suspended, ContractStatuses.Active)]
    [InlineData(ContractStatuses.Expired, ContractStatuses.Expired)]
    public async Task Annulling_a_decision_lifts_its_suspension_but_an_ended_contract_stays_ended(string contractStatus, string expected)
    {
        using var f = await Fixture.Create();
        await SeedFine(f);
        await SeedRunningContract(f);
        using (var seed = f.NewDb())
        {
            var fine = await seed.Penalties.Include(p => p.violation).SingleAsync();
            fine.violation.contract_id = 920;
            fine.permit_suspension_months = 1;
            var permit = await seed.DigitalPermits.Include(p => p.contract).SingleAsync(p => p.permit_id == RunningPermit);
            permit.permit_status = PermitStatuses.Suspended;
            permit.suspended_at = DateTime.UtcNow.AddDays(-10);
            permit.suspended_until = TodayVn.AddDays(20);
            permit.suspension_reason = "Theo Quyết định xử phạt số 01/QĐ-XPHC: tước quyền sử dụng giấy phép 1 tháng.";
            permit.contract.contract_status = contractStatus;
            await seed.SaveChangesAsync();
        }

        await Complaints(f).CorrectPenaltyAsync(f.Actor, Fine,
            new CorrectPenaltyRequest(ComplaintOutcomes.Annul, null, "03/QĐ-HB", "Lập nhầm hộ kinh doanh."), default);

        using var read = f.NewDb();
        Assert.Equal(PenaltyStatuses.Cancelled, (await read.Penalties.SingleAsync()).penalty_status);
        var after = await read.DigitalPermits.Include(p => p.contract).SingleAsync(p => p.permit_id == RunningPermit);
        Assert.Equal((PermitStatuses.Active, expected), (after.permit_status, after.contract.contract_status));
        Assert.Null(after.suspended_until);
    }

    [Fact]
    public async Task A_household_reports_a_refund_it_did_not_receive_and_the_ward_records_it_again()
    {
        using var f = await Fixture.Create();
        await SeedFine(f);
        var today = BusinessCalendar.Today(TimeProvider.System);
        var refundId = (await Complaints(f).CorrectPenaltyAsync(f.Actor, Fine,
            new CorrectPenaltyRequest(ComplaintOutcomes.Annul, null, "03/QĐ-HB", "Lập nhầm hộ kinh doanh."), default)).Id!.Value;

        await Assert.ThrowsAsync<ConflictException>(() => Complaints(f).RecordRefundOrderAsync(
            f.Actor, refundId, new RefundOrderRequest("LHT-02", today), default));
        await Complaints(f).SubmitRefundAccountAsync(10, 10, refundId, new RefundAccountRequest("Chủ hộ A", "0123456789", "Vietcombank"), default);
        await Complaints(f).RecordRefundOrderAsync(f.Actor, refundId, new RefundOrderRequest("LHT-02", today), default);
        await Assert.ThrowsAsync<ConflictException>(() => Complaints(f).ConfirmRefundAsync(10, 10, refundId, default));
        await Complaints(f).RecordTreasuryRefundAsync(f.Actor, refundId, new TreasuryRefundRequest("KB-0002", today), default);
        await Complaints(f).DisputeRefundAsync(10, 10, refundId, "Tài khoản chưa thấy tiền sau 3 ngày.", default);
        await Complaints(f).RecordTreasuryRefundAsync(f.Actor, refundId, new TreasuryRefundRequest("KB-0002-LAI", today), default);
        await Complaints(f).ConfirmRefundAsync(10, 10, refundId, default);

        using var verify = f.NewDb();
        var refund = await verify.PenaltyRefunds.SingleAsync();
        Assert.Equal((PenaltyRefundStatuses.Confirmed, "KB-0002-LAI"), (refund.refund_status, refund.treasury_reference));
        Assert.Null(refund.complaint_id);
        Assert.NotNull(refund.dispute_note);
    }

    [Fact]
    public async Task The_decider_lowers_a_paid_fine_and_the_difference_comes_back_with_its_late_money()
    {
        using var f = await Fixture.Create();
        await SeedFine(f);

        var result = await Complaints(f).CorrectPenaltyAsync(f.Actor, Fine,
            new CorrectPenaltyRequest(ComplaintOutcomes.Amend, 600_000m, "04/QĐ-SĐ", "Áp nhầm mức phạt của hành vi khác."), default);

        using var read = f.NewDb();
        var penalty = await read.Penalties.SingleAsync();
        Assert.Equal((PenaltyStatuses.Paid, 600_000m, 1_000_000m), (penalty.penalty_status, penalty.amount, penalty.amount_before_relief!.Value));
        var refund = await read.PenaltyRefunds.SingleAsync();
        Assert.Equal(result.Id, refund.refund_id);
        // 400 000 of the fine, and 500 - 300 đ of the late money paid on it.
        Assert.Equal((400_000m, 200m), (refund.fine_amount, refund.late_amount));
        Assert.Equal(PaymentStatuses.Success, (await read.PaymentTransactions.SingleAsync()).transaction_status);
    }

    [Fact]
    public async Task A_decision_under_complaint_is_changed_only_by_the_complaint_decision_and_one_complaint_runs_at_a_time()
    {
        using var f = await Fixture.Create();
        await SeedFine(f, PenaltyStatuses.Unpaid);
        var id = (await Complaints(f).FileAsync(10, 10, AnnulFine(), default)).Id!.Value;

        await Assert.ThrowsAsync<ConflictException>(() => Complaints(f).FileAsync(10, 10, AnnulFine(), default));
        await Assert.ThrowsAsync<ConflictException>(() => Complaints(f).CorrectPenaltyAsync(f.Actor, Fine,
            new CorrectPenaltyRequest(ComplaintOutcomes.Annul, null, "05/QĐ-HB", "Hủy"), default));
        var target = (await Complaints(f).ListTargetsAsync(10, default)).Single();
        Assert.False(target.CanComplain);
        Assert.Equal(id, target.OpenComplaintId);

        await Complaints(f).WithdrawAsync(10, 10, id, "Đã nộp phạt.", default);
        var again = (await Complaints(f).FileAsync(10, 10, AnnulFine(), default)).Id!.Value;
        await Complaints(f).DecideAcceptanceAsync(f.Actor, again, new ComplaintAcceptanceRequest(true, true, null), default);
        await Complaints(f).ResolveAsync(f.Actor, again,
            new ResolveComplaintRequest(ComplaintOutcomes.Upheld, "06/QĐ-GQKN", "Biên bản lập tại chỗ, có ảnh và lượt quét mã.", null), default);

        var refused = await Assert.ThrowsAsync<DomainRuleException>(() => Complaints(f).FileAsync(10, 10, AnnulFine(), default));
        Assert.Equal(ComplaintMessages.AlreadyResolved, refused.Message);
        using var read = f.NewDb();
        Assert.Equal(PenaltyStatuses.Unpaid, (await read.Penalties.SingleAsync()).penalty_status);
        var resolved = await read.SanctionComplaints.SingleAsync(c => c.complaint_id == again);
        Assert.Equal(ComplaintDeadlines.ResolutionDue(BusinessCalendar.Today(TimeProvider.System), isComplex: true), resolved.resolution_due_on);
    }

    [Fact]
    public async Task A_complaint_more_than_ninety_days_after_the_decision_is_out_of_time()
    {
        using var f = await Fixture.Create();
        await SeedFine(f, PenaltyStatuses.Unpaid, decidedAt: DateTime.UtcNow.AddDays(-95));

        var target = (await Complaints(f).ListTargetsAsync(10, default)).Single();
        Assert.Equal((false, ComplaintMessages.Late), (target.CanComplain, target.BlockedReason));
        var refused = await Assert.ThrowsAsync<DomainRuleException>(() => Complaints(f).FileAsync(10, 10, AnnulFine(), default));
        Assert.Equal(ComplaintMessages.Late, refused.Message);
    }

    [Fact]
    public async Task Suspended_execution_does_not_run_the_payment_term_and_an_upheld_decision_moves_the_due_date()
    {
        using var f = await Fixture.Create();
        // Monday 02/11/2026, 10:00 in Hà Nội; the fine is due 12/11.
        var monday = new DateTimeOffset(2026, 11, 2, 3, 0, 0, TimeSpan.Zero);
        await SeedFine(f, PenaltyStatuses.Unpaid, decidedAt: monday.UtcDateTime.AddDays(-1), dueDate: new DateOnly(2026, 11, 12));
        var day1 = new FixedClock(monday);

        var id = (await Complaints(f, day1).FileAsync(10, 10, AnnulFine(), default)).Id!.Value;
        await Assert.ThrowsAsync<ConflictException>(() => Complaints(f, day1).SuspendExecutionAsync(f.Actor, id, "07/QĐ-TĐC", default));
        await Complaints(f, day1).DecideAcceptanceAsync(f.Actor, id, new ComplaintAcceptanceRequest(true, false, null), default);
        await Complaints(f, day1).SuspendExecutionAsync(f.Actor, id, "07/QĐ-TĐC", default);
        await Assert.ThrowsAsync<ConflictException>(() => Complaints(f, day1).SuspendExecutionAsync(f.Actor, id, "08/QĐ-TĐC", default));
        using (var read = f.NewDb())
        {
            Assert.Equal(new DateOnly(2026, 11, 2), (await read.Penalties.SingleAsync()).execution_suspended_on);
            Assert.Equal(new DateOnly(2026, 11, 11), (await read.SanctionComplaints.SingleAsync()).acceptance_due_on);
        }

        await Complaints(f, new FixedClock(monday.AddDays(10))).ResolveAsync(f.Actor, id,
            new ResolveComplaintRequest(ComplaintOutcomes.Upheld, "09/QĐ-GQKN", "Biên bản lập tại chỗ, có ảnh.", null), default);

        using var verify = f.NewDb();
        var penalty = await verify.Penalties.SingleAsync();
        Assert.Null(penalty.execution_suspended_on);
        Assert.Equal(new DateOnly(2026, 11, 22), penalty.payment_due_date);
        Assert.Equal(PenaltyStatuses.Unpaid, penalty.penalty_status);
    }

    [Fact]
    public async Task A_decision_under_complaint_does_not_count_toward_the_revocation_threshold()
    {
        using var f = await Fixture.Create();
        using (var setup = f.NewDb())
        {
            setup.WardCompliancePolicies.Add(new WardCompliancePolicy
            {
                ward_unit_id = 1, ward_unit_type = "WARD", violation_threshold_count = 1, violation_window_days = 365,
                updated_by = f.Actor.UserId, updated_at = DateTime.UtcNow,
            });
            await setup.SaveChangesAsync();
        }

        await SeedFine(f);
        Assert.Equal(1, (await f.NewService().GetViolationDetailAsync(f.Actor, FinedViolation, default)).ComplianceFlag.SanctionedViolationCount);

        var id = (await Complaints(f).FileAsync(10, 10, AnnulFine(), default)).Id!.Value;
        var underComplaint = (await f.NewService().GetViolationDetailAsync(f.Actor, FinedViolation, default)).ComplianceFlag;
        Assert.Equal((0, false), (underComplaint.SanctionedViolationCount, underComplaint.ViolationThresholdReached));

        await Complaints(f).WithdrawAsync(10, 10, id, null, default);
        Assert.Equal(1, (await f.NewService().GetViolationDetailAsync(f.Actor, FinedViolation, default)).ComplianceFlag.SanctionedViolationCount);
    }

    [Fact]
    public async Task Only_the_person_with_sanction_authority_of_the_same_ward_decides_a_complaint()
    {
        using var f = await Fixture.Create();
        await SeedFine(f);
        var id = (await Complaints(f).FileAsync(10, 10, AnnulFine(), default)).Id!.Value;
        var clerk = f.Actor with { SanctionAuthorityTitle = null };
        var otherWard = new WardActor(2, 2, "Cán bộ 2", "Chủ tịch UBND Phường 2");

        await Assert.ThrowsAsync<ForbiddenException>(() => Complaints(f).DecideAcceptanceAsync(
            clerk, id, new ComplaintAcceptanceRequest(true, false, null), default));
        await Assert.ThrowsAsync<ForbiddenException>(() => Complaints(f).CorrectPenaltyAsync(
            clerk, Fine, new CorrectPenaltyRequest(ComplaintOutcomes.Annul, null, "10/QĐ-HB", "Hủy"), default));
        await Assert.ThrowsAsync<NotFoundException>(() => Complaints(f).DecideAcceptanceAsync(
            otherWard, id, new ComplaintAcceptanceRequest(true, false, null), default));
        Assert.Empty(await Complaints(f).ListForWardAsync(otherWard, null, default));
        await Assert.ThrowsAsync<NotFoundException>(() => Complaints(f).GetForVendorAsync(11, id, default));
    }

    // ================================================================ two-step revocation

    [Fact]
    public async Task A_revocation_waits_for_the_explanation_then_frees_the_slot_and_keeps_the_settlement_it_was_decided_on()
    {
        using var f = await Fixture.Create();
        var today = await SeedRunningContract(f);
        var preview = await Revocations(f).PreviewAsync(f.Actor, RunningPermit, RevocationKinds.Violation, default);
        Assert.Equal((19, 1_000_000m, 500_000m), (preview.UnusedDays, preview.RentRefund, preview.DepositRefundEstimate));

        var id = (await Revocations(f).NoticeAsync(f.Actor, new NoticeRevocationRequest(RunningPermit, RevocationKinds.Violation,
            "Ba quyết định xử phạt trong 12 tháng.", "Điều 6 khoản 2 điểm c hợp đồng", RevocationTerms.Written, true), default)).Id!.Value;

        var early = await Assert.ThrowsAsync<DomainRuleException>(() => Revocations(f).DecideAsync(f.Actor, id, RevocationDecision, default));
        Assert.Contains("còn hạn giải trình", early.Message);
        await Assert.ThrowsAsync<ConflictException>(() => Revocations(f).NoticeAsync(f.Actor, new NoticeRevocationRequest(RunningPermit,
            RevocationKinds.Violation, "Lần hai", "Điều 6", RevocationTerms.Direct, false), default));
        await Assert.ThrowsAsync<DomainRuleException>(() => Complaints(f).FileAsync(10, 10, new FileComplaintRequest(
            ComplaintTargets.Revocation, id, "Tôi không đồng ý với thông báo thu hồi.", ComplaintOutcomes.Annul, null, null, true), default));

        await Revocations(f).ExplainAsync(10, 10, id, "Tôi đã dọn hàng vào trong ô và cam kết không tái phạm.", default);
        await Assert.ThrowsAsync<ConflictException>(() => Revocations(f).ExplainAsync(10, 10, id, "Lần hai", default));
        await Revocations(f).DecideAsync(f.Actor, id, RevocationDecision, default);

        using var read = f.NewDb();
        var revocation = await read.PermitRevocations.SingleAsync();
        Assert.Equal(RevocationStatuses.Decided, revocation.revocation_status);
        Assert.Equal(19, revocation.unused_days);
        Assert.Equal(1_000_000m, revocation.rent_refund_amount);
        Assert.Equal(500_000m, revocation.deposit_paid);
        Assert.Equal(0m, revocation.outstanding_fees);
        Assert.Equal(RevocationTerms.ExplanationDue(today, RevocationTerms.Written), revocation.explanation_due_on);
        Assert.Equal(RevocationTerms.HandoverDue(today), revocation.handover_due_on);
        Assert.Equal(RevocationTerms.DepositRefundDue(today), revocation.deposit_refund_due_on);
        Assert.Equal(("Cán bộ phường", "Chủ tịch UBND Phường"), (revocation.signer_name, revocation.signer_title));
        Assert.Equal(PermitStatuses.Revoked, (await read.DigitalPermits.SingleAsync()).permit_status);
        Assert.Equal(ContractStatuses.Revoked, (await read.RentalContracts.SingleAsync()).contract_status);
        Assert.Equal(SlotStatuses.Available, (await read.SidewalkSlots.SingleAsync(s => s.slot_id == 100)).slot_status);

        var dto = await Revocations(f).GetForWardAsync(f.Actor, id, default);
        Assert.True(dto.Settlement.Frozen);
        Assert.Equal(500_000m, dto.Settlement.DepositRefundEstimate);
        Assert.Single(await Revocations(f).ListForVendorAsync(10, default));
        Assert.Empty(await Revocations(f).ListForVendorAsync(11, default));
    }

    [Fact]
    public async Task A_withdrawn_notice_revokes_nothing_and_cannot_be_decided()
    {
        using var f = await Fixture.Create();
        await SeedRunningContract(f);
        var id = (await Revocations(f).NoticeAsync(f.Actor, new NoticeRevocationRequest(RunningPermit, RevocationKinds.Violation,
            "Lấn vỉa hè nhiều lần.", "Điều 6 khoản 2 hợp đồng", RevocationTerms.Direct, false), default)).Id!.Value;

        await Revocations(f).WithdrawAsync(f.Actor, id, "Hộ kinh doanh đã khắc phục.", default);

        await Assert.ThrowsAsync<ConflictException>(() => Revocations(f).DecideAsync(f.Actor, id, RevocationDecision, default));
        await Assert.ThrowsAsync<ConflictException>(() => Revocations(f).ExplainAsync(10, 10, id, "Giải trình muộn.", default));
        using var read = f.NewDb();
        Assert.Equal(RevocationStatuses.Withdrawn, (await read.PermitRevocations.SingleAsync()).revocation_status);
        Assert.Equal(PermitStatuses.Active, (await read.DigitalPermits.SingleAsync()).permit_status);
        // A new notice may follow once the first is closed.
        await Revocations(f).NoticeAsync(f.Actor, new NoticeRevocationRequest(RunningPermit, RevocationKinds.Violation,
            "Tái phạm sau khi rút thông báo.", "Điều 6 khoản 2 hợp đồng", RevocationTerms.Direct, false), default);
    }

    [Fact]
    public async Task A_revocation_for_the_public_interest_waits_thirty_days_unless_urgent_and_refunds_the_unused_days()
    {
        using var f = await Fixture.Create();
        await SeedRunningContract(f);
        var id = (await Revocations(f).NoticeAsync(f.Actor, new NoticeRevocationRequest(RunningPermit, RevocationKinds.PublicInterest,
            "Thi công cải tạo vỉa hè.", "Kế hoạch chỉnh trang đô thị của phường", RevocationTerms.Written, false), default)).Id!.Value;
        await Revocations(f).ExplainAsync(10, 10, id, "Đề nghị bố trí ô khác gần đó.", default);

        var refused = await Assert.ThrowsAsync<DomainRuleException>(() => Revocations(f).DecideAsync(f.Actor, id, RevocationDecision, default));
        Assert.Contains("30 ngày", refused.Message);
        await Revocations(f).DecideAsync(f.Actor, id,
            RevocationDecision with { UrgentReason = "Sự cố sụt lún vỉa hè, phải rào chắn ngay." }, default);

        using var read = f.NewDb();
        var revocation = await read.PermitRevocations.SingleAsync();
        // The period paid ahead, and 19 of the 30 days of the current one.
        Assert.Equal(1_633_333m, revocation.rent_refund_amount);
        Assert.NotNull(revocation.urgent_reason);
    }

    [Fact]
    public async Task A_complaint_decision_that_annuls_a_revocation_gives_the_slot_back_and_reopens_the_periods_to_come()
    {
        using var f = await Fixture.Create();
        var today = await SeedRunningContract(f, thirdStatus: FeeItemStatuses.Pending);
        var revocationId = await RevokeInTwoSteps(f, RunningPermit, "Ba quyết định xử phạt trong 12 tháng.");
        using (var sweep = f.NewDb())
        {
            // What the fee sweeper does to a period that never began.
            (await sweep.FeeScheduleItems.SingleAsync(i => i.fee_item_id == 33)).item_status = FeeItemStatuses.Cancelled;
            await sweep.SaveChangesAsync();
        }

        var target = (await Complaints(f).ListTargetsAsync(10, default)).Single(t => t.TargetType == ComplaintTargets.Revocation);
        Assert.True(target.CanComplain);
        await Assert.ThrowsAsync<DomainRuleException>(() => Complaints(f).FileAsync(10, 10, new FileComplaintRequest(
            ComplaintTargets.Revocation, revocationId, "Xin giảm.", ComplaintOutcomes.Amend, 100m, null, true), default));
        var id = (await Complaints(f).FileAsync(10, 10, new FileComplaintRequest(ComplaintTargets.Revocation, revocationId,
            "Hai trong ba quyết định đang được xem xét lại, chưa đủ ngưỡng thu hồi.", ComplaintOutcomes.Annul, null, null, true), default)).Id!.Value;
        await Assert.ThrowsAsync<ForbiddenException>(() => Complaints(f).SuspendExecutionAsync(
            f.Actor with { SanctionAuthorityTitle = null }, id, "x", default));
        await Complaints(f).DecideAcceptanceAsync(f.Actor, id, new ComplaintAcceptanceRequest(true, false, null), default);
        await Assert.ThrowsAsync<DomainRuleException>(() => Complaints(f).SuspendExecutionAsync(f.Actor, id, "11/QĐ-TĐC", default));
        await Assert.ThrowsAsync<DomainRuleException>(() => Complaints(f).ResolveAsync(f.Actor, id,
            new ResolveComplaintRequest(ComplaintOutcomes.Amended, "12/QĐ-GQKN", "Sửa", 1m), default));
        await Complaints(f).ResolveAsync(f.Actor, id,
            new ResolveComplaintRequest(ComplaintOutcomes.Annulled, "12/QĐ-GQKN", "Chưa đủ ngưỡng thu hồi khi ra quyết định.", null), default);

        using var read = f.NewDb();
        var revocation = await read.PermitRevocations.SingleAsync();
        Assert.Equal((RevocationStatuses.Annulled, true), (revocation.revocation_status, revocation.restored!.Value));
        var permit = await read.DigitalPermits.SingleAsync();
        Assert.Equal(PermitStatuses.Active, permit.permit_status);
        Assert.Null(permit.revoked_at);
        Assert.Equal(ContractStatuses.Active, (await read.RentalContracts.SingleAsync()).contract_status);
        Assert.Equal(SlotStatuses.Active, (await read.SidewalkSlots.SingleAsync(s => s.slot_id == 100)).slot_status);
        Assert.Equal(FeeItemStatuses.Pending, (await read.FeeScheduleItems.SingleAsync(i => i.fee_item_id == 33)).item_status);
        Assert.True(today <= (await read.FeeScheduleItems.SingleAsync(i => i.fee_item_id == 33)).due_date);
        Assert.Contains(await read.AuditLogs.Select(a => a.action).ToListAsync(), a => a == "PERMIT_REVOCATION_ANNULLED");
    }

    [Fact]
    public async Task A_revocation_annulled_after_the_slot_went_to_someone_else_refunds_the_unused_days_instead()
    {
        using var f = await Fixture.Create();
        var today = await SeedRunningContract(f);
        var revocationId = await RevokeInTwoSteps(f, RunningPermit, "Ba quyết định xử phạt trong 12 tháng.");
        using (var relet = f.NewDb())
        {
            relet.RentalApplications.Add(new RentalApplication
            {
                application_id = 3, registration_id = 2, slot_id = 100, application_method = "MANUAL_SELECTED", application_status = "APPROVED", requested_term_days = 30,
            });
            relet.RentalContracts.Add(new RentalContract
            {
                contract_id = 921, application_id = 3, slot_id = 100, vendor_id = 11, start_date = today, end_date = today.AddDays(30),
                contract_status = ContractStatuses.Active, created_at = DateTime.UtcNow,
            });
            await relet.SaveChangesAsync();
        }

        var id = (await Complaints(f).FileAsync(10, 10, new FileComplaintRequest(ComplaintTargets.Revocation, revocationId,
            "Quyết định thu hồi dựa trên quyết định xử phạt đã bị hủy.", ComplaintOutcomes.Annul, null, null, true), default)).Id!.Value;
        await Complaints(f).DecideAcceptanceAsync(f.Actor, id, new ComplaintAcceptanceRequest(true, false, null), default);
        await Complaints(f).ResolveAsync(f.Actor, id,
            new ResolveComplaintRequest(ComplaintOutcomes.Annulled, "13/QĐ-GQKN", "Căn cứ thu hồi không còn.", null), default);

        using (var read = f.NewDb())
        {
            var revocation = await read.PermitRevocations.SingleAsync();
            Assert.Equal((RevocationStatuses.Annulled, false), (revocation.revocation_status, revocation.restored!.Value));
            // Not at fault after all: the unused 19 of 30 days come back with the period paid ahead.
            Assert.Equal(1_633_333m, revocation.rent_refund_amount);
            Assert.Equal(PermitStatuses.Revoked, (await read.DigitalPermits.SingleAsync()).permit_status);
        }

        await Revocations(f).RecordRentRefundAsync(f.Actor, revocationId, "UNC-0001", default);
        await Assert.ThrowsAsync<ConflictException>(() => Revocations(f).RecordRentRefundAsync(f.Actor, revocationId, "UNC-0002", default));
        using var verify = f.NewDb();
        Assert.Equal("UNC-0001", (await verify.PermitRevocations.SingleAsync()).rent_refund_reference);
    }

    [Fact]
    public async Task Only_the_person_with_sanction_authority_notices_or_decides_a_revocation()
    {
        using var f = await Fixture.Create();
        await SeedRunningContract(f);
        var clerk = f.Actor with { SanctionAuthorityTitle = null };
        var request = new NoticeRevocationRequest(RunningPermit, RevocationKinds.Violation, "Lấn vỉa hè.", "Điều 6", RevocationTerms.Direct, false);

        await Assert.ThrowsAsync<ForbiddenException>(() => Revocations(f).NoticeAsync(clerk, request, default));
        await Assert.ThrowsAsync<NotFoundException>(() => Revocations(f).NoticeAsync(new WardActor(2, 2, "Cán bộ 2", "Chủ tịch"), request, default));
        var id = (await Revocations(f).NoticeAsync(f.Actor, request, default)).Id!.Value;
        await Assert.ThrowsAsync<ForbiddenException>(() => Revocations(f).DecideAsync(clerk, id, RevocationDecision, default));
        await Assert.ThrowsAsync<ForbiddenException>(() => Revocations(f).WithdrawAsync(clerk, id, "Rút", default));
        await Assert.ThrowsAsync<NotFoundException>(() => Revocations(f).ExplainAsync(11, 11, id, "Không phải của tôi.", default));
    }
}
