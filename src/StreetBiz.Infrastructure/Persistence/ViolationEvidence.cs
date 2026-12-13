using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// The evidence chain of one record, in the order it was built: the citizen's report it came from (a
/// lead), the officer's QR scan at the slot, the photo of the record, the written verification, and
/// the household's explanation. Each link says who stands behind it and what the server can vouch for
/// -- when it received the file, the position declared and its distance from the slot, the hash
/// printed on the record. Shared by the ward's case view, the complaint resolution and the record.
/// </summary>
internal static class ViolationEvidence
{
    public static async Task<ViolationEvidenceDto> BuildAsync(
        StreetBizDbContext db, Violation violation, bool decided, DateOnly today, CancellationToken ct)
    {
        var slot = violation.slot_id is { } slotId
            ? await db.SidewalkSlots.AsNoTracking().Where(s => s.slot_id == slotId)
                .Select(s => new { s.latitude, s.longitude }).SingleOrDefaultAsync(ct)
            : null;
        var report = violation.source_report_id is { } reportId
            ? await db.VendorReports.AsNoTracking().Where(r => r.report_id == reportId)
                .Select(r => new { r.created_at, r.evidence_url }).SingleOrDefaultAsync(ct)
            : null;
        var scan = violation.inspection_scan_id is { } scanId
            ? await db.PermitScanLogs.AsNoTracking().Where(s => s.scan_id == scanId)
                .Select(s => new
                {
                    s.scanned_at,
                    s.photo_url,
                    s.latitude,
                    s.longitude,
                    ByName = s.UserAccount != null ? s.UserAccount.full_name : null,
                })
                .SingleOrDefaultAsync(ct)
            : null;
        var recorderName = await db.UserAccounts.AsNoTracking()
            .Where(u => u.user_id == violation.recorded_by)
            .Select(u => u.full_name).SingleOrDefaultAsync(ct);

        var urls = new[] { report?.evidence_url, scan?.photo_url, violation.evidence_url }
            .Where(url => !string.IsNullOrEmpty(url)).Select(url => url!).Distinct().ToArray();
        var captures = await EvidenceCaptureLog.ForUrlsAsync(db, urls, ct);
        EvidenceCaptureDto? CaptureOf(string? url) => url is not null && captures.TryGetValue(url, out var c) ? c : null;
        double? DistanceTo(decimal? lat, decimal? lng) =>
            slot is not null && lat is { } a && lng is { } b
                ? Math.Round(GeoMath.DistanceMeters((double)a, (double)b, (double)slot.latitude, (double)slot.longitude), 1)
                : null;

        var items = new List<EvidenceItemDto>();
        if (report is not null)
        {
            var capture = CaptureOf(report.evidence_url);
            items.Add(new EvidenceItemDto(
                "REPORT", "Phản ánh của người dân (nguồn tin, chưa xác minh)", EvidenceOrigins.Citizen, Verified: false,
                report.evidence_url, Utc(report.created_at), ByName: null,
                DistanceTo(capture?.Latitude, capture?.Longitude), capture,
                "Chỉ dùng để cán bộ đến kiểm tra; không là căn cứ lập biên bản."));
        }

        if (scan is not null)
        {
            items.Add(new EvidenceItemDto(
                "SCAN", "Lượt quét mã QR của cán bộ tại ô", EvidenceOrigins.Officer, Verified: true,
                scan.photo_url, Utc(scan.scanned_at), scan.ByName,
                DistanceTo(scan.latitude, scan.longitude), CaptureOf(scan.photo_url),
                scan.latitude is null ? "Lượt quét không có vị trí GPS." : null));
        }

        if (violation.evidence_url is { Length: > 0 } photo)
        {
            var capture = CaptureOf(photo);
            var fromReport = report?.evidence_url == photo;
            var byOfficer = !fromReport && EvidenceFiles.TryParseUrl(photo, out var owner, out _) && owner == violation.recorded_by;
            var onCamera = capture?.CaptureMethod == CaptureMethods.Camera;
            items.Add(new EvidenceItemDto(
                "PHOTO",
                fromReport ? "Ảnh của người phản ánh, đính kèm biên bản" : "Ảnh hiện trường của biên bản",
                byOfficer ? EvidenceOrigins.Officer : EvidenceOrigins.Citizen,
                Verified: byOfficer && onCamera,
                photo, capture?.ReceivedAt ?? Utc(violation.recorded_at), byOfficer ? recorderName : null,
                DistanceTo(capture?.Latitude, capture?.Longitude), capture,
                byOfficer && onCamera ? null
                    : capture is null ? "Không có thông tin lúc tải lên (ảnh trước khi hệ thống ghi mã băm)."
                    : "Ảnh không chụp trực tiếp bằng camera trong ứng dụng; chỉ dùng tham khảo."));
        }

        if (violation.verification_note is { Length: > 0 } note)
        {
            items.Add(new EvidenceItemDto(
                "VERIFICATION", "Biên bản xác minh (Điều 59 Luật XLVPHC)", EvidenceOrigins.Officer, Verified: true,
                null, Utc(violation.recorded_at), recorderName, null, null, note));
        }

        if (violation.explanation_received_at is { } explainedAt)
        {
            items.Add(new EvidenceItemDto(
                "EXPLANATION", "Giải trình của hộ kinh doanh", EvidenceOrigins.Vendor, Verified: false,
                null, Utc(explainedAt), violation.violator_full_name, null, null, violation.explanation_content));
        }

        var occurredAt = Utc(violation.occurred_at ?? violation.recorded_at);
        var limitationEndsOn = EvidenceRules.LimitationEndsOn(BusinessCalendar.DateOf(occurredAt));
        var decisionDueOn = EvidenceRules.DecisionDueOn(
            BusinessCalendar.DateOf(violation.recorded_at),
            violation.explanation_required || violation.verification_note is not null);
        return new ViolationEvidenceDto(
            occurredAt,
            violation.occurred_at is not null,
            violation.source,
            violation.source_report_id,
            violation.inspection_scan_id,
            violation.verification_note,
            limitationEndsOn,
            decisionDueOn,
            items.OrderBy(item => item.At).ToArray(),
            EvidenceRules.Warnings(today, limitationEndsOn, decisionDueOn, decided,
                fromReport: violation.source == "CUSTOMER_REPORT",
                hasInspection: violation.inspection_scan_id is not null,
                hasVerification: violation.verification_note is not null));
    }

    /// <summary>The short hash of the record's own photo, to print on it; null when it has none.</summary>
    public static async Task<string?> PhotoShortHashAsync(StreetBizDbContext db, string? evidenceUrl, CancellationToken ct) =>
        evidenceUrl is { Length: > 0 }
            ? await db.EvidenceCaptures.AsNoTracking().Where(c => c.file_url == evidenceUrl)
                .Select(c => c.sha256).SingleOrDefaultAsync(ct) is { } sha ? EvidenceRules.ShortHash(sha) : null
            : null;

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
