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
    string? ResultKind = null);

/// <summary>A declared business line (Mẫu số 1 mục 4).</summary>
public sealed record RegistrationBusinessLineDto(string? LineCode, string LineName, bool IsMain);

/// <summary>A non-blocking finding of the filing check, with its HKD code.</summary>
public sealed record RegistrationNoticeDto(string Code, string Field, string Message);

/// <summary>A level-4 code of the Hệ thống ngành kinh tế Việt Nam (GET /api/business-lines).</summary>
public sealed record BusinessLineDto(string Code, string Name, bool IsConditional, bool IsFoodRelated);

/// <summary>
/// Where the registration stands at the registration office, for the household: the receipt of
/// its current filing and the day the result is due, whether the fee is recorded, and the
/// certificate once approved.
/// </summary>
public sealed record RegistrationProcedureDto(
    string ReceiptNumber,
    DateTime SubmittedAt,
    DateOnly? ResultDueOn,
    bool IsOverdue,
    string? FeeStatus,
    decimal? FeeAmount,
    string? FeeReceiptNumber,
    string? CertificateNumber,
    DateTime? CertificateIssuedAt);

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
