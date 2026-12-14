using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Features.SanctionComplaints;

/// <summary>How a piece of evidence reached the server, as the uploading client declares it.</summary>
public static class CaptureMethods
{
    /// <summary>Taken with the camera inside the app, uploaded at once (the ward's inspection screens).</summary>
    public const string Camera = "CAMERA";
    /// <summary>Picked from the phone's photo library.</summary>
    public const string Library = "LIBRARY";
    /// <summary>Uploaded from a browser: nothing says when or where it was taken.</summary>
    public const string Web = "WEB";

    public static bool IsValid(string? value) => value is Camera or Library or Web;

    public static string Label(string value) => value switch
    {
        Camera => "Chụp bằng camera trong ứng dụng",
        Library => "Chọn từ thư viện ảnh",
        _ => "Tải lên từ trình duyệt, không chụp trực tiếp",
    };
}

/// <summary>Who stands behind a piece of evidence in a case file.</summary>
public static class EvidenceOrigins
{
    /// <summary>The officer's own: the basis of a record (Điều 58 Luật XLVPHC).</summary>
    public const string Officer = "OFFICER";
    /// <summary>A citizen's report photo: a lead the ward must verify itself, never the basis of a record.</summary>
    public const string Citizen = "CITIZEN";
    /// <summary>The household's own, given with an explanation or a complaint.</summary>
    public const string Vendor = "VENDOR";
}

/// <summary>
/// The rules of a sanction case file that the system can check: the one-year limitation (Điều 6
/// khoản 1 điểm a Luật XLVPHC), the time to decide (Điều 66 khoản 1: 7 working days from the record,
/// one month when the household explains or the facts are verified, Điều 59), and what a record
/// raised from a citizen's report needs (Điều 58: made where the officer finds the violation).
/// </summary>
public static class EvidenceRules
{
    public const int LimitationYears = 1;
    public const int DecisionWorkingDays = 7;
    public const int ExtendedDecisionMonths = 1;

    /// <summary>A record is made on the spot: the officer's scan must be this recent.</summary>
    public const int InspectionWindowHours = 12;

    /// <summary>A phone's clock may run a little ahead; a time within this is taken as now.</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    public const int VerificationNoteMinLength = 30;
    public const int VerificationNoteMaxLength = 2000;

    public const string ReportNeedsInspection =
        "Phản ánh của người dân chỉ là nguồn tin. Để lập biên bản, cán bộ phải quét mã QR của ô tại hiện trường "
        + "(có vị trí GPS, sau thời điểm phản ánh) hoặc ghi biên bản xác minh theo Điều 59 Luật XLVPHC, nêu rõ từng nguồn đối chứng "
        + "(từ hai phản ánh độc lập, lời thừa nhận của hộ kinh doanh, camera công cộng).";

    public const string LimitationPassed =
        "Đã quá thời hiệu xử phạt 01 năm kể từ khi vi phạm xảy ra (Điều 6 Luật XLVPHC), không được lập biên bản hay ra quyết định xử phạt.";

    /// <summary>The last day a fine may still be decided for a violation of that day.</summary>
    public static DateOnly LimitationEndsOn(DateOnly occurredOn) => occurredOn.AddYears(LimitationYears).AddDays(-1);

    /// <summary>The last day to decide, from the day of the record (Điều 66 khoản 1).</summary>
    public static DateOnly DecisionDueOn(DateOnly recordedOn, bool explainedOrVerified) =>
        explainedOrVerified
            ? recordedOn.AddMonths(ExtendedDecisionMonths)
            : BusinessCalendar.AddWorkingDays(recordedOn, DecisionWorkingDays);

    /// <summary>The first 12 hex digits of a SHA-256, in groups of four: short enough to print, long enough to compare.</summary>
    public static string ShortHash(string sha256) =>
        sha256.Length < 12
            ? sha256.ToUpperInvariant()
            : $"{sha256[..4]}-{sha256[4..8]}-{sha256[8..12]}".ToUpperInvariant();

