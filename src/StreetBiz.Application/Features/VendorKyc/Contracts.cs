namespace StreetBiz.Application.Features.VendorKyc;

/// <summary>
/// Fields read off a Vietnamese citizen ID card by OCR, used to pre-fill the REG-01 form
/// (Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC). Every value is a suggestion the applicant
/// must review and may correct -- OCR is decision support, never the source of truth (BR-41).
///
/// Ethnicity/IdIssuedDate/IdIssuedPlace are printed on the BACK of the card only, so they stay
/// null when no back photo was supplied.
/// </summary>
public sealed record KycIdCardExtraction(
    string? IdNumber,
    string? FullName,
    DateOnly? DateOfBirth,
    string? Gender,
    string? Nationality,
    string? Ethnicity,
    string? PermanentAddress,
    DateOnly? IdIssuedDate,
    string? IdIssuedPlace,
    int ConfidencePercent,
    bool NeedsManualVerification,
    IReadOnlyList<string> Warnings,
    bool IsAiGenerated,
    string Summary,
    /// <summary>Who actually read the card ("VNPT eKYC", "Gemini Vision"); null when nobody did.</summary>
    string? Provider);

/// <summary>
/// Whether the applicant's portrait was taken of a live person in front of the camera (not a
/// photo of a photo, a screen or a mask). It says nothing about WHO that person is: the portrait
/// is not compared with the CCCD photo any more, the reviewing officer compares the two by eye
/// before approving (BR-41).
/// </summary>
public sealed record KycLivenessResult(
    bool IsLive,
    /// <summary>
    /// VNPT's raw <c>liveness_prob</c> × 100, kept for the record; null when VNPT gave none. It is
    /// NOT the chance that the person is live: VNPT does not document it, and in live tests a photo
    /// of a CCCD scored 98.7 on a "failure" verdict. Never show it as a score; show the verdict.
    /// </summary>
    double? ScorePercent,
    bool NeedsManualVerification,
    IReadOnlyList<string> Warnings,
    bool IsAiGenerated,
    string Summary,
    string? Provider);

/// <summary>Server-recorded outcome of one AI check, shown to the reviewing officer.</summary>
public sealed record KycCheckRecord(
    string CheckType,
    string Provider,
    bool? IsMatch,
    decimal? SimilarityPercent,
    int? ConfidencePercent,
    string? Warnings,
    DateTime CreatedAt);

/// <summary>Calls the eKYC provider. Implementations never write application state.</summary>
public interface IKycVerificationService
{
    /// <param name="backFileUrl">Optional: without it, dân tộc / ngày cấp / nơi cấp stay null.</param>
    Task<KycIdCardExtraction> ExtractIdCardAsync(string frontFileUrl, string? backFileUrl, CancellationToken ct);

    Task<KycLivenessResult> CheckLivenessAsync(string selfieFileUrl, CancellationToken ct);
}

/// <summary>Persists and reads back the AI check outcomes (see db/StreetBiz_SQL_Server.sql).</summary>
public interface IKycResultRepository
{
    Task RecordIdCardCheckAsync(long userId, KycIdCardExtraction extraction, CancellationToken ct);

    Task RecordLivenessAsync(long userId, KycLivenessResult result, CancellationToken ct);

    /// <summary>Attaches this user's not-yet-linked checks to the registration they belong to.</summary>
    Task LinkPendingResultsAsync(long userId, long registrationId, CancellationToken ct);

    /// <summary>The latest check of each type for a registration, for the reviewing officer.</summary>
    Task<IReadOnlyList<KycCheckRecord>> ListForRegistrationAsync(long registrationId, CancellationToken ct);
}

public static class KycCheckTypes
{
    public const string IdCardOcr = "ID_CARD_OCR";
    public const string Liveness = "LIVENESS";

    /// <summary>No longer run; rows recorded before the switch to liveness are still shown.</summary>
    public const string FaceMatch = "FACE_MATCH";
}

public static class KycMessages
{
    public const string ConsentRequired =
        "Vui lòng đồng ý cho phép xử lý dữ liệu sinh trắc học trước khi quét CCCD hoặc kiểm tra người thật.";
    public const string FrontPhotoRequired = "Vui lòng tải ảnh mặt trước CCCD.";
    public const string SelfiePhotoRequired = "Vui lòng tải ảnh chân dung.";
    public const string NotConfigured =
        "[Hệ thống — chưa xác minh bằng AI] Dịch vụ eKYC chưa được cấu hình. Vui lòng nhập thông tin thủ công.";
    public const string ProviderUnavailable =
        "[Hệ thống — chưa xác minh bằng AI] Không gọi được dịch vụ eKYC. Vui lòng nhập thông tin thủ công, cán bộ sẽ đối chiếu trực tiếp.";
    public const string TookTooLong =
        "[Hệ thống — chưa xác minh bằng AI] Dịch vụ eKYC phản hồi quá lâu. Vui lòng thử lại sau ít phút hoặc nhập thông tin thủ công, cán bộ sẽ đối chiếu trực tiếp.";
    public const string LivenessUnavailable =
        "[Hệ thống — chưa xác minh bằng AI] Chưa kiểm tra được người thật vì dịch vụ eKYC không phản hồi. Bạn vẫn nộp hồ sơ được, cán bộ phường sẽ đối chiếu trực tiếp.";
    public const string LivenessPhotoRejected =
        "[Hệ thống — chưa xác minh bằng AI] Không nhận ra khuôn mặt hợp lệ trong ảnh. Chụp lại thẳng mặt, đủ sáng, chỉ một người trong khung hình.";
}
