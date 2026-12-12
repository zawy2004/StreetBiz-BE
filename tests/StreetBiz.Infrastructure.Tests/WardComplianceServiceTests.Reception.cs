using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Common;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Security;
using StreetBiz.Infrastructure.Services;
using StreetBiz.Infrastructure.Services.Documents;
using StreetBiz.Infrastructure.Tests.Support;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// Bước 4: the ward receives a filing: receipt "{mã phường}-{yyMMdd}-{0001}", unique in the ward,
/// and a due day counted in working days.
/// </summary>
public sealed partial class WardComplianceServiceTests
{
    // Friday 11/12/2026, 10:00 in Đà Nẵng.
    private static readonly FixedClock FridayMorning = new(new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero));

    private static async Task AddSubmitted(Fixture f, long id, long vendorId)
    {
        using var db = f.NewDb();
        if (!await db.Vendors.AnyAsync(v => v.vendor_id == vendorId))
        {
            db.UserAccounts.Add(new UserAccount
            {
                user_id = vendorId, phone_number = $"09000001{vendorId:00}", password_hash = "x", full_name = $"Chủ hộ {vendorId}",
                role_code = "VENDOR", account_status = "ACTIVE",
            });
            db.Vendors.Add(new Vendor { vendor_id = vendorId, user_id = vendorId });
        }
        db.BusinessRegistrations.Add(new BusinessRegistration
        {
            registration_id = id, vendor_id = vendorId, ward_unit_id = 1, vendor_type = "ITINERANT",
            display_name = $"Hộ {id}", registration_status = "SUBMITTED",
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Receiving_numbers_the_file_for_the_ward_and_the_day_and_sets_its_due_day()
    {
        using var f = await Fixture.Create();
        await AddSubmitted(f, 3, 20);

        var first = await f.NewService(clock: FridayMorning).ReceiveEnrollmentAsync(f.Actor, 2, default);
        var second = await f.NewService(clock: FridayMorning).ReceiveEnrollmentAsync(f.Actor, 3, default);

        Assert.Equal("RECEIVED", first.Status);
        Assert.Equal("00001-261211-0001", first.Procedure!.ReceiptNumber);
        Assert.Equal("00001-261211-0002", second.Procedure!.ReceiptNumber);
        // Friday + 3 working days: Monday, Tuesday, Wednesday.
        Assert.Equal(new DateOnly(2026, 12, 16), first.Procedure.ResultDueOn);
        Assert.Equal(3, first.Procedure.WorkingDaysLeft);
        Assert.NotNull(first.Procedure.ReceivedAt);

        var notice = await f.NewDb().Notifications.SingleAsync(n => n.user_id == 11);
        Assert.Equal("Phường đã tiếp nhận hồ sơ", notice.title);
        Assert.Contains("00001-261211-0001", notice.body);
        Assert.Contains("16/12/2026", notice.body);

        // Receiving again keeps the number; taking it into review keeps it too.
        var again = await f.NewService(clock: FridayMorning).ReceiveEnrollmentAsync(f.Actor, 2, default);
        Assert.Equal("00001-261211-0001", again.Procedure!.ReceiptNumber);
        var claimed = await f.NewService(clock: FridayMorning).ClaimEnrollmentAsync(f.Actor, 2, default);
        Assert.Equal("UNDER_REVIEW", claimed.Status);
        Assert.Equal("00001-261211-0001", claimed.Procedure!.ReceiptNumber);
    }

    [Fact]
    public async Task A_file_taken_straight_into_review_is_received_first()
    {
        using var f = await Fixture.Create();

        var claimed = await f.NewService(clock: FridayMorning).ClaimEnrollmentAsync(f.Actor, 2, default);

        Assert.Equal("UNDER_REVIEW", claimed.Status);
        Assert.Equal("00001-261211-0001", claimed.Procedure!.ReceiptNumber);
        Assert.Equal(new DateOnly(2026, 12, 16), claimed.Procedure.ResultDueOn);
    }

    [Fact]
    public async Task The_wards_processing_days_set_the_due_day()
    {
        using var f = await Fixture.Create();
        using (var db = f.NewDb())
        {
            db.WardRegistrationPolicies.Add(new WardRegistrationPolicy { ward_unit_id = 1, processing_days = 5 });
            await db.SaveChangesAsync();
        }

        var received = await f.NewService(clock: FridayMorning).ReceiveEnrollmentAsync(f.Actor, 2, default);

        // Monday 14 .. Friday 18.
        Assert.Equal(new DateOnly(2026, 12, 18), received.Procedure!.ResultDueOn);
    }

    [Fact]
    public async Task Only_a_filed_registration_of_the_officers_ward_can_be_received()
    {
        using var f = await Fixture.Create();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            f.NewService().ReceiveEnrollmentAsync(new WardActor(2, 2, "Cán bộ 2"), 2, default));
        // Registration 1 is already approved.
        await Assert.ThrowsAsync<DomainRuleException>(() => f.NewService().ReceiveEnrollmentAsync(f.Actor, 1, default));
    }

    [Fact]
    public async Task The_inbox_shows_the_receipt_and_the_working_days_left()
    {
        using var f = await Fixture.Create();
        await f.NewService(clock: FridayMorning).ReceiveEnrollmentAsync(f.Actor, 2, default);
        // Seen on Thursday 17/12: one working day past the Wednesday due day.
        var thursday = new FixedClock(new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero));

        var inbox = await f.NewService(clock: thursday).ListEnrollmentsAsync(f.Actor, null, 1, default);

        var row = Assert.Single(inbox, i => i.Id == "2");
        Assert.Equal("00001-261211-0001", row.ReceiptNumber);
        Assert.Equal(-1, row.WorkingDaysLeft);
        Assert.True(row.IsOverdue);
    }

    [Fact]
    public async Task Officers_receiving_at_the_same_moment_never_share_a_receipt_number()
    {
        using var db = await SqliteTestDatabase.CreateFileAsync();
        var ids = new List<long>();
        using (var seed = db.NewIsolatedContext())
        {
            for (var i = 0; i < 6; i++)
            {
                AddHousehold(seed, 100 + i);
                var reg = new BusinessRegistration
                {
                    vendor_id = 100 + i, ward_unit_id = SqliteTestDatabase.Ward, vendor_type = "ITINERANT",
                    display_name = $"Hộ song song {i}", registration_status = "SUBMITTED",
                };
                seed.BusinessRegistrations.Add(reg);
                await seed.SaveChangesAsync();
                ids.Add(reg.registration_id);
            }
        }

        var actor = new WardActor(SqliteTestDatabase.Officer, SqliteTestDatabase.Ward, "Cán bộ");
        var contexts = ids.Select(_ => db.NewIsolatedContext()).ToList();
        try
        {
            var results = await Task.WhenAll(ids.Select((id, i) => Task.Run(() =>
                IsolatedService(contexts[i], FridayMorning).ReceiveEnrollmentAsync(actor, id, default))));

            var numbers = results.Select(r => r.Procedure!.ReceiptNumber).ToList();
            Assert.Equal(6, numbers.Distinct().Count());
            Assert.Equal(
                Enumerable.Range(1, 6).Select(n => $"00001-261211-{n:0000}"),
                numbers.Order());
        }
        finally
        {
            contexts.ForEach(c => c.Dispose());
        }
    }

    internal static void AddHousehold(StreetBizDbContext db, long id)
    {
        db.UserAccounts.Add(new UserAccount
        {
            user_id = id, phone_number = $"0911{id:000000}", password_hash = "x", full_name = $"Chủ hộ {id}",
            role_code = "VENDOR", account_status = "ACTIVE",
        });
        db.Vendors.Add(new Vendor { vendor_id = id, user_id = id });
    }

    private static WardComplianceService IsolatedService(StreetBizDbContext db, TimeProvider clock) =>
        new(
            db,
            new PermitTokenService(Options.Create(new PermitSettings { SigningKey = "test-only-signing-key-0123456789" })),
            new NoOpAiComplianceService(),
            new KycResultRepository(db, new DateTimeProvider()),
            new AiAssistanceLogs(db, clock),
            clock,
            new RegistrationDocumentGenerator(),
            new DocumentCheckFailures());
}

