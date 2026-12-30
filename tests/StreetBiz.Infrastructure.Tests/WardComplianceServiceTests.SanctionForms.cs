using DocumentFormat.OpenXml.Packaging;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// The forms of an administrative sanction beyond the fine (Điều 21-26 Luật XLVPHC): a warning as
/// the main sanction, the permit suspended for a set time, and exhibits held at the scene and then
/// confiscated or given back.
/// </summary>
public sealed partial class WardComplianceServiceTests
{
    private const string Type = "UNAUTHORIZED_BUSINESS_USE";

    private static DateOnly TodayVn => BusinessCalendar.Today(TimeProvider.System);

    /// <summary>An ACTIVE contract with an ACTIVE permit on slot 100, held by vendor 10. A contract
    /// is approved from one application, so each extra one gets an application of its own.</summary>
    private static async Task SeedPermit(Fixture f, long contractId, long permitId, long applicationId = 1)
    {
        using var seed = f.NewDb();
        if (applicationId != 1)
        {
            seed.RentalApplications.Add(new RentalApplication
            {
                application_id = applicationId, registration_id = 1, slot_id = 100,
                application_method = "MANUAL_SELECTED", application_status = "APPROVED", requested_term_days = 30
            });
        }

        seed.RentalContracts.Add(new RentalContract
        {
            contract_id = contractId, application_id = applicationId, slot_id = 100, vendor_id = 10,
            start_date = TodayVn, end_date = TodayVn.AddDays(30),
            contract_status = ContractStatuses.Active, created_at = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
        seed.DigitalPermits.Add(new DigitalPermit
        {
            permit_id = permitId, contract_id = contractId, qr_payload = $"payload-{permitId}",
            permit_status = PermitStatuses.Active, issued_at = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
    }

    private static async Task<long> Record(Fixture f, long? contractId = null, IReadOnlyList<ViolationExhibitInput>? exhibits = null)
    {
        var detail = await f.NewService().RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            contractId, contractId is null ? 100 : null, contractId is null ? 10 : null,
            Type, "Bày bàn ghế lấn lối đi", null, Exhibits: exhibits), default);
        return detail.ViolationId;
    }

    private static SanctionWardViolationRequest Decision(
        string number = "QD-01",
        string form = SanctionForms.Fine,
        string? warningReason = null,
        long? amountOverride = null,
        int? suspensionMonths = null,
        IReadOnlyList<long>? confiscate = null,
        string? suspensionReason = null,
        bool intentional = true) =>
        new(1, number, null, AmountOverride: amountOverride, SanctionForm: form, WarningReason: warningReason,
            PermitSuspensionMonths: suspensionMonths, ConfiscatedExhibitIds: confiscate,
            PermitSuspensionReason: suspensionReason, ConfiscationIntentional: intentional);

    /// <summary>An exhibit held with its condition written down and sealed, to verify facts.</summary>
    private static ViolationExhibitInput Held(
        string description, decimal quantity, string unit, string? photo = null, string? witness = null, bool? signed = true) =>
        new(description, quantity, unit, photo, Condition: "Còn nguyên, đã qua sử dụng", HoldGround: ExhibitHoldGrounds.Verify,
            Sealed: true, ViolatorSigned: signed, WitnessName: witness);

    /// <summary>What rate row 1 allows besides the fine (the fixture's row allows nothing).</summary>
    private static async Task Allow(Fixture f, bool warning = false, int? minMonths = null, int? maxMonths = null, bool confiscation = false)
    {
        using var seed = f.NewDb();
        var row = await seed.PenaltyFeeSchedules.SingleAsync(s => s.penalty_schedule_id == 1);
        row.allows_warning = warning;
        row.permit_suspension_min_months = minMonths;
        row.permit_suspension_max_months = maxMonths;
        row.allows_confiscation = confiscation;
        await seed.SaveChangesAsync();
    }

    /// <summary>The hold decision for the given exhibits, by the fixture's sanction authority.</summary>
    private static Task<WardViolationDetailDto> DecideHold(Fixture f, long violationId, params long[] ids) =>
        f.NewService().DecideExhibitHoldAsync(f.Actor, violationId, new ExhibitHoldDecisionRequest("QD-TG-01", ids), default);

    [Fact]
    public async Task A_warning_is_a_decision_with_nothing_to_pay()
    {
        using var f = await Fixture.Create();
        await Allow(f, warning: true);
        var violationId = await Record(f);

        var result = await f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(form: SanctionForms.Warning, warningReason: "Vi phạm lần đầu, đã tự khắc phục"), default);

        Assert.Equal(PenaltyStatuses.Warned, result.Status);
        Assert.Equal(SanctionForms.Warning, result.SanctionForm);
        Assert.Equal("Vi phạm lần đầu, đã tự khắc phục", result.WarningReason);
        Assert.Equal(0m, result.PenaltyAmount);
        Assert.Equal("QD-01", result.SanctionDecisionNumber);

        using var read = f.NewDb();
        var penalty = await read.Penalties.SingleAsync();
        Assert.Null(penalty.payment_due_date);
        Assert.Null(penalty.treasury_account_number);
        Assert.False(PenaltyStatuses.IsPayable(penalty.penalty_status));
        var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PENALTY_SANCTION_ISSUED");
        Assert.Contains("cảnh cáo", notice.body);
        Assert.DoesNotContain("Kho bạc", notice.body);
        Assert.Contains(await read.AuditLogs.Select(a => a.details).ToListAsync(), d => d!.Contains("Hình thức: cảnh cáo"));
    }

    [Fact]
    public async Task A_fine_is_still_the_default_form()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f);

