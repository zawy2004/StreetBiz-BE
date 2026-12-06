namespace StreetBiz.Application.Features.FoodSafety;

/// <summary>
/// Food-safety (ATTP) certificate for some dishes of one storefront. The vendor submits,
/// the ward reviews and forwards the file to the department (Chi cục ATTP, outside the
/// system), then records the department's result. See db/StreetBiz_SQL_Server.sql.
/// </summary>
public static class FoodSafetyStatuses
{
    public const string Submitted = "SUBMITTED";
    public const string MoreInformationRequired = "MORE_INFORMATION_REQUIRED";
    public const string Forwarded = "FORWARDED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";

    /// <summary>Statuses in which an application still claims its dishes.</summary>
    public static readonly string[] Open = [Submitted, MoreInformationRequired, Forwarded];
}

public static class FoodSafetyDecisions
{
    public const string RequestInfo = "REQUEST_INFO";
    public const string Reject = "REJECT";
    public const string Forward = "FORWARD";
    public const string RecordApproved = "RECORD_APPROVED";
    public const string RecordRejected = "RECORD_REJECTED";
}

/// <summary>
/// Hồ sơ đề nghị cấp Giấy chứng nhận cơ sở đủ điều kiện ATTP (Điều 36 NĐ 15/2018/NĐ-CP, sửa đổi
/// bởi NĐ 155/2018/NĐ-CP; Điều 6 TT 43/2018/TT-BCT): the five documents in
/// <see cref="Required"/> must all be attached before the file is submitted or forwarded to the
/// department. Health and training papers may come as several files, one per person (the owner
/// and everyone who handles food). Since NĐ 155/2018 the training confirmation is issued by the
/// facility owner itself, not by the authority.
/// </summary>
public static class FoodSafetyEvidenceTypes
{
    /// <summary>a) Đơn đề nghị cấp Giấy chứng nhận (Mẫu số 01, Phụ lục I NĐ 155/2018).</summary>
    public const string ApplicationForm = "APPLICATION_FORM";
    /// <summary>b) Bản sao Giấy chứng nhận đăng ký hộ kinh doanh có ngành nghề thực phẩm.</summary>
    public const string BusinessRegistration = "BUSINESS_REGISTRATION";
    /// <summary>c) Bản thuyết minh cơ sở vật chất, trang thiết bị, dụng cụ (sơ đồ mặt bằng, quy trình).</summary>
    public const string PremisesDescription = "PREMISES_DESCRIPTION";
    /// <summary>d) Giấy xác nhận đủ sức khỏe của chủ cơ sở và người trực tiếp kinh doanh.</summary>
    public const string HealthCheck = "HEALTH_CHECK";
    /// <summary>đ) Giấy xác nhận đã được tập huấn kiến thức ATTP (hoặc danh sách).</summary>
    public const string Training = "TRAINING";
    public const string PremisesPhoto = "PREMISES_PHOTO";
    /// <summary>A certificate already held (e.g. an earlier one being renewed).</summary>
    public const string Certificate = "CERTIFICATE";
    public const string Other = "OTHER";

    public static readonly string[] Required =
        [ApplicationForm, BusinessRegistration, PremisesDescription, HealthCheck, Training];

    public static readonly string[] All = [.. Required, PremisesPhoto, Certificate, Other];

    public static string Label(string type) => type switch
    {
        ApplicationForm => "Đơn đề nghị cấp Giấy chứng nhận cơ sở đủ điều kiện ATTP",
        BusinessRegistration => "Bản sao Giấy chứng nhận đăng ký hộ kinh doanh",
        PremisesDescription => "Bản thuyết minh cơ sở vật chất, trang thiết bị, dụng cụ",
        HealthCheck => "Giấy xác nhận đủ sức khỏe",
        Training => "Giấy xác nhận tập huấn kiến thức ATTP",
        PremisesPhoto => "Ảnh cơ sở",
        Certificate => "Giấy chứng nhận ATTP đã có",
        _ => "Giấy tờ khác",
    };

