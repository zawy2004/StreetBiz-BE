using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Features.PayoutAccounts;
using StreetBiz.Infrastructure.Persistence.Repositories;
using static StreetBiz.Infrastructure.Tests.PayeeTestFixture;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>Proposals to change a ward's receiving account wait, one at a time, for an approver.</summary>
public sealed class PayoutChangeRequestRepositoryTests
{
    private static readonly PayeeChannelInfo Channel = new("MB Bank", "0123456789", "UBND PHUONG HAI CHAU", true);

    private static NewPayoutChange Change(string clientId) =>
        new(Ward, Officer, clientId, "v1:api", "v1:checksum", Channel);

    [Fact]
    public async Task A_newer_proposal_replaces_the_one_still_waiting()
    {
        using var f = await Create();
        var repository = new PayoutChangeRequestRepository(f.Db);

        var first = await repository.CreateAsync(Change("client-old"), Now.UtcDateTime, default);
        var second = await repository.CreateAsync(Change("client-new"), Now.UtcDateTime.AddMinutes(5), default);

        var pending = await repository.GetPendingAsync(Ward, default);
        Assert.Equal(second, pending!.RequestId);
        Assert.Equal("client-new", pending.ClientId);
        Assert.Equal("UBND PHUONG HAI CHAU", pending.AccountName);
        Assert.Equal("CANCELLED", (await f.Db.PayeeAccountChangeRequests.AsNoTracking().SingleAsync(r => r.request_id == first)).status);
        Assert.Null(await repository.GetPendingAsync(OtherWard, default));
        // The audit keeps what the approver compares, never the keys.
        var audit = await f.Db.AuditLogs.AsNoTracking().FirstAsync(a => a.action == "WARD_PAYOUT_CHANGE_PROPOSED");
        Assert.DoesNotContain("v1:api", audit.details);
    }

    [Fact]
    public async Task A_decision_closes_the_proposal_once()
    {
        using var f = await Create();
        var repository = new PayoutChangeRequestRepository(f.Db);
        var id = await repository.CreateAsync(Change("client-new"), Now.UtcDateTime, default);

        await repository.DecideAsync(id, OtherWardOfficer, approved: false, "Sai tên chủ tài khoản", Now.UtcDateTime, default);

        var row = await f.Db.PayeeAccountChangeRequests.AsNoTracking().SingleAsync();
        Assert.Equal("REJECTED", row.status);
        Assert.Equal("Sai tên chủ tài khoản", row.decision_note);
        Assert.Null(await repository.GetPendingAsync(Ward, default));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            repository.DecideAsync(id, OtherWardOfficer, approved: true, null, Now.UtcDateTime, default));
    }

    [Fact]
    public async Task Only_the_wards_other_active_officers_are_told()
    {
        using var f = await Create();
        var repository = new PayoutChangeRequestRepository(f.Db);

        await repository.NotifyOfficersAsync(Ward, Officer, "Tiêu đề", "Nội dung", Now.UtcDateTime, default);

        // Officer 1 acted and the fixture's ward has no other officer; the other ward hears nothing.
        Assert.Empty(await f.Db.Notifications.AsNoTracking().ToListAsync());
        await repository.NotifyOfficersAsync(OtherWard, Officer, "Tiêu đề", "Nội dung", Now.UtcDateTime, default);
        Assert.Equal([OtherWardOfficer], (await f.Db.Notifications.AsNoTracking().ToListAsync()).Select(n => n.user_id));
    }
}
