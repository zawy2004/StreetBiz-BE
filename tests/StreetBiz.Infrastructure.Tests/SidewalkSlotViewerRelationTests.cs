using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// The slot map tells a vendor which slots are theirs: rented (an ACTIVE or SUSPENDED contract in
/// their name), applied for (an open application from one of their registrations) or held (a live
/// hold). Other vendors' slots, closed applications, ended contracts and lapsed holds are not theirs.
/// </summary>
public sealed class SidewalkSlotViewerRelationTests : IAsyncLifetime
{
    private const long Me = 100;
    private const long Someone = 200;
    private const long MyRegistration = 11;
    private const long TheirRegistration = 22;

    private const long Rented = 1;
    private const long RentedButSuspended = 2;
    private const long Applied = 3;
    private const long Held = 4;
    private const long HoldLapsed = 5;
    private const long OldContract = 6;
    private const long RejectedApplication = 7;
    private const long TheirsRented = 8;
    private const long TheirsHeld = 9;
    private const long RentedAndReapplied = 10;
    private const long TransferredToMe = 12;

    private readonly DateTime now = DateTime.UtcNow;
    private SqliteConnection connection = null!;
    private TestContext db = null!;

    public async Task InitializeAsync()
    {
        connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = OFF;";
            await pragma.ExecuteNonQueryAsync();
        }

        db = new TestContext(new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();

        db.BusinessRegistrations.AddRange(Registration(MyRegistration, Me), Registration(TheirRegistration, Someone));
        db.SidewalkSlots.AddRange(Enumerable.Range(1, 12).Select(i => Slot(i)));
        db.RentalContracts.AddRange(
            Contract(1, Rented, Me, ContractStatuses.Active),
            Contract(2, RentedButSuspended, Me, ContractStatuses.Suspended),
            Contract(3, OldContract, Me, ContractStatuses.Expired),
            Contract(4, TheirsRented, Someone, ContractStatuses.Active),
            Contract(5, RentedAndReapplied, Me, ContractStatuses.Active),
            // Applied for by someone else, then transferred: the contract is in my name now.
            Contract(6, TransferredToMe, Me, ContractStatuses.Active));
        db.RentalApplications.AddRange(
            Application(1, Applied, MyRegistration, ApplicationStatuses.UnderReview),
            Application(2, RejectedApplication, MyRegistration, ApplicationStatuses.Rejected),
            Application(3, TheirsRented, TheirRegistration, ApplicationStatuses.Pending),
            Application(4, RentedAndReapplied, MyRegistration, ApplicationStatuses.Pending));
        db.SlotHolds.AddRange(
            Hold(Held, MyRegistration, now.AddMinutes(10)),
            Hold(HoldLapsed, MyRegistration, now.AddMinutes(-1)),
            Hold(TheirsHeld, TheirRegistration, now.AddMinutes(10)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    private SidewalkSlotRepository Repository() => new(db, new StreetBiz.Infrastructure.Common.DateTimeProvider());

    private async Task<IReadOnlyDictionary<long, string>> RelationsOfMe() =>
        await Repository().GetViewerRelationsAsync(Me, Enumerable.Range(1, 12).Select(i => (long)i).ToList(), CancellationToken.None);

    [Fact]
    public async Task A_slot_I_rent_is_mine_even_while_its_contract_is_suspended()
    {
        var relations = await RelationsOfMe();

        Assert.Equal(SlotViewerRelations.Renting, relations[Rented]);
        Assert.Equal(SlotViewerRelations.Renting, relations[RentedButSuspended]);
        Assert.Equal(SlotViewerRelations.Renting, relations[TransferredToMe]);
    }

    [Fact]
    public async Task A_slot_I_applied_for_or_hold_is_marked_so()
    {
        var relations = await RelationsOfMe();

        Assert.Equal(SlotViewerRelations.Applied, relations[Applied]);
        Assert.Equal(SlotViewerRelations.Holding, relations[Held]);
    }

    [Fact]
    public async Task Renting_wins_over_an_open_application_on_the_same_slot()
    {
        var relations = await RelationsOfMe();

        Assert.Equal(SlotViewerRelations.Renting, relations[RentedAndReapplied]);
    }

    [Fact]
    public async Task Ended_contracts_closed_applications_lapsed_holds_and_other_vendors_slots_are_not_mine()
    {
        var relations = await RelationsOfMe();

        Assert.DoesNotContain(HoldLapsed, relations.Keys);
        Assert.DoesNotContain(OldContract, relations.Keys);
        Assert.DoesNotContain(RejectedApplication, relations.Keys);
        Assert.DoesNotContain(TheirsRented, relations.Keys);
        Assert.DoesNotContain(TheirsHeld, relations.Keys);
    }

    [Fact]
    public async Task Only_the_slots_asked_about_are_answered()
    {
        var relations = await Repository().GetViewerRelationsAsync(Me, [Applied], CancellationToken.None);

        Assert.Equal([Applied], relations.Keys);
    }

    private static BusinessRegistration Registration(long id, long vendorId) => new()
    {
        registration_id = id, vendor_id = vendorId, vendor_type = "INDIVIDUAL", display_name = $"Hộ {id}",
        ward_unit_id = 10, registration_status = "APPROVED", created_at = DateTime.UtcNow,
    };

    private static SidewalkSlot Slot(long id) => new()
    {
        slot_id = id, slot_code = $"NVL-{id:00}", zone_id = 1, latitude = 16.05m, longitude = 108.22m,
        slot_status = SlotStatuses.Available, source = SlotSources.WardDefined, created_at = DateTime.UtcNow,
    };

    private static RentalContract Contract(long id, long slotId, long vendorId, string status) => new()
    {
        contract_id = id, application_id = id, slot_id = slotId, vendor_id = vendorId,
        start_date = new DateOnly(2026, 1, 1), end_date = new DateOnly(2027, 1, 1),
        contract_status = status, created_at = DateTime.UtcNow,
    };

    private static RentalApplication Application(long id, long slotId, long registrationId, string status) => new()
    {
        application_id = 100 + id, registration_id = registrationId, slot_id = slotId,
        application_method = "MANUAL_SELECTED", requested_term_days = 90, application_status = status,
        created_at = DateTime.UtcNow,
    };

    private static SlotHold Hold(long slotId, long registrationId, DateTime expiresAt) => new()
    {
        slot_id = slotId, registration_id = registrationId, held_at = DateTime.UtcNow, expires_at = expiresAt,
    };

    private sealed class TestContext(DbContextOptions<StreetBizDbContext> options)
        : StreetBizDbContext(options)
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
