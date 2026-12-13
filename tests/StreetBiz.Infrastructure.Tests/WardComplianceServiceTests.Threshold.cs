using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// Điều 6 khoản 2 điểm c of the contract names the revocation threshold as it stood at signing: a
/// later change of the ward's policy does not reach back into a contract already signed.
/// </summary>
public sealed partial class WardComplianceServiceTests
{
    [Fact]
    public async Task A_contract_keeps_the_threshold_it_was_signed_under()
    {
        using var f = await Fixture.Create();
        using (var setup = f.NewDb())
        {
            setup.WardCompliancePolicies.Add(new WardCompliancePolicy
            {
                ward_unit_id = 1, ward_unit_type = "WARD", violation_threshold_count = 3, violation_window_days = 365,
                updated_by = f.Actor.UserId, updated_at = DateTime.UtcNow,
            });
            await setup.SaveChangesAsync();
        }

        await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);
        using (var tighten = f.NewDb())
        {
            var policy = await tighten.WardCompliancePolicies.SingleAsync();
            policy.violation_threshold_count = 1;
            policy.violation_window_days = 30;
            await tighten.SaveChangesAsync();
        }

        var detail = await f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null), default);

        using var read = f.NewDb();
        var contract = await read.RentalContracts.SingleAsync();
        Assert.Equal((3, 365), (contract.revocation_threshold_count, contract.revocation_threshold_days));
        Assert.Equal(3, detail.ComplianceFlag.ViolationThreshold);
    }

    [Fact]
    public async Task A_household_without_a_signed_threshold_falls_under_the_wards_current_one()
    {
        using var f = await Fixture.Create();
        await f.NewService().DecideRentalApplicationAsync(
            f.Actor, 1, new WardRentalApplicationDecision("APPROVE", "Đạt yêu cầu", "PENDING"), default);
        using (var setup = f.NewDb())
        {
            setup.WardCompliancePolicies.Add(new WardCompliancePolicy
            {
                ward_unit_id = 1, ward_unit_type = "WARD", violation_threshold_count = 2, violation_window_days = 90,
                updated_by = f.Actor.UserId, updated_at = DateTime.UtcNow,
            });
            await setup.SaveChangesAsync();
        }

        var detail = await f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null), default);

        using var read = f.NewDb();
        Assert.Null((await read.RentalContracts.SingleAsync()).revocation_threshold_count);
        Assert.Equal(2, detail.ComplianceFlag.ViolationThreshold);
    }
}
