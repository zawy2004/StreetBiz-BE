using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// EvidenceCaptures: one row per uploaded evidence file, written when the server receives it. The
/// table refuses updates and deletes (TR_EvidenceCaptures_AppendOnly), so how a file came in cannot
/// be rewritten after a record or a decision relies on it.
/// </summary>
public sealed class EvidenceCaptureLog(StreetBizDbContext db, TimeProvider clock) : IEvidenceCaptureLog
{
    public async Task RecordAsync(EvidenceCaptureInput capture, CancellationToken cancellationToken)
    {
        db.EvidenceCaptures.Add(new EvidenceCapture
        {
            file_url = capture.FileUrl,
            original_sha256 = capture.OriginalSha256,
            sha256 = capture.Sha256,
            uploaded_by = capture.UploadedBy,
            uploader_role = capture.UploaderRole,
            capture_method = capture.CaptureMethod,
            latitude = capture.Latitude,
            longitude = capture.Longitude,
            accuracy_meters = capture.AccuracyMeters,
            device_captured_at = capture.DeviceCapturedAt,
            received_at = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, EvidenceCaptureDto>> ForUrlsAsync(
        IReadOnlyCollection<string> fileUrls, CancellationToken cancellationToken) =>
        await ForUrlsAsync(db, fileUrls, cancellationToken);

    internal static async Task<IReadOnlyDictionary<string, EvidenceCaptureDto>> ForUrlsAsync(
        StreetBizDbContext db, IReadOnlyCollection<string> fileUrls, CancellationToken cancellationToken)
    {
        if (fileUrls.Count == 0)
        {
            return new Dictionary<string, EvidenceCaptureDto>();
        }

        var rows = await db.EvidenceCaptures.AsNoTracking()
            .Where(capture => fileUrls.Contains(capture.file_url))
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.file_url, ToDto);
    }

    internal static EvidenceCaptureDto ToDto(EvidenceCapture row) => new(
        row.file_url,
        row.sha256,
        EvidenceRules.ShortHash(row.sha256),
        row.capture_method,
        CaptureMethods.Label(row.capture_method),
        row.uploader_role,
        row.latitude,
        row.longitude,
        row.accuracy_meters,
        row.device_captured_at is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null,
        DateTime.SpecifyKind(row.received_at, DateTimeKind.Utc));
}
