namespace StreetBiz.Application.Features.DataProtection;

/// <summary>
/// Bước 10: data quality and the protection of personal data (Luật Bảo vệ dữ liệu cá nhân
/// 91/2025/QH15, Nghị định 356/2025) at the level a capstone needs.
/// </summary>
public static class PersonalData
{
    /// <summary>"0xx*****1234": the first digit and the last four; what every ward list and detail shows.</summary>
    public static string? MaskId(string? idNumber)
    {
        if (string.IsNullOrWhiteSpace(idNumber))
        {
            return idNumber;
        }
        var id = idNumber.Trim();
        if (id.Length < 8)
        {
            return new string('*', id.Length);
        }
        return id[0] + "xx" + new string('*', id.Length - 7) + id[^4..];
    }

    /// <summary>The fields an access log names.</summary>
    public const string FullIdNumber = "ID_NUMBER_FULL";
    public const string RetentionPurge = "RETENTION_PURGE";
}

public static class ConsentPurposes
{
    public const string RegistrationProcessing = "REGISTRATION_PROCESSING";
    public const string IdImageStorage = "ID_IMAGE_STORAGE";
    /// <summary>Sensitive data (dân tộc): withdrawing it clears the stored value.</summary>
    public const string Ethnicity = "ETHNICITY";
    /// <summary>Optional: withdrawing it deletes the portrait.</summary>
    public const string Selfie = "SELFIE";

    public static readonly IReadOnlyList<string> All = [RegistrationProcessing, IdImageStorage, Ethnicity, Selfie];

    public static string Label(string purpose) => purpose switch
    {
        RegistrationProcessing => "Xử lý hồ sơ đăng ký hộ kinh doanh",
        IdImageStorage => "Lưu ảnh CCCD để phường đối chiếu",
        Ethnicity => "Thông tin dân tộc (dữ liệu cá nhân nhạy cảm)",
        Selfie => "Ảnh chân dung để đối chiếu khuôn mặt (tùy chọn)",
        _ => purpose,
    };
}

/// <summary>The version of the "Chính sách xử lý dữ liệu" text a consent was given under.</summary>
public static class DataPolicy
{
    public const string Version = "2026-12";
}

public static class PostAuditResults
{
    public const string Pending = "PENDING";
    public const string Passed = "PASSED";
    public const string NeedsAdjustment = "NEEDS_ADJUSTMENT";
    public const string Violation = "VIOLATION";

    public static readonly IReadOnlyList<string> Recordable = [Passed, NeedsAdjustment, Violation];

    public static string Label(string? status) => status switch
    {
        Pending => "Chờ hậu kiểm",
        Passed => "Đạt",
        NeedsAdjustment => "Cần điều chỉnh",
        Violation => "Sai phạm",
        _ => "",
    };
}

public sealed class PostAuditOptions
{
    public const string SectionName = "PostAudit";
    public bool JobEnabled { get; set; } = true;
    /// <summary>Share of the week's approved files sampled, in percent.</summary>
    public double SamplePercent { get; set; } = 5;
    /// <summary>A fixed seed: the same week always gives the same sample (reproducible, checkable).</summary>
    public int Seed { get; set; } = 20261210;
}

public sealed class DataRetentionOptions
{
    public const string SectionName = "DataRetention";
    /// <summary>CCCD and portrait photos of a REJECTED or WITHDRAWN file are deleted after this many days.</summary>
    public int ClosedFileDays { get; set; } = 90;
    /// <summary>A DRAFT untouched for this many days is abandoned: its photos are deleted.</summary>
    public int AbandonedDraftDays { get; set; } = 30;
}

public static class DataProtectionMessages
{
    public const string PurposeRequired = "Cần ghi mục đích xem dữ liệu (ít nhất 10 ký tự).";
    public const string NotHandling = "Chỉ cán bộ đang thụ lý hồ sơ mới được xem số định danh đầy đủ hoặc ảnh giấy tờ.";
    public const string NotFound = "Không tìm thấy hồ sơ tại phường của bạn.";
    public const string EvidenceNotFound = "Không tìm thấy giấy tờ hoặc giấy tờ đã bị xóa theo thời hạn lưu giữ.";
    public const string UnknownPurpose = "Mục đích xử lý dữ liệu không hợp lệ.";
    public const string LinkExpired = "Đường dẫn đã hết hạn hoặc không hợp lệ.";
    public const string NotSampled = "Hồ sơ này không nằm trong danh sách hậu kiểm.";
    public const string ResultInvalid = "Kết quả hậu kiểm phải là PASSED, NEEDS_ADJUSTMENT hoặc VIOLATION.";
    public const string NoteRequired = "Cần ghi nhận xét khi hồ sơ cần điều chỉnh hoặc có sai phạm.";
}

public sealed record RevealRequest(string Purpose);

public sealed record RevealedIdNumberDto(long RegistrationId, string IdNumber);

public sealed record SignedLinkDto(string Url, DateTime ExpiresAt);

public sealed record ConsentDto(string Purpose, string Label, bool Granted, string? Version, DateTime? GrantedAt, DateTime? WithdrawnAt);

public sealed record PostAuditDto(
    long RegistrationId,
    string Name,
    string? HouseholdBusinessCode,
    DateTime? ApprovedAt,
    string Status,
    string StatusLabel,
    DateTime? SelectedAt,
    DateTime? RecordedAt,
    string? Note);

public sealed record RecordPostAuditRequest(string Result, string? Note);

public sealed record KpiCount(string Key, string Label, int Count);

public sealed record WardKpiDto(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<KpiCount> ByStatus,
    int Decided,
    int DecidedOnTime,
    double? OnTimeRate,
    double? AverageProcessingDays,
    int Received,
    IReadOnlyList<KpiCount> SupplementsByCode,
    double? SupplementRate,
    int PostAudited,
    int PostAuditPassed,
    double? PostAuditPassRate);

/// <summary>Ward side: a full identification number or an ID photo, for the officer handling the file, logged.</summary>
public interface IPersonalDataService
{
    Task<RevealedIdNumberDto> RevealIdNumberAsync(long registrationId, RevealRequest request, CancellationToken ct);
    Task<SignedLinkDto> EvidenceLinkAsync(long registrationId, long evidenceId, RevealRequest request, CancellationToken ct);
    /// <summary>Logs an officer opening a CCCD photo or portrait through the authorised download.</summary>
    Task LogFileOpenedAsync(long ownerUserId, string fileName, CancellationToken ct);
    /// <summary>The caller's consents, one per purpose.</summary>
    Task<IReadOnlyList<ConsentDto>> ConsentsAsync(CancellationToken ct);
    Task<IReadOnlyList<ConsentDto>> GrantAsync(string purpose, CancellationToken ct);
    Task<IReadOnlyList<ConsentDto>> WithdrawAsync(string purpose, CancellationToken ct);
}

/// <summary>Signs and checks the short-lived links an ID photo is served through.</summary>
public interface IFileLinkSigner
{
    /// <summary>A token for the stored file, valid until <paramref name="expiresAt"/>.</summary>
    string Sign(string storagePath, DateTime expiresAt);
    /// <summary>The stored path, or null when the token is forged or expired.</summary>
    string? Verify(string token);
}

public interface IPostAuditService
{
    Task<IReadOnlyList<PostAuditDto>> ListAsync(bool open, CancellationToken ct);
    Task<PostAuditDto> RecordAsync(long registrationId, RecordPostAuditRequest request, CancellationToken ct);
}

public interface IWardKpiService
{
    Task<WardKpiDto> GetAsync(DateOnly? from, DateOnly? to, CancellationToken ct);
}
