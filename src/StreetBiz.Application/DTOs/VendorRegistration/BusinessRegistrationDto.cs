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
    RegistrationProcedureDto? Procedure = null);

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
    decimal? CapitalContribution);

public sealed record RegistrationEvidenceDto(
    long EvidenceId,
    long RegistrationId,
    string EvidenceType,
    string FileUrl,
    DateTime UploadedAt);

public sealed record BusinessRegistrationDetailDto(
    BusinessRegistrationDto Registration,
    IReadOnlyList<RegistrationEvidenceDto> Evidence);
