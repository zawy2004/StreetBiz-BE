using StreetBiz.Application.DTOs.VendorRegistration;

namespace StreetBiz.Application.Features.VendorRegistration;

// Bước 7: who files (and the household head's confirmation, HKD-11), the household authorisation
// template (HKD-10), and food safety -- the commitment of street food or the certificate of any
// other food business (ATTP-01/02). No SMS or OTP is ever sent: the household head confirms in
// their own StreetBiz account.

/// <summary>Filing on someone else's behalf: the household head's phone (their StreetBiz account) and how the filer is related.</summary>
public sealed record SetFilerRequest(string? OwnerPhone, string? Relationship);

public sealed record RegistrationFilerDto(
    long OwnerAccountId,
    string OwnerName,
    string OwnerPhoneMasked,
    string? Relationship,
    DateTime? OwnerConfirmedAt,
    bool AuthorizationOnFile);

/// <summary>A filing someone made in the caller's name, waiting for (or holding) their confirmation.</summary>
public sealed record OwnerConsentRequestDto(
    long RegistrationId,
    string DisplayName,
    string FilerName,
    string? Relationship,
    string RegistrationStatus,
    DateTime? ConfirmedAt);

public sealed record FoodSafetyCertificateRequest(string CertificateNumber, DateOnly IssuedOn, DateOnly ExpiresOn);

public sealed record RegistrationFoodSafetyDto(
    string Mode,
    string ModeLabel,
    DateTime? CommitmentAt,
    string? CertificateNumber,
    DateOnly? CertificateIssuedOn,
    DateOnly? CertificateExpiresOn,
    bool Satisfied,
    IReadOnlyList<RegistrationNoticeDto> Notices);

public sealed record GeneratedFile(byte[] Content, string ContentType, string FileName);

public interface IRegistrationPartiesService
{
    Task<RegistrationFilerDto?> GetFilerAsync(long registrationId, CancellationToken ct);

    /// <summary>A null or empty phone clears it: the household head files for themself.</summary>
    Task<RegistrationFilerDto?> SetFilerAsync(long registrationId, SetFilerRequest request, CancellationToken ct);

    Task<IReadOnlyList<OwnerConsentRequestDto>> ListOwnerConsentsAsync(CancellationToken ct);

    Task<OwnerConsentRequestDto> ConfirmOwnerAsync(long registrationId, CancellationToken ct);

    Task<RegistrationFoodSafetyDto> GetFoodSafetyAsync(long registrationId, CancellationToken ct);

    Task<RegistrationFoodSafetyDto> SignFoodSafetyCommitmentAsync(long registrationId, CancellationToken ct);

    Task<RegistrationFoodSafetyDto> SetFoodSafetyCertificateAsync(long registrationId, FoodSafetyCertificateRequest request, CancellationToken ct);

    /// <summary>Bản cam kết bảo đảm an toàn thực phẩm, as signed (PDF).</summary>
    Task<GeneratedFile> FoodSafetyCommitmentPdfAsync(long registrationId, CancellationToken ct);

    /// <summary>The authorisation of one member as household head, with the members filled in, to print and sign (DOCX).</summary>
    Task<GeneratedFile> HouseholdAuthorizationTemplateAsync(long registrationId, CancellationToken ct);
}