        var result = await f.NewService().SanctionViolationAsync(f.Actor, violationId, Decision(), default);

        Assert.Equal((PenaltyStatuses.Unpaid, SanctionForms.Fine, 2_500_000m), (result.Status, result.SanctionForm, result.PenaltyAmount));
        using var read = f.NewDb();
        Assert.NotNull((await read.Penalties.SingleAsync()).payment_due_date);
    }

    [Fact]
    public async Task A_warning_takes_no_amount()
    {
        using var f = await Fixture.Create();
        await Allow(f, warning: true);
        var violationId = await Record(f);

        var ex = await Assert.ThrowsAsync<WardException>(() => f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(form: SanctionForms.Warning, warningReason: "Lần đầu", amountOverride: 1_000_000), default));

        Assert.Equal("warning_has_no_amount", ex.ErrorCode);
    }

    [Fact]
    public async Task A_record_takes_one_decision_only()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f);
        await f.NewService().SanctionViolationAsync(f.Actor, violationId, Decision(), default);

        await Assert.ThrowsAsync<ConflictException>(() => f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(number: "QD-02", form: SanctionForms.Warning, warningReason: "Đổi ý"), default));

        using var read = f.NewDb();
        var penalty = await read.Penalties.SingleAsync();
        Assert.Equal(("QD-01", PenaltyStatuses.Unpaid), (penalty.decision_number, penalty.penalty_status));
    }

    [Fact]
    public async Task Suspending_a_permit_for_a_term_records_its_last_day_and_lifting_clears_it()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);

        await f.NewService().ExecutePermitActionAsync(f.Actor, 955,
            new WardPermitActionRequest("SUSPEND", "Tái phạm lấn chiếm", SuspensionMonths: 3), default);

        var lastDay = PermitSuspensionTerms.LastDay(TodayVn, 3);
        using (var read = f.NewDb())
        {
            var permit = await read.DigitalPermits.Include(p => p.contract).SingleAsync(p => p.permit_id == 955);
            Assert.Equal((PermitStatuses.Suspended, ContractStatuses.Suspended, lastDay),
                (permit.permit_status, permit.contract.contract_status, permit.suspended_until));
            var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PERMIT_STATUS_SUSPENDED");
            Assert.Contains($"hiệu lực trở lại từ ngày {lastDay.AddDays(1):dd/MM/yyyy}", notice.body);
        }

        await f.NewService().ExecutePermitActionAsync(f.Actor, 955, new WardPermitActionRequest("REINSTATE", "Đã khắc phục"), default);

        using var after = f.NewDb();
        Assert.Null((await after.DigitalPermits.SingleAsync(p => p.permit_id == 955)).suspended_until);
    }

    [Fact]
    public async Task A_suspension_without_a_term_lasts_until_the_ward_lifts_it()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);

        await f.NewService().ExecutePermitActionAsync(f.Actor, 955, new WardPermitActionRequest("SUSPEND", "Nợ phí thuê ô"), default);

        using var read = f.NewDb();
        var permit = await read.DigitalPermits.SingleAsync(p => p.permit_id == 955);
        Assert.Equal(PermitStatuses.Suspended, permit.permit_status);
        Assert.Null(permit.suspended_until);
    }

    [Fact]
    public async Task Revoking_a_suspended_permit_drops_its_suspension_term()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        await f.NewService().ExecutePermitActionAsync(f.Actor, 955,
            new WardPermitActionRequest("SUSPEND", "Tái phạm", SuspensionMonths: 2), default);

        await RevokeInTwoSteps(f, 955, "Tái phạm nhiều lần");

        using var read = f.NewDb();
        var permit = await read.DigitalPermits.SingleAsync(p => p.permit_id == 955);
        Assert.Equal((PermitStatuses.Revoked, (DateOnly?)null), (permit.permit_status, permit.suspended_until));
    }

    [Fact]
    public async Task A_decision_can_suspend_the_permit_for_a_term()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        await Allow(f, minMonths: 3, maxMonths: 9);
        var violationId = await Record(f, contractId: 905);

        var result = await f.NewService().SanctionViolationAsync(f.Actor, violationId, Decision(suspensionMonths: 6), default);

        var lastDay = PermitSuspensionTerms.LastDay(TodayVn, 6);
        Assert.Equal((6, lastDay), (result.PermitSuspensionMonths, result.PermitSuspendedUntil));
        using var read = f.NewDb();
        var permit = await read.DigitalPermits.Include(p => p.contract).SingleAsync(p => p.permit_id == 955);
        Assert.Equal((PermitStatuses.Suspended, ContractStatuses.Suspended, lastDay),
            (permit.permit_status, permit.contract.contract_status, permit.suspended_until));
        Assert.Contains("QD-01", permit.suspension_reason);
        var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PENALTY_SANCTION_ISSUED");
        Assert.Contains("Tước quyền sử dụng giấy phép 6 tháng", notice.body);
    }

    [Fact]
    public async Task A_decision_cannot_suspend_a_permit_the_record_does_not_name()
    {
        using var f = await Fixture.Create();
        await Allow(f, minMonths: 1, maxMonths: 1);
        var violationId = await Record(f); // a slot and a vendor, no contract

        await Assert.ThrowsAsync<ConflictException>(() =>
            f.NewService().SanctionViolationAsync(f.Actor, violationId, Decision(suspensionMonths: 1), default));

        using var read = f.NewDb();
        Assert.False(await read.Penalties.AnyAsync());
    }

    [Fact]
    public async Task A_decision_cannot_suspend_a_permit_already_suspended()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        await Allow(f, minMonths: 1, maxMonths: 1);
        var violationId = await Record(f, contractId: 905);
        await f.NewService().ExecutePermitActionAsync(f.Actor, 955, new WardPermitActionRequest("SUSPEND", "Nợ phí"), default);

        await Assert.ThrowsAsync<ConflictException>(() =>
            f.NewService().SanctionViolationAsync(f.Actor, violationId, Decision(suspensionMonths: 1), default));
    }

    [Fact]
    public async Task A_suspension_is_lifted_the_day_after_its_last_day_and_no_sooner()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        await SeedPermit(f, 906, 956, applicationId: 31);
        await SeedPermit(f, 907, 957, applicationId: 32);
        var today = TodayVn;
        using (var seed = f.NewDb())
        {
            foreach (var (id, until) in new (long, DateOnly?)[] { (955, today.AddDays(-1)), (956, today), (957, null) })
            {
                var permit = await seed.DigitalPermits.Include(p => p.contract).SingleAsync(p => p.permit_id == id);
                permit.permit_status = PermitStatuses.Suspended;
                permit.suspended_at = DateTime.UtcNow.AddMonths(-1);
                permit.suspension_reason = "Theo quyết định";
                permit.suspended_until = until;
                permit.contract.contract_status = ContractStatuses.Suspended;
            }

            await seed.SaveChangesAsync();
        }

        using (var db = f.NewDb())
        {
            Assert.Equal(1, await new PermitSuspensionExpirySweeper(db, TimeProvider.System).SweepAsync(default));
        }

        using var read = f.NewDb();
        var permits = await read.DigitalPermits.Include(p => p.contract).OrderBy(p => p.permit_id).ToListAsync();
        Assert.Equal(
            new[] { (PermitStatuses.Active, ContractStatuses.Active), (PermitStatuses.Suspended, ContractStatuses.Suspended), (PermitStatuses.Suspended, ContractStatuses.Suspended) },
            permits.Select(p => (p.permit_status, p.contract.contract_status)).ToArray());
        Assert.Null(permits[0].suspended_until);
        var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PERMIT_REINSTATED");
        Assert.Equal((10L, 955L), (notice.user_id, notice.related_entity_id!.Value));

        using var again = f.NewDb();
        Assert.Equal(0, await new PermitSuspensionExpirySweeper(again, TimeProvider.System).SweepAsync(default));
    }

    [Fact]
    public async Task A_contract_that_expired_while_suspended_is_not_brought_back_by_the_sweep()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        await SeedPermit(f, 906, 956, applicationId: 31);
        using (var seed = f.NewDb())
        {
            foreach (var (id, contractStatus) in new[] { (955L, ContractStatuses.Expired), (956L, ContractStatuses.Suspended) })
            {
                var permit = await seed.DigitalPermits.Include(p => p.contract).SingleAsync(p => p.permit_id == id);
                permit.permit_status = PermitStatuses.Suspended;
                permit.suspended_at = DateTime.UtcNow.AddMonths(-1);
                permit.suspension_reason = "Theo quyết định";
                permit.suspended_until = TodayVn.AddDays(-1);
                permit.contract.contract_status = contractStatus;
            }

            await seed.SaveChangesAsync();
        }

        using (var db = f.NewDb())
        {
            Assert.Equal(1, await new PermitSuspensionExpirySweeper(db, TimeProvider.System).SweepAsync(default));
        }

        using var read = f.NewDb();
        var permits = await read.DigitalPermits.Include(p => p.contract).OrderBy(p => p.permit_id).ToListAsync();
        Assert.Equal(
            new[] { (PermitStatuses.Suspended, ContractStatuses.Expired), (PermitStatuses.Active, ContractStatuses.Active) },
            permits.Select(p => (p.permit_status, p.contract.contract_status)).ToArray());
        var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PERMIT_REINSTATED");
        Assert.Equal(956L, notice.related_entity_id);
    }

    [Fact]
    public async Task Exhibits_are_held_on_the_record_and_settled_by_the_decision()
    {
        using var f = await Fixture.Create();
        await Allow(f, warning: true, confiscation: true);
        var violationId = await Record(f, exhibits:
        [
            Held("Bàn nhựa", 2, "cái"),
            Held("Ô che nắng", 1, "chiếc"),
        ]);
        var service = f.NewService();

        var added = await service.AddExhibitAsync(f.Actor, violationId, Held("Ghế nhựa", 4, "cái"), default);
        Assert.Equal(3, added.Exhibits!.Count);
        Assert.All(added.Exhibits, e => Assert.Equal(ExhibitStatuses.Held, e.Status));
        var (table, umbrella, chairs) = (added.Exhibits[0].ExhibitId, added.Exhibits[1].ExhibitId, added.Exhibits[2].ExhibitId);

        var returned = await f.NewService().ReturnExhibitAsync(f.Actor, violationId, chairs,
            new ReturnViolationExhibitRequest("Ghế của nhà bên cạnh, giữ nhầm"), default);
        Assert.Equal(ExhibitStatuses.Returned, returned.Exhibits!.Single(e => e.ExhibitId == chairs).Status);

        // Only an exhibit still held can be confiscated.
        var refused = await Assert.ThrowsAsync<WardException>(() => f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(confiscate: [chairs]), default));
        Assert.Equal("exhibit_not_held", refused.ErrorCode);

        await DecideHold(f, violationId, table);
        var decided = await f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(form: SanctionForms.Warning, warningReason: "Lần đầu", confiscate: [table]), default);

        var byId = decided.Exhibits!.ToDictionary(e => e.ExhibitId);
        Assert.Equal(ExhibitStatuses.Confiscated, byId[table].Status);
        Assert.Equal(ExhibitStatuses.Returned, byId[umbrella].Status);
        Assert.Contains("QD-01", byId[umbrella].ResolutionNote);
        Assert.Equal("Ghế của nhà bên cạnh, giữ nhầm", byId[chairs].ResolutionNote);

        using var read = f.NewDb();
        var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PENALTY_SANCTION_ISSUED");
        Assert.Contains("Tịch thu tang vật: 2 cái Bàn nhựa", notice.body);
        Assert.Contains("Trả lại tang vật: 1 chiếc Ô che nắng", notice.body);
        Assert.All(await read.ViolationExhibits.ToListAsync(), e => Assert.Equal(f.Actor.UserId, e.resolved_by));

        // Once decided, the record's exhibits are settled.
        await Assert.ThrowsAsync<ConflictException>(() => f.NewService().AddExhibitAsync(f.Actor, violationId,
            Held("Xe đẩy", 1, "chiếc"), default));
    }

    [Fact]
    public async Task An_exhibit_photo_must_be_the_officers_own_upload()
    {
        using var f = await Fixture.Create();

        var ex = await Assert.ThrowsAsync<WardException>(() => Record(f, exhibits:
            [Held("Bàn nhựa", 1, "cái", photo: "https://evil.example/x.jpg")]));

        Assert.Equal("evidence_invalid", ex.ErrorCode);
        using var read = f.NewDb();
        Assert.False(await read.Violations.AnyAsync());
    }

    [Fact]
    public async Task Another_wards_officer_cannot_touch_the_exhibits()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [Held("Bàn nhựa", 1, "cái")]);
        var otherWard = new WardActor(2, 2, "Cán bộ 2", "Chủ tịch UBND Phường 2");

        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().AddExhibitAsync(otherWard, violationId,
            Held("Ghế", 1, "cái"), default));
        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().ReturnExhibitAsync(otherWard, violationId, 1,
            new ReturnViolationExhibitRequest("Trả"), default));
    }

    [Fact]
    public async Task The_record_document_lists_the_held_exhibits()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [Held("Bàn nhựa", 2, "cái")]);

        var doc = await f.NewService().GenerateViolationDocumentAsync(f.Actor, violationId, default);

        using var stream = new MemoryStream(doc.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("Tạm giữ tang vật, phương tiện vi phạm hành chính", text);
        Assert.Contains("1. 2 cái Bàn nhựa; tình trạng: Còn nguyên, đã qua sử dụng", text);
        Assert.Contains("đã niêm phong", text);
    }

    // ---- Only what the decree provides (Điều 22, 25, 26) ----

    [Fact]
    public async Task A_warning_needs_a_rate_row_that_provides_one()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f);

        var ex = await Assert.ThrowsAsync<WardException>(() => f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(form: SanctionForms.Warning, warningReason: "Lần đầu"), default));

        Assert.Equal("warning_not_provided", ex.ErrorCode);
        using var read = f.NewDb();
        Assert.False(await read.Penalties.AnyAsync());
    }

    [Theory]
    [InlineData(14, 0, true)]
    [InlineData(15, 360, true)]
    [InlineData(16, 0, false)]
    [InlineData(13, 360, false)]
    public async Task A_violator_aged_14_to_under_16_may_always_be_warned(int years, int extraDays, bool allowed)
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f);
        using (var seed = f.NewDb())
        {
            var violation = await seed.Violations.SingleAsync();
            var violationDate = BusinessCalendar.Today(TimeProvider.System);
            violation.violator_date_of_birth = violationDate.AddYears(-years).AddDays(-extraDays);
            await seed.SaveChangesAsync();
        }

        var detail = await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default);
        Assert.Equal(allowed, detail.ViolatorIsMinorForWarning);

        var decide = () => f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(form: SanctionForms.Warning, warningReason: "Người chưa thành niên"), default);
        if (allowed)
        {
            Assert.Equal(PenaltyStatuses.Warned, (await decide()).Status);
        }
        else
        {
            Assert.Equal("warning_not_provided", (await Assert.ThrowsAsync<WardException>(decide)).ErrorCode);
        }
    }

    [Fact]
    public async Task A_suspension_needs_a_frame_on_the_rate_row()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        var violationId = await Record(f, contractId: 905);

        var ex = await Assert.ThrowsAsync<WardException>(() =>
            f.NewService().SanctionViolationAsync(f.Actor, violationId, Decision(suspensionMonths: 1), default));

        Assert.Equal("suspension_not_provided", ex.ErrorCode);
    }

    [Theory]
    [InlineData(2, null, "suspension_out_of_frame")]
    [InlineData(10, "Tái phạm", "suspension_out_of_frame")]
    [InlineData(4, null, "suspension_reason_required")]
    [InlineData(4, "   ", "suspension_reason_required")]
    public async Task A_suspension_term_stays_in_the_frame_and_off_the_middle_needs_a_reason(int months, string? reason, string code)
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        await Allow(f, minMonths: 3, maxMonths: 9); // middle: 6
        var violationId = await Record(f, contractId: 905);

        var ex = await Assert.ThrowsAsync<WardException>(() => f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(suspensionMonths: months, suspensionReason: reason), default));

        Assert.Equal(code, ex.ErrorCode);
    }

    [Fact]
    public async Task A_suspension_off_the_middle_records_its_reason()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
        await Allow(f, minMonths: 3, maxMonths: 9);
        var violationId = await Record(f, contractId: 905);

        var result = await f.NewService().SanctionViolationAsync(f.Actor, violationId,
            Decision(suspensionMonths: 4, suspensionReason: "Đã tự nguyện khắc phục"), default);

        Assert.Equal((4, "Đã tự nguyện khắc phục"), (result.PermitSuspensionMonths, result.PermitSuspensionReason));
        using var read = f.NewDb();
        var notice = await read.Notifications.SingleAsync(n => n.notification_type == "PENALTY_SANCTION_ISSUED");
        Assert.Contains("(lý do: Đã tự nguyện khắc phục)", notice.body);
    }

    [Theory]
    [InlineData(1, 2, 1)]
    [InlineData(1, 3, 2)]
    [InlineData(6, 6, 6)]
    public void The_middle_of_a_frame_rounds_down(int min, int max, int expected) =>
        Assert.Equal(expected, PermitSuspensionTerms.Midpoint(min, max));

    [Fact]
    public async Task Confiscation_needs_the_rate_row_the_intent_and_a_hold_decision()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [Held("Bàn nhựa", 1, "cái")]);
        var table = (await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default)).Exhibits![0].ExhibitId;

        async Task<string> Refused(SanctionWardViolationRequest request) =>
            (await Assert.ThrowsAsync<WardException>(() => f.NewService().SanctionViolationAsync(f.Actor, violationId, request, default))).ErrorCode;

        Assert.Equal("confiscation_not_provided", await Refused(Decision(confiscate: [table])));
        await Allow(f, confiscation: true);
        Assert.Equal("confiscation_intent_required", await Refused(Decision(confiscate: [table], intentional: false)));
        Assert.Equal("exhibit_hold_undecided", await Refused(Decision(confiscate: [table])));

        await DecideHold(f, violationId, table);
        var decided = await f.NewService().SanctionViolationAsync(f.Actor, violationId, Decision(confiscate: [table]), default);
        Assert.Equal(ExhibitStatuses.Confiscated, decided.Exhibits!.Single().Status);
    }

    // ---- Tạm giữ (Điều 125) ----

    [Fact]
    public async Task A_hold_lasts_seven_working_days_and_records_its_condition_and_ground()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits:
        [
            new ViolationExhibitInput("Xe đẩy", 1, "chiếc", Condition: "Móp góc trái", HoldGround: ExhibitHoldGrounds.Prevent,
                Sealed: false, UnsealedReason: "Phương tiện cồng kềnh, không niêm phong được"),
        ]);

        var exhibit = (await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default)).Exhibits!.Single();

        Assert.Equal(BusinessCalendar.AddWorkingDays(TodayVn, 7), exhibit.HoldUntil);
        Assert.Equal(("Móp góc trái", ExhibitHoldGrounds.Prevent, false, "Phương tiện cồng kềnh, không niêm phong được", true),
            (exhibit.Condition, exhibit.HoldGround, exhibit.Sealed, exhibit.UnsealedReason, exhibit.HeldWithRecord));
        Assert.Null(exhibit.ViolatorSigned);
        Assert.False(exhibit.HoldDecisionOverdue);
        Assert.False(exhibit.HoldExpired);
    }

    [Fact]
    public async Task Holding_exhibits_tells_the_wards_sanction_authorities_to_decide_within_24_hours()
    {
        using var f = await Fixture.Create();
        using (var seed = f.NewDb())
        {
            seed.UserAccounts.Add(new UserAccount
            {
                user_id = 50, phone_number = "0900000050", password_hash = "x", full_name = "Phó Chủ tịch",
                role_code = "WARD_AUTHORITY", ward_unit_id = 1, account_status = "ACTIVE", sanction_authority_title = "Phó Chủ tịch UBND Phường"
            });
            seed.UserAccounts.Add(new UserAccount
            {
                user_id = 51, phone_number = "0900000051", password_hash = "x", full_name = "Cán bộ tuần tra",
                role_code = "WARD_AUTHORITY", ward_unit_id = 1, account_status = "ACTIVE"
            });
            await seed.SaveChangesAsync();
        }

        await Record(f, exhibits: [Held("Bàn nhựa", 2, "cái")]);

        using var read = f.NewDb();
        var notices = await read.Notifications.Where(n => n.notification_type == WorkNotificationTypes.ExhibitHeld).ToListAsync();
        var notice = Assert.Single(notices);
        Assert.Equal(50L, notice.user_id);
        Assert.Contains("Cần ra quyết định tạm giữ trước", notice.body);
        Assert.Contains("Điều 125 khoản 2", notice.body);
    }

    [Fact]
    public async Task Only_a_sanction_authority_decides_a_hold_and_only_within_24_hours()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [Held("Bàn nhựa", 1, "cái"), Held("Ghế", 2, "cái")]);
        var ids = (await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default)).Exhibits!.Select(e => e.ExhibitId).ToArray();
        var officer = new WardActor(f.Actor.UserId, f.Actor.WardId, f.Actor.Name, SanctionAuthorityTitle: null);

        await Assert.ThrowsAsync<ForbiddenException>(() => f.NewService().DecideExhibitHoldAsync(officer, violationId,
            new ExhibitHoldDecisionRequest("QD-TG", [ids[0]]), default));

        var decided = await DecideHold(f, violationId, ids[0]);
        var first = decided.Exhibits!.Single(e => e.ExhibitId == ids[0]);
        Assert.Equal("QD-TG-01", first.HoldDecisionNumber);
        Assert.NotNull(first.HoldDecidedAt);
        await Assert.ThrowsAsync<ConflictException>(() => DecideHold(f, violationId, ids[0]));

        using (var seed = f.NewDb())
        {
            var late = await seed.ViolationExhibits.SingleAsync(e => e.exhibit_id == ids[1]);
            late.held_at = DateTime.UtcNow.AddHours(-25);
            await seed.SaveChangesAsync();
        }

        var overdue = (await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default)).Exhibits!.Single(e => e.ExhibitId == ids[1]);
        Assert.True(overdue.HoldDecisionOverdue);
        var ex = await Assert.ThrowsAsync<WardException>(() => DecideHold(f, violationId, ids[1]));
        Assert.Equal("hold_decision_late", ex.ErrorCode);
    }

    [Fact]
    public async Task A_hold_is_extended_by_decision_within_one_or_two_months_of_the_day_held()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [Held("Bàn nhựa", 1, "cái")]);
        var id = (await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default)).Exhibits!.Single().ExhibitId;
        ExtendExhibitHoldRequest Extend(string ground, DateOnly until) => new([id], ground, until, "QD-KD-01", "Chờ xác minh nguồn gốc");

        var undecided = await Assert.ThrowsAsync<WardException>(() => f.NewService().ExtendExhibitHoldAsync(f.Actor, violationId,
            Extend(ExhibitHoldTerms.ExplanationOrVerification, TodayVn.AddMonths(1)), default));
        Assert.Equal("exhibit_hold_undecided", undecided.ErrorCode);

        await DecideHold(f, violationId, id);
        var tooFar = await Assert.ThrowsAsync<WardException>(() => f.NewService().ExtendExhibitHoldAsync(f.Actor, violationId,
            Extend(ExhibitHoldTerms.ExplanationOrVerification, TodayVn.AddMonths(1).AddDays(1)), default));
        Assert.Equal("extension_out_of_range", tooFar.ErrorCode);

        var extended = await f.NewService().ExtendExhibitHoldAsync(f.Actor, violationId,
            Extend(ExhibitHoldTerms.ExplanationOrVerification, TodayVn.AddMonths(1)), default);
        var exhibit = extended.Exhibits!.Single();
        Assert.Equal((TodayVn.AddMonths(1), ExhibitHoldTerms.ExplanationOrVerification, "QD-KD-01"),
            (exhibit.HoldUntil, exhibit.HoldExtensionGround, exhibit.HoldExtensionDecisionNumber));

        var further = await f.NewService().ExtendExhibitHoldAsync(f.Actor, violationId,
            Extend(ExhibitHoldTerms.Complex, TodayVn.AddMonths(2)), default);
        Assert.Equal(TodayVn.AddMonths(2), further.Exhibits!.Single().HoldUntil);
    }

    [Fact]
    public async Task A_hold_past_its_last_day_is_flagged_and_cannot_be_extended()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [Held("Bàn nhựa", 1, "cái")]);
        var id = (await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default)).Exhibits!.Single().ExhibitId;
        await DecideHold(f, violationId, id);
        using (var seed = f.NewDb())
        {
            var exhibit = await seed.ViolationExhibits.SingleAsync();
            exhibit.hold_until = TodayVn.AddDays(-1);
            await seed.SaveChangesAsync();
        }

        Assert.True((await f.NewService().GetViolationDetailAsync(f.Actor, violationId, default)).Exhibits!.Single().HoldExpired);
        var ex = await Assert.ThrowsAsync<WardException>(() => f.NewService().ExtendExhibitHoldAsync(f.Actor, violationId,
            new ExtendExhibitHoldRequest([id], ExhibitHoldTerms.Complex, TodayVn.AddDays(10), "QD-KD", "Phức tạp"), default));
        Assert.Equal("hold_expired", ex.ErrorCode);
    }

    [Fact]
    public async Task An_exhibit_held_later_has_its_own_hold_record_signed_by_a_witness()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [Held("Bàn nhựa", 1, "cái")]);
        var added = await f.NewService().AddExhibitAsync(f.Actor, violationId,
            Held("Ô che nắng", 1, "chiếc", witness: "Trần Văn Bảy", signed: false), default);
        var (onRecord, later) = (added.Exhibits![0], added.Exhibits[1]);
        Assert.Equal((false, (bool?)false, "Trần Văn Bảy"), (later.HeldWithRecord, later.ViolatorSigned, later.WitnessName));

        var doc = await f.NewService().GenerateExhibitHoldDocumentAsync(f.Actor, violationId, later.ExhibitId, default);
        using (var stream = new MemoryStream(doc.Content))
        using (var word = WordprocessingDocument.Open(stream, false))
        {
            var text = word.MainDocumentPart!.Document!.Body!.InnerText;
            string[] items =
            [
                "Mẫu biên bản số 15", "/BB-TG", "BIÊN BẢN",
                "Tạm giữ tang vật, phương tiện vi phạm hành chính,giấy phép, chứng chỉ hành nghề",
                "1. Người có thẩm quyền lập biên bản:", "2. Với sự chứng kiến của:", "Họ và tên: Trần Văn Bảy",
                "Tiến hành tạm giữ và lập biên bản tạm giữ tang vật, phương tiện vi phạm hành chính",
                "2. Tang vật, phương tiện vi phạm hành chính bị tạm giữ, gồm:",
                "Tên tang vật, phương tiện vi phạm hành chínhĐơn vị tínhSố lượngChủng loạiTình trạng, đặc điểmGhi chú",
                "1Ô che nắngchiếc1Còn nguyên, đã qua sử dụng",
                "3. Giấy phép, chứng chỉ hành nghề bị tạm giữ, gồm:",
                "chúng tôi không tạm giữ thêm thứ gì khác.", "4. Ý kiến trình bày của cá nhân vi phạm:",
                "5. Ý kiến trình bày của người chứng kiến (nếu có):", "6. Ý kiến bổ sung (nếu có):",
                "được lập thành 02 bản", "cá nhân vi phạm không ký biên bản",
                "CÁ NHÂN/NGƯỜI ĐẠI DIỆN CỦA TỔ CHỨC VI PHẠM", "NGƯỜI LẬP BIÊN BẢN", "NGƯỜI CHỨNG KIẾN",
                "NGƯỜI NHẬN BIÊN BẢN",
            ];
            var at = 0;
            foreach (var item in items)
            {
                var next = text.IndexOf(item, at, StringComparison.Ordinal);
                Assert.True(next >= 0, $"Missing or out of order: {item}");
                at = next + item.Length;
            }
            // Điều 125 khoản 1, 3, 8: ground, sealing and term go in "Ghi chú".
            Assert.Contains("Tạm giữ để", text);
            Assert.Contains("Tạm giữ đến hết ngày", text);
        }

        var onRecordDoc = await Assert.ThrowsAsync<WardException>(() =>
            f.NewService().GenerateExhibitHoldDocumentAsync(f.Actor, violationId, onRecord.ExhibitId, default));
        Assert.Equal("exhibit_on_record", onRecordDoc.ErrorCode);

        // The violation record lists only what it held itself.
        var record = await f.NewService().GenerateViolationDocumentAsync(f.Actor, violationId, default);
        using var recordStream = new MemoryStream(record.Content);
        using var recordWord = WordprocessingDocument.Open(recordStream, false);
        Assert.DoesNotContain("Ô che nắng", recordWord.MainDocumentPart!.Document!.Body!.InnerText);
    }
}
