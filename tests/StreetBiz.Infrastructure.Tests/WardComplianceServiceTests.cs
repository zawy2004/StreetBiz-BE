using DocumentFormat.OpenXml.Packaging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Common;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Security;
using StreetBiz.Infrastructure.Services;
using StreetBiz.Infrastructure.Services.Documents;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// A prior draft of WardComplianceService approved rental applications with no
/// transaction at all, letting two officers double-book the same slot. These
/// tests exist specifically to guard against that regression.
/// </summary>
public sealed partial class WardComplianceServiceTests
{
    [Fact]
    public async Task Concurrent_approvals_for_the_same_slot_only_one_succeeds()
    {
        using var f = await Fixture.Create();

        var t1 = f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);
        var t2 = f.NewService().DecideRentalApplicationAsync(
            f.Actor, 2, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);

        var results = await Task.WhenAll(t1.ContinueWith(TryUnwrap), t2.ContinueWith(TryUnwrap));

        Assert.Single(results, r => r.Ok);
        Assert.Single(results, r => !r.Ok);

        using var verify = f.NewDb();
        var activeContracts = await verify.RentalContracts
            .CountAsync(c => c.slot_id == 100 && c.contract_status == "ACTIVE");
        Assert.Equal(1, activeContracts);

        static (bool Ok, Exception? Error) TryUnwrap(Task<WardRentalApplicationDetailDto> t) =>
            t.IsFaulted ? (false, t.Exception!.InnerException) : (true, null);
    }

    [Fact]
    public async Task A_decided_rental_application_cannot_be_decided_again_even_with_its_current_status()
    {
        using var f = await Fixture.Create();
        await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);
        await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 2, new WardRentalApplicationDecision("REJECT", "Ô đã có người thuê", "PENDING"), default);

        // A stale page sends the status it now shows: that matches, but the application is closed.
        await Assert.ThrowsAsync<ConflictException>(() => f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("REJECT", "Đổi ý", "APPROVED"), default));
        await Assert.ThrowsAsync<ConflictException>(() => f.NewService().DecideRentalApplicationAsync(
            f.Actor, 2, new WardRentalApplicationDecision("APPROVE", "Đổi ý", "REJECTED"), default));

        using var verify = f.NewDb();
        Assert.Equal("APPROVED", (await verify.RentalApplications.SingleAsync(a => a.application_id == 1)).application_status);
        Assert.Equal("REJECTED", (await verify.RentalApplications.SingleAsync(a => a.application_id == 2)).application_status);
        Assert.Equal(1, await verify.RentalContracts.CountAsync(c => c.slot_id == 100 && c.contract_status == "ACTIVE"));
    }

    [Fact]
    public async Task An_event_zones_rental_application_is_blocked_once_the_term_outruns_the_event()
    {
        using var f = await Fixture.Create();
        using (var setup = f.NewDb())
        {
            var zone = await setup.PricingZones.SingleAsync(z => z.zone_id == 1);
            zone.rental_mode = "EVENT";
            zone.event_start_date = DateOnly.FromDateTime(DateTime.UtcNow);
            zone.event_end_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5); // application_id=1 requests 30 days
            await setup.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() =>
            f.NewService().DecideRentalApplicationAsync(
                f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default));
        Assert.Contains("sự kiện", ex.Message);

        var detail = await f.NewService().GetRentalApplicationDetailAsync(f.Actor, 2, default);
        Assert.Contains(detail.Blockers, b => b.Contains("sự kiện"));
    }

    [Fact]
    public async Task Sanction_amount_always_comes_from_the_wards_own_schedule_row()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            ContractId: null, SlotId: 100, VendorId: 10,
            ViolationType: "UNAUTHORIZED_BUSINESS_USE", Description: "Bày bán ngoài ranh giới ô", EvidenceUrl: null), default);

        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var result = await service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(
                PenaltyScheduleId: 1, DecisionNumber: "QD-2026-001", Notes: null), default);

        // 2,500,000 is the seeded PenaltyFeeSchedules amount -- must match exactly,
        // regardless of anything an AI legal-suggestion call might have proposed.
        Assert.Equal(2500000m, result.PenaltyAmount);
        Assert.Equal("QD-2026-001", result.SanctionDecisionNumber);
        // Signer comes from the authenticated actor's own account, never from the request.
        Assert.Equal("Cán bộ phường", result.SignerName);
        Assert.Equal("Chủ tịch UBND Phường", result.SignerTitle);
    }

    [Fact]
    public async Task The_officer_may_move_the_fine_inside_the_legal_bracket_with_a_reason_and_nowhere_else()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        using (var seed = f.NewDb())
        {
            var schedule = await seed.PenaltyFeeSchedules.SingleAsync(s => s.penalty_schedule_id == 1);
            schedule.legal_basis = "Nghị định 168/2024/NĐ-CP: hành vi (khung 2.000.000 - 3.000.000đ)";
            await seed.SaveChangesAsync();
        }

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            ContractId: null, SlotId: 100, VendorId: 10,
            ViolationType: "UNAUTHORIZED_BUSINESS_USE", Description: "Bày bán ngoài ranh giới ô", EvidenceUrl: null), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var outside = await Assert.ThrowsAsync<WardException>(() => service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-1", null, AmountOverride: 3_500_000, AmountReason: "Tái phạm"), default));
        Assert.Equal("amount_outside_bracket", outside.Code);

        var noReason = await Assert.ThrowsAsync<WardException>(() => service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-1", null, AmountOverride: 2_200_000), default));
        Assert.Equal("amount_reason_required", noReason.Code);

        var result = await service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-1", null, AmountOverride: 2_200_000, AmountReason: "Vi phạm lần đầu, tự khắc phục"),
            default);
        Assert.Equal(2_200_000m, result.PenaltyAmount);
    }

    [Fact]
    public async Task A_fine_cannot_be_moved_when_the_legal_basis_states_no_bracket()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            ContractId: null, SlotId: 100, VendorId: 10,
            ViolationType: "UNAUTHORIZED_BUSINESS_USE", Description: "Bày bán ngoài ranh giới ô", EvidenceUrl: null), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var error = await Assert.ThrowsAsync<WardException>(() => service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-2", null, AmountOverride: 2_000_000, AmountReason: "x"), default));

        Assert.Equal("no_legal_bracket", error.Code);
    }

    [Fact]
    public async Task Recording_a_violation_freezes_the_violators_identity_from_their_registration()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        var detail = await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            ContractId: null, SlotId: 100, VendorId: 10,
            ViolationType: "UNAUTHORIZED_BUSINESS_USE", Description: "Bày bán ngoài ranh giới ô", EvidenceUrl: null), default);

        Assert.Equal("Chủ hộ A", detail.ViolatorFullName);
        Assert.Matches(@"^0001/BB-VPHC-\d{4}$", detail.BienBanSo); // first violation in the fixture's DB
        Assert.Equal("A-01 - Khu A", detail.PreparedLocation); // fixture's slot_code + zone_name, not typed by the officer

        using var read = f.NewDb();
        var stored = await read.Violations.SingleAsync();
        // registration_id 1 (fixture) has no owner_date_of_birth/id_number seeded -- confirms
        // these come from the registration row, not made up, and stay null when absent there.
        Assert.Null(stored.violator_date_of_birth);
        Assert.Null(stored.violator_id_number);
    }

    [Theory]
    // Recorded on Monday 12/10/2026 at 09:00 in Đà Nẵng. The day of the record is not counted and
    // the window runs to the end of its last working day (Điều 147-148 BLDS via Điều 8 Luật XLVPHC):
    // DIRECT = Tue + Wed, closing at 24:00 Wed 14/10; WRITTEN = 13, 14, 15, 16, 19, closing 24:00 Mon 19/10.
    [InlineData("DIRECT", "2026-10-14T17:00:00Z")]
    [InlineData("WRITTEN", "2026-10-19T17:00:00Z")]
    public async Task Explanation_deadline_runs_to_the_end_of_the_last_working_day(string method, string deadlineUtc)
    {
        using var f = await Fixture.Create();
        var service = f.NewService(clock: new FixedClock(new DateTimeOffset(2026, 10, 12, 2, 0, 0, TimeSpan.Zero)));
        var expectedDeadline = DateTime.Parse(deadlineUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);

        var detail = await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null,
            ExplanationRequired: true, ExplanationMethod: method), default);

        Assert.True(detail.ExplanationRequired);
        Assert.Equal(method, detail.ExplanationMethod);
        Assert.Equal(expectedDeadline, detail.ExplanationDeadlineAt);

        // The ward's only officer keeps the pending decision in their own list; the household is told its right.
        using var read = f.NewDb();
        var notices = await read.Notifications.Where(n => n.notification_type == "VIOLATION_RECORDED").ToListAsync();
        Assert.All(notices, n => Assert.Equal(("Violation", detail.ViolationId), (n.related_entity_type, n.related_entity_id!.Value)));
        Assert.Equal(2, notices.Count);
        Assert.Contains(notices, n => n.user_id == f.Actor.UserId && n.title == "Có biên bản vi phạm chờ ra quyết định");
        Assert.Contains(notices, n => n.user_id != f.Actor.UserId
            && n.body.Contains(method == "DIRECT" ? "hết ngày 14/10/2026" : "hết ngày 19/10/2026"));
    }

    [Fact]
    public async Task The_violation_list_filters_on_the_stage_it_shows_before_paging()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        for (var i = 0; i < 2; i++)
        {
            await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
                null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", $"Vi phạm {i}", null), default);
        }
        using var read = f.NewDb();
        var ids = await read.Violations.OrderBy(v => v.violation_id).Select(v => v.violation_id).ToListAsync();
        await service.SanctionViolationAsync(f.Actor, ids[0],
            new SanctionWardViolationRequest(1, "QD-2026-020", null), default);

        var pending = await service.ListViolationsAsync(f.Actor, "PENDING_SANCTION", 1, default);
        Assert.Equal([ids[1]], pending.Select(v => v.ViolationId));

        var decided = await service.ListViolationsAsync(f.Actor, "unpaid, paid,WAIVED,CANCELLED", 1, default);
        Assert.Equal([ids[0]], decided.Select(v => v.ViolationId));
        Assert.All(decided, v => Assert.Equal("UNPAID", v.Status));

        Assert.Empty(await service.ListViolationsAsync(f.Actor, "PAID", 1, default));
        Assert.Equal(2, (await service.ListViolationsAsync(f.Actor, null, 1, default)).Count);
        Assert.Equal(2, (await service.ListViolationsAsync(f.Actor, "PENDING_SANCTION,UNPAID", 1, default)).Count);
    }

    [Fact]
    public async Task Sanctioning_is_refused_while_the_explanation_window_is_still_open()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null,
            ExplanationRequired: true, ExplanationMethod: "WRITTEN"), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var ex = await Assert.ThrowsAsync<WardException>(() =>
            service.SanctionViolationAsync(f.Actor, violationId,
                new SanctionWardViolationRequest(1, "QD-2026-010", null), default));
        Assert.Equal("explanation_window_open", ex.Code);

        // Explicitly acknowledging early sanction overrides the block.
        var result = await service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-2026-010", null, AcknowledgeEarlySanction: true), default);
        Assert.Equal("QD-2026-010", result.SanctionDecisionNumber);
    }

    [Fact]
    public async Task Sanctioning_succeeds_once_the_violators_explanation_is_recorded()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null,
            ExplanationRequired: true, ExplanationMethod: "DIRECT"), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var explained = await service.RecordExplanationAsync(f.Actor, violationId,
            new RecordExplanationRequest("Tôi đã dọn dẹp ngay sau khi bị nhắc nhở."), default);
        Assert.NotNull(explained.ExplanationReceivedAt);

        var result = await service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-2026-011", null), default);
        Assert.Equal("QD-2026-011", result.SanctionDecisionNumber);
    }

    [Fact]
    public async Task Compliance_flag_is_off_when_the_ward_has_not_configured_a_policy()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;
        await service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-2026-100", null), default);

        var detail = await service.GetViolationDetailAsync(f.Actor, violationId, default);

        Assert.Null(detail.ComplianceFlag.ViolationThreshold);
        Assert.False(detail.ComplianceFlag.ViolationThresholdReached);
        Assert.False(detail.ComplianceFlag.HasOverduePenalty);
    }

    [Fact]
    public async Task Compliance_flag_only_reaches_threshold_once_enough_violations_are_sanctioned_in_window()
    {
        using var f = await Fixture.Create();
        using (var setup = f.NewDb())
        {
            setup.WardCompliancePolicies.Add(new WardCompliancePolicy
            {
                ward_unit_id = 1,
                ward_unit_type = "WARD",
                violation_threshold_count = 2,
                violation_window_days = 90,
                updated_by = f.Actor.UserId,
                updated_at = DateTime.UtcNow,
            });
            await setup.SaveChangesAsync();
        }
        var service = f.NewService();

        async Task<long> RecordAndSanction(string decisionNumber)
        {
            await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
                null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null), default);
            using var read = f.NewDb();
            var violationId = await read.Violations.OrderByDescending(v => v.violation_id)
                .Select(v => v.violation_id).FirstAsync();
            await service.SanctionViolationAsync(f.Actor, violationId,
                new SanctionWardViolationRequest(1, decisionNumber, null), default);
            return violationId;
        }

        var first = await RecordAndSanction("QD-2026-101");
        var firstDetail = await service.GetViolationDetailAsync(f.Actor, first, default);
        Assert.Equal(1, firstDetail.ComplianceFlag.SanctionedViolationCount);
        Assert.False(firstDetail.ComplianceFlag.ViolationThresholdReached);

        var second = await RecordAndSanction("QD-2026-102");
        var secondDetail = await service.GetViolationDetailAsync(f.Actor, second, default);
        Assert.Equal(2, secondDetail.ComplianceFlag.SanctionedViolationCount);
        Assert.Equal(2, secondDetail.ComplianceFlag.ViolationThreshold);
        Assert.True(secondDetail.ComplianceFlag.ViolationThresholdReached);
    }

    [Fact]
    public async Task Compliance_flag_reports_an_unpaid_penalty_only_once_it_is_past_the_ward_s_grace_period()
    {
        using var f = await Fixture.Create();
        using (var setup = f.NewDb())
        {
            setup.WardCompliancePolicies.Add(new WardCompliancePolicy
            {
                ward_unit_id = 1,
                ward_unit_type = "WARD",
                unpaid_penalty_grace_days = 5,
                updated_by = f.Actor.UserId,
                updated_at = DateTime.UtcNow,
            });
            await setup.SaveChangesAsync();
        }
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;
        await service.SanctionViolationAsync(f.Actor, violationId,
            new SanctionWardViolationRequest(1, "QD-2026-110", null), default);

        var freshDetail = await service.GetViolationDetailAsync(f.Actor, violationId, default);
        Assert.False(freshDetail.ComplianceFlag.HasOverduePenalty);

        // Back-date the penalty past the 5-day grace period.
        using (var age = f.NewDb())
        {
            var penalty = await age.Penalties.SingleAsync(p => p.violation_id == violationId);
            penalty.created_at = DateTime.UtcNow.AddDays(-6);
            await age.SaveChangesAsync();
        }

        var overdueDetail = await service.GetViolationDetailAsync(f.Actor, violationId, default);
        Assert.True(overdueDetail.ComplianceFlag.HasOverduePenalty);
        Assert.True(overdueDetail.ComplianceFlag.OverduePenaltyDays >= 5);
    }

    [Fact]
    public async Task Approving_an_application_bills_exactly_what_the_vendor_was_quoted()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            var zone = await seed.PricingZones.SingleAsync(z => z.zone_id == 1);
            zone.price_display_unit = "MONTH";
            zone.price_per_month = 1_000_000;
            zone.price_per_day = 33_333;
            zone.quarter_discount_percent = 10;
            seed.ZoneFeeComponents.AddRange(
                new ZoneFeeComponent { zone_id = 1, component_name = "Phí vệ sinh", calc_basis = "PER_DAY", unit_amount = 3_000, sort_order = 0 },
                new ZoneFeeComponent { zone_id = 1, component_name = "Phí hồ sơ", calc_basis = "ONE_TIME", unit_amount = 150_000, sort_order = 1 },
                new ZoneFeeComponent { zone_id = 1, component_name = "Tiền đặt cọc", calc_basis = "DEPOSIT", unit_amount = 500_000, sort_order = 2 });
            var app = await seed.RentalApplications.SingleAsync(a => a.application_id == 1);
            app.requested_term_days = 90;
            await seed.SaveChangesAsync();
        }

        await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);

        using var verify = f.NewDb();
        var contract = await verify.RentalContracts.SingleAsync();
        // Inclusive end date: 90 days run start .. start+89.
        Assert.Equal(contract.start_date.AddDays(89), contract.end_date);

        var schedule = await verify.FeeSchedules.Include(fs => fs.FeeScheduleItems)
            .SingleAsync(fs => fs.contract_id == contract.contract_id);
        // 3 x 1 000 000 - 10% + 90 x 3 000 + 150 000 + 500 000 deposit -- not 90 x 33 333.
        Assert.Equal(3_620_000, schedule.total_amount);
        Assert.Equal(3, schedule.FeeScheduleItems.Count);
        Assert.Equal(schedule.total_amount, schedule.FeeScheduleItems.Sum(i => i.amount));
    }

    [Fact]
    public async Task Revoking_a_permit_from_the_compliance_banner_is_tagged_in_the_audit_log()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        await service.DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);

        long permitId;
        using (var read = f.NewDb())
        {
            permitId = await read.DigitalPermits.Select(p => p.permit_id).SingleAsync();
        }

        var revocationId = await RevokeInTwoSteps(f, permitId, "Đủ 3 lần vi phạm", basedOnThreshold: true);

        using var verify = f.NewDb();
        var auditDetails = await verify.AuditLogs
            .Where(a => a.entity_type == "PermitRevocation" && a.entity_id == revocationId && a.action == "PERMIT_REVOKED")
            .Select(a => a.details).SingleAsync();
        Assert.Contains("đạt ngưỡng vi phạm", auditDetails);
    }

    [Theory]
    [InlineData("REVOKE")]
    [InlineData("revoke")]
    public async Task A_permit_is_never_revoked_in_one_step(string action)
    {
        using var f = await Fixture.Create();
        await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);
        long permitId;
        using (var read = f.NewDb())
        {
            permitId = await read.DigitalPermits.Select(p => p.permit_id).SingleAsync();
        }

        var refused = await Assert.ThrowsAsync<DomainRuleException>(() => f.NewService().ExecutePermitActionAsync(
            f.Actor, permitId, new WardPermitActionRequest(action, "Vi phạm nghiêm trọng"), default));

        Assert.Contains("giải trình", refused.Message);
        using var verify = f.NewDb();
        Assert.Equal(PermitStatuses.Active, (await verify.DigitalPermits.SingleAsync()).permit_status);
    }

    /// <summary>Revokes a permit the only way it can be: a notice, the vendor's explanation, then the decision.</summary>
    private static async Task<long> RevokeInTwoSteps(Fixture f, long permitId, string grounds, bool basedOnThreshold = false)
    {
        long revocationId;
        using (var db = f.NewDb())
        {
            var notice = await new PermitRevocationService(db, TimeProvider.System).NoticeAsync(f.Actor,
                new NoticeRevocationRequest(permitId, RevocationKinds.Violation, grounds, "Điều 6.2 hợp đồng thuê ô",
                    RevocationTerms.Written, basedOnThreshold), default);
            revocationId = notice.Id!.Value;
        }

        using (var db = f.NewDb())
        {
            var vendor = await db.DigitalPermits.Where(p => p.permit_id == permitId)
                .Select(p => new { p.contract.vendor_id, p.contract.vendor.user_id }).SingleAsync();
            await new PermitRevocationService(db, TimeProvider.System).ExplainAsync(
                vendor.vendor_id, vendor.user_id, revocationId, "Tôi đã khắc phục, xin không thu hồi.", default);
        }

        using (var db = f.NewDb())
        {
            await new PermitRevocationService(db, TimeProvider.System).DecideAsync(f.Actor, revocationId,
                new DecideRevocationRequest("QĐ-TH/01", "Giải trình không có căn cứ để giữ giấy phép.", null), default);
        }

        return revocationId;
    }

    [Fact]
    public async Task Generating_the_bien_ban_document_produces_a_valid_docx_containing_the_recorded_data()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Bày bán ngoài ranh giới ô", null,
            WitnessName: "Nguyễn Văn Chứng", WitnessRole: "WITNESS",
            ExplanationRequired: true, ExplanationMethod: "WRITTEN"), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var doc = await service.GenerateViolationDocumentAsync(f.Actor, violationId, default);

        Assert.NotEmpty(doc.Content);
        Assert.EndsWith(".docx", doc.FileName);

        using var stream = new MemoryStream(doc.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("BIÊN BẢN VI PHẠM HÀNH CHÍNH", text);
        Assert.Contains("Chủ hộ A", text); // violator snapshot, frozen from the registration
        Assert.Contains("Nguyễn Văn Chứng", text);
        Assert.Contains("Bày bán ngoài ranh giới ô", text);
    }

    [Fact]
    public async Task The_penalty_decision_follows_form_02_and_needs_a_decision_number()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Bày bán ngoài ranh giới ô", null), default);
        long violationId;
        using (var read = f.NewDb()) violationId = (await read.Violations.SingleAsync()).violation_id;

        await Assert.ThrowsAnyAsync<Exception>(() => service.GeneratePenaltyDecisionDocumentAsync(f.Actor, violationId, default));

        using (var seed = f.NewDb())
        {
            seed.Penalties.Add(new Penalty
            {
                violation_id = violationId,
                penalty_schedule_id = 1,
                amount = 2500000,
                penalty_status = "UNPAID",
                decision_number = "07/QĐ-XPHC",
                signer_name = "Nguyễn Văn Ký",
                signer_title = "Chủ tịch",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var doc = await service.GeneratePenaltyDecisionDocumentAsync(f.Actor, violationId, default);

        Assert.Equal("QD_XuPhat_07-QĐ-XPHC.docx", doc.FileName);
        using var stream = new MemoryStream(doc.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        foreach (var item in new[]
                 {
                     "CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", "Số: 07/QĐ-XPHC", "QUYẾT ĐỊNH", "Xử phạt vi phạm hành chính",
                     "Căn cứ Điều 57, Điều 68, Điều 70, Điều 78", "Điều 1.", "Điều 2.", "Điều 3.", "Nơi nhận:",
                     "Nguyễn Văn Ký", "Chủ hộ A", "2.500.000"
                 })
        {
            Assert.Contains(item, text);
        }
    }

    [Fact]
    public async Task The_bien_ban_follows_form_01_item_by_item()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Bày bán ngoài ranh giới ô", null), default);
        long violationId;
        using (var read = f.NewDb()) violationId = (await read.Violations.SingleAsync()).violation_id;

        var doc = await service.GenerateViolationDocumentAsync(f.Actor, violationId, default);

        using var stream = new MemoryStream(doc.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        string[] items =
        [
            "Mẫu biên bản số 01", "CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", "BIÊN BẢN VI PHẠM HÀNH CHÍNH", "Căn cứ:",
            "1. Người có thẩm quyền lập biên bản:", "2. Với sự chứng kiến của:", "3. Người phiên dịch:",
            "Tiến hành lập biên bản vi phạm hành chính đối với ông (bà) có tên sau đây:",
            "2. Đã có các hành vi vi phạm hành chính:", "3. Quy định tại:", "4. Cá nhân/tổ chức bị thiệt hại (nếu có):",
            "5. Ý kiến trình bày của cá nhân vi phạm:", "6. Ý kiến trình bày của đại diện chính quyền, người chứng kiến (nếu có):",
            "7. Ý kiến trình bày của cá nhân/tổ chức bị thiệt hại (nếu có):",
            "8. Chúng tôi đã yêu cầu cá nhân vi phạm chấm dứt ngay hành vi vi phạm.",
            "9. Các biện pháp ngăn chặn và bảo đảm xử lý vi phạm hành chính được áp dụng, gồm:",
            "10. Quyền và thời hạn giải trình:", "11. Yêu cầu ông (bà)", "Biên bản lập xong hồi",
            "CÁ NHÂN/NGƯỜI ĐẠI DIỆN CỦA TỔ CHỨC VI PHẠM", "NGƯỜI LẬP BIÊN BẢN", "ĐẠI DIỆN CHÍNH QUYỀN",
            "NGƯỜI PHIÊN DỊCH", "NGƯỜI CHỨNG KIẾN", "NGƯỜI NHẬN BIÊN BẢN",
        ];
        var at = 0;
        foreach (var item in items)
        {
            var next = text.IndexOf(item, at, StringComparison.Ordinal);
            Assert.True(next >= 0, $"Missing or out of order: {item}");
            at = next + item.Length;
        }
        Assert.Contains("Kết quả tuần tra, kiểm tra thực tế tại hiện trường", text);

        // Thể thức: A4, Times New Roman 13.
        var size = word.MainDocumentPart.Document.Body.Elements<DocumentFormat.OpenXml.Wordprocessing.SectionProperties>().Single().GetFirstChild<DocumentFormat.OpenXml.Wordprocessing.PageSize>()!;
        Assert.Equal((11906U, 16838U), (size.Width!.Value, size.Height!.Value));
        var defaults = word.MainDocumentPart.StyleDefinitionsPart!.Styles!.DocDefaults!.RunPropertiesDefault!.RunPropertiesBaseStyle!;
        Assert.Equal("Times New Roman", defaults.RunFonts!.Ascii!.Value);
        Assert.Equal("26", defaults.FontSize!.Val!.Value);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("pdf")]
    public async Task Generating_the_approved_registration_document_has_no_draft_watermark(string format)
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        // registration_id 1 is seeded APPROVED for ward 1 (Fixture.Create).
        var (content, fileName) = await service.GenerateEnrollmentDocumentAsync(f.Actor, 1, format, default);

        Assert.NotEmpty(content);
        Assert.EndsWith($".{format}", fileName);
        if (format == "docx")
        {
            using var stream = new MemoryStream(content);
            using var word = WordprocessingDocument.Open(stream, false);
            var text = word.MainDocumentPart!.Document!.Body!.InnerText;
            Assert.Contains("GIẤY ĐỀ NGHỊ ĐĂNG KÝ HỘ KINH DOANH", text);
            Assert.Contains("HỘ A", text); // display_name, in capitals as Mẫu số 1 asks
            Assert.Contains("Mẫu số 1", text); // petition header, not an agency letterhead
            Assert.DoesNotContain("BẢN NHÁP", text);
        }
        else
        {
            // PdfDocumentRenderer defaults to WinAnsi (cp1252) encoding, which silently drops
            // every Vietnamese diacritic ("Độc lập" renders as "c l p"). Rendering must use
            // Identity-H (Unicode) encoding instead -- see OfficialPdfBuilder.Render.
            var pdfText = System.Text.Encoding.Latin1.GetString(content);
            Assert.Contains("Identity-H", pdfText);
            Assert.DoesNotContain("WinAnsiEncoding", pdfText);
        }
    }

    [Fact]
    public async Task Generating_the_registration_document_for_an_unapproved_filing_is_watermarked_draft()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        // registration_id 2 is seeded SUBMITTED (not yet reviewed) for ward 1.
        var (content, _) = await service.GenerateEnrollmentDocumentAsync(f.Actor, 2, "docx", default);

        using var stream = new MemoryStream(content);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("BẢN NHÁP", text);
    }

    [Fact]
    public async Task Recording_an_explanation_when_none_was_required_is_refused()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var ex = await Assert.ThrowsAsync<WardException>(() =>
            service.RecordExplanationAsync(f.Actor, violationId, new RecordExplanationRequest("..."), default));
        Assert.Equal("explanation_not_required", ex.Code);
    }

    [Fact]
    public async Task Delivering_and_refusing_a_violation_record_are_tracked_separately()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var delivered = await service.DeliverViolationAsync(f.Actor, violationId,
            new DeliverViolationRequest("Chủ hộ A", Refused: false, RefusalReason: null), default);
        Assert.NotNull(delivered.DeliveredAt);
        Assert.Equal("Chủ hộ A", delivered.DeliveredToName);
        Assert.False(delivered.DeliveryRefused);

        var refused = await service.DeliverViolationAsync(f.Actor, violationId,
            new DeliverViolationRequest(null, Refused: true, RefusalReason: "Bỏ đi khỏi hiện trường"), default);
        Assert.True(refused.DeliveryRefused);
        Assert.Null(refused.DeliveredToName);
        Assert.Equal("Bỏ đi khỏi hiện trường", refused.DeliveryRefusalReason);
    }

    [Fact]
    public async Task An_officer_without_sanction_authority_cannot_sign()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        var noAuthority = new WardActor(f.Actor.UserId, f.Actor.WardId, f.Actor.Name, SanctionAuthorityTitle: null);

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            ContractId: null, SlotId: 100, VendorId: 10,
            ViolationType: "UNAUTHORIZED_BUSINESS_USE", Description: "Bày bán ngoài ranh giới ô", EvidenceUrl: null), default);
        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.SanctionViolationAsync(noAuthority, violationId,
                new SanctionWardViolationRequest(PenaltyScheduleId: 1, DecisionNumber: "QD-2026-002", Notes: null), default));
        Assert.Contains("thẩm quyền", ex.Message);
    }

    [Fact]
    public async Task Sanctioning_with_another_wards_schedule_is_rejected()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null), default);

        using var read = f.NewDb();
        var violationId = (await read.Violations.SingleAsync()).violation_id;

        // penalty_schedule_id 2 belongs to ward 2, not ward 1 (f.Actor's ward).
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.SanctionViolationAsync(f.Actor, violationId,
                new SanctionWardViolationRequest(PenaltyScheduleId: 2, DecisionNumber: "QD-X", Notes: null), default));
    }

    [Fact]
    public async Task Other_ward_cannot_read_or_decide_on_this_wards_registration()
    {
        using var f = await Fixture.Create();
        var foreignActor = new WardActor(2, 2, "Cán bộ phường khác");
        var service = f.NewService();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetEnrollmentDetailAsync(foreignActor, 1, default));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.DecideEnrollmentAsync(foreignActor, 1,
                new WardEnrollmentDecision("APPROVE", "X", "SUBMITTED"), default));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GenerateEnrollmentDocumentAsync(foreignActor, 1, "docx", default));
    }

    [Fact]
    public async Task Approving_an_enrollment_without_manual_identity_verification_is_blocked()
    {
        // BR-41: AI-OCR (id_number/AiComplianceService) only reads and self-compares an
        // uploaded photo -- it never queries the national population database -- so it can
        // never by itself satisfy the KYC gate. Only ConfirmIdentityAsync can.
        using var f = await Fixture.Create();
        var service = f.NewService();

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() =>
            service.DecideEnrollmentAsync(f.Actor, 2,
                new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));

        Assert.Contains("đối chiếu CCCD", ex.Message);
    }

    [Fact]
    public async Task Confirming_identity_then_approving_succeeds_and_is_reflected_on_the_detail()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await GiveRequiredEvidence(f, registrationId: 2);
        var confirmed = await service.ConfirmIdentityAsync(f.Actor, 2,
            new ConfirmEnrollmentIdentity("Đối chiếu trực tiếp tại UBND phường ngày 20/09/2026"), default);
        Assert.True(confirmed.IdentityVerified);
        await service.RecordEnrollmentFeeAsync(f.Actor, 2, new RecordEnrollmentFee(true, null, null), default);

        var result = await service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default);

        // Bước 6: an approval goes to the tax office for the household business code first.
        Assert.Equal("AWAITING_TAX_CODE", result.Status);
        Assert.True(result.IdentityVerified);
    }

    [Fact]
    public async Task The_officer_records_the_id_number_from_the_original_cccd_when_the_file_has_none()
    {
        // A household that declined the AI scan reaches the ward with no number; the tax gateway needs one.
        using var f = await Fixture.Create();

        var confirmed = await f.NewService().ConfirmIdentityAsync(f.Actor, 2,
            new ConfirmEnrollmentIdentity("Đối chiếu CCCD gốc", "048090009999"), default);

        Assert.True(confirmed.IdentityVerified);
        using var db = f.NewDb();
        Assert.Equal("048090009999", (await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).id_number);
        Assert.True(await db.RegistrationIdentityClaims.AnyAsync(c => c.registration_id == 2 && c.id_number == "048090009999"));
        Assert.Contains("ghi số định danh", (await db.AuditLogs.SingleAsync(a => a.action == "ENROLLMENT_IDENTITY_VERIFIED")).details);
    }

    [Fact]
    public async Task The_officer_cannot_overwrite_a_different_number_already_on_the_file()
    {
        using var f = await Fixture.Create();
        await SetRegistration(f, 2, r => r.id_number = "048090001111");
        var service = f.NewService();

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() => service.ConfirmIdentityAsync(f.Actor, 2,
            new ConfirmEnrollmentIdentity("Đối chiếu CCCD gốc", "048090002222"), default));
        Assert.Contains("HKD-01", ex.Message);

        // The same number simply confirms.
        var confirmed = await service.ConfirmIdentityAsync(f.Actor, 2,
            new ConfirmEnrollmentIdentity("Đối chiếu CCCD gốc", "048090001111"), default);
        Assert.True(confirmed.IdentityVerified);
    }

    [Fact]
    public async Task A_recorded_number_already_held_by_another_live_household_is_refused_and_nothing_is_kept()
    {
        // BR-06: one live household per person.
        using var f = await Fixture.Create();
        using (var db = f.NewDb())
        {
            db.RegistrationIdentityClaims.Add(new RegistrationIdentityClaim { registration_id = 1, id_number = "048090001234" });
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<ConflictException>(() => f.NewService().ConfirmIdentityAsync(f.Actor, 2,
            new ConfirmEnrollmentIdentity("Đối chiếu CCCD gốc", "048090001234"), default));

        using var read = f.NewDb();
        var reg = await read.BusinessRegistrations.SingleAsync(r => r.registration_id == 2);
        Assert.Null(reg.id_number);
        Assert.Null(reg.identity_verified_at);
        Assert.False(await read.RegistrationIdentityClaims.AnyAsync(c => c.registration_id == 2));
    }

    private static async Task ShareOneCccd(Fixture f, string otherStatus)
    {
        // Registration 1 (vendor 10) is headed by the person who is a member of registration 2 (vendor 11).
        using var db = f.NewDb();
        var other = await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 1);
        other.id_number = "048090001234";
        other.registration_status = otherStatus;
        db.BusinessRegistrationHouseholdMembers.Add(new BusinessRegistrationHouseholdMember
        {
            registration_id = 2, full_name = "Thành viên", id_number = "048090001234", created_at = DateTime.UtcNow,
        });
        // A member registering together also brings the household documents (BR-07), so only the
        // one-household-per-person rule is left to decide.
        foreach (var type in new[] { "HOUSEHOLD_MEMBER_ID", "HOUSEHOLD_MEETING_MINUTES", "HOUSEHOLD_AUTHORIZATION" })
        {
            db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = 2, evidence_type = type, file_url = $"/uploads/2-{type}.pdf", uploaded_at = DateTime.UtcNow,
            });
        }

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Approving_is_refused_when_a_person_on_the_file_already_stands_in_another_accounts_approved_household()
    {
        using var f = await Fixture.Create();
        await ShareOneCccd(f, "APPROVED");
        await GiveRequiredEvidence(f, registrationId: 2);
        var service = f.NewService();
        await service.ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);
        await service.RecordEnrollmentFeeAsync(f.Actor, 2, new RecordEnrollmentFee(true, null, null), default);

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));

        Assert.Contains("01 hộ kinh doanh", ex.Message);
        Assert.Contains("#1", ex.Message);
        using var read = f.NewDb();
        Assert.Equal("SUBMITTED", (await read.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).registration_status);
    }

    [Fact]
    public async Task A_file_still_waiting_with_the_same_cccd_blocks_the_approval()
    {
        // BR-06 (Nghị định 168/2025): every live file -- not only an approved one -- holds its people,
        // so a second file naming the same CCCD cannot be approved while the first is still waiting.
        using var f = await Fixture.Create();
        await ShareOneCccd(f, "SUBMITTED");
        await GiveRequiredEvidence(f, registrationId: 2);
        var service = f.NewService();
        await service.ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);
        await service.RecordEnrollmentFeeAsync(f.Actor, 2, new RecordEnrollmentFee(true, null, null), default);

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));

        Assert.StartsWith("HKD-03", error.Message);
        using var db = f.NewDb();
        Assert.Equal("SUBMITTED", (await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).registration_status);
    }

    [Fact]
    public async Task Document_check_refuses_honestly_without_separate_biometric_consent()
    {
        // Luat Bao ve du lieu ca nhan 2025 / Nghi dinh 356/2025/ND-CP requires biometric-data
        // consent to be a separate, explicit action. Registration 1 in the fixture has none.
        using var f = await Fixture.Create();
        var service = f.NewService();

        var result = await service.ReRunDocumentCheckAsync(f.Actor, 1, default);

        Assert.False(result.IsAiGenerated);
        Assert.True(result.NeedsManualVerification);
        Assert.Contains(result.Discrepancies, d => d.Contains("sinh trắc học"));
    }

    [Fact]
    public async Task Opening_an_enrollment_never_calls_the_ai_provider()
    {
        // Opening a record used to run OCR + compare on every view: 4-45 s per open when the
        // provider was slow or out of quota. Now only the officer's explicit re-run calls it.
        using var f = await Fixture.Create();
        await GiveConsentAndIdPhoto(f, registrationId: 2);
        var ai = new CountingAiComplianceService();

        var notRunYet = await f.NewService(ai).GetEnrollmentDetailAsync(f.Actor, 2, default);
        Assert.Null(notRunYet.AiCheck);
        Assert.Equal(0, ai.Extractions);

        var run = await f.NewService(ai).ReRunDocumentCheckAsync(f.Actor, 2, default);
        Assert.True(run.IsAiGenerated);

        var stored = await f.NewService(ai).GetEnrollmentDetailAsync(f.Actor, 2, default);
        var again = await f.NewService(ai).GetEnrollmentDetailAsync(f.Actor, 2, default);
        Assert.Equal(1, ai.Extractions);
        Assert.Equal(1, ai.Comparisons);
        Assert.Equal(run.Summary, stored.AiCheck!.Summary);
        Assert.Equal(run.Summary, again.AiCheck!.Summary);
    }

    [Fact]
    public async Task Evidence_reaches_the_officer_with_its_vietnamese_name_not_the_database_code()
    {
        using var f = await Fixture.Create();
        await GiveConsentAndIdPhoto(f, registrationId: 2);
        using (var db = f.NewDb())
        {
            db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = 2,
                evidence_type = "IDENTITY_DOCUMENT_BACK",
                file_url = "/uploads/cccd-back.jpg",
                uploaded_at = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var detail = await f.NewService(new CountingAiComplianceService()).GetEnrollmentDetailAsync(f.Actor, 2, default);

        Assert.Equal(
            new[] { ("IDENTITY_DOCUMENT", "CCCD mặt trước"), ("IDENTITY_DOCUMENT_BACK", "CCCD mặt sau") },
            detail.Evidence.Select(e => (e.Type, e.Label)).OrderBy(x => x.Type));
    }

    [Fact]
    public async Task Changed_evidence_hides_the_stale_check_until_it_is_run_again()
    {
        using var f = await Fixture.Create();
        await GiveConsentAndIdPhoto(f, registrationId: 2);
        var ai = new CountingAiComplianceService();
        await f.NewService(ai).ReRunDocumentCheckAsync(f.Actor, 2, default);

        using (var db = f.NewDb())
        {
            (await db.RegistrationEvidences.SingleAsync(e => e.registration_id == 2)).file_url = "/uploads/cccd-new.jpg";
            await db.SaveChangesAsync();
        }

        var afterChange = await f.NewService(ai).GetEnrollmentDetailAsync(f.Actor, 2, default);
        Assert.Null(afterChange.AiCheck);
        Assert.Equal(1, ai.Comparisons);

        await f.NewService(ai).ReRunDocumentCheckAsync(f.Actor, 2, default);
        Assert.Equal(2, ai.Comparisons);
    }

    [Fact]
    public async Task Opening_still_shows_the_consent_refusal_without_calling_the_provider()
    {
        // Registration 1 in the fixture has no separate biometric consent.
        using var f = await Fixture.Create();
        var ai = new CountingAiComplianceService();

        var detail = await f.NewService(ai).GetEnrollmentDetailAsync(f.Actor, 1, default);

        Assert.NotNull(detail.AiCheck);
        Assert.False(detail.AiCheck!.IsAiGenerated);
        Assert.Contains(detail.AiCheck.Discrepancies, d => d.Contains("sinh trắc học"));
        Assert.Equal(0, ai.Extractions);
    }

    [Fact]
    public async Task A_failed_check_is_not_retried_for_ten_minutes_then_runs_again()
    {
        using var f = await Fixture.Create();
        await GiveConsentAndIdPhoto(f, registrationId: 2);
        var ai = new CountingAiComplianceService { ProviderDown = true };
        var start = new DateTimeOffset(2026, 10, 16, 2, 0, 0, TimeSpan.Zero); // 09:00 in Đà Nẵng

        var failed = await f.NewService(ai, new FixedClock(start)).ReRunDocumentCheckAsync(f.Actor, 2, default);
        Assert.False(failed.IsAiGenerated);
        Assert.Equal(1, ai.Comparisons);

        var blocked = await f.NewService(ai, new FixedClock(start.AddMinutes(5))).ReRunDocumentCheckAsync(f.Actor, 2, default);
        Assert.Equal(1, ai.Comparisons); // not sent to the provider again
        Assert.Contains("09:00", blocked.Summary);
        Assert.Contains("09:10", blocked.Summary);

        await f.NewService(ai, new FixedClock(start.AddMinutes(11))).ReRunDocumentCheckAsync(f.Actor, 2, default);
        Assert.Equal(2, ai.Comparisons);

        using var db = f.NewDb();
        Assert.Null((await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).ai_check_result);
    }

    [Fact]
    public async Task A_check_that_runs_past_its_time_budget_answers_check_by_hand()
    {
        using var f = await Fixture.Create();
        await GiveConsentAndIdPhoto(f, registrationId: 2);
        var service = f.NewService(new HangingAiComplianceService());

        var started = DateTime.UtcNow;
        var result = await service.ReRunDocumentCheckAsync(f.Actor, 2, default);

        Assert.False(result.IsAiGenerated);
        Assert.True(result.NeedsManualVerification);
        Assert.Contains("30 giây", result.Summary);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(40));
    }

    [Fact]
    public async Task Approving_without_the_required_documents_is_refused()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        await service.ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));

        Assert.Contains("CCCD mặt trước", ex.Message);
    }

    [Fact]
    public async Task Approving_a_household_registered_by_several_members_needs_their_documents()
    {
        using var f = await Fixture.Create();
        await GiveRequiredEvidence(f, registrationId: 2);
        using (var db = f.NewDb())
        {
            db.BusinessRegistrationHouseholdMembers.Add(new BusinessRegistrationHouseholdMember
            {
                registration_id = 2, full_name = "Thành viên", id_number = "048090001234", created_at = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var service = f.NewService();
        await service.ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);
        await service.RecordEnrollmentFeeAsync(f.Actor, 2, new RecordEnrollmentFee(true, null, null), default);

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));
        Assert.Contains("Giấy tờ pháp lý của thành viên hộ gia đình", ex.Message);

        using (var db = f.NewDb())
        {
            foreach (var type in new[] { "HOUSEHOLD_MEMBER_ID", "HOUSEHOLD_MEETING_MINUTES", "HOUSEHOLD_AUTHORIZATION" })
            {
                db.RegistrationEvidences.Add(new RegistrationEvidence
                {
                    registration_id = 2, evidence_type = type, file_url = $"/uploads/2-{type}.pdf", uploaded_at = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync();
        }

        var approved = await f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default);
        Assert.Equal("AWAITING_TAX_CODE", approved.Status);
    }

    [Theory]
    [InlineData("WITHDRAWN")]
    [InlineData("REJECTED")]
    public async Task A_terminal_registration_cannot_be_approved_even_with_a_matching_expected_status(string status)
    {
        using var f = await Fixture.Create();
        using (var db = f.NewDb())
        {
            (await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).registration_status = status;
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<DomainRuleException>(() => f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", status), default));
    }

    [Fact]
    public async Task A_decision_cannot_be_flipped_after_the_fact()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        // Registration 1 is already APPROVED; rejecting it afterwards is not a legal move.
        await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 1,
            new WardEnrollmentDecision("REJECT", "Đổi ý", "APPROVED"), default));
    }

    [Fact]
    public async Task Claiming_moves_a_submitted_file_into_review_and_is_idempotent()
    {
        using var f = await Fixture.Create();

        var claimed = await f.NewService().ClaimEnrollmentAsync(f.Actor, 2, default);
        var again = await f.NewService().ClaimEnrollmentAsync(f.Actor, 2, default);

        Assert.Equal("UNDER_REVIEW", claimed.Status);
        Assert.Equal("UNDER_REVIEW", again.Status);

        // A decision must now be made against the new status.
        await GiveRequiredEvidence(f, registrationId: 2);
        await f.NewService().ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);
        var decided = await f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("REJECT", "Thiếu thông tin", "UNDER_REVIEW"), default);
        Assert.Equal("REJECTED", decided.Status);
    }

    // ---- WARD-06: request additional registration evidence ---------------------------------------

    [Fact]
    public async Task Asking_for_more_information_records_the_reason_notifies_the_vendor_and_is_audited()
    {
        using var f = await Fixture.Create();

        var result = await f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("MORE_INFO", "Bổ sung ảnh CCCD mặt sau rõ nét", "SUBMITTED"), default);

        Assert.Equal("MORE_INFORMATION_REQUIRED", result.Status);
        using var verify = f.NewDb();
        var reg = await verify.BusinessRegistrations.Include(r => r.vendor).SingleAsync(r => r.registration_id == 2);
        Assert.Equal("Bổ sung ảnh CCCD mặt sau rõ nét", reg.review_decision_reason);
        Assert.NotNull(reg.reviewed_at);
        var notice = await verify.Notifications.SingleAsync(n => n.related_entity_type == "BusinessRegistration" && n.related_entity_id == 2);
        Assert.Equal(reg.vendor.user_id, notice.user_id);
        Assert.Equal("Hồ sơ điểm bán cần bổ sung", notice.title);
        // Bước 5: reception names the items to add; only they are opened for editing.
        Assert.Contains("yêu cầu bổ sung", notice.body);
        Assert.Contains("Chỉ những nội dung này được mở để sửa", notice.body);
        // Bước 5: from SUBMITTED the request for more papers is an incomplete reception.
        Assert.Single(verify.AuditLogs.Where(a => a.action == "ENROLLMENT_RECEPTION_INCOMPLETE" && a.entity_id == 2));
    }

    [Fact]
    public async Task A_file_waiting_for_more_information_cannot_be_approved_until_the_vendor_resubmits()
    {
        using var f = await Fixture.Create();
        await f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("MORE_INFO", "Thiếu giấy tờ", "SUBMITTED"), default);

        await Assert.ThrowsAsync<DomainRuleException>(() => f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Duyệt luôn", "MORE_INFORMATION_REQUIRED"), default));
        // A second request for the same file is refused too: it is already with the vendor.
        await Assert.ThrowsAsync<DomainRuleException>(() => f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("MORE_INFO", "Lại thiếu", "MORE_INFORMATION_REQUIRED"), default));
    }

    [Fact]
    public async Task The_vendor_can_fix_and_resubmit_and_the_file_returns_to_the_wards_queue_with_a_clean_slate()
    {
        using var f = await Fixture.Create();
        await f.NewService().ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);
        await f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("MORE_INFO", "Thiếu giấy tờ", "SUBMITTED"), default);
        var waiting = await f.NewService().ListEnrollmentsAsync(f.Actor, "SUBMITTED", 1, default);
        Assert.DoesNotContain(waiting, r => r.Id == "2");

        using (var db = f.NewDb())
        {
            var repository = new BusinessRegistrationRepository(db, new DateTimeProvider());
            await repository.UpdateAndResubmitAsync(2, new StreetBiz.Application.Common.Models.NewBizRegistration(
                "ITINERANT", "Hộ B (đã bổ sung)", null, null, null, 1), default);
        }

        var queue = await f.NewService().ListEnrollmentsAsync(f.Actor, "SUBMITTED", 1, default);
        Assert.Contains(queue, r => r.Id == "2");
        using var verify = f.NewDb();
        var reg = await verify.BusinessRegistrations.SingleAsync(r => r.registration_id == 2);
        Assert.Equal("SUBMITTED", reg.registration_status);
        // The previous request and the identity check described the old file; both are cleared.
        Assert.Null(reg.review_decision_reason);
        Assert.Null(reg.reviewed_at);
        Assert.Null(reg.identity_verified_at);
        // The officer can now pick it up again.
        Assert.Equal("UNDER_REVIEW", (await f.NewService().ClaimEnrollmentAsync(f.Actor, 2, default)).Status);
    }

    [Fact]
    public async Task While_waiting_for_the_vendor_the_officer_cannot_take_the_file_into_review()
    {
        using var f = await Fixture.Create();
        await f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("MORE_INFO", "Thiếu giấy tờ", "SUBMITTED"), default);

        await Assert.ThrowsAsync<DomainRuleException>(() => f.NewService().ClaimEnrollmentAsync(f.Actor, 2, default));
    }

    [Fact]
    public async Task A_vendor_edit_clears_the_officers_identity_confirmation()
    {
        using var f = await Fixture.Create();
        await f.NewService().ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);

        using var db = f.NewDb();
        var repository = new BusinessRegistrationRepository(db, new DateTimeProvider());
        await repository.UpdateAndResubmitAsync(2, new StreetBiz.Application.Common.Models.NewBizRegistration(
            "ITINERANT", "Hộ B", null, null, null, 1), default);

        using var verify = f.NewDb();
        var reg = await verify.BusinessRegistrations.SingleAsync(r => r.registration_id == 2);
        Assert.Null(reg.identity_verified_at);
        Assert.Equal("SUBMITTED", reg.registration_status);
    }

    [Fact]
    public async Task A_vendor_cannot_edit_a_file_an_officer_is_reviewing()
    {
        using var f = await Fixture.Create();
        await f.NewService().ClaimEnrollmentAsync(f.Actor, 2, default);

        using var db = f.NewDb();
        var repository = new BusinessRegistrationRepository(db, new DateTimeProvider());
        await Assert.ThrowsAsync<DomainRuleException>(() => repository.UpdateAndResubmitAsync(2,
            new StreetBiz.Application.Common.Models.NewBizRegistration("ITINERANT", "Hộ B", null, null, null, 1), default));
    }

    [Fact]
    public async Task A_draft_registration_is_invisible_to_the_ward()
    {
        using var f = await Fixture.Create();
        using (var db = f.NewDb())
        {
            (await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).registration_status = "DRAFT";
            await db.SaveChangesAsync();
        }

        var list = await f.NewService().ListEnrollmentsAsync(f.Actor, null, 1, default);

        Assert.DoesNotContain(list, item => item.DisplayName == "Hộ B");
        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().GetEnrollmentDetailAsync(f.Actor, 2, default));
    }

    [Fact]
    public async Task Fast_track_check_lists_each_condition_and_is_not_eligible_until_all_pass()
    {
        using var f = await Fixture.Create();

        var before = await f.NewService().CheckFastTrackAsync(f.Actor, 2, default);

        Assert.False(before.Eligible);
        Assert.False(before.Criteria.Single(c => c.Code == "FIXED_STOREFRONT").Passed); // fixture vendor is itinerant
        Assert.False(before.Criteria.Single(c => c.Code == "BUSINESS_LICENSE").Passed);

        using (var db = f.NewDb())
        {
            var reg = await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2);
            reg.vendor_type = "FIXED_STOREFRONT";
            reg.declared_address = "12 Lê Duẩn";
            reg.food_safety_commitment_at = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        await GiveRequiredEvidence(f, registrationId: 2);
        using (var db = f.NewDb())
        {
            db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = 2, evidence_type = "BUSINESS_LICENSE", file_url = "/uploads/gpkd.jpg", uploaded_at = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var after = await f.NewService().CheckFastTrackAsync(f.Actor, 2, default);

        Assert.True(after.Eligible);
        Assert.All(after.Criteria, c => Assert.True(c.Passed));
    }

    [Fact]
    public async Task The_ward_queue_can_be_narrowed_to_one_vendor_type()
    {
        using var f = await Fixture.Create();
        using (var db = f.NewDb())
        {
            (await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).vendor_type = "FIXED_STOREFRONT";
            await db.SaveChangesAsync();
        }

        var fixedOnly = await f.NewService().ListEnrollmentsAsync(f.Actor, null, 1, default, "FIXED_STOREFRONT");
        var itinerantOnly = await f.NewService().ListEnrollmentsAsync(f.Actor, null, 1, default, "ITINERANT");

        Assert.Equal(["Hộ B"], fixedOnly.Select(i => i.DisplayName));
        Assert.Equal(["Hộ A"], itinerantOnly.Select(i => i.DisplayName));
    }

    [Fact]
    public async Task The_pending_queue_puts_fast_track_files_first_then_the_oldest()
    {
        using var f = await Fixture.Create();
        using (var db = f.NewDb())
        {
            // BR-06: one live file per account, so the two other files belong to two more vendors.
            db.UserAccounts.AddRange(
                new UserAccount { user_id = 12, phone_number = "0900000012", password_hash = "x", full_name = "Chủ hộ C", role_code = "VENDOR", account_status = "ACTIVE" },
                new UserAccount { user_id = 13, phone_number = "0900000013", password_hash = "x", full_name = "Chủ hộ D", role_code = "VENDOR", account_status = "ACTIVE" });
            db.Vendors.AddRange(new Vendor { vendor_id = 12, user_id = 12 }, new Vendor { vendor_id = 13, user_id = 13 });
            db.BusinessRegistrations.AddRange(
                new BusinessRegistration { registration_id = 3, vendor_id = 12, ward_unit_id = 1, vendor_type = "FIXED_STOREFRONT", display_name = "Nhanh", registration_status = "SUBMITTED", fast_track_flag = true, created_at = new DateTime(2026, 10, 3) },
                new BusinessRegistration { registration_id = 4, vendor_id = 13, ward_unit_id = 1, vendor_type = "ITINERANT", display_name = "Cũ", registration_status = "SUBMITTED", created_at = new DateTime(2026, 10, 1) });
            (await db.BusinessRegistrations.SingleAsync(r => r.registration_id == 2)).created_at = new DateTime(2026, 10, 2);
            await db.SaveChangesAsync();
        }

        var queue = await f.NewService().ListEnrollmentsAsync(f.Actor, "SUBMITTED", 1, default);

        Assert.Equal(["Nhanh", "Cũ", "Hộ B"], queue.Select(i => i.DisplayName));
    }

    // ---- The registration procedure (HkdProcedure) ----

    private static async Task<WardComplianceService> ReadyToDecide(Fixture f)
    {
        await GiveRequiredEvidence(f, registrationId: 2);
        var service = f.NewService();
        await service.ConfirmIdentityAsync(f.Actor, 2, new ConfirmEnrollmentIdentity("Đã đối chiếu CCCD"), default);
        return service;
    }

    private static async Task SetRegistration(Fixture f, long id, Action<BusinessRegistration> change)
    {
        using var db = f.NewDb();
        change(await db.BusinessRegistrations.SingleAsync(r => r.registration_id == id));
        await db.SaveChangesAsync();
    }

    private static string DocxText(byte[] content)
    {
        using var stream = new MemoryStream(content);
        using var word = WordprocessingDocument.Open(stream, false);
        return word.MainDocumentPart!.Document!.Body!.InnerText;
    }

    [Fact]
    public async Task Approval_needs_the_fee_and_then_issues_the_registration_certificate()
    {
        using var f = await Fixture.Create();
        var service = await ReadyToDecide(f);

        var refused = await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));
        Assert.Contains("Chưa ghi nhận lệ phí", refused.Message);

        var withFee = await service.RecordEnrollmentFeeAsync(f.Actor, 2, new RecordEnrollmentFee(false, 100_000m, "BL-0001"), default);
        Assert.Equal("PAID", withFee.Procedure!.Fee!.Status);
        Assert.All(withFee.Procedure.Checks, c => Assert.True(c.Passed, c.Key));

        var approved = await f.NewService().DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default);

        // Bước 6: the certificate is issued once the tax office returns the household business code.
        Assert.Equal("AWAITING_TAX_CODE", approved.Status);
        Assert.Null(approved.Procedure!.CertificateNumber);
        using var read = f.NewDb();
        Assert.Single(await read.AuditLogs.Where(a => a.action == "ENROLLMENT_FEE_RECORDED").ToListAsync());
    }

    [Fact]
    public async Task A_name_already_registered_in_the_ward_blocks_approval()
    {
        using var f = await Fixture.Create();
        // Registration 1 is the approved "Hộ A"; the prefix, case and spacing do not make a new name.
        await SetRegistration(f, 2, r => r.display_name = "hộ kinh doanh  HỘ A");
        var service = await ReadyToDecide(f);
        await service.RecordEnrollmentFeeAsync(f.Actor, 2, new RecordEnrollmentFee(true, null, null), default);

        var detail = await service.GetEnrollmentDetailAsync(f.Actor, 2, default);
        Assert.False(detail.Procedure!.Checks.Single(c => c.Key == "NAME").Passed);
        var refused = await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));
        Assert.Contains("Trùng tên", refused.Message);
    }

    [Fact]
    public async Task A_banned_business_line_blocks_approval()
    {
        using var f = await Fixture.Create();
        await SetRegistration(f, 2, r => r.business_line = "Buôn bán pháo nổ dịp Tết");
        var service = await ReadyToDecide(f);
        await service.RecordEnrollmentFeeAsync(f.Actor, 2, new RecordEnrollmentFee(true, null, null), default);

        var refused = await Assert.ThrowsAsync<DomainRuleException>(() => service.DecideEnrollmentAsync(f.Actor, 2,
            new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default));
        Assert.Contains("Kinh doanh pháo nổ", refused.Message);
    }

    [Fact]
    public async Task The_fee_is_recorded_only_on_a_file_still_waiting_and_only_in_the_officers_ward()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            service.RecordEnrollmentFeeAsync(f.Actor, 1, new RecordEnrollmentFee(true, null, null), default));
        await Assert.ThrowsAsync<NotFoundException>(() => service.RecordEnrollmentFeeAsync(
            new WardActor(2, 2, "Cán bộ 2"), 2, new RecordEnrollmentFee(true, null, null), default));
    }

    [Fact]
    public async Task The_queue_flags_a_file_past_its_due_day_but_not_one_waiting_on_the_household()
    {
        using var f = await Fixture.Create();
        await SetRegistration(f, 2, r =>
        {
            r.submitted_at = new DateTime(2020, 1, 1, 2, 0, 0, DateTimeKind.Utc);
            r.filing_count = 1;
            r.result_due_on = new DateOnly(2020, 1, 6);
        });

        var item = (await f.NewService().ListEnrollmentsAsync(f.Actor, null, 1, default)).Single(i => i.Id == "2");
        Assert.True(item.IsOverdue);
        Assert.Equal(new DateOnly(2020, 1, 6), item.ResultDueOn);

        await SetRegistration(f, 2, r => r.registration_status = "MORE_INFORMATION_REQUIRED");
        Assert.False((await f.NewService().ListEnrollmentsAsync(f.Actor, null, 1, default)).Single(i => i.Id == "2").IsOverdue);
    }

    [Fact]
    public async Task The_procedure_documents_are_the_receipt_the_certificate_and_the_notice()
    {
        using var f = await Fixture.Create();
        await SetRegistration(f, 2, r =>
        {
            r.submitted_at = new DateTime(2026, 12, 7, 2, 0, 0, DateTimeKind.Utc);
            r.filing_count = 1;
            r.result_due_on = new DateOnly(2026, 12, 10);
            r.business_line = "Bán bánh mì";
        });
        var service = await ReadyToDecide(f);

        var (receipt, receiptName) = await service.GenerateEnrollmentProcedureDocumentAsync(f.Actor, 2, "receipt", default);
        Assert.Equal("GiayTiepNhan_2.docx", receiptName);
        var receiptText = DocxText(receipt);
        Assert.Contains("GIẤY TIẾP NHẬN HỒ SƠ VÀ HẸN TRẢ KẾT QUẢ", receiptText);
        Assert.Contains("Số: 2.1/TNHS", receiptText);
        Assert.Contains("Ngày hẹn trả kết quả: 10/12/2026", receiptText);
        Assert.Contains("CCCD mặt trước", receiptText);

        await Assert.ThrowsAsync<DomainRuleException>(() => service.GenerateEnrollmentProcedureDocumentAsync(f.Actor, 2, "certificate", default));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GenerateEnrollmentProcedureDocumentAsync(new WardActor(2, 2, "Cán bộ 2"), 2, "receipt", default));

        await service.DecideEnrollmentAsync(f.Actor, 2, new WardEnrollmentDecision("MORE_INFO", "Bổ sung ảnh CCCD rõ nét", "SUBMITTED"), default);
        var notice = DocxText((await f.NewService().GenerateEnrollmentProcedureDocumentAsync(f.Actor, 2, "notice", default)).Content);
        Assert.Contains("Về việc sửa đổi, bổ sung hồ sơ đăng ký hộ kinh doanh", notice);
        Assert.Contains("Bổ sung ảnh CCCD rõ nét", notice);

        await SetRegistration(f, 2, r =>
        {
            r.registration_status = "SUBMITTED";
            r.fee_status = "EXEMPT";
            r.fee_recorded_at = DateTime.UtcNow;
        });
        await f.NewService().DecideEnrollmentAsync(f.Actor, 2, new WardEnrollmentDecision("APPROVE", "Đạt yêu cầu", "SUBMITTED"), default);
        // Bước 6: the tax office's code arrives and the certificate is issued.
        await SetRegistration(f, 2, r =>
        {
            r.registration_status = "APPROVED";
            r.certificate_number = "HKD-1-000002";
            r.certificate_issued_at = DateTime.UtcNow;
        });
        var certificate = DocxText((await f.NewService().GenerateEnrollmentProcedureDocumentAsync(f.Actor, 2, "certificate", default)).Content);
        Assert.Contains("GIẤY CHỨNG NHẬN ĐĂNG KÝ HỘ KINH DOANH", certificate);
        Assert.Contains("Số: HKD-1-000002", certificate);
        Assert.Contains("Mã số hộ kinh doanh:", certificate);
        Assert.Contains("HỘ KINH DOANH HỘ B", certificate);
        Assert.Contains("Ngành, nghề kinh doanh: Bán bánh mì", certificate);
    }

    private static async Task GiveRequiredEvidence(Fixture f, long registrationId)
    {
        using var db = f.NewDb();
        foreach (var type in new[] { "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK" })
        {
            db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = registrationId,
                evidence_type = type,
                file_url = $"/uploads/{registrationId}-{type}.jpg",
                uploaded_at = DateTime.UtcNow,
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task GiveConsentAndIdPhoto(Fixture f, long registrationId)
    {
        using var db = f.NewDb();
        (await db.BusinessRegistrations.SingleAsync(r => r.registration_id == registrationId))
            .biometric_consent_at = DateTime.UtcNow;
        db.RegistrationEvidences.Add(new RegistrationEvidence
        {
            registration_id = registrationId,
            evidence_type = "IDENTITY_DOCUMENT",
            file_url = "/uploads/cccd.jpg",
            uploaded_at = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("VALID", true)]
    [InlineData("NOT_YET_VALID", false)]
    [InlineData("SUSPENDED", false)]
    [InlineData("EXPIRED", false)]
    [InlineData("REVOKED", false)]
    [InlineData("ACTIVE", false)] // the old (wrong) comparison target -- must NOT be treated as valid
    [InlineData(null, false)]
    public void Permit_validity_matches_the_real_effective_status_enum_not_ACTIVE(string? effectiveStatus, bool expectedValid)
    {
        // Regression for a bug where InspectPermitAsync compared effective_status against
        // "ACTIVE" -- a value that column can never actually hold -- so every scanned permit,
        // including genuinely valid ones, always reported as invalid.
        Assert.Equal(expectedValid, WardComplianceService.IsPermitEffectivelyValid(effectiveStatus));
    }

    private static async Task SeedActiveContract(Fixture f, long contractId, long vendorId)
    {
        using var seed = f.NewDb();
        seed.RentalContracts.Add(new RentalContract
        {
            contract_id = contractId, application_id = 1, slot_id = 100, vendor_id = vendorId,
            start_date = DateOnly.FromDateTime(DateTime.UtcNow),
            end_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
            contract_status = "ACTIVE", created_at = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
    }

    [Fact]
    public async Task A_violation_recorded_against_a_contract_carries_that_contracts_vendor_and_slot()
    {
        // Regression: a record naming only the contract was saved with vendor_id NULL, so its fine
        // never reached the vendor's finance page and could not be paid.
        using var f = await Fixture.Create();
        await SeedActiveContract(f, 950, vendorId: 10);

        await f.NewService().RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            ContractId: 950, SlotId: null, VendorId: null,
            ViolationType: "UNAUTHORIZED_BUSINESS_USE", Description: "Lấn lòng đường", EvidenceUrl: null), default);

        using var read = f.NewDb();
        var violation = await read.Violations.SingleAsync();
        Assert.Equal(10, violation.vendor_id);
        Assert.Equal(100, violation.slot_id);
        Assert.Equal(950, violation.contract_id);
    }

    [Fact]
    public async Task A_vendor_that_does_not_hold_the_contract_is_refused()
    {
        using var f = await Fixture.Create();
        await SeedActiveContract(f, 951, vendorId: 10);

        var ex = await Assert.ThrowsAsync<WardException>(() => f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(
                ContractId: 951, SlotId: null, VendorId: 30,
                ViolationType: "UNAUTHORIZED_BUSINESS_USE", Description: "Lấn lòng đường", EvidenceUrl: null), default));

        Assert.Equal("contract_mismatch", ex.ErrorCode);
        using var read = f.NewDb();
        Assert.False(await read.Violations.AnyAsync());
    }

    [Fact]
    public async Task Approving_an_application_is_blocked_when_the_slots_existing_contract_is_only_suspended()
    {
        // Regression: a SUSPENDED contract is still legally in force (not
        // cancelled/expired/revoked); a prior version only checked for ACTIVE, letting a
        // second application be approved for a slot whose occupant was merely suspended.
        using var f = await Fixture.Create();

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 900, application_id = 1, slot_id = 100, vendor_id = 10,
                start_date = DateOnly.FromDateTime(DateTime.UtcNow),
                end_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                contract_status = "SUSPENDED", created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.DecideRentalApplicationAsync(f.Actor, 1,
                new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default));
    }

    [Fact]
    public async Task Revoking_a_permit_frees_the_slot_and_marks_the_contract_revoked()
    {
        // Regression: revoking once wrote only DigitalPermit.permit_status, leaving RentalContract
        // stuck at ACTIVE and the slot permanently occupied. The revocation decision does all three.
        using var f = await Fixture.Create();

        long permitId;
        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 901, application_id = 1, slot_id = 100, vendor_id = 10,
                start_date = DateOnly.FromDateTime(DateTime.UtcNow),
                end_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                contract_status = "ACTIVE", created_at = DateTime.UtcNow
            });
            seed.SidewalkSlots.First(s => s.slot_id == 100).slot_status = "ACTIVE";
            await seed.SaveChangesAsync();

            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 950, contract_id = 901, qr_payload = "test-payload",
                permit_status = "ACTIVE", issued_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
            permitId = 950;
        }

        await RevokeInTwoSteps(f, permitId, "Vi phạm nghiêm trọng");

        using var verify = f.NewDb();
        var contract = await verify.RentalContracts.SingleAsync(c => c.contract_id == 901);
        var slot = await verify.SidewalkSlots.SingleAsync(s => s.slot_id == 100);
        Assert.Equal("REVOKED", contract.contract_status);
        Assert.Equal("AVAILABLE", slot.slot_status);
    }

    [Fact]
    public async Task Violation_targets_are_found_by_slot_code_name_or_phone_and_stay_in_the_ward()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 905, application_id = 1, slot_id = 100, vendor_id = 10,
                start_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5),
                end_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                contract_status = "SUSPENDED", created_at = DateTime.UtcNow
            });
            // More households than one page: the old picker only ever showed the first 20.
            for (var i = 0; i < 25; i++)
            {
                seed.UserAccounts.Add(new UserAccount { user_id = 200 + i, phone_number = $"09111{i:00000}", password_hash = "x", full_name = $"Bà Năm {i}", role_code = "VENDOR", account_status = "ACTIVE" });
                seed.Vendors.Add(new Vendor { vendor_id = 200 + i, user_id = 200 + i });
                seed.BusinessRegistrations.Add(new BusinessRegistration { registration_id = 200 + i, vendor_id = 200 + i, ward_unit_id = 1, vendor_type = "ITINERANT", display_name = $"Quán chè số {i}", registration_status = "APPROVED" });
            }
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        var all = await service.SearchViolationTargetsAsync(f.Actor, null, default);
        Assert.Equal(26, all.Total); // Hộ B is only SUBMITTED
        Assert.Equal(20, all.Items.Count);
        Assert.Equal(10, all.Items[0].VendorId); // the one holding a slot comes first

        var hits = (await service.SearchViolationTargetsAsync(f.Actor, " a-01 ", default)).Items;
        var bySlot = Assert.Single(hits);
        var slot = Assert.Single(bySlot.Slots);
        Assert.Equal((905L, 100L, "A-01", "SUSPENDED"), (slot.ContractId, slot.SlotId, slot.SlotCode, slot.ContractStatus));
        // Typed without the dash, as on a phone keyboard.
        Assert.Equal(bySlot.VendorId, Assert.Single((await service.SearchViolationTargetsAsync(f.Actor, "A01", default)).Items).VendorId);
        Assert.Equal(10, Assert.Single((await service.SearchViolationTargetsAsync(f.Actor, "chu ho a", default)).Items).VendorId);
        Assert.Equal(10, Assert.Single((await service.SearchViolationTargetsAsync(f.Actor, "0900000010", default)).Items).VendorId);

        var late = await service.SearchViolationTargetsAsync(f.Actor, "chè số 24", default);
        Assert.Equal(224, Assert.Single(late.Items).VendorId); // found although it is past the first 20

        var otherWard = await service.SearchViolationTargetsAsync(new WardActor(2, 2, "Cán bộ 2"), null, default);
        Assert.Equal(0, otherWard.Total);
    }

    [Fact]
    public async Task A_suspended_permit_can_be_reinstated_and_a_revoked_one_takes_no_further_action()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 903, application_id = 1, slot_id = 100, vendor_id = 10,
                start_date = DateOnly.FromDateTime(DateTime.UtcNow),
                end_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                contract_status = "ACTIVE", created_at = DateTime.UtcNow
            });
            seed.SidewalkSlots.First(s => s.slot_id == 100).slot_status = "ACTIVE";
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 952, contract_id = 903, qr_payload = "reinstate-payload",
                permit_status = "ACTIVE", issued_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        Task Act(string action) => f.NewService().ExecutePermitActionAsync(f.Actor, 952, new WardPermitActionRequest(action, "Đã khắc phục"), default);

        await Assert.ThrowsAsync<ConflictException>(() => Act("REINSTATE")); // nothing to lift
        await Act("SUSPEND");
        await Assert.ThrowsAsync<ConflictException>(() => Act("SUSPEND"));
        await Act("REINSTATE");

        using (var read = f.NewDb())
        {
            var permit = await read.DigitalPermits.Include(p => p.contract).ThenInclude(x => x.slot).SingleAsync(p => p.permit_id == 952);
            Assert.Equal(("ACTIVE", "ACTIVE", "ACTIVE"), (permit.permit_status, permit.contract.contract_status, permit.contract.slot.slot_status));
            Assert.Null(permit.suspended_at);
            Assert.Equal(1, await read.Notifications.CountAsync(n => n.notification_type == "PERMIT_REINSTATED"));
        }

        await RevokeInTwoSteps(f, 952, "Tái phạm sau khi gỡ đình chỉ");
        foreach (var action in new[] { "SUSPEND", "REINSTATE" })
        {
            await Assert.ThrowsAsync<ConflictException>(() => Act(action));
        }
    }

    [Fact]
    public async Task Suspending_a_permit_notifies_the_vendors_account_not_the_user_with_the_vendor_id()
    {
        // Regression: the notice was addressed to user_id = vendor_id. The fixture's vendors
        // share their user ids, so this vendor's two ids differ on purpose.
        using var f = await Fixture.Create();

        using (var seed = f.NewDb())
        {
            seed.UserAccounts.Add(new UserAccount
            {
                user_id = 40, phone_number = "0900000040", password_hash = "x",
                full_name = "Chủ hộ C", role_code = "VENDOR", account_status = "ACTIVE"
            });
            seed.Vendors.Add(new Vendor { vendor_id = 30, user_id = 40 });
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 902, application_id = 1, slot_id = 100, vendor_id = 30,
                start_date = DateOnly.FromDateTime(DateTime.UtcNow),
                end_date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                contract_status = "ACTIVE", created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();

            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 951, contract_id = 902, qr_payload = "test-payload-2",
                permit_status = "ACTIVE", issued_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await f.NewService().ExecutePermitActionAsync(f.Actor, 951,
            new WardPermitActionRequest("SUSPEND", "Lấn chiếm lối đi"), default);

        using var verify = f.NewDb();
        var recipient = await verify.Notifications
            .Where(n => n.notification_type == "PERMIT_STATUS_SUSPENDED")
            .Select(n => n.user_id).SingleAsync();
        Assert.Equal(40, recipient);
    }

    [Fact]
    public async Task Risk_queue_flags_registration_with_no_evidence_and_explains_why()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        var queue = await service.GetRiskQueueAsync(f.Actor, default);

        var flagged = Assert.Single(queue, x => x.RegistrationId == "2");
        Assert.Contains(flagged.Breakdown, b => b.Reason.Contains("minh chứng"));
        Assert.True(flagged.Score > 0);
    }

    [Fact]
    public async Task Approving_renewal_extends_contract_end_date_and_appends_the_renewal_term_to_the_open_schedule()
    {
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var initialEndDate = today.AddDays(30);

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 501,
                application_id = 1,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = initialEndDate,
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.FeeSchedules.Add(new FeeSchedule
            {
                fee_schedule_id = 501,
                contract_id = 501,
                revision = 1,
                total_amount = 1500000,
                generated_at = DateTime.UtcNow
            });
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 501,
                contract_id = 501,
                qr_payload = "qr-renewal-501",
                permit_status = "ACTIVE",
                issued_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 601,
                contract_id = 501,
                requested_term_days = 30,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        var detail = await service.GetRenewalDetailAsync(f.Actor, 601, default);
        Assert.True(detail.CanApprove);
        Assert.True(detail.IsFastTrackEligible);
        Assert.Equal(initialEndDate, detail.CurrentEndDate);
        Assert.Equal(initialEndDate.AddDays(30), detail.ProposedEndDate);

        var result = await service.DecideRenewalAsync(
            f.Actor, 601, new WardRenewalDecision("APPROVE", "Đủ điều kiện theo quy định", "PENDING"), default);

        Assert.Equal("APPROVED", result.Status);

        using var verify = f.NewDb();
        var contract = await verify.RentalContracts.SingleAsync(c => c.contract_id == 501);
        Assert.Equal(initialEndDate.AddDays(30), contract.end_date);

        var renewal = await verify.RenewalRequests.SingleAsync(r => r.renewal_id == 601);
        Assert.Equal("APPROVED", renewal.renewal_status);
        Assert.Equal(initialEndDate.AddDays(30), renewal.new_end_date);
        Assert.Equal(1, renewal.reviewed_by);

        // The original term's schedule stays open (its instalments may already be paid); the
        // renewal's 30 days (one month at 50 000 x 30) are added to it from the day after the old end.
        var schedule = await verify.FeeSchedules.Include(fs => fs.FeeScheduleItems)
            .SingleAsync(fs => fs.contract_id == 501);
        Assert.Equal(501, schedule.fee_schedule_id);
        Assert.Null(schedule.superseded_at);
        Assert.Equal(3_000_000, schedule.total_amount);
        var renewalItem = Assert.Single(schedule.FeeScheduleItems);
        Assert.Equal(initialEndDate.AddDays(1), renewalItem.due_date);
        Assert.Equal(1_500_000, renewalItem.amount);

        var audit = await verify.AuditLogs.SingleAsync(a => a.action == "RENEWAL_APPROVED");
        Assert.Equal(601, audit.entity_id);
        Assert.Contains("501", audit.details);
    }

    [Fact]
    public async Task Renewal_review_uses_registration_linked_to_the_contract_application()
    {
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using (var seed = f.NewDb())
        {
            seed.BusinessRegistrations.Add(new BusinessRegistration
            {
                registration_id = 3,
                vendor_id = 10,
                ward_unit_id = 1,
                vendor_type = "ITINERANT",
                // BR-06: hộ A already has a live file (1), so this other one is an old, withdrawn file.
                display_name = "Hồ sơ đã rút của hộ A",
                registration_status = "WITHDRAWN"
            });
            seed.RentalApplications.Add(new RentalApplication
            {
                application_id = 3,
                registration_id = 3,
                slot_id = 100,
                application_method = "MANUAL_SELECTED",
                application_status = "APPROVED",
                requested_term_days = 30
            });
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 505,
                application_id = 3,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = today.AddDays(30),
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 505,
                contract_id = 505,
                qr_payload = "qr-renewal-505",
                permit_status = "ACTIVE",
                issued_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 605,
                contract_id = 505,
                requested_term_days = 30,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        var detail = await service.GetRenewalDetailAsync(f.Actor, 605, default);

        Assert.Equal(3, detail.RegistrationId);
        Assert.Equal("WITHDRAWN", detail.RegistrationStatus);
        Assert.False(detail.CanApprove);
        Assert.Contains(detail.Blockers, b => b.Contains("BR-16", StringComparison.OrdinalIgnoreCase));

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            service.DecideRenewalAsync(
                f.Actor,
                605,
                new WardRenewalDecision("APPROVE", "Không được duyệt nhầm hồ sơ khác", "PENDING"),
                default));
    }

    [Fact]
    public async Task Approving_renewal_is_blocked_when_penalty_is_unpaid()
    {
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 506,
                application_id = 1,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = today.AddDays(30),
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 506,
                contract_id = 506,
                qr_payload = "qr-renewal-506",
                permit_status = "ACTIVE",
                issued_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 606,
                contract_id = 506,
                requested_term_days = 30,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            seed.Violations.Add(new Violation
            {
                violation_id = 706,
                contract_id = 506,
                slot_id = 100,
                vendor_id = 10,
                violation_type = "UNAUTHORIZED_BUSINESS_USE",
                description = "Lấn chiếm lối đi",
                recorded_by = 1,
                recorder_role = "WARD_AUTHORITY",
                source = "WARD_INSPECTION",
                recorded_at = DateTime.UtcNow
            });
            seed.Penalties.Add(new Penalty
            {
                penalty_id = 706,
                violation_id = 706,
                penalty_schedule_id = 1,
                amount = 2500000,
                penalty_status = "UNPAID",
                decision_number = "QD-706",
                signer_name = "Chủ tịch UBND Phường",
                signer_title = "Chủ tịch",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        var detail = await service.GetRenewalDetailAsync(f.Actor, 606, default);

        Assert.False(detail.CanApprove);
        Assert.Equal(1, detail.Scorecard.UnpaidPenaltyCount);

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() =>
            service.DecideRenewalAsync(
                f.Actor,
                606,
                new WardRenewalDecision("APPROVE", "Đủ điều kiện", "PENDING"),
                default));
        Assert.Contains("chưa hoàn thành nộp phạt", ex.Message);
    }

    /// <summary>Mirrors HasOutstandingDebtAsync, the same debt definition that already blocks
    /// SIDE-07 (return slot) and BR-27 (slot transfer): renewal approval must not let a vendor
    /// who owes overdue rent for the current term get that term extended for free.</summary>
    [Fact]
    public async Task Approving_renewal_is_blocked_when_a_regular_fee_item_is_overdue()
    {
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 507,
                application_id = 1,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = today.AddDays(30),
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 507,
                contract_id = 507,
                qr_payload = "qr-renewal-507",
                permit_status = "ACTIVE",
                issued_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 607,
                contract_id = 507,
                requested_term_days = 30,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            seed.FeeSchedules.Add(new FeeSchedule
            {
                fee_schedule_id = 507,
                contract_id = 507,
                revision = 1,
                total_amount = 1500000,
                generated_at = DateTime.UtcNow
            });
            seed.FeeScheduleItems.Add(new FeeScheduleItem
            {
                fee_item_id = 707,
                fee_schedule_id = 507,
                due_date = today.AddDays(-5),
                amount = 1500000,
                item_status = "OVERDUE"
            });
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        var detail = await service.GetRenewalDetailAsync(f.Actor, 607, default);

        Assert.False(detail.CanApprove);
        Assert.False(detail.IsFastTrackEligible);
        Assert.Contains(detail.Blockers, b => b.Contains("quá hạn", StringComparison.OrdinalIgnoreCase));

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() =>
            service.DecideRenewalAsync(
                f.Actor,
                607,
                new WardRenewalDecision("APPROVE", "Đủ điều kiện", "PENDING"),
                default));
        Assert.Contains("quá hạn", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Rejecting_renewal_leaves_contract_end_date_untouched_and_records_reason()
    {
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var initialEndDate = today.AddDays(30);

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 502,
                application_id = 1,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = initialEndDate,
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 602,
                contract_id = 502,
                requested_term_days = 30,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        var result = await service.DecideRenewalAsync(
            f.Actor, 602, new WardRenewalDecision("REJECT", "Tuyến phố chuẩn bị chỉnh trang hạ tầng", "PENDING"), default);

        Assert.Equal("REJECTED", result.Status);

        using var verify = f.NewDb();
        var contract = await verify.RentalContracts.SingleAsync(c => c.contract_id == 502);
        Assert.Equal(initialEndDate, contract.end_date); // Untouched

        var renewal = await verify.RenewalRequests.SingleAsync(r => r.renewal_id == 602);
        Assert.Equal("REJECTED", renewal.renewal_status);
        Assert.Equal("Tuyến phố chuẩn bị chỉnh trang hạ tầng", renewal.review_decision_reason);
    }

    [Fact]
    public async Task Other_ward_cannot_review_or_decide_on_renewal()
    {
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 503,
                application_id = 1,
                slot_id = 100, // Ward 1
                vendor_id = 10,
                start_date = today,
                end_date = today.AddDays(30),
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 603,
                contract_id = 503,
                requested_term_days = 30,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var otherWardActor = new WardActor(2, 2, "Cán bộ Phường 2");
        var service = f.NewService();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetRenewalDetailAsync(otherWardActor, 603, default));

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.DecideRenewalAsync(otherWardActor, 603, new WardRenewalDecision("APPROVE", "Lý do", "PENDING"), default));
    }

    [Fact]
    public async Task Concurrent_renewal_decisions_handled_honestly_via_expected_status()
    {
        // Two officers open the same renewal, both see PENDING, both decide "APPROVE" against
        // that same expected status. Only one may win -- the loser must get an honest 409
        // Conflict (ConflictException) rather than a silently overwritten decision.
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 504,
                application_id = 1,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = today.AddDays(30),
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 504,
                contract_id = 504,
                qr_payload = "qr-renewal-504",
                permit_status = "ACTIVE",
                issued_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 604,
                contract_id = 504,
                requested_term_days = 30,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var t1 = f.NewService().DecideRenewalAsync(
            f.Actor, 604, new WardRenewalDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);
        var t2 = f.NewService().DecideRenewalAsync(
            f.Actor, 604, new WardRenewalDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);

        var results = await Task.WhenAll(t1.ContinueWith(TryUnwrap), t2.ContinueWith(TryUnwrap));

        Assert.Single(results, r => r.Ok);
        Assert.Single(results, r => !r.Ok && r.Error is ConflictException);

        using var verify = f.NewDb();
        var renewal = await verify.RenewalRequests.SingleAsync(r => r.renewal_id == 604);
        Assert.Equal("APPROVED", renewal.renewal_status);

        static (bool Ok, Exception? Error) TryUnwrap(Task<WardRenewalDetailDto> t) =>
            t.IsFaulted ? (false, t.Exception!.InnerException) : (true, null);
    }

    [Fact]
    public async Task Batch_approve_processes_each_renewal_independently_and_reports_per_item_failures()
    {
        // Idea 4 (WARD-09): a batch call is "click Approve N times" with one shared reason, not
        // a shortcut around per-item checks -- one stale item must not abort the rest, and each
        // outcome is reported back individually rather than the whole call failing 409/404.
        using var f = await Fixture.Create();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 505,
                application_id = 1,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = today.AddDays(30),
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 605,
                contract_id = 505,
                qr_payload = "qr-renewal-605",
                permit_status = "ACTIVE",
                issued_at = DateTime.UtcNow
            });
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 605,
                contract_id = 505,
                requested_term_days = 15,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 506,
                application_id = 2,
                slot_id = 100,
                vendor_id = 10,
                start_date = today,
                end_date = today.AddDays(30),
                contract_status = "ACTIVE",
                created_at = DateTime.UtcNow
            });
            seed.DigitalPermits.Add(new DigitalPermit
            {
                permit_id = 606,
                contract_id = 506,
                qr_payload = "qr-renewal-606",
                permit_status = "ACTIVE",
                issued_at = DateTime.UtcNow
            });
            // Actually PENDING, but the batch request below claims it as UNDER_REVIEW -- the
            // stand-in for "another officer already touched this one".
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 606,
                contract_id = 506,
                requested_term_days = 15,
                renewal_status = "PENDING",
                created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var service = f.NewService();
        var batchResult = await service.BatchDecideRenewalsAsync(
            f.Actor,
            new WardRenewalBatchDecisionRequest(
                Items:
                [
                    new WardRenewalBatchDecisionItemRequest(605, "PENDING"),
                    new WardRenewalBatchDecisionItemRequest(606, "UNDER_REVIEW"),
                ],
                Decision: "APPROVE",
                Reason: "Đủ điều kiện gia hạn theo quy định, điểm bán chấp hành tốt quy chế hè phố"),
            default);

        Assert.Equal(2, batchResult.TotalRequested);
        Assert.Equal(1, batchResult.SuccessCount);
        Assert.Equal(1, batchResult.FailureCount);

        var succeeded = Assert.Single(batchResult.Results, r => r.RenewalId == 605);
        Assert.True(succeeded.Success);
        Assert.Equal(today.AddDays(30).AddDays(15), succeeded.NewEndDate);

        var failed = Assert.Single(batchResult.Results, r => r.RenewalId == 606);
        Assert.False(failed.Success);
        Assert.NotNull(failed.ErrorMessage);
        Assert.Null(failed.NewEndDate);

        using var verify = f.NewDb();
        Assert.Equal("APPROVED", (await verify.RenewalRequests.SingleAsync(r => r.renewal_id == 605)).renewal_status);
        // The failed item must be untouched, not half-applied.
        Assert.Equal("PENDING", (await verify.RenewalRequests.SingleAsync(r => r.renewal_id == 606)).renewal_status);
    }

    [Fact]
    public async Task An_approval_after_midnight_in_Da_Nang_starts_the_contract_on_the_Vietnamese_date()
    {
        // 01:30 on Tuesday 13/10 in Đà Nẵng is still Monday 12/10 in UTC. The contract (and so the
        // permit's validity window) must start on the 13th, the day the officer approved it.
        using var f = await Fixture.Create();
        var clock = new FixedClock(new DateTimeOffset(2026, 10, 12, 18, 30, 0, TimeSpan.Zero));

        await f.NewService(clock: clock).DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);

        using var verify = f.NewDb();
        var contract = await verify.RentalContracts.SingleAsync(c => c.application_id == 1);
        Assert.Equal(new DateOnly(2026, 10, 13), contract.start_date);
        Assert.Equal(new DateOnly(2026, 10, 13).AddDays(30 - 1), contract.end_date); // 30-day term, end inclusive
    }

    [Fact]
    public async Task Renewal_decision_is_due_at_the_end_of_the_third_working_day()
    {
        using var f = await Fixture.Create();
        var today = BusinessCalendar.Today(TimeProvider.System);
        using (var seed = f.NewDb())
        {
            seed.RentalContracts.Add(new RentalContract
            {
                contract_id = 920, application_id = 1, slot_id = 100, vendor_id = 10,
                start_date = today, end_date = today.AddDays(30), contract_status = "ACTIVE", created_at = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
            // Filed Friday 28/08/2026 at 10:00 in Đà Nẵng: 31/08 (swapped), 01/09 and 02/09 are off,
            // so the 3 working days are 03, 04 and 07/09 and the decision is due by 24:00 Mon 07/09.
            seed.RenewalRequests.Add(new RenewalRequest
            {
                renewal_id = 720, contract_id = 920, requested_term_days = 30, renewal_status = "PENDING",
                created_at = new DateTime(2026, 8, 28, 3, 0, 0, DateTimeKind.Utc)
            });
            await seed.SaveChangesAsync();
        }

        var detail = await f.NewService().GetRenewalDetailAsync(f.Actor, 720, default);

        Assert.Equal(new DateTime(2026, 9, 7, 17, 0, 0, DateTimeKind.Utc), detail.SlaDueAt);
    }

    [Fact]
    public async Task Inspecting_a_permit_by_its_number_works_in_the_officers_own_ward()
    {
        using var f = await Fixture.Create();
        await SeedPermitsInTwoWards(f);

        var result = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest("960", null, null, null), default);

        Assert.True(result.Found);
        Assert.True(result.IsOwnWard);
        Assert.Equal(960, result.PermitId);
        Assert.Equal(910, result.ContractId);
    }

    [Fact]
    public async Task A_typed_permit_number_is_not_lost_to_another_wards_contract_with_that_number()
    {
        // Production: permit 39 (BD-04, this ward) answered "not found" because contract 39 of a
        // permit in another ward matched the same number first.
        using var f = await Fixture.Create();
        await SeedPermitsInTwoWards(f);
        using (var seed = f.NewDb())
        {
            var today = BusinessCalendar.Today(TimeProvider.System);
            seed.SidewalkSlots.Add(new SidewalkSlot { slot_id = 201, zone_id = 2, slot_code = "B-02", source = "WARD_DEFINED", slot_status = "ACTIVE", latitude = 10, longitude = 106 });
            seed.RentalApplications.Add(new RentalApplication { application_id = 21, registration_id = 1, slot_id = 201, application_method = "MANUAL_SELECTED", application_status = "APPROVED", requested_term_days = 30 });
            seed.RentalContracts.Add(new RentalContract { contract_id = 960, application_id = 21, slot_id = 201, vendor_id = 10, start_date = today, end_date = today.AddDays(30), contract_status = "ACTIVE", created_at = DateTime.UtcNow });
            await seed.SaveChangesAsync();
            // The other ward's row is stored first, so a plain "first match" picks it.
            var own = await seed.Database.SqlQueryRaw<string>("SELECT qr_payload AS Value FROM vw_PermitValidity WHERE permit_id = 960").SingleAsync();
            await seed.Database.ExecuteSqlRawAsync("DELETE FROM vw_PermitValidity WHERE permit_id = 960");
            await seed.Database.ExecuteSqlRawAsync(
                "INSERT INTO vw_PermitValidity VALUES (962, 960, 'other-960', 201, 10, {0}, {1}, 'ACTIVE', 'ACTIVE', 'VALID'), " +
                "(960, 910, {2}, 100, 10, {0}, {1}, 'ACTIVE', 'ACTIVE', 'VALID')",
                today.ToString("yyyy-MM-dd"), today.AddDays(30).ToString("yyyy-MM-dd"), own);
        }

        var result = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest("960", null, null, null), default);

        Assert.True(result.Found);
        Assert.True(result.IsOwnWard);
        Assert.Equal(960, result.PermitId);
        Assert.Equal(910, result.ContractId);
    }

    [Fact]
    public async Task Another_wards_permit_cannot_be_looked_up_by_its_sequential_number()
    {
        // Permit and contract numbers are sequential; answering them for every ward would let an
        // officer enumerate the city's vendors. The signed QR is required instead.
        using var f = await Fixture.Create();
        await SeedPermitsInTwoWards(f);
        var service = f.NewService();

        foreach (var number in new[] { "961", "911" })
        {
            var result = await service.InspectPermitAsync(f.Actor, new InspectWardPermitRequest(number, null, null, null), default);
            Assert.False(result.Found);
            Assert.Equal("NOT_FOUND", result.EffectiveStatus);
            Assert.Null(result.VendorName);
        }
    }

    [Fact]
    public async Task Another_wards_signed_QR_shows_validity_only_and_no_ids_to_act_on()
    {
        using var f = await Fixture.Create();
        var (_, otherPayload) = await SeedPermitsInTwoWards(f);

        var result = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest(otherPayload, null, null, null), default);

        Assert.True(result.Found);
        Assert.True(result.IsValid);
        Assert.False(result.IsOwnWard);
        Assert.Equal("B-01", result.SlotCode);
        Assert.Null(result.PermitId);
        Assert.Null(result.ContractId);
        Assert.Null(result.VendorId);
        Assert.Null(result.SlotId);
        Assert.Null(result.AiVisionResult);
        // The scan is still on record, against the permit that was shown.
        using var verify = f.NewDb();
        Assert.Equal(961, (await verify.PermitScanLogs.SingleAsync()).permit_id);
    }

    [Fact]
    public async Task The_inspectors_scanner_reads_the_printed_link_as_well_as_the_bare_token()
    {
        using var f = await Fixture.Create();
        var (ownPayload, _) = await SeedPermitsInTwoWards(f);
        var link = $"http://192.168.1.5:5173/q/{ownPayload}?v=4";

        var result = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest(link, null, null, null), default);

        Assert.True(result.Found);
        Assert.True(result.IsValid);
        Assert.Equal(960, result.PermitId);
        using var verify = f.NewDb();
        Assert.Equal(link, (await verify.PermitScanLogs.SingleAsync()).qr_payload);
    }

    [Theory]
    [InlineData("javascript:alert(document.domain)")]
    [InlineData("https://evil.example/steal.jpg")]
    [InlineData("/api/uploads/evidence/99/0123456789abcdef0123456789abcdef.jpg")] // another user's file
    public async Task A_violation_photo_that_is_not_an_own_upload_is_refused(string url)
    {
        using var f = await Fixture.Create();

        var ex = await Assert.ThrowsAsync<WardException>(() => f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", url), default));

        Assert.Equal("evidence_invalid", ex.ErrorCode);
        using var read = f.NewDb();
        Assert.False(await read.Violations.AnyAsync());
    }

    [Fact]
    public async Task A_violation_photo_the_officer_uploaded_is_kept()
    {
        using var f = await Fixture.Create();
        var own = EvidenceFiles.BuildUrl(f.Actor.UserId, "0123456789abcdef0123456789abcdef.jpg");

        await f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", own), default);

        using var read = f.NewDb();
        Assert.Equal(own, (await read.Violations.SingleAsync()).evidence_url);
    }

    [Fact]
    public async Task A_violation_raised_from_a_report_may_reuse_that_reports_photo()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);
        var reporterPhoto = EvidenceFiles.BuildUrl(20, "fedcba9876543210fedcba9876543210.jpg");
        using (var seed = f.NewDb())
        {
            (await seed.VendorReports.SingleAsync(r => r.report_id == reportId)).evidence_url = reporterPhoto;
            await seed.SaveChangesAsync();
        }

        await f.NewService().RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", reporterPhoto, SourceReportId: reportId,
            VerificationNote: VerifiedInWriting), default);

        using var read = f.NewDb();
        Assert.Equal(reporterPhoto, (await read.Violations.SingleAsync()).evidence_url);
    }

    [Fact]
    public async Task A_violation_raised_from_a_report_closes_the_report_in_the_same_transaction()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);

        var detail = await f.NewService().RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            ContractId: null, SlotId: 100, VendorId: 10, ViolationType: "UNAUTHORIZED_BUSINESS_USE",
            Description: "Bày bán lấn vỉa hè theo phản ánh", EvidenceUrl: null, SourceReportId: reportId,
            VerificationNote: VerifiedInWriting), default);

        using var verify = f.NewDb();
        var violation = await verify.Violations.SingleAsync();
        Assert.Equal(("CUSTOMER_REPORT", reportId), (violation.source, violation.source_report_id!.Value));
        var report = await verify.VendorReports.SingleAsync();
        Assert.Equal(("REVIEWED", "VIOLATION_RECORDED", 1L), (report.report_status, report.resolution, report.reviewed_by!.Value));
        Assert.Contains(detail.BienBanSo!, report.resolution_note);
        Assert.NotNull(report.reviewed_at);
        Assert.Equal(1, await verify.AuditLogs.CountAsync(a => a.action == "VENDOR_REPORT_RESOLVED" && a.entity_id == reportId));
        // The reporter and the vendor are both told; the vendor without the reporter's identity.
        var notices = await verify.Notifications.Where(n => n.notification_type == "VENDOR_REPORT_RESOLVED").ToListAsync();
        Assert.Equal([10L, 20L], notices.Select(n => n.user_id).Order());
        Assert.DoesNotContain("Người phản ánh", notices.Single(n => n.user_id == 10).body);
    }

    [Fact]
    public async Task A_report_yields_at_most_one_violation()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);
        var request = new RecordWardViolationRequest(
            ContractId: null, SlotId: 100, VendorId: 10, ViolationType: "UNAUTHORIZED_BUSINESS_USE",
            Description: "Lấn vỉa hè", EvidenceUrl: null, SourceReportId: reportId,
            VerificationNote: VerifiedInWriting);
        await f.NewService().RecordViolationAsync(f.Actor, request, default);

        var second = await Assert.ThrowsAsync<WardException>(() => f.NewService().RecordViolationAsync(f.Actor, request, default));

        Assert.Equal(409, second.StatusCode);
        using var verify = f.NewDb();
        Assert.Equal(1, await verify.Violations.CountAsync());
    }

    [Fact]
    public async Task A_violation_from_a_report_must_name_the_reports_vendor_or_slot_and_otherwise_saves_nothing()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 11, slotId: null);

        var mismatch = await Assert.ThrowsAsync<WardException>(() => f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null, SourceReportId: reportId),
            default));

        Assert.Equal(("report_mismatch", 400), (mismatch.Code, mismatch.StatusCode));
        using var verify = f.NewDb();
        Assert.Empty(await verify.Violations.ToListAsync());
        Assert.Equal("PENDING", (await verify.VendorReports.SingleAsync()).report_status);
    }

    [Fact]
    public async Task Another_wards_report_cannot_be_turned_into_a_violation()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);

        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().RecordViolationAsync(
            new WardActor(2, 2, "Cán bộ 2"),
            new RecordWardViolationRequest(null, null, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null, SourceReportId: reportId),
            default));
        using var verify = f.NewDb();
        Assert.Empty(await verify.Violations.ToListAsync());
    }

    /// <summary>A pending citizen report by customer 20 ("Người phản ánh"), in ward 1 through vendor 10's registration.</summary>
    private static async Task<long> SeedCitizenReport(Fixture f, long vendorId, long? slotId)
    {
        using var seed = f.NewDb();
        if (!await seed.Roles.AnyAsync(r => r.role_code == "CUSTOMER"))
        {
            seed.Roles.Add(new Role { role_code = "CUSTOMER", role_name = "Customer" });
            seed.UserAccounts.Add(new UserAccount
            {
                user_id = 20, phone_number = "0905000201", password_hash = "x", full_name = "Người phản ánh",
                role_code = "CUSTOMER", account_status = "ACTIVE",
            });
        }

        var report = new VendorReport
        {
            reporter_user_id = 20, vendor_id = vendorId, slot_id = slotId, report_reason = "Bày bán lấn vỉa hè",
            report_status = "PENDING", report_type = "GENERAL", created_at = DateTime.UtcNow, due_at = DateTime.UtcNow.AddDays(9),
        };
        seed.VendorReports.Add(report);
        await seed.SaveChangesAsync();
        return report.report_id;
    }

    // ---------------- ward lists: renewals, rental applications, patrol heatmap ----------------

    private static async Task SeedRenewal(TestContext seed, long contractId, long renewalId, DateTime createdAt, bool clean, long applicationId = 1)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        seed.RentalContracts.Add(new RentalContract
        {
            contract_id = contractId, application_id = applicationId, slot_id = 100, vendor_id = 10,
            start_date = today.AddDays(-30), end_date = today.AddDays(10), contract_status = "ACTIVE", created_at = createdAt,
        });
        seed.DigitalPermits.Add(new DigitalPermit
        {
            permit_id = contractId, contract_id = contractId, qr_payload = $"qr-{contractId}", permit_status = "ACTIVE", issued_at = createdAt,
        });
        seed.FeeSchedules.Add(new FeeSchedule { fee_schedule_id = contractId, contract_id = contractId, revision = 1, total_amount = 1_500_000, generated_at = createdAt });
        if (!clean)
        {
            seed.FeeScheduleItems.Add(new FeeScheduleItem
            {
                fee_schedule_id = contractId, due_date = today.AddDays(-5), amount = 500_000, item_status = "OVERDUE",
            });
        }
        seed.RenewalRequests.Add(new RenewalRequest
        {
            renewal_id = renewalId, contract_id = contractId, requested_term_days = 30, renewal_status = "PENDING", created_at = createdAt,
        });
        await seed.SaveChangesAsync();
    }

    [Fact]
    public async Task The_renewal_list_marks_clean_files_prices_the_term_and_flags_overdue_ones()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            await SeedRenewal(seed, 801, 811, DateTime.UtcNow.AddHours(-1), clean: true);
            await SeedRenewal(seed, 802, 812, DateTime.UtcNow.AddDays(-40), clean: false, applicationId: 2);
        }

        var list = await f.NewService().ListRenewalsAsync(f.Actor, null, 1, default);

        var fresh = Assert.Single(list, r => r.ContractId == 801);
        var stale = Assert.Single(list, r => r.ContractId == 802);
        // Newest first.
        Assert.True(list.ToList().IndexOf(fresh) < list.ToList().IndexOf(stale));
        Assert.True(fresh.IsFastTrackEligible);
        Assert.False(fresh.IsOverdue);
        Assert.Equal(fresh.CurrentEndDate.AddDays(30), fresh.ProposedEndDate);
        Assert.True(fresh.TotalFee > 0);
        // An overdue instalment makes the file not clean; 40 days past the decision deadline it is overdue.
        Assert.False(stale.IsFastTrackEligible);
        Assert.True(stale.IsOverdue);
    }

    [Fact]
    public async Task The_renewal_list_filters_by_status_pages_by_twenty_and_stays_in_the_ward()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            await SeedRenewal(seed, 803, 813, DateTime.UtcNow, clean: true);
        }
        var service = f.NewService();

        Assert.Single(await service.ListRenewalsAsync(f.Actor, "PENDING", 1, default));
        Assert.Empty(await service.ListRenewalsAsync(f.Actor, "APPROVED", 1, default));
        Assert.Empty(await service.ListRenewalsAsync(f.Actor, null, 2, default));
        Assert.Empty(await service.ListRenewalsAsync(new WardActor(2, 2, "Cán bộ Phường 2"), null, 1, default));
    }

    [Fact]
    public async Task The_rental_application_list_is_the_wards_own_newest_first_and_filters_by_status()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();

        var all = await service.ListRentalApplicationsAsync(f.Actor, null, 1, default);
        Assert.Equal(2, all.Count);
        Assert.All(all, a => Assert.Equal("PENDING", a.Status));
        Assert.Equal(2, (await service.ListRentalApplicationsAsync(f.Actor, " ", 1, default)).Count);
        Assert.Empty(await service.ListRentalApplicationsAsync(f.Actor, "APPROVED", 1, default));
        Assert.Empty(await service.ListRentalApplicationsAsync(f.Actor, null, 2, default));
        Assert.Empty(await service.ListRentalApplicationsAsync(new WardActor(2, 2, "Cán bộ Phường 2"), null, 1, default));
    }

    [Fact]
    public async Task The_patrol_heatmap_groups_the_wards_violations_by_weekday_hour_and_zone()
    {
        using var f = await Fixture.Create();
        var tuesday8 = new DateTime(2026, 11, 17, 1, 0, 0, DateTimeKind.Utc); // 08:00 Tuesday in Da Nang
        using (var seed = f.NewDb())
        {
            seed.Violations.AddRange(
                new Violation { violation_id = 901, slot_id = 100, vendor_id = 10, violation_type = "UNAUTHORIZED_BUSINESS_USE", description = "a", recorded_by = 1, recorded_at = tuesday8, source = "WARD_INSPECTION" },
                new Violation { violation_id = 902, slot_id = 100, vendor_id = 10, violation_type = "UNAUTHORIZED_BUSINESS_USE", description = "b", recorded_by = 1, recorded_at = tuesday8.AddMinutes(20), source = "WARD_INSPECTION" },
                new Violation { violation_id = 903, slot_id = 100, vendor_id = 10, violation_type = "UNAUTHORIZED_BUSINESS_USE", description = "c", recorded_by = 1, recorded_at = tuesday8.AddDays(1).AddHours(5), source = "WARD_INSPECTION" });
            await seed.SaveChangesAsync();
        }

        var points = await f.NewService().GetPatrolHeatmapAsync(f.Actor, default);

        Assert.Equal(3, points.Sum(p => p.ViolationCount));
        Assert.Contains(points, p => p.ViolationCount == 2);
        Assert.Empty(await f.NewService().GetPatrolHeatmapAsync(new WardActor(2, 2, "Cán bộ Phường 2"), default));
    }

    // ---- Rental application decisions: the refusal path and its guards ----

    [Fact]
    public async Task Rejecting_a_rental_application_frees_the_slot_tells_the_vendor_and_is_audited()
    {
        using var f = await Fixture.Create();

        var detail = await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("REJECT", "  Không phù hợp quy hoạch tuyến  ", "PENDING"), default);

        Assert.Equal("REJECTED", detail.Status);
        using var verify = f.NewDb();
        var app = await verify.RentalApplications.SingleAsync(a => a.application_id == 1);
        Assert.Equal("REJECTED", app.application_status);
        Assert.Equal("Không phù hợp quy hoạch tuyến", app.review_decision_reason);
        Assert.Equal(1, app.reviewed_by);
        Assert.Equal("AVAILABLE", (await verify.SidewalkSlots.SingleAsync(s => s.slot_id == 100)).slot_status);
        var note = await verify.Notifications.SingleAsync();
        Assert.Equal(10, note.user_id);
        Assert.Equal("PERMIT_APPLICATION_REJECTED", note.notification_type);
        Assert.Contains("A-01", note.body);
        Assert.Contains(await verify.AuditLogs.Select(a => a.action).ToListAsync(), a => a == "PERMIT_REJECTED");
        Assert.False(await verify.RentalContracts.AnyAsync());
    }

    [Fact]
    public async Task A_rental_decision_needs_the_status_the_officer_saw_and_the_officers_own_ward()
    {
        using var f = await Fixture.Create();
        var otherWard = new WardActor(2, 2, "Cán bộ 2", "Chủ tịch UBND Phường 2");

        await Assert.ThrowsAsync<ConflictException>(() => f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("REJECT", "Lý do", "UNDER_REVIEW"), default));
        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().DecideRentalApplicationAsync(
            otherWard, 1, new WardRentalApplicationDecision("REJECT", "Lý do", "PENDING"), default));
        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().GetRentalApplicationDetailAsync(otherWard, 1, default));
        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().DecideRentalApplicationAsync(
            f.Actor, 999, new WardRentalApplicationDecision("APPROVE", "Lý do", "PENDING"), default));
    }

    [Fact]
    public async Task An_application_whose_registration_is_not_approved_shows_the_blocker_and_cannot_be_approved()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            seed.RentalApplications.Add(new RentalApplication { application_id = 3, registration_id = 2, slot_id = 100,
                application_method = "MANUAL_SELECTED", application_status = "PENDING", requested_term_days = 30 });
            await seed.SaveChangesAsync();
        }

        var detail = await f.NewService().GetRentalApplicationDetailAsync(f.Actor, 3, default);
        Assert.Contains(detail.Blockers, b => b.Contains("BR-16"));

        var ex = await Assert.ThrowsAsync<DomainRuleException>(() => f.NewService().DecideRentalApplicationAsync(
            f.Actor, 3, new WardRentalApplicationDecision("APPROVE", "Đạt", "PENDING"), default));
        Assert.Contains("BR-16", ex.Message);
    }

    // ---- On-site inspection: position check and photo analysis ----

    [Fact]
    public async Task Inspecting_far_from_the_slot_warns_and_an_ai_photo_check_is_logged_against_the_scan()
    {
        using var f = await Fixture.Create();
        var (ownPayload, _) = await SeedPermitsInTwoWards(f);
        var ai = new VisionAi();

        // The slot sits at (10, 106); 0.01° of latitude is ~1.1 km away.
        var result = await f.NewService(ai).InspectPermitAsync(f.Actor,
            new InspectWardPermitRequest(ownPayload, 10.01, 106, "/api/uploads/evidence/1/0123456789abcdef0123456789abcdef.jpg"), default);

        Assert.True(result.Found);
        Assert.False(result.IsLocationMatched);
        Assert.True(result.DistanceMeters > 1000);
        Assert.Contains("lệch vị trí", result.LocationWarning);
        Assert.NotNull(result.AiVisionResult);
        Assert.True(result.AiVisionResult!.DetectedEncroachment);
        Assert.NotNull(result.AiVisionResult.AiLogId);
        Assert.Equal(1, ai.PhotoCalls);
        using var verify = f.NewDb();
        var scan = await verify.PermitScanLogs.SingleAsync();
        Assert.Equal(10.01m, scan.latitude);
        Assert.NotNull(scan.photo_url);
    }

    [Fact]
    public async Task Inspecting_at_the_slot_matches_the_position_and_skips_the_photo_check_without_a_photo()
    {
        using var f = await Fixture.Create();
        var (ownPayload, _) = await SeedPermitsInTwoWards(f);
        var ai = new VisionAi();

        var result = await f.NewService(ai).InspectPermitAsync(f.Actor,
            new InspectWardPermitRequest(ownPayload, 10.00001, 106.00001, null), default);

        Assert.True(result.IsLocationMatched);
        Assert.Null(result.LocationWarning);
        Assert.Null(result.AiVisionResult);
        Assert.Equal(0, ai.PhotoCalls);
    }

    // ---- The biên bản carries every fact that was recorded ----

    [Fact]
    public async Task The_bien_ban_lists_the_violators_identity_witness_containment_explanation_and_delivery()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            var reg = await seed.BusinessRegistrations.SingleAsync(r => r.registration_id == 1);
            reg.owner_gender = "FEMALE";
            reg.owner_date_of_birth = new DateOnly(1985, 4, 12);
            reg.owner_nationality = "Việt Nam";
            reg.id_number = "048185000123";
            reg.id_issued_date = new DateOnly(2021, 6, 1);
            reg.id_issued_place = "Cục Cảnh sát QLHC về TTXH";
            reg.permanent_address = "12 Lê Duẩn, Hải Châu, Đà Nẵng";
            await seed.SaveChangesAsync();
        }
        var service = f.NewService();
        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Kê bàn ghế lấn lối đi", null,
            WitnessName: "Trần Văn Chứng", WitnessRole: "WITNESS",
            WitnessOccupation: "Bảo vệ tổ dân phố", WitnessAddress: "5 Hùng Vương",
            ContainmentMeasures: "Yêu cầu thu dọn bàn ghế ngay",
            ExplanationRequired: true, ExplanationMethod: "WRITTEN"), default);
        long violationId;
        using (var read = f.NewDb()) violationId = (await read.Violations.SingleAsync()).violation_id;
        await service.RecordExplanationAsync(f.Actor, violationId, new RecordExplanationRequest("Tôi xin khắc phục ngay."), default);
        await service.DeliverViolationAsync(f.Actor, violationId, new DeliverViolationRequest("Chủ hộ A", false, null), default);

        var doc = await service.GenerateViolationDocumentAsync(f.Actor, violationId, default);

        using var stream = new MemoryStream(doc.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("Giới tính: Nữ", text);
        Assert.Contains("12/04/1985", text);
        Assert.Contains("Quốc tịch: Việt Nam", text);
        Assert.Contains("Nơi ở hiện tại: 12 Lê Duẩn", text);
        Assert.Contains("048185000123; ngày cấp: 01/06/2021; nơi cấp: Cục Cảnh sát QLHC về TTXH", text);
        Assert.Contains("Nghề nghiệp: Bảo vệ tổ dân phố", text);
        Assert.Contains("Địa chỉ: 5 Hùng Vương", text);
        Assert.Contains("Yêu cầu thu dọn bàn ghế ngay", text);
        // The explanation itself is not part of Mẫu 01; the record states the right to give one.
        Assert.Contains("10. Quyền và thời hạn giải trình: Trong thời hạn 05 ngày làm việc", text);
        Assert.Contains("có quyền gửi văn bản giải trình đến", text);
        Assert.DoesNotContain("Tôi xin khắc phục ngay.", text);
        Assert.Contains("Biên bản đã giao trực tiếp cho Chủ hộ A là cá nhân vi phạm", text);
    }

    [Fact]
    public async Task The_bien_ban_says_when_the_violator_refused_to_take_it()
    {
        using var f = await Fixture.Create();
        var service = f.NewService();
        await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Vi phạm", null), default);
        long violationId;
        using (var read = f.NewDb()) violationId = (await read.Violations.SingleAsync()).violation_id;
        await service.DeliverViolationAsync(f.Actor, violationId, new DeliverViolationRequest(null, true, "Bỏ đi"), default);

        var doc = await service.GenerateViolationDocumentAsync(f.Actor, violationId, default);

        using var stream = new MemoryStream(doc.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        Assert.Contains("Người vi phạm từ chối nhận biên bản. Lý do: Bỏ đi", word.MainDocumentPart!.Document!.Body!.InnerText);
    }

    // ---- Risk queue ----

    [Fact]
    public async Task Risk_queue_scores_recent_violations_and_an_unverified_fast_track_file()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            var reg = await seed.BusinessRegistrations.SingleAsync(r => r.registration_id == 2);
            reg.fast_track_flag = true;
            reg.id_number = null;
            await seed.SaveChangesAsync();
        }
        var service = f.NewService();
        for (var i = 0; i < 4; i++)
        {
            await service.RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
                null, 100, 11, "UNAUTHORIZED_BUSINESS_USE", $"Vi phạm {i}", null), default);
        }

        var queue = await service.GetRiskQueueAsync(f.Actor, default);

        var item = Assert.Single(queue, q => q.RegistrationId == "2");
        Assert.Contains(item.Breakdown, b => b.Reason == "4 vi phạm trong 90 ngày qua" && b.Points == 9);
        Assert.Contains(item.Breakdown, b => b.Reason.Contains("xét nhanh") && b.Points == 5);
        Assert.Empty(await service.GetRiskQueueAsync(new WardActor(2, 2, "Cán bộ 2", "Chủ tịch"), default));
    }

    private sealed class VisionAi : IAiComplianceService
    {
        private readonly NoOpAiComplianceService inner = new();
        public int PhotoCalls { get; private set; }
        public Task<AiIdExtractionResult> ExtractIdDocumentAsync(IReadOnlyList<WardEvidenceDto> evidence, CancellationToken ct) => inner.ExtractIdDocumentAsync(evidence, ct);
        public Task<AiDocumentCheckResult> CompareDeclaredProfileAsync(string declaredName, string? extractedIdNumber, string declaredAddress, AiIdExtractionResult extraction, CancellationToken ct) =>
            inner.CompareDeclaredProfileAsync(declaredName, extractedIdNumber, declaredAddress, extraction, ct);
        public Task<AiEncroachmentResult> AnalyzeInspectionPhotoAsync(string photoUrl, double? slotWidth, double? slotLength, CancellationToken ct)
        {
            PhotoCalls++;
            return Task.FromResult(new AiEncroachmentResult(true, 35, "Bàn ghế vượt vạch 35 cm.", new[] { "Bàn nhựa ngoài vạch" }, true));
        }
        public Task<AiLegalSuggestion> ClassifyAndDraftAsync(string? description, IReadOnlyList<PenaltyScheduleItemDto> availableSchedules, CancellationToken ct) => inner.ClassifyAndDraftAsync(description, availableSchedules, ct);
        public Task<string> AnswerVendorAssistantAsync(string question, string? context, CancellationToken ct) => inner.AnswerVendorAssistantAsync(question, context, ct);
        public Task<AiProposalAssessment> AssessProposalSiteAsync(AiProposalSiteInput input, CancellationToken ct) => inner.AssessProposalSiteAsync(input, ct);
        public Task<IReadOnlyDictionary<long, string>?> ExplainGeofenceDriftAsync(IReadOnlyList<GeofenceDriftFacts> items, CancellationToken ct) => inner.ExplainGeofenceDriftAsync(items, ct);
        public Task<AiPriceAdvice?> AdviseZonePriceAsync(ZonePriceFacts facts, CancellationToken ct) => inner.AdviseZonePriceAsync(facts, ct);
    }

    /// <summary>Slot A-01 as a 1.5 x 2 m north-south rectangle, a neighbour ~3 m north and a tree ~5 m east.</summary>
    private static async Task MeasureSlot100(Fixture f)
    {
        using var db = f.NewDb();
        var slot = await db.SidewalkSlots.SingleAsync(s => s.slot_id == 100);
        slot.width_meters = 1.5m;
        slot.length_meters = 2m;
        slot.bearing_degrees = 0m;
        db.SidewalkSlots.Add(new SidewalkSlot { slot_id = 105, zone_id = 1, slot_code = "A-02", source = "WARD_DEFINED", slot_status = "AVAILABLE", latitude = 10.000027m, longitude = 106m, width_meters = 1.5m, length_meters = 2m, bearing_degrees = 0m });
        db.StreetFeatures.Add(new StreetFeature { feature_id = 50, zone_id = 1, feature_type = "TREE", label = "Cây bàng", latitude = 10m, longitude = 106.000046m });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_signed_contract_keeps_the_ground_it_let_even_if_the_slot_changes_later()
    {
        using var f = await Fixture.Create();
        await MeasureSlot100(f);
        await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);

        long contractId;
        using (var db = f.NewDb())
        {
            var contract = await db.RentalContracts.SingleAsync(c => c.application_id == 1);
            contractId = contract.contract_id;
            Assert.Equal((10m, 106m, 1.5m, 2m, 0m), (contract.slot_latitude!.Value, contract.slot_longitude!.Value,
                contract.slot_width_meters!.Value, contract.slot_length_meters!.Value, contract.slot_bearing_degrees!.Value));
            (await db.SidewalkSlots.SingleAsync(s => s.slot_id == 100)).width_meters = 3m;
            await db.SaveChangesAsync();
        }

        using var read = f.NewDb();
        var survey = (await new RentalContractRepository(read).GetSlotSurveyAsync(contractId, default))!;

        Assert.Equal("CONTRACT", survey.Source);
        Assert.Equal(1.5m, survey.WidthMeters);
        Assert.Equal(3m, survey.AreaSquareMeters);
        var neighbor = Assert.Single(survey.Neighbors);
        Assert.Equal("A-02", neighbor.SlotCode);
        Assert.InRange(neighbor.EdgeGapMeters, 0.9, 1.1);
        Assert.Equal(0, neighbor.DirectionDegrees);
        var tree = Assert.Single(survey.Landmarks);
        Assert.Equal("Cây bàng", tree.Label);
        Assert.Equal(0, tree.AlongMeters);
        Assert.InRange(tree.CrossMeters, 4.2, 4.4);
        Assert.Equal(90, tree.DirectionDegrees);
    }

    [Fact]
    public async Task An_inspection_shows_the_survey_in_the_officers_ward_only()
    {
        using var f = await Fixture.Create();
        var (own, other) = await SeedPermitsInTwoWards(f);
        await MeasureSlot100(f);

        var mine = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest(own, null, null, null), default);
        var theirs = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest(other, null, null, null), default);

        // Seeded straight into the table, so the contract recorded no ground of its own.
        Assert.Equal("SLOT", mine.Survey!.Source);
        Assert.Equal("A-02", Assert.Single(mine.Survey.Neighbors).SlotCode);
        Assert.True(theirs.Found);
        Assert.Null(theirs.Survey);
    }

    private sealed class Fixture : IDisposable
    {
        public SqliteConnection Connection { get; } = new("Data Source=:memory:");
        public WardActor Actor { get; } = new(1, 1, "Cán bộ phường", "Chủ tịch UBND Phường");

        public static async Task<Fixture> Create()
        {
            var f = new Fixture();
            await f.Connection.OpenAsync();
            using var db = f.NewDb();
            await db.Database.EnsureCreatedAsync();

            db.Roles.AddRange(
                new Role { role_code = "WARD_AUTHORITY", role_name = "Ward" },
                new Role { role_code = "VENDOR", role_name = "Vendor" });
            db.AdministrativeUnits.AddRange(
                new AdministrativeUnit { unit_id = 1, unit_type = "WARD", unit_name = "Phường 1" },
                new AdministrativeUnit { unit_id = 2, unit_type = "WARD", unit_name = "Phường 2" });
            db.UserAccounts.AddRange(
                new UserAccount { user_id = 1, phone_number = "0900000001", password_hash = "x", full_name = "Cán bộ", role_code = "WARD_AUTHORITY", ward_unit_id = 1, account_status = "ACTIVE" },
                new UserAccount { user_id = 2, phone_number = "0900000002", password_hash = "x", full_name = "Cán bộ 2", role_code = "WARD_AUTHORITY", ward_unit_id = 2, account_status = "ACTIVE" },
                new UserAccount { user_id = 10, phone_number = "0900000010", password_hash = "x", full_name = "Chủ hộ A", role_code = "VENDOR", account_status = "ACTIVE" },
                new UserAccount { user_id = 11, phone_number = "0900000011", password_hash = "x", full_name = "Chủ hộ B", role_code = "VENDOR", account_status = "ACTIVE" });
            db.Vendors.AddRange(
                new Vendor { vendor_id = 10, user_id = 10 },
                new Vendor { vendor_id = 11, user_id = 11 });
            db.BusinessRegistrations.AddRange(
                new BusinessRegistration { registration_id = 1, vendor_id = 10, ward_unit_id = 1, vendor_type = "ITINERANT", display_name = "Hộ A", registration_status = "APPROVED" },
                new BusinessRegistration { registration_id = 2, vendor_id = 11, ward_unit_id = 1, vendor_type = "ITINERANT", display_name = "Hộ B", registration_status = "SUBMITTED" });
            db.PricingZones.Add(new PricingZone { zone_id = 1, ward_unit_id = 1, zone_name = "Khu A", price_per_day = 50000, created_by = 1 });
            db.SidewalkSlots.Add(new SidewalkSlot { slot_id = 100, zone_id = 1, slot_code = "A-01", source = "WARD_DEFINED", slot_status = "PENDING_APPLICATION", latitude = 10, longitude = 106 });
            db.RentalApplications.AddRange(
                new RentalApplication { application_id = 1, registration_id = 1, slot_id = 100, application_method = "MANUAL_SELECTED", application_status = "PENDING", requested_term_days = 30 },
                new RentalApplication { application_id = 2, registration_id = 1, slot_id = 100, application_method = "MANUAL_SELECTED", application_status = "PENDING", requested_term_days = 30 });
            db.ViolationTypes.Add(new ViolationType { violation_type_code = "UNAUTHORIZED_BUSINESS_USE", description = "Sử dụng trái phép vỉa hè", is_active = true });
            db.PenaltyFeeSchedules.AddRange(
                new PenaltyFeeSchedule { penalty_schedule_id = 1, ward_unit_id = 1, violation_type = "UNAUTHORIZED_BUSINESS_USE", penalty_amount = 2500000, legal_basis = "Nghị định 168/2024/NĐ-CP", created_by = 1 },
                new PenaltyFeeSchedule { penalty_schedule_id = 2, ward_unit_id = 2, violation_type = "UNAUTHORIZED_BUSINESS_USE", penalty_amount = 9999999, legal_basis = "Khung khác phường 2", created_by = 2 });

            await db.SaveChangesAsync();
            return f;
        }

        public TestContext NewDb() =>
            new(new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(Connection).Options);

        /// <summary>Shared by every service of this fixture, as the singleton is in the API.</summary>
        public DocumentCheckFailures DocumentCheckFailures { get; } = new();

        public WardComplianceService NewService(IAiComplianceService? ai = null, TimeProvider? clock = null)
        {
            // One context per service, shared with its KYC repository, so both see the same
            // change tracker -- mirrors the scoped lifetimes in DependencyInjection.
            var db = NewDb();
            return new WardComplianceService(
                db,
                new PermitTokenService(Options.Create(new PermitSettings { SigningKey = "test-only-signing-key-0123456789" })),
                ai ?? new NoOpAiComplianceService(),
                new KycResultRepository(db, new DateTimeProvider()),
                new AiAssistanceLogs(db, clock ?? TimeProvider.System),
                clock ?? TimeProvider.System,
                new RegistrationDocumentGenerator(),
                DocumentCheckFailures);
        }

        public void Dispose() => Connection.Dispose();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Signs QR payloads with the same key as Fixture.NewService, as a real permit would be.
    private static readonly PermitTokenService Tokens =
        new(Options.Create(new PermitSettings { SigningKey = "test-only-signing-key-0123456789" }));

    /// <summary>A permit on slot 100 (ward 1) and one on slot 200, which belongs to ward 2.</summary>
    private static async Task<(string OwnPayload, string OtherPayload)> SeedPermitsInTwoWards(Fixture f)
    {
        var today = BusinessCalendar.Today(TimeProvider.System);
        var ownPayload = Tokens.Create(910, DateTime.UtcNow);
        var otherPayload = Tokens.Create(911, DateTime.UtcNow);
        using var seed = f.NewDb();
        seed.PricingZones.Add(new PricingZone { zone_id = 2, ward_unit_id = 2, zone_name = "Khu B", price_per_day = 40000, created_by = 2 });
        seed.SidewalkSlots.Add(new SidewalkSlot { slot_id = 200, zone_id = 2, slot_code = "B-01", source = "WARD_DEFINED", slot_status = "ACTIVE", latitude = 10, longitude = 106 });
        seed.RentalApplications.Add(new RentalApplication { application_id = 20, registration_id = 1, slot_id = 200, application_method = "MANUAL_SELECTED", application_status = "APPROVED", requested_term_days = 30 });
        seed.RentalContracts.AddRange(
            new RentalContract { contract_id = 910, application_id = 1, slot_id = 100, vendor_id = 10, start_date = today, end_date = today.AddDays(30), contract_status = "ACTIVE", created_at = DateTime.UtcNow },
            new RentalContract { contract_id = 911, application_id = 20, slot_id = 200, vendor_id = 10, start_date = today, end_date = today.AddDays(30), contract_status = "ACTIVE", created_at = DateTime.UtcNow });
        await seed.SaveChangesAsync();
        seed.DigitalPermits.AddRange(
            new DigitalPermit { permit_id = 960, contract_id = 910, qr_payload = ownPayload, permit_status = "ACTIVE", issued_at = DateTime.UtcNow },
            new DigitalPermit { permit_id = 961, contract_id = 911, qr_payload = otherPayload, permit_status = "ACTIVE", issued_at = DateTime.UtcNow });
        await seed.SaveChangesAsync();
        // The SQL Server view is not created by EnsureCreated; a table with the same shape stands in for it.
        await seed.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS vw_PermitValidity (permit_id INTEGER, contract_id INTEGER, qr_payload TEXT, slot_id INTEGER,
              vendor_id INTEGER, start_date TEXT, end_date TEXT, permit_status TEXT, contract_status TEXT, effective_status TEXT)
            """);
        await seed.Database.ExecuteSqlRawAsync(
            "INSERT INTO vw_PermitValidity VALUES (960, 910, {0}, 100, 10, {2}, {3}, 'ACTIVE', 'ACTIVE', 'VALID'), " +
            "(961, 911, {1}, 200, 10, {2}, {3}, 'ACTIVE', 'ACTIVE', 'VALID')",
            ownPayload, otherPayload, today.ToString("yyyy-MM-dd"), today.AddDays(30).ToString("yyyy-MM-dd"));
        return (ownPayload, otherPayload);
    }

    /// Deterministic no-op double: every test in this file exercises DB/business-rule
    /// behavior, not the AI provider (see AiComplianceServiceTests for that).
    private sealed class NoOpAiComplianceService : IAiComplianceService
    {
        public Task<AiIdExtractionResult> ExtractIdDocumentAsync(IReadOnlyList<WardEvidenceDto> evidence, CancellationToken ct) =>
            Task.FromResult(new AiIdExtractionResult(null, null, null, 0, false));

        public Task<AiDocumentCheckResult> CompareDeclaredProfileAsync(string declaredName, string? extractedIdNumber, string declaredAddress, AiIdExtractionResult extraction, CancellationToken ct) =>
            Task.FromResult(new AiDocumentCheckResult(0, false, true, "[test]", Array.Empty<string>(), false));

        public Task<AiEncroachmentResult> AnalyzeInspectionPhotoAsync(string photoUrl, double? slotWidth, double? slotLength, CancellationToken ct) =>
            Task.FromResult(new AiEncroachmentResult(false, 0, "[test]", Array.Empty<string>(), false));

        public Task<AiLegalSuggestion> ClassifyAndDraftAsync(string? description, IReadOnlyList<PenaltyScheduleItemDto> availableSchedules, CancellationToken ct) =>
            Task.FromResult(new AiLegalSuggestion("UNKNOWN", null, null, null, "[test]", "[test]", false));

        public Task<string> AnswerVendorAssistantAsync(string question, string? context, CancellationToken ct) =>
            Task.FromResult("[test] Trợ lý StreetBiz sẵn sàng hỗ trợ.");

        public Task<AiProposalAssessment> AssessProposalSiteAsync(AiProposalSiteInput input, CancellationToken ct) =>
            Task.FromResult(AiInsightRules.FallbackProposalAssessment(input));

        public Task<IReadOnlyDictionary<long, string>?> ExplainGeofenceDriftAsync(IReadOnlyList<GeofenceDriftFacts> items, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<long, string>?>(null);

        public Task<AiPriceAdvice?> AdviseZonePriceAsync(ZonePriceFacts facts, CancellationToken ct) =>
            Task.FromResult<AiPriceAdvice?>(null);
    }

    /// Counts provider calls; `ProviderDown` makes it answer like the real service does
    /// when the AI provider is unreachable (IsAiGenerated = false).
    private sealed class CountingAiComplianceService : IAiComplianceService
    {
        private readonly NoOpAiComplianceService inner = new();
        public int Extractions { get; private set; }
        public int Comparisons { get; private set; }
        public bool ProviderDown { get; init; }

        public Task<AiIdExtractionResult> ExtractIdDocumentAsync(IReadOnlyList<WardEvidenceDto> evidence, CancellationToken ct)
        {
            Extractions++;
            return Task.FromResult(new AiIdExtractionResult("001200000001", "Hộ B", null, 95, !ProviderDown));
        }

        public Task<AiDocumentCheckResult> CompareDeclaredProfileAsync(string declaredName, string? extractedIdNumber, string declaredAddress, AiIdExtractionResult extraction, CancellationToken ct)
        {
            Comparisons++;
            return Task.FromResult(new AiDocumentCheckResult(
                92, true, false, $"check #{Comparisons}", Array.Empty<string>(), IsAiGenerated: !ProviderDown));
        }

        public Task<AiEncroachmentResult> AnalyzeInspectionPhotoAsync(string photoUrl, double? slotWidth, double? slotLength, CancellationToken ct) =>
            inner.AnalyzeInspectionPhotoAsync(photoUrl, slotWidth, slotLength, ct);

        public Task<AiLegalSuggestion> ClassifyAndDraftAsync(string? description, IReadOnlyList<PenaltyScheduleItemDto> availableSchedules, CancellationToken ct) =>
            inner.ClassifyAndDraftAsync(description, availableSchedules, ct);

        public Task<string> AnswerVendorAssistantAsync(string question, string? context, CancellationToken ct) =>
            inner.AnswerVendorAssistantAsync(question, context, ct);

        public Task<AiProposalAssessment> AssessProposalSiteAsync(AiProposalSiteInput input, CancellationToken ct) =>
            inner.AssessProposalSiteAsync(input, ct);

        public Task<IReadOnlyDictionary<long, string>?> ExplainGeofenceDriftAsync(IReadOnlyList<GeofenceDriftFacts> items, CancellationToken ct) =>
            inner.ExplainGeofenceDriftAsync(items, ct);

        public Task<AiPriceAdvice?> AdviseZonePriceAsync(ZonePriceFacts facts, CancellationToken ct) =>
            inner.AdviseZonePriceAsync(facts, ct);
    }

    /// Never answers until cancelled, like a provider that hangs.
    private sealed class HangingAiComplianceService : IAiComplianceService
    {
        private readonly NoOpAiComplianceService inner = new();

        public async Task<AiIdExtractionResult> ExtractIdDocumentAsync(IReadOnlyList<WardEvidenceDto> evidence, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }

        public Task<AiDocumentCheckResult> CompareDeclaredProfileAsync(string declaredName, string? extractedIdNumber, string declaredAddress, AiIdExtractionResult extraction, CancellationToken ct) =>
            inner.CompareDeclaredProfileAsync(declaredName, extractedIdNumber, declaredAddress, extraction, ct);

        public Task<AiEncroachmentResult> AnalyzeInspectionPhotoAsync(string photoUrl, double? slotWidth, double? slotLength, CancellationToken ct) =>
            inner.AnalyzeInspectionPhotoAsync(photoUrl, slotWidth, slotLength, ct);

        public Task<AiLegalSuggestion> ClassifyAndDraftAsync(string? description, IReadOnlyList<PenaltyScheduleItemDto> availableSchedules, CancellationToken ct) =>
            inner.ClassifyAndDraftAsync(description, availableSchedules, ct);

        public Task<string> AnswerVendorAssistantAsync(string question, string? context, CancellationToken ct) =>
            inner.AnswerVendorAssistantAsync(question, context, ct);

        public Task<AiProposalAssessment> AssessProposalSiteAsync(AiProposalSiteInput input, CancellationToken ct) =>
            inner.AssessProposalSiteAsync(input, ct);

        public Task<IReadOnlyDictionary<long, string>?> ExplainGeofenceDriftAsync(IReadOnlyList<GeofenceDriftFacts> items, CancellationToken ct) =>
            inner.ExplainGeofenceDriftAsync(items, ct);

        public Task<AiPriceAdvice?> AdviseZonePriceAsync(ZonePriceFacts facts, CancellationToken ct) =>
            inner.AdviseZonePriceAsync(facts, ct);
    }

    private sealed class TestContext(DbContextOptions<StreetBizDbContext> options) : StreetBizDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            foreach (var entity in modelBuilder.Model.GetEntityTypes())
                foreach (var property in entity.GetProperties())
                {
                    if (property.GetComputedColumnSql() is not null)
                    {
                        property.SetComputedColumnSql(null);
                        property.ValueGenerated = ValueGenerated.Never;
                    }
                    property.SetDefaultValueSql(null);
                }
        }
    }
}
