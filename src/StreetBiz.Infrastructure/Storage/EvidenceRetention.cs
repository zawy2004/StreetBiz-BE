using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence;

namespace StreetBiz.Infrastructure.Storage;

public sealed class EvidenceRetentionOptions
{
    public const string SectionName = "EvidenceRetention";

    public bool Enabled { get; set; } = true;

    /// <summary>How often the sweep runs. Once a day is plenty: retention is counted in years.</summary>
    public int IntervalMinutes { get; set; } = 24 * 60;
}

/// <summary>
/// BR-47 / PRI-06: disposes of registration evidence (CCCD photos, licences, portraits) once its
/// <c>retention_expires_at</c> has passed. The file is deleted from storage, the OCR text read off
/// it is cleared, and <c>file_url</c> becomes <see cref="EvidenceFiles.DisposedUrl"/> so the row
/// keeps its type and dates for the audit trail without pointing at anything. A registration still
/// being reviewed keeps its papers until it is decided, whatever the date.
/// </summary>
public sealed class EvidenceRetentionSweeper(StreetBizDbContext db, IFileStorage storage, TimeProvider clock)
{
    /// <summary>Rows handled per batch, so one run never holds a large transaction.</summary>
    public const int BatchSize = 200;

    /// <summary>Statuses whose papers an officer may still need to look at.</summary>
    public static readonly string[] InReview =
    [
        RegistrationStatuses.Submitted,
        RegistrationStatuses.Received,
        RegistrationStatuses.UnderReview,
        RegistrationStatuses.PendingApproval,
        RegistrationStatuses.AwaitingTaxCode,
        RegistrationStatuses.MoreInformationRequired,
    ];

    /// <summary>Disposes of every expired file; returns how many rows were disposed of.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var disposed = 0;
        while (true)
        {
            var batch = await db.RegistrationEvidences
                .Where(e => e.retention_expires_at != null
                    && e.retention_expires_at <= now
                    && e.file_url != EvidenceFiles.DisposedUrl
                    && !InReview.Contains(e.registration.registration_status))
                .OrderBy(e => e.evidence_id)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                return disposed;
            }

            foreach (var evidence in batch)
            {
                if (EvidenceFiles.TryParseUrl(evidence.file_url, out var ownerUserId, out var fileName))
                {
                    await storage.DeleteAsync(EvidenceFiles.StoragePath(ownerUserId, fileName), cancellationToken);
                }
                evidence.file_url = EvidenceFiles.DisposedUrl;
                evidence.ocr_extracted_data = null;
            }
            await db.SaveChangesAsync(cancellationToken);
            disposed += batch.Count;
        }
    }
}

/// <summary>Runs <see cref="EvidenceRetentionSweeper"/> once a day, first fifteen minutes after start-up.</summary>
public sealed class EvidenceRetentionService(
    IServiceScopeFactory scopeFactory,
    IOptions<EvidenceRetentionOptions> options,
    TimeProvider clock,
    ILogger<EvidenceRetentionService> logger) : BackgroundService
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
            await Task.Delay(TimeSpan.FromMinutes(15), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(60, settings.IntervalMinutes)), clock);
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
            var disposed = await scope.ServiceProvider.GetRequiredService<EvidenceRetentionSweeper>()
                .SweepAsync(cancellationToken);
            // Bước 10: photos of closed files after N days and of abandoned drafts after 30.
            disposed += await scope.ServiceProvider.GetRequiredService<Services.DataRetention>().SweepAsync(cancellationToken);
            if (disposed > 0)
            {
                // A count only: never which person or which file.
                logger.LogInformation("Evidence retention disposed of {Count} expired file(s).", disposed);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Evidence retention deferred ({ErrorType}); it will run again on the next tick.", ex.GetType().Name);
        }
    }
}