    /// <summary>The warnings a case file shows the decider, in Vietnamese; empty when nothing is due.</summary>
    public static IReadOnlyList<string> Warnings(
        DateOnly today, DateOnly limitationEndsOn, DateOnly decisionDueOn, bool decided, bool fromReport, bool hasInspection, bool hasVerification)
    {
        var warnings = new List<string>();
        if (!decided)
        {
            if (today > limitationEndsOn)
            {
                warnings.Add(LimitationPassed);
            }
            else if (limitationEndsOn.DayNumber - today.DayNumber <= 30)
            {
                warnings.Add($"Thời hiệu xử phạt hết vào ngày {limitationEndsOn:dd/MM/yyyy}.");
            }

            if (today > decisionDueOn)
            {
                warnings.Add($"Đã quá hạn ra quyết định ({decisionDueOn:dd/MM/yyyy}, Điều 66 Luật XLVPHC). Ghi rõ lý do chậm trong hồ sơ.");
            }
            else if (decisionDueOn.DayNumber - today.DayNumber <= 2)
            {
                warnings.Add($"Hạn ra quyết định là ngày {decisionDueOn:dd/MM/yyyy}.");
            }
        }

        if (fromReport && !hasInspection && !hasVerification)
        {
            warnings.Add("Biên bản lập từ phản ánh nhưng không có lượt kiểm tra hiện trường hay biên bản xác minh.");
        }

        return warnings;
    }
}

/// <summary>How one uploaded file came in, written once by the upload endpoint (EvidenceCaptures).</summary>
public sealed record EvidenceCaptureInput(
    string FileUrl,
    string OriginalSha256,
    string Sha256,
    long UploadedBy,
    string UploaderRole,
    string CaptureMethod,
    decimal? Latitude,
    decimal? Longitude,
    decimal? AccuracyMeters,
    DateTime? DeviceCapturedAt);

/// <summary>What the server knows of one evidence file. Null fields were not declared.</summary>
public sealed record EvidenceCaptureDto(
    string FileUrl,
    string Sha256,
    string ShortHash,
    string CaptureMethod,
    string CaptureMethodLabel,
    string UploaderRole,
    decimal? Latitude,
    decimal? Longitude,
    decimal? AccuracyMeters,
    DateTime? DeviceCapturedAt,
    DateTime ReceivedAt);

/// <summary>
/// One link of a case file's chain: a photo or a scan, who it came from, and what the server can
/// vouch for (the time it received it, the position declared and its distance from the slot, the hash
/// printed on the record). <paramref name="Verified"/> is false for anything the ward did not capture
/// itself, which is shown as a lead only.
/// </summary>
public sealed record EvidenceItemDto(
    string Kind,
    string Label,
    string Origin,
    bool Verified,
    string? FileUrl,
    DateTime At,
    string? ByName,
    double? DistanceMeters,
    EvidenceCaptureDto? Capture,
    string? Note);

/// <summary>The evidence chain of a record and the deadlines it runs against.</summary>
public sealed record ViolationEvidenceDto(
    DateTime OccurredAt,
    bool OccurredAtDeclared,
    string Source,
    long? SourceReportId,
    long? InspectionScanId,
    string? VerificationNote,
    DateOnly LimitationEndsOn,
    DateOnly DecisionDueOn,
    IReadOnlyList<EvidenceItemDto> Items,
    IReadOnlyList<string> Warnings);

/// <summary>Writes and reads EvidenceCaptures. Append-only: a file's capture row is never changed.</summary>
public interface IEvidenceCaptureLog
{
    Task RecordAsync(EvidenceCaptureInput capture, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<string, EvidenceCaptureDto>> ForUrlsAsync(
        IReadOnlyCollection<string> fileUrls, CancellationToken cancellationToken);
}
