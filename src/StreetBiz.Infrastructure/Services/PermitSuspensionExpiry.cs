using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

public sealed class PermitSuspensionExpiryOptions
{
    public const string SectionName = "PermitSuspensionExpiry";

    public bool Enabled { get; set; } = true;

    public int IntervalMinutes { get; set; } = 30;
}

/// <summary>
/// A permit suspended for a set time (1-24 months) -- by a sanction decision's tước quyền sử dụng
/// giấy phép (Điều 25 Luật XLVPHC) or by the ward's own suspension as the permit's issuer -- is
/// back in force the day after its last day. Lifts every such suspension that has run out -- the permit and its contract
/// return to ACTIVE -- and tells the household. A contract that ended meanwhile stays ended. A suspension with no last day is left to the ward.
/// Idempotent: a lifted permit is no longer SUSPENDED, so it is not picked up again.
/// </summary>
public sealed class PermitSuspensionExpirySweeper(StreetBizDbContext db, TimeProvider clock)
{
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = BusinessCalendar.Today(clock);

        var permits = await db.DigitalPermits
            .Include(p => p.contract).ThenInclude(c => c.slot)
            .Include(p => p.contract).ThenInclude(c => c.vendor)
            .Where(p => p.permit_status == PermitStatuses.Suspended
                && p.suspended_until != null
                && p.suspended_until < today)
            .ToListAsync(cancellationToken);

        foreach (var permit in permits)
        {
            var lastDay = permit.suspended_until!.Value;
            WardComplianceService.LiftSuspension(permit);
            if (permit.contract.contract_status != ContractStatuses.Active)
            {
                // The contract ended while suspended: the permit now reads as ended, not suspended, and
                // nothing is back in force to tell the household about.
                continue;
            }

            db.Notifications.Add(new Notification
            {
                user_id = permit.contract.vendor.user_id,
                notification_type = "PERMIT_REINSTATED",
                title = "Giấy phép sử dụng hè phố có hiệu lực trở lại",
                body = $"Thời hạn đình chỉ giấy phép tại ô {permit.contract.slot.slot_code} đã hết ngày "
                    + $"{lastDay.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}. "
                    + "Giấy phép có hiệu lực trở lại từ hôm nay.",
                related_entity_type = "DigitalPermit",
                related_entity_id = permit.permit_id,
                is_read = false,
                sent_at = now,
            });
        }

        if (permits.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return permits.Count;
    }
}

public sealed class PermitSuspensionExpiryService(
    IServiceScopeFactory scopeFactory,
    IOptions<PermitSuspensionExpiryOptions> options,
    TimeProvider clock,
    ILogger<PermitSuspensionExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        try
        {
            // Soon after start-up (a suspension may have run out while the API was down), then
            // often enough that a permit is back in force early on the morning it should be.
            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(5, settings.IntervalMinutes)), clock);
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var lifted = await scope.ServiceProvider.GetRequiredService<PermitSuspensionExpirySweeper>()
                .SweepAsync(cancellationToken);
            if (lifted > 0)
            {
                logger.LogInformation("Permit suspensions ended: {Count}.", lifted);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Permit suspension expiry deferred ({ErrorType}); retrying on the next tick.", ex.GetType().Name);
        }
    }
}
