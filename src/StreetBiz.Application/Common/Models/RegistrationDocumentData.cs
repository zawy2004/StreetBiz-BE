namespace StreetBiz.Application.Common.Models;

/// <summary>
/// Everything Mẫu số 01 (Phụ lục II, Thông tư 68/2025/TT-BTC — "GIẤY ĐỀ NGHỊ ĐĂNG KÝ HỘ KINH
/// DOANH") needs, already resolved by the caller (vendor-side or ward-side query handler) so
/// <see cref="IRegistrationDocumentGenerator"/> stays a pure formatter with no DB access of its
/// own -- the same content built from the same data regardless of which role downloads it.
/// </summary>
public sealed record RegistrationDocumentData(
    long RegistrationId,
    string WardName,
    string OwnerFullName,
    string DisplayName,
    string VendorType,
    string? DeclaredAddress,
    string RegistrationStatus,
    DateOnly? OwnerDateOfBirth,
    string? OwnerGender,
    string? OwnerEthnicity,
    string? OwnerNationality,
    string? IdNumber,
    string? IdType,
    DateOnly? IdIssuedDate,
    string? IdIssuedPlace,
    string? PermanentAddress,
    string? ContactAddress,
    string? BusinessLine,
    string? BusinessLineCode,
    decimal? CapitalAmount,
    int? LaborCount,
    DateOnly? PlannedStartDate,
    DateTime? FoodSafetyCommitmentAt,
    IReadOnlyList<RegistrationDocumentHouseholdMember> HouseholdMembers,
    /// <summary>Null unless RegistrationStatus is APPROVED -- printed only once a decision exists.</summary>
    DateTime? ReviewedAt,
    /// <summary>May be null even when approved (e.g. printed from the vendor's own copy, which
    /// does not need the reviewing officer's name -- that accountability already lives in
    /// AuditLogs per BR-46). When known (ward-side download), it is shown.</summary>
    string? ReviewedByName,
    /// <summary>The Mẫu số 1 sections beyond the owner and the name (lines table, tax, members, commitments).</summary>
    RegistrationDocumentForm68? Form68 = null,
    /// <summary>When the file reached the office: the day Mẫu số 1 is dated (the day it was filed, not printed).</summary>
    DateTime? SubmittedAt = null);

/// <summary>
/// The rest of Mẫu số 1 (Phụ lục II, Thông tư 68/2025/TT-BTC) as the form prints it. The members
/// list includes the owner (Form68 mục 7, ghi chú 5) when the members of a household register together.
/// </summary>
public sealed record RegistrationDocumentForm68(
    string RegistrationForm,
    string? OwnerPhone,
    string? OwnerEmail,
    string? BusinessNameForeign,
    string? BusinessNameShort,
    string? HqPhone,
    bool NoFixedLocation,
    string? TaxNoticeAddress,
    string VatMethod,
    IReadOnlyList<RegistrationBusinessLine> BusinessLines,
    string? CapitalAmountInWords,
    string? CurrentAddress);

public sealed record RegistrationDocumentHouseholdMember(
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

public interface IRegistrationDocumentGenerator
{
    /// <summary>`format` is "docx" or "pdf" (validated by the caller's request DTO/validator).</summary>
    Task<(byte[] Content, string FileName)> GenerateAsync(RegistrationDocumentData data, string format, CancellationToken ct);
}

/// <summary>
/// A procedure document of a filed registration (HkdProcedure): the filing receipt
/// ("receipt"), the household business registration certificate ("certificate"), or the notice
/// of a request for more information or a refusal ("notice"). Built only for the household that
/// owns the registration or for an officer of its ward.
/// </summary>
public interface IHkdProcedureDocuments
{
    /// <param name="ownerVendorId">The household asking: the registration must be its own.</param>
    /// <param name="wardId">The officer's ward: the registration must be filed there.</param>
    Task<(byte[] Content, string FileName)> BuildAsync(
        long registrationId, string kind, long? ownerVendorId, int? wardId, CancellationToken ct);
}
