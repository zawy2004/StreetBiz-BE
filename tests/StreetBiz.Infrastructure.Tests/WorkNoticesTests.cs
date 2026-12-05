using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Tests.Support;
using static StreetBiz.Infrastructure.Tests.Support.SqliteTestDatabase;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>Whoever has to act on a new request is told about it, with the record to open.</summary>
public sealed class WorkNoticesTests
{
    private static async Task<List<(long User, string Type, string? Entity, long? Id)>> SentAsync(SqliteTestDatabase db) =>
        (await db.NewContext().Notifications.OrderBy(n => n.notification_id).ToListAsync())
            .Select(n => (n.user_id, n.notification_type, n.related_entity_type, n.related_entity_id)).ToList();

    [Fact]
    public async Task The_ward_is_told_about_a_rental_application_but_not_about_a_refused_duplicate()
    {
        using var db = await CreateAsync();
        var repository = new RentalApplicationRepository(db.Db);

        var id = await repository.CreateAsync(RegistrationB, SlotFree, ApplicationMethods.ManualSelected, 60, null, default);
        Assert.Null(await repository.CreateAsync(RegistrationB, SlotFree, ApplicationMethods.ManualSelected, 60, null, default));

        Assert.Equal([(Officer, "WARD_REVIEW", "RentalApplication", id)], await SentAsync(db));
        Assert.Equal("\"Xe B\" xin thuê ô S-02 trong 60 ngày.", (await db.NewContext().Notifications.SingleAsync()).body);
    }

    [Fact]
    public async Task The_ward_is_told_about_a_renewal_request()
    {
        using var db = await CreateAsync();
        var id = await new RenewalRequestRepository(db.Db).CreateAsync(ContractA, 90, default);
        Assert.Equal([(Officer, "WARD_REVIEW", "RenewalRequest", (long?)id)], await SentAsync(db));
    }

    [Fact]
    public async Task A_transfer_asks_the_receiver_first_and_reaches_the_ward_only_when_accepted()
    {
        using var db = await CreateAsync();
        var repository = new SlotTransferRequestRepository(db.Db);

        var id = await repository.CreateAsync(ContractA, VendorA, VendorB, default);
        Assert.Equal([(VendorB, "SLOT_TRANSFER_REQUEST", "transfers", (long?)id)], await SentAsync(db));

        await repository.SetStatusAsync(id, TransferStatuses.AcceptedByReceiver, DateTime.UtcNow, default);
        Assert.Equal(
            [(VendorA, "SLOT_TRANSFER_ANSWERED", "transfers", (long?)id), (Officer, "WARD_REVIEW", "transfers", (long?)id)],
            (await SentAsync(db)).Skip(1));
    }

    [Fact]
    public async Task A_declined_transfer_tells_the_sender_and_not_the_ward()
    {
        using var db = await CreateAsync();
        var repository = new SlotTransferRequestRepository(db.Db);
        var id = await repository.CreateAsync(ContractA, VendorA, VendorB, default);

        await repository.SetStatusAsync(id, TransferStatuses.Rejected, null, default);

        var answer = Assert.Single((await SentAsync(db)).Skip(1));
        Assert.Equal((VendorA, "SLOT_TRANSFER_ANSWERED", "transfers", (long?)id), answer);
    }

    [Fact]
    public async Task The_ward_is_told_about_a_proposed_slot_and_a_returned_one()
    {
        using var db = await CreateAsync();

        var slotId = await new SidewalkSlotRepository(db.Db, new TestClock(DateTime.UtcNow)).ProposeAsync(
            RegistrationB, new NewSlotProposal(Zone, 16.08m, 108.22m, 2m, 2m, "photo"), "P-1", default);
        await new RentalContractRepository(db.Db).CancelAsync(ContractA, VendorA, "Nghỉ bán", default);

        Assert.Equal(
            [(Officer, "WARD_REVIEW", "proposals", (long?)slotId), (Officer, "SLOT_RETURNED", "RentalContract", (long?)ContractA)],
            await SentAsync(db));
    }

    [Fact]
    public async Task An_address_change_is_the_wards_work_only_when_it_touches_a_slot()
    {
        using var db = await CreateAsync();
        var repository = new AddressChangeRequestRepository(db.Db, TimeProvider.System);

        await repository.CreateAsync(RegistrationB, new NewAddressChangeRequest("1 Trần Phú", null, null, null, null), default);
        Assert.Empty(await SentAsync(db));

        var id = await repository.CreateAsync(RegistrationA, new NewAddressChangeRequest("2 Trần Phú", null, null, null, SlotFree), default);
        Assert.Equal([(Officer, "WARD_REVIEW", "conflicts", (long?)id)], await SentAsync(db));
    }

    [Fact]
    public async Task Another_wards_officer_and_a_suspended_one_hear_nothing()
    {
        using var db = await CreateAsync();
        db.Db.AdministrativeUnits.Add(new AdministrativeUnit { unit_id = 2, unit_type = "WARD", unit_name = "Phường Hai" });
        db.Db.UserAccounts.AddRange(Account(30, 2, "ACTIVE"), Account(31, Ward, "SUSPENDED"), Account(32, Ward, "ACTIVE"));
        await db.Db.SaveChangesAsync();

        await new RenewalRequestRepository(db.Db).CreateAsync(ContractA, 90, default);

        Assert.Equal([Officer, 32L], (await SentAsync(db)).Select(n => n.User).Order());

        static UserAccount Account(long id, int ward, string status) => new()
        {
            user_id = id, phone_number = $"09000000{id}", password_hash = "test-only", full_name = $"User {id}",
            role_code = "WARD_AUTHORITY", ward_unit_id = ward, account_status = status,
        };
    }
}
