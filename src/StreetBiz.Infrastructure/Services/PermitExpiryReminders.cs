using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Email;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

public sealed class PermitExpiryReminderOptions
{
    public const string SectionName = "PermitExpiryReminders";

    public bool Enabled { get; set; } = true;

    public int IntervalMinutes { get; set; } = 6 * 60;
}

/// <summary>
/// Tells a household its sidewalk permit (an ACTIVE rental contract) is about to end: once when
/// 30 days are left and again at 7, as an in-app notification (PERMIT_EXPIRING) that is also
/// mailed to a verified address. Idempotent: a reminder already sent for this end date is not
/// repeated, and a renewal (a later end date) starts the count again.
/// </summary>
public sealed class PermitExpiryReminderSweeper(StreetBizDbContext db, TimeProvider clock)
{
    public const int FirstReminderDays = 30;
    public const int LastReminderDays = 7;

    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = BusinessCalendar.Today(clock);
        var horizon = today.AddDays(FirstReminderDays);

        var contracts = await db.RentalContracts.AsNoTracking()
            .Where(c => c.contract_status == ContractStatuses.Active && c.end_date >= today && c.end_date <= horizon)
            .Select(c => new { c.contract_id, c.end_date, c.slot.slot_code, UserId = c.vendor.user_id })
            .ToListAsync(cancellationToken);
        if (contracts.Count == 0)
        {
            return 0;
        }

        var ids = contracts.Select(c => (long?)c.contract_id).ToList();
        var earliest = now.AddDays(-(FirstReminderDays + 1));
        var sent = await db.Notifications.AsNoTracking()
            .Where(n => n.notification_type == NotificationEmailKinds.PermitExpiring
                && n.related_entity_type == "RentalContract"
                && ids.Contains(n.related_entity_id)
                && n.sent_at >= earliest)
            .Select(n => new { n.related_entity_id, n.sent_at })
            .ToListAsync(cancellationToken);

        var created = 0;
        foreach (var contract in contracts)
        {
            var daysLeft = contract.end_date.DayNumber - today.DayNumber;
            // One reminder per stage: the 30-day stage, then the 7-day stage. A stage is done once a
            // reminder about this end date was sent inside it (a day of slack for the UTC/local shift).
            var stageDays = daysLeft <= LastReminderDays ? LastReminderDays : FirstReminderDays;
            var stageStart = contract.end_date.AddDays(-(stageDays + 1)).ToDateTime(TimeOnly.MinValue);
            if (sent.Any(n => n.related_entity_id == contract.contract_id && n.sent_at >= stageStart))
            {
                continue;
            }

            db.Notifications.Add(new Notification
            {
                user_id = contract.UserId,
                notification_type = NotificationEmailKinds.PermitExpiring,
                title = $"Giấy phép ô {contract.slot_code} sắp hết hạn",
                body = $"Giấy phép vỉa hè ô {contract.slot_code} hết hiệu lực ngày "
                    + $"{contract.end_date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} (còn {daysLeft} ngày). "
                    + "Gửi yêu cầu gia hạn sớm để không bị gián đoạn bán hàng.",
                related_entity_type = "RentalContract",
                related_entity_id = contract.contract_id,
                sent_at = now,
            });
            created++;
        }

        if (created > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return created;
    }
}

public sealed class PermitExpiryReminderService(
    IServiceScopeFactory scopeFactory,
    IOptions<PermitExpiryReminderOptions> options,
    TimeProvider clock,
    ILogger<PermitExpiryReminderService> logger) : BackgroundService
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
            // Out of the way of start-up; then every few hours (reminders are idempotent).
            await Task.Delay(TimeSpan.FromMinutes(5), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(30, settings.IntervalMinutes)), clock);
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
            var created = await scope.ServiceProvider.GetRequiredService<PermitExpiryReminderSweeper>()
                .SweepAsync(cancellationToken);
            if (created > 0)
            {
                logger.LogInformation("Permit expiry reminders sent: {Count}.", created);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Permit expiry reminders deferred ({ErrorType}); retrying on the next tick.", ex.GetType().Name);
        }
    }
}
