using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Common.Models;

/// <summary>A business line declared on a registration (Mẫu số 1 mục 4).</summary>
public sealed record RegistrationBusinessLine(string? LineCode, string LineName, bool IsMain);

/// <summary>A level-4 code of the Hệ thống ngành kinh tế Việt Nam (BusinessLineCatalog).</summary>
/// <param name="Keywords">Everyday words for the line, comma-separated (search and examples only; never a rule).</param>
public sealed record BusinessLineCatalogEntry(
    string Code, string Name, bool IsConditional, bool IsFoodRelated, string? Keywords = null);

/// <summary>
/// A ward's pilot parameters for household registration (WardRegistrationPolicies). A ward with
/// no row gets <see cref="Default"/>.
/// </summary>
public sealed record WardRegistrationPolicy(
    bool EnforceForm68,
    bool AllowPresumptiveVat,
    IReadOnlyList<string> ForbiddenNameWords,
    // Bước 4: the fee for a NEW_REGISTRATION (0 = none) and the working days to decide once received.
    decimal RegistrationFeeAmount = 0,
    int ProcessingDays = HkdProcedure.ReviewWorkingDays)
{
    public static readonly WardRegistrationPolicy Default = new(false, false, []);
}

/// <summary>
/// The Mẫu số 1 (Thông tư 68/2025/TT-BTC, Phụ lục II) fields of a stored registration, beyond the
/// ones BizRegistration has carried since REG-01. Grouped so older call sites that build a
/// BizRegistration positionally keep compiling.
/// </summary>
public sealed record RegistrationFormData(
    string RegistrationForm,
    string? BusinessNameForeign,
    string? BusinessNameShort,
    string? HqPhone,
    bool NoFixedLocation,
    string? CurrentAddress,
    DateOnly? IdExpiryDate,
    string? TaxNoticeAddress,
    string VatMethod,
    DateTime? CommitDataSharingAt,
    DateTime? CommitEligibilityAt,
    DateTime? CommitPremisesAt,
    DateTime? CommitTruthfulAt,
    DateTime? EthnicityConsentAt,
    DateTime? IdImageConsentAt,
    DateTime? OcrConfirmedAt,
    /// <summary>The owner's 12-digit personal identification number, read from the CCCD.</summary>
    string? IdNumber,
    IReadOnlyList<RegistrationBusinessLine> BusinessLines,
    // ---- Entry route (Bước 2) ----
    string EntryRoute = Security.EntryRoutes.NewRegistration,
    /// <summary>EXISTING_CERTIFICATE: mã số hộ kinh doanh, date and issuer as printed on the household's certificate.</summary>
    string? HouseholdBusinessCode = null,
    DateOnly? ExistingCertificateIssuedOn = null,
    string? ExistingCertificateIssuer = null,
    /// <summary>EXEMPT_ITINERANT: when the vendor declared the khoản 3 Điều 82 low-income exemption.</summary>
    DateTime? LowIncomeDeclaredAt = null,
    /// <summary>
    /// The name as Mẫu số 1 writes it ("HỘ KINH DOANH " + the proper name, in capitals), derived from
    /// the display name on save; null for a seller's file (EXEMPT_ITINERANT), which is not a household business.
    /// </summary>
    string? HouseholdBusinessName = null)
{
    public static readonly RegistrationFormData Empty = new(
        Security.RegistrationForms.Individual, null, null, null, false, null, null, null,
        Security.VatMethods.Declaration, null, null, null, null, null, null, null, null, []);
}

/// <summary>
/// The Mẫu số 1 fields supplied when a registration is created or edited. A null tick box leaves
/// the stored timestamp as it is (older clients never send one); true stamps it if unset; false
/// clears it (the applicant withdrew the commitment or consent).
/// </summary>
public sealed record NewRegistrationFormData(
    string? RegistrationForm = null,
    string? BusinessNameForeign = null,
    string? BusinessNameShort = null,
    string? HqPhone = null,
    bool? NoFixedLocation = null,
    string? CurrentAddress = null,
    DateOnly? IdExpiryDate = null,
    string? TaxNoticeAddress = null,
    string? VatMethod = null,
    bool? CommitDataSharing = null,
    bool? CommitEligibility = null,
    bool? CommitPremises = null,
    bool? CommitTruthful = null,
    bool? EthnicityConsent = null,
    bool? IdImageConsent = null,
    bool? OcrConfirmed = null,
    /// <summary>Null = derive one main line from BusinessLine/BusinessLineCode (older clients).</summary>
    IReadOnlyList<RegistrationBusinessLine>? BusinessLines = null,
    /// <summary>Null keeps the stored route (NEW_REGISTRATION for a new file): older clients never send one.</summary>
    string? EntryRoute = null,
    string? HouseholdBusinessCode = null,
    DateOnly? ExistingCertificateIssuedOn = null,
    string? ExistingCertificateIssuer = null,
    bool? LowIncomeDeclared = null);
