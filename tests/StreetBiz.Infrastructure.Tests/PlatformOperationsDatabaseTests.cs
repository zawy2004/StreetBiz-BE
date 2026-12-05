using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Models;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// Opt-in, read-only: the officer, refund and audit log reads translate on SQL Server
/// (STREETBIZ_DB_CONNECTION). Skipped on unit and CI runs.
/// </summary>
public sealed class PlatformOperationsDatabaseTests
{
    [Fact]
    public async Task Live_database_officer_refund_and_audit_reads_translate_when_connection_is_supplied()
    {
        var connection = Environment.GetEnvironmentVariable("STREETBIZ_DB_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
        {
            return;
        }

        await using var db = new StreetBizDbContext(
            new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlServer(connection).Options);
        var repository = new PlatformAdministrationRepository(db, TimeProvider.System);

        var officers = await repository.ListOfficersAsync(null, null, null, 1, 20, default);
        _ = await repository.ListOfficersAsync(1, "ACTIVE", "a", 1, 20, default);
        if (officers.Items.Count > 0)
        {
            Assert.NotNull(await repository.GetOfficerAsync(officers.Items[0].UserId, default));
        }

        _ = await repository.ListRefundsAsync(null, 1, 20, default);
        _ = await repository.ListRefundsAsync("PENDING", 1, 20, default);

        var now = DateTime.UtcNow;
        var all = await repository.ListAuditLogsAsync(
            new AuditLogFilter(null, null, null, null, null, null, null, null, false), 1, 50, default);
        _ = await repository.ListAuditLogsAsync(
            new AuditLogFilter(1, "WARD_AUTHORITY", "a", "ADM_ACCOUNT_SUSPEND", "UserAccount", 1, now.AddDays(-30), now, true),
            2, 10, default);
        var facets = await repository.GetAuditLogFacetsAsync(false, default);
        Assert.Equal(all.TotalCount, facets.Actions.Sum(action => action.Count));
    }
}
