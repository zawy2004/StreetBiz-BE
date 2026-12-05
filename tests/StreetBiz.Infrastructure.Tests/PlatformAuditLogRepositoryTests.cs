using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>The audit log page on real rows (SQLite): filters, the sign-in exclusion, paging and facets.</summary>
public sealed class PlatformAuditLogRepositoryTests
{
    private static readonly DateTime T = new(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc);

    private static AuditLogFilter Filter(
        long? actor = null,
        string? role = null,
        string? search = null,
        string? action = null,
        string? entityType = null,
        long? entityId = null,
        DateTime? from = null,
        DateTime? to = null,
        bool signIns = false) =>
        new(actor, role, search, action, entityType, entityId, from, to, signIns);

    [Fact]
    public async Task The_trail_is_newest_first_names_the_actor_and_leaves_sign_ins_out()
    {
        using var f = await Fixture.Create();

        var page = await f.Repository.ListAuditLogsAsync(Filter(), 1, 50, default);

        Assert.Equal(new long[] { 5, 4, 2, 1 }, page.Items.Select(row => row.AuditId));
        Assert.Equal(4, page.TotalCount);
        var officerRow = page.Items.Single(row => row.AuditId == 4);
        Assert.Equal("Cán bộ", officerRow.ActorName);
        Assert.Equal("WARD_AUTHORITY", officerRow.ActorRole);
        Assert.Equal("Phường Hải Châu", officerRow.ActorWardName);
        Assert.Null(page.Items.Single(row => row.AuditId == 1).ActorWardName);
    }

    [Fact]
    public async Task Sign_ins_appear_only_when_asked_for()
    {
        using var f = await Fixture.Create();

        var page = await f.Repository.ListAuditLogsAsync(Filter(signIns: true), 1, 50, default);

        Assert.Equal(5, page.TotalCount);
        Assert.Contains(page.Items, row => row.Action == SecurityActions.LoginSuccess);
    }

    [Fact]
    public async Task Each_filter_narrows_the_trail()
    {
        using var f = await Fixture.Create();
        async Task<long[]> Ids(AuditLogFilter filter) =>
            (await f.Repository.ListAuditLogsAsync(filter, 1, 50, default)).Items.Select(r => r.AuditId).ToArray();

        Assert.Equal(new long[] { 5, 2, 1 }, await Ids(Filter(actor: 1)));
        Assert.Equal(new long[] { 4 }, await Ids(Filter(role: "WARD_AUTHORITY")));
        Assert.Equal(new long[] { 4 }, await Ids(Filter(search: "Cán")));
        Assert.Equal(new long[] { 4 }, await Ids(Filter(search: "0900000003")));
        Assert.Equal(new long[] { 1 }, await Ids(Filter(action: "ADM_ACCOUNT_SUSPEND")));
        Assert.Equal(new long[] { 4 }, await Ids(Filter(entityType: "Penalty")));
        Assert.Equal(new long[] { 2, 1 }, await Ids(Filter(entityType: "UserAccount", entityId: 2)));
        Assert.Equal(new long[] { 4, 2 }, await Ids(Filter(from: T.AddHours(1), to: T.AddHours(4))));
        Assert.Empty(await Ids(Filter(search: "%")));
    }

    [Fact]
    public async Task Pages_hold_the_requested_slice_and_long_details_are_trimmed()
    {
        using var f = await Fixture.Create();

        var second = await f.Repository.ListAuditLogsAsync(Filter(), 2, 2, default);

        Assert.Equal(new long[] { 2, 1 }, second.Items.Select(row => row.AuditId));
        var trimmed = second.Items.Single(row => row.AuditId == 2).Details!;
        Assert.Equal(2001, trimmed.Length);
        Assert.EndsWith("…", trimmed);
    }

    [Fact]
    public async Task Facets_count_actions_and_record_types_without_sign_ins()
    {
        using var f = await Fixture.Create();

        var facets = await f.Repository.GetAuditLogFacetsAsync(false, default);
        var withSignIns = await f.Repository.GetAuditLogFacetsAsync(true, default);

        Assert.Equal(
            new[] { "ADM_ACCOUNT_REACTIVATE", "ADM_ACCOUNT_SUSPEND", "ADM_REPORT_EXPORT", "SANCTION_DECISION_ISSUED" },
            facets.Actions.Select(a => a.Value));
        Assert.All(facets.Actions, a => Assert.Equal(1, a.Count));
        Assert.Contains(facets.EntityTypes, e => e.Value == "UserAccount" && e.Count == 2);
        Assert.Contains(withSignIns.Actions, a => a.Value == SecurityActions.LoginSuccess);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        public TestContext Db { get; private set; } = null!;
        public PlatformAdministrationRepository Repository { get; private set; } = null!;

        public static async Task<Fixture> Create()
        {
            var f = new Fixture();
            await f.connection.OpenAsync();
            f.Db = new TestContext(new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(f.connection).Options);
            await f.Db.Database.EnsureCreatedAsync();
            f.Repository = new PlatformAdministrationRepository(f.Db, TimeProvider.System);
            f.Db.Roles.AddRange(
                new Role { role_code = "PLATFORM_ADMIN", role_name = "Admin" },
                new Role { role_code = "VENDOR", role_name = "Vendor" },
                new Role { role_code = "WARD_AUTHORITY", role_name = "Ward" });
            f.Db.AdministrativeUnits.Add(new AdministrativeUnit { unit_id = 1, unit_type = "WARD", unit_name = "Phường Hải Châu" });
            f.Db.UserAccounts.AddRange(
                new UserAccount { user_id = 1, phone_number = "0900000001", password_hash = "x", full_name = "Quản trị", role_code = "PLATFORM_ADMIN", account_status = "ACTIVE" },
                new UserAccount { user_id = 2, phone_number = "0900000002", password_hash = "x", full_name = "Hộ bán", role_code = "VENDOR", account_status = "ACTIVE" },
                new UserAccount { user_id = 3, phone_number = "0900000003", password_hash = "x", full_name = "Cán bộ", role_code = "WARD_AUTHORITY", ward_unit_id = 1, ward_unit_type = "WARD", account_status = "ACTIVE" });
            f.Db.AuditLogs.AddRange(
                Log(1, 1, "ADM_ACCOUNT_SUSPEND", "UserAccount", 2, T, "{\"reason\":\"Vi phạm\"}"),
                Log(2, 1, "ADM_ACCOUNT_REACTIVATE", "UserAccount", 2, T.AddHours(2), new string('x', 2500)),
                Log(3, 2, SecurityActions.LoginSuccess, "UserAccount", 2, T.AddHours(2.5), null),
                Log(4, 3, "SANCTION_DECISION_ISSUED", "Penalty", 9, T.AddHours(3), null),
                Log(5, 1, "ADM_REPORT_EXPORT", "ReportExport", 1, T.AddHours(5), null));
            await f.Db.SaveChangesAsync();
            f.Db.ChangeTracker.Clear();
            return f;
        }

        private static AuditLog Log(long id, long actor, string action, string type, long entity, DateTime at, string? details) => new()
        {
            audit_id = id,
            actor_user_id = actor,
            action = action,
            entity_type = type,
            entity_id = entity,
            details = details,
            created_at = at,
        };

        public void Dispose()
        {
            Db.Dispose();
            connection.Dispose();
        }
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
                    if (property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?))
                        modelBuilder.Entity(entity.ClrType).Property(property.Name).HasConversion<double>();
                }
        }
    }
}