public sealed class RegistrationDueSweeperTests
{
    [Fact]
    public async Task The_ward_hears_once_a_day_about_files_due_within_a_working_day_or_overdue()
    {
        using var db = await SqliteTestDatabase.CreateAsync();
        var received = new DateTime(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);
        var household = 200L;
        void File(string name, string status, DateOnly due, string receipt)
        {
            WardComplianceServiceTests.AddHousehold(db.Db, ++household);
            db.Db.BusinessRegistrations.Add(new BusinessRegistration
            {
                vendor_id = household, ward_unit_id = SqliteTestDatabase.Ward, vendor_type = "ITINERANT",
                display_name = name, registration_status = status, receipt_number = receipt, received_at = received, due_date = due,
            });
        }
        File("Quá hạn", RegistrationStatuses.UnderReview, new DateOnly(2026, 12, 15), "00001-261211-0001");
        File("Hạn thứ Hai", RegistrationStatuses.Received, new DateOnly(2026, 12, 21), "00001-261211-0002");
        File("Còn xa", RegistrationStatuses.Received, new DateOnly(2026, 12, 23), "00001-261211-0003");
        File("Đã duyệt", RegistrationStatuses.Approved, new DateOnly(2026, 12, 10), "00001-261211-0004");
        await db.Db.SaveChangesAsync();

        // Friday 18/12/2026, 08:00 in Đà Nẵng: the next working day is Monday 21.
        var friday = new FixedClock(new DateTimeOffset(2026, 12, 18, 1, 0, 0, TimeSpan.Zero));
        Assert.Equal(1, await new RegistrationDueSweeper(db.NewContext(), friday).SweepAsync(default));
        Assert.Equal(0, await new RegistrationDueSweeper(db.NewContext(), friday).SweepAsync(default));

        var notice = await db.NewContext().Notifications.SingleAsync(n => n.notification_type == RegistrationDueSweeper.NoticeType);
        Assert.Equal(SqliteTestDatabase.Officer, notice.user_id);
        Assert.Contains("1 hồ sơ quá hạn xử lý (00001-261211-0001)", notice.body);
        Assert.Contains("1 hồ sơ đến hạn trong 1 ngày làm việc (00001-261211-0002)", notice.body);
        Assert.DoesNotContain("0003", notice.body);
        Assert.DoesNotContain("0004", notice.body);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
