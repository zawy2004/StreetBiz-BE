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
        IReadOnlyList<long>? confiscate = null) =>
        new(1, number, null, AmountOverride: amountOverride, SanctionForm: form, WarningReason: warningReason,
            PermitSuspensionMonths: suspensionMonths, ConfiscatedExhibitIds: confiscate);

    [Fact]
    public async Task A_warning_is_a_decision_with_nothing_to_pay()
    {
        using var f = await Fixture.Create();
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

        await f.NewService().ExecutePermitActionAsync(f.Actor, 955, new WardPermitActionRequest("REVOKE", "Tái phạm nhiều lần"), default);

        using var read = f.NewDb();
        var permit = await read.DigitalPermits.SingleAsync(p => p.permit_id == 955);
        Assert.Equal((PermitStatuses.Revoked, (DateOnly?)null), (permit.permit_status, permit.suspended_until));
    }

    [Fact]
    public async Task A_decision_can_suspend_the_permit_for_a_term()
    {
        using var f = await Fixture.Create();
        await SeedPermit(f, 905, 955);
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
    public async Task Exhibits_are_held_on_the_record_and_settled_by_the_decision()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits:
        [
            new ViolationExhibitInput("Bàn nhựa", 2, "cái"),
            new ViolationExhibitInput("Ô che nắng", 1, "chiếc"),
        ]);
        var service = f.NewService();

        var added = await service.AddExhibitAsync(f.Actor, violationId, new ViolationExhibitInput("Ghế nhựa", 4, "cái"), default);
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
            new ViolationExhibitInput("Xe đẩy", 1, "chiếc"), default));
    }

    [Fact]
    public async Task An_exhibit_photo_must_be_the_officers_own_upload()
    {
        using var f = await Fixture.Create();

        var ex = await Assert.ThrowsAsync<WardException>(() => Record(f, exhibits:
            [new ViolationExhibitInput("Bàn nhựa", 1, "cái", "https://evil.example/x.jpg")]));

        Assert.Equal("evidence_invalid", ex.ErrorCode);
        using var read = f.NewDb();
        Assert.False(await read.Violations.AnyAsync());
    }

    [Fact]
    public async Task Another_wards_officer_cannot_touch_the_exhibits()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [new ViolationExhibitInput("Bàn nhựa", 1, "cái")]);
        var otherWard = new WardActor(2, 2, "Cán bộ 2", "Chủ tịch UBND Phường 2");

        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().AddExhibitAsync(otherWard, violationId,
            new ViolationExhibitInput("Ghế", 1, "cái"), default));
        await Assert.ThrowsAsync<NotFoundException>(() => f.NewService().ReturnExhibitAsync(otherWard, violationId, 1,
            new ReturnViolationExhibitRequest("Trả"), default));
    }

    [Fact]
    public async Task The_record_document_lists_the_held_exhibits()
    {
        using var f = await Fixture.Create();
        var violationId = await Record(f, exhibits: [new ViolationExhibitInput("Bàn nhựa", 2, "cái")]);

        var doc = await f.NewService().GenerateViolationDocumentAsync(f.Actor, violationId, default);

        using var stream = new MemoryStream(doc.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("Tạm giữ tang vật, phương tiện vi phạm hành chính", text);
        Assert.Contains("1. 2 cái Bàn nhựa", text);
    }
}