    /// <summary>Labels of the required documents that none of <paramref name="attached"/> covers.</summary>
    public static IReadOnlyList<string> Missing(IEnumerable<string> attached)
    {
        var present = attached.ToHashSet(StringComparer.Ordinal);
        return Required.Where(type => !present.Contains(type)).Select(Label).ToList();
    }
}

/// <summary>How a dish stands with respect to ATTP, as shown on the vendor's menu.</summary>
public static class DishFoodSafetyStatuses
{
    public const string NotRequired = "NOT_REQUIRED";
    public const string Missing = "MISSING";
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
}

public static class MenuRules
{
    /// <summary>
    /// A street stall sells a few signature dishes, which keeps food safety manageable.
    /// Counts every non-archived dish (admin-hidden ones too).
    /// </summary>
    public const int MaxActiveItemsPerStorefront = 5;
}

public sealed record FoodSafetyDishDto(long MenuItemId, string Name, string CategoryName, string? ImageUrl);

public sealed record FoodSafetyEvidenceDto(string EvidenceType, string FileUrl, DateTime UploadedAt);

public sealed record FoodSafetyApplicationDto(
    long ApplicationId,
    long StorefrontId,
    string StorefrontName,
    string VendorName,
    string Status,
    string? VendorNote,
    string? ReviewReason,
    DateTime? ReviewedAt,
    DateTime? ForwardedAt,
    string? DepartmentName,
    string? CertificateNumber,
    DateOnly? IssuedOn,
    DateOnly? ExpiresOn,
    bool IsExpired,
    string? ResultReason,
    DateTime? ResultRecordedAt,
    DateTime SubmittedAt,
    IReadOnlyList<FoodSafetyDishDto> Dishes,
    IReadOnlyList<FoodSafetyEvidenceDto> Evidence,
    IReadOnlyList<string> Actions);

public sealed record FoodSafetyEvidenceInput(string EvidenceType, string FileUrl);

public sealed record FoodSafetySubmitInput(
    long StorefrontId,
    long[] MenuItemIds,
    string? Note,
    FoodSafetyEvidenceInput[] Evidence);

public sealed record FoodSafetyDecisionInput(
    string Decision,
    string Reason,
    string ExpectedStatus,
    string? DepartmentName,
    string? CertificateNumber,
    DateOnly? IssuedOn,
    DateOnly? ExpiresOn);

public interface IFoodSafetyService
{
    Task<IReadOnlyList<FoodSafetyApplicationDto>> VendorList(CancellationToken ct);
    Task<FoodSafetyApplicationDto> VendorGet(long id, CancellationToken ct);
    Task<FoodSafetyApplicationDto> Submit(FoodSafetySubmitInput input, CancellationToken ct);
    Task<FoodSafetyApplicationDto> Resubmit(long id, FoodSafetySubmitInput input, CancellationToken ct);
    Task<FoodSafetyApplicationDto> Withdraw(long id, CancellationToken ct);

    /// <summary>
    /// Mẫu số 01 (Phụ lục I NĐ 155/2018/NĐ-CP), the application form of the dossier, prefilled for
    /// one of the vendor's stalls as .docx or .pdf. Lists <paramref name="menuItemIds"/> as the
    /// goods, or, when none are given, the stall's dishes that need an ATTP certificate.
    /// </summary>
    Task<(byte[] Content, string FileName)> ApplicationForm(
        long storefrontId, long[]? menuItemIds, string format, CancellationToken ct);

    Task<IReadOnlyList<FoodSafetyApplicationDto>> WardList(string? status, CancellationToken ct);
    Task<FoodSafetyApplicationDto> WardGet(long id, CancellationToken ct);
    Task<FoodSafetyApplicationDto> Decide(long id, FoodSafetyDecisionInput input, CancellationToken ct);

    /// <summary>True when the evidence file belongs to an ATTP file of a storefront in that ward.</summary>
    Task<bool> EvidenceBelongsToWardAsync(string fileUrl, int wardId, CancellationToken ct);
}
