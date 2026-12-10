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

public sealed class RegistrationDueReminderOptions
{
    public const string SectionName = "RegistrationDueReminders";

    public bool Enabled { get; set; } = true;

    /// <summary>How often the sweep runs; it notifies each ward at most once a Vietnamese day.</summary>
    public int IntervalMinutes { get; set; } = 60;
}

/// <summary>Bước 4: reads WorkingCalendarHolidays into <see cref="BusinessCalendar"/>.</summary>
public sealed class WorkingCalendarLoader(StreetBizDbContext db)
{
    public async Task<int> LoadAsync(CancellationToken cancellationToken)
    {
        var days = await db.WorkingCalendarHolidays.AsNoTracking()
            .Select(d => new { d.calendar_date, d.is_working_day })
            .ToListAsync(cancellationToken);
        BusinessCalendar.UseStoredDays(
            days.Where(d => !d.is_working_day).Select(d => d.calendar_date),
            days.Where(d => d.is_working_day).Select(d => d.calendar_date));
        return days.Count;
    }
}

/// <summary>
/// Bước 4: each day, tells every ward which received files are due within one working day or
/// already overdue ("Hạn xử lý"). One notice per ward per Vietnamese day, so a restart or a
/// shorter interval never repeats it.
/// </summary>
public sealed class RegistrationDueSweeper(StreetBizDbContext db, TimeProvider clock)
{
    public const string NoticeType = "REGISTRATION_DUE";

    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = BusinessCalendar.Today(clock);
        var horizon = BusinessCalendar.AddWorkingDays(today, 1);

        var files = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.due_date != null && r.due_date <= horizon
                && (r.registration_status == RegistrationStatuses.Received
                    || r.registration_status == RegistrationStatuses.UnderReview
                    || r.registration_status == RegistrationStatuses.PendingApproval))
            .Select(r => new { r.registration_id, r.ward_unit_id, r.due_date, r.receipt_number })
            .ToListAsync(cancellationToken);
        if (files.Count == 0)
        {
            return 0;
        }

        var startOfToday = BusinessCalendar.StartOfDayUtc(today);
        var notified = 0;
        foreach (var ward in files.GroupBy(f => f.ward_unit_id))
        {
            var alreadyToday = await db.Notifications.AsNoTracking()
                .AnyAsync(n => n.notification_type == NoticeType
                    && n.related_entity_type == "AdministrativeUnit"
                    && n.related_entity_id == ward.Key
                    && n.sent_at >= startOfToday, cancellationToken);
            if (alreadyToday)
            {
                continue;
            }

            var overdue = ward.Where(f => f.due_date < today).ToList();
            var dueSoon = ward.Where(f => f.due_date >= today).ToList();
            var parts = new List<string>();
            if (overdue.Count > 0)
            {
                parts.Add($"{overdue.Count} hồ sơ quá hạn xử lý ({Receipts(overdue.Select(f => f.receipt_number))})");
            }
            if (dueSoon.Count > 0)
            {
                parts.Add($"{dueSoon.Count} hồ sơ đến hạn trong 1 ngày làm việc ({Receipts(dueSoon.Select(f => f.receipt_number))})");
            }

            await WorkNotices.AddForWardAsync(
                db, ward.Key,
                new(NoticeType, "Hồ sơ đăng ký sắp đến hạn xử lý", $"{string.Join("; ", parts)}. Mở hộp hồ sơ, cột Hạn xử lý.",
                    "AdministrativeUnit", ward.Key),
                now, cancellationToken);
            notified++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return notified;
    }

    private static string Receipts(IEnumerable<string?> numbers) =>
        string.Join(", ", numbers.Where(n => n is not null).Take(5));
}

/// <summary>
/// Bước 7: reminds a household whose food safety certificate expires within 30 days (once per
/// certificate: saving a new one clears food_safety_reminded_at). An expired one is ATTP-02.
/// </summary>
public sealed class FoodSafetyCertificateReminder(StreetBizDbContext db, TimeProvider clock)
{
    public const int DaysAhead = 30;

    public async Task<int> RemindAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now.AddHours(7));
        var horizon = today.AddDays(DaysAhead);
        var due = await db.BusinessRegistrations
            .Where(r => r.food_safety_mode == FoodSafetyModes.Certificate
                && r.food_safety_reminded_at == null
                && r.food_safety_certificate_expires_on != null
                && r.food_safety_certificate_expires_on <= horizon
                && (r.registration_status == RegistrationStatuses.Approved || RegistrationStatuses.ActivePending.Contains(r.registration_status)))
            .Include(r => r.vendor)
            .Take(200)
            .ToListAsync(cancellationToken);
        foreach (var r in due)
        {
            var expires = r.food_safety_certificate_expires_on!.Value;
            db.Notifications.Add(new Notification
            {
                user_id = r.vendor.user_id,
                notification_type = "FOOD_SAFETY",
                title = expires < today ? "Giấy chứng nhận ATTP đã hết hạn" : "Giấy chứng nhận ATTP sắp hết hạn",
                body = $"Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm số {r.food_safety_certificate_number} của "
                    + $"'{r.display_name}' hết hạn ngày {expires:dd/MM/yyyy}. Vui lòng gia hạn và cập nhật giấy mới.",
                related_entity_type = "BusinessRegistration",
                related_entity_id = r.registration_id,
                is_read = false,
                sent_at = now,
            });
            r.food_safety_reminded_at = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        return due.Count;
    }
}

/// <summary>Runs <see cref="WorkingCalendarLoader"/> and <see cref="RegistrationDueSweeper"/>.</summary>
public sealed class RegistrationProcedureService(
    IServiceScopeFactory scopeFactory,
    IOptions<RegistrationDueReminderOptions> options,
    TimeProvider clock,
    ILogger<RegistrationProcedureService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The calendar first: due dates computed before it is loaded would miss stored holidays.
            await RunOnceAsync(sweep: false, stoppingToken);
            if (!options.Value.Enabled)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(5, options.Value.IntervalMinutes)), clock);
            do
            {
                await RunOnceAsync(sweep: true, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunOnceAsync(bool sweep, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<WorkingCalendarLoader>().LoadAsync(cancellationToken);
            if (sweep)
            {
                var wards = await scope.ServiceProvider.GetRequiredService<RegistrationDueSweeper>().SweepAsync(cancellationToken);
                if (wards > 0)
                {
                    logger.LogInformation("Registration due reminders sent to {Count} ward(s).", wards.ToString(CultureInfo.InvariantCulture));
                }

                await scope.ServiceProvider.GetRequiredService<FoodSafetyCertificateReminder>().RemindAsync(cancellationToken);
                // Bước 9: notified suspensions start and end by themselves.
                await scope.ServiceProvider.GetRequiredService<RegistrationSuspensionSweeper>().SweepAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Registration procedure job deferred ({ErrorType}); retrying on the next tick.", ex.GetType().Name);
        }
    }
}
