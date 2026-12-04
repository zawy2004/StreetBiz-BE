using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Features.Tax;

namespace StreetBiz.Infrastructure.Services;

public sealed class RevenueReminderOptions
{
    public const string SectionName = "RevenueReminder";

    /// <summary>Off switch for the end-of-day reminder.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The hour (Vietnamese time, 0-23) from which the reminder goes out. Evening, when the day's
    /// selling is mostly over but the household still remembers what came in.
    /// </summary>
    public int FromHour { get; set; } = 20;

    /// <summary>
    /// How often to check. A reminder is sent once per household per day whatever the interval,
    /// so a shorter one only makes it arrive closer to <see cref="FromHour"/>.
    /// </summary>
    public int IntervalMinutes { get; set; } = 15;
}

/// <summary>
/// Timer for <see cref="RemindUnrecordedSalesCommand"/>: kept apart from the tax sweep, which runs a
/// few times a day and would land the evening reminder at any hour. Runs once at startup, then on
/// the timer; before <see cref="RevenueReminderOptions.FromHour"/> a run does nothing. A hosted
/// service is a singleton, so it resolves <see cref="ISender"/> from a new scope per run.
/// </summary>
public sealed class RevenueReminderHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<RevenueReminderOptions> options,
    TimeProvider clock,
    ILogger<RevenueReminderHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, options.Value.IntervalMinutes));
        using var timer = new PeriodicTimer(interval, clock);

        await RunOnceAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunOnceAsync(stoppingToken);
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var fromHour = Math.Clamp(options.Value.FromHour, 0, 23);
            var sent = await scope.ServiceProvider.GetRequiredService<ISender>()
                .Send(new RemindUnrecordedSalesCommand(fromHour), cancellationToken);
            if (sent > 0)
            {
                logger.LogInformation("Revenue reminder: {Sent} household(s) reminded to record today's direct sales.", sent);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A failed run must not crash the host: the next tick tries again, and the reminder is once per day.
            logger.LogError(exception, "Revenue reminder failed; will retry on the next tick.");
        }
    }
}
