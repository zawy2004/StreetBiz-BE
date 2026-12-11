namespace StreetBiz.Application.DTOs.VendorRegistration;

public sealed record BusinessRegistrationDto(
    long RegistrationId,
    string VendorType,
    string DisplayName,
    string? DeclaredAddress,
    decimal? AddressLatitude,
    decimal? AddressLongitude,
    int WardUnitId,
    string RegistrationStatus,
    bool FastTrackFlag,
    string? ReviewDecisionReason,
    DateTime? ReviewedAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    // ---- Chủ hộ kinh doanh (Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC) ----
    DateOnly? OwnerDateOfBirth,
    string? OwnerGender,
    string? OwnerEthnicity,
    string? OwnerNationality,
    string? IdType,
    DateOnly? IdIssuedDate,
    string? IdIssuedPlace,
    string? PermanentAddress,
    string? ContactAddress,
    // ---- Ngành nghề, quy mô hộ kinh doanh ----
    string? BusinessLine,
    string? BusinessLineCode,
    decimal? CapitalAmount,
    int? LaborCount,
    DateOnly? PlannedStartDate,
    // ---- Cam kết ATTP / xác minh danh tính thủ công ----
    DateTime? FoodSafetyCommitmentAt,
    DateTime? IdentityVerifiedAt,
    string? IdentityVerificationNote,
    IReadOnlyList<HouseholdMemberDto> HouseholdMembers,
    /// <summary>Receipt, due day, fee and certificate (HkdProcedure); null on a registration never filed.</summary>
    RegistrationProcedureDto? Procedure = null,
    // ---- Mẫu số 1 Phụ lục II, Thông tư 68/2025/TT-BTC ----
    string RegistrationForm = "INDIVIDUAL",
    string? BusinessNameForeign = null,
    string? BusinessNameShort = null,
    string? HqPhone = null,
    bool NoFixedLocation = false,
    string? CurrentAddress = null,
    DateOnly? IdExpiryDate = null,
    string? TaxNoticeAddress = null,
    string VatMethod = "DECLARATION",
    DateTime? CommitDataSharingAt = null,
    DateTime? CommitEligibilityAt = null,
    DateTime? CommitPremisesAt = null,
    DateTime? CommitTruthfulAt = null,
    DateTime? EthnicityConsentAt = null,
    DateTime? IdImageConsentAt = null,
    DateTime? OcrConfirmedAt = null,
    /// <summary>Vốn kinh doanh "bằng chữ", as the form writes it.</summary>
    string? CapitalAmountInWords = null,
    IReadOnlyList<RegistrationBusinessLineDto>? BusinessLines = null,
    /// <summary>Findings of the filing check that did not block it (HKD-07, or HKD-xx while the ward does not enforce them).</summary>
    IReadOnlyList<RegistrationNoticeDto>? Notices = null,
    // ---- Entry route (Bước 2) ----
    string EntryRoute = Common.Security.EntryRoutes.NewRegistration,
    string? HouseholdBusinessCode = null,
    DateOnly? ExistingCertificateIssuedOn = null,
    string? ExistingCertificateIssuer = null,
    DateTime? LowIncomeDeclaredAt = null,
    /// <summary>"Hồ sơ người bán" for an exempt street vendor; "Hộ kinh doanh" otherwise.</summary>
    string? ResultKind = null,
    /// <summary>"HỘ KINH DOANH …" as Mẫu số 1 writes it; null for a seller's file. DisplayName stays the shop's name.</summary>
    string? HouseholdBusinessName = null)
{
    /// <summary>Bước 4: set while a NEW_REGISTRATION draft owes the ward's fee before it is filed.</summary>
    public RegistrationFeeDueDto? FeeDue { get; init; }
}

/// <summary>A declared business line (Mẫu số 1 mục 4).</summary>
public sealed record RegistrationBusinessLineDto(string? LineCode, string LineName, bool IsMain);

/// <summary>A non-blocking finding of the filing check, with its HKD code.</summary>
public sealed record RegistrationNoticeDto(string Code, string Field, string Message);

/// <summary>A level-4 code of the Hệ thống ngành kinh tế Việt Nam (GET /api/business-lines).</summary>
/// <param name="Keywords">Everyday words for the line ("trà đá, cà phê"), shown as examples in the picker.</param>
public sealed record BusinessLineDto(
    string Code, string Name, bool IsConditional, bool IsFoodRelated, string? Keywords = null);

/// <summary>
/// Where the registration stands at the registration office, for the household: the receipt of
/// its current filing and the day the result is due, whether the fee is recorded, and the
/// certificate once approved.
/// </summary>
/// <summary>
/// Bước 4: the registration fee owed before the filing goes to the ward, paid by VietQR into the
/// ward's own payOS account. <see cref="LastPaymentStatus"/> is the latest attempt (PENDING, FAILED…).
/// </summary>
public sealed record RegistrationFeeDueDto(
    decimal Amount,
    string PayeeName,
    string? BankName,
    string? AccountName,
    long? LastTransactionId,
    string? LastPaymentStatus);

public sealed record RegistrationProcedureDto(
    string ReceiptNumber,
    DateTime SubmittedAt,
    DateOnly? ResultDueOn,
    bool IsOverdue,
    string? FeeStatus,
    decimal? FeeAmount,
    string? FeeReceiptNumber,
    string? CertificateNumber,
    DateTime? CertificateIssuedAt)
{
    /// <summary>Bước 4: true once the reception desk accepted the filing (status RECEIVED or later).</summary>
    public DateTime? ReceivedAt { get; init; }

    /// <summary>Bước 4: working days left until <see cref="ResultDueOn"/> while the file is with the ward.</summary>
    public int? WorkingDaysLeft { get; init; }

    /// <summary>Bước 4: when the fee was paid online (payOS).</summary>
    public DateTime? FeePaidAt { get; init; }
}

public sealed record HouseholdMemberDto(
    long MemberId,
    string FullName,
    DateOnly? DateOfBirth,
    string? IdNumber,
    string? RelationshipToOwner,
    decimal? CapitalContribution,
    string? Gender = null,
    string? Nationality = null,
    string? Ethnicity = null,
    string? PermanentAddress = null,
    string? CurrentAddress = null,
    bool IsOwner = false);

public sealed record RegistrationEvidenceDto(
    long EvidenceId,
    long RegistrationId,
    string EvidenceType,
    string FileUrl,
    DateTime UploadedAt);

public sealed record BusinessRegistrationDetailDto(
    BusinessRegistrationDto Registration,
    IReadOnlyList<RegistrationEvidenceDto> Evidence);
