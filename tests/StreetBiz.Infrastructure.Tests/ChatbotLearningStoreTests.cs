using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Time.Testing;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>The assistant's memory: counters per (role, words, route) that only add up, never go negative, and fade when unused.</summary>
public sealed class ChatbotLearningStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 5, 0, 0, TimeSpan.Zero);
    private SqliteConnection connection = null!;
    private TestContext db = null!;
    private readonly FakeTimeProvider clock = new(Now);
    private ChatbotLearningStore Store => new(db, clock);

    public async Task InitializeAsync()
    {
        connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        db = new TestContext(new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Uses_and_ratings_add_up_on_one_row()
    {
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 1, 0, 0, default);
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 1, 0, 0, default);
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 0, 1, 0, default);

        var row = Assert.Single(await Store.RecallAsync("VENDOR", default));
        Assert.Equal((2, 1, 0), (row.Uses, row.Helpful, row.Unhelpful));
    }

    [Fact]
    public async Task A_changed_rating_moves_without_going_below_zero()
    {
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 1, 0, 0, default);
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 0, -1, 1, default);

        var row = Assert.Single(await Store.RecallAsync("VENDOR", default));
        Assert.Equal((0, 1), (row.Helpful, row.Unhelpful));
    }

    [Fact]
    public async Task A_correction_alone_never_creates_a_lesson()
    {
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 0, -1, 0, default);
        Assert.Empty(await Store.RecallAsync("VENDOR", default));
    }

    [Fact]
    public async Task Each_role_recalls_only_its_own_lessons()
    {
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 1, 0, 0, default);
        await Store.RecordAsync("WARD_AUTHORITY", "ho so xu ly", "tool:ward.registrations", 1, 0, 0, default);

        Assert.All(await Store.RecallAsync("VENDOR", default), r => Assert.Equal("VENDOR", r.Role));
        Assert.Equal(2, (await Store.ListAsync(null, 50, default)).Count);
    }

    [Fact]
    public async Task Idle_unrated_lessons_are_forgotten_and_helpful_ones_kept()
    {
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 1, 0, 0, default);
        await Store.RecordAsync("VENDOR", "don hang xu ly", "tool:vendor.orders", 1, 1, 0, default);
        clock.Advance(TimeSpan.FromDays(ChatbotLearningStore.IdleDays + 1));

        Assert.Equal(1, await ChatbotLearningStore.ForgetIdleAsync(db, clock.GetUtcNow(), default));
        Assert.Equal("tool:vendor.orders", Assert.Single(await Store.RecallAsync("VENDOR", default)).Route);
    }

    [Fact]
    public async Task An_admin_can_forget_a_bad_lesson()
    {
        await Store.RecordAsync("VENDOR", "han phi qua", "tool:vendor.fees", 1, 0, 0, default);
        var id = Assert.Single(await Store.RecallAsync("VENDOR", default)).Id;

        Assert.True(await Store.ForgetAsync(id, default));
        Assert.Empty(await Store.RecallAsync("VENDOR", default));
    }

    private sealed class TestContext(DbContextOptions<StreetBizDbContext> options) : StreetBizDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            foreach (var entity in builder.Model.GetEntityTypes())
                foreach (var p in entity.GetProperties())
                {
                    if (p.GetComputedColumnSql() != null)
                    {
                        p.SetComputedColumnSql(null);
                        p.ValueGenerated = ValueGenerated.Never;
                    }

                    p.SetDefaultValueSql(null);
                }
        }
    }
}
