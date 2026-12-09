using StreetBiz.Application.Common.Models;

namespace StreetBiz.API.Controllers;

public sealed record HouseholdMemberRequest(
    string? FullName,
    DateOnly? DateOfBirth,
    string? IdNumber,
    string? RelationshipToOwner,
    decimal? CapitalContribution,
    string? Gender = null,
    string? Nationality = null,
    string? Ethnicity = null,
    string? PermanentAddress = null,
    string? CurrentAddress = null,
    bool IsOwner = false)
{
    public NewHouseholdMember ToModel() => new(
        FullName ?? string.Empty, DateOfBirth, IdNumber, RelationshipToOwner, CapitalContribution,
        Gender, Nationality, Ethnicity, PermanentAddress, CurrentAddress, IsOwner);
}

/// <summary>A business line of the form (Mẫu số 1 mục 4); LineCode is a level-4 code from GET /api/business-lines.</summary>
public sealed record BusinessLineRequest(string? LineCode, string? LineName, bool IsMain = false)
{
    public RegistrationBusinessLine ToModel() => new(LineCode, LineName ?? string.Empty, IsMain);
}


public sealed record SubmitRegistrationRequest(
    string? VendorType,
    string? DisplayName,
    string? DeclaredAddress,
    decimal? AddressLatitude,
    decimal? AddressLongitude,
    int? WardUnitId,
    DateOnly? OwnerDateOfBirth = null,
    string? OwnerGender = null,
    string? OwnerEthnicity = null,
    string? OwnerNationality = null,
    string? IdType = null,
    DateOnly? IdIssuedDate = null,
    string? IdIssuedPlace = null,
    string? PermanentAddress = null,
    string? ContactAddress = null,
    string? BusinessLine = null,
    string? BusinessLineCode = null,
    decimal? CapitalAmount = null,
    int? LaborCount = null,
    DateOnly? PlannedStartDate = null,
    bool FoodSafetyCommitment = false,
    IReadOnlyList<HouseholdMemberRequest>? HouseholdMembers = null,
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
    IReadOnlyList<BusinessLineRequest>? BusinessLines = null,
    // ---- Entry route (Bước 2): EXISTING_CERTIFICATE | NEW_REGISTRATION | EXEMPT_ITINERANT ----
    string? EntryRoute = null,
    string? HouseholdBusinessCode = null,
    DateOnly? ExistingCertificateIssuedOn = null,
    string? ExistingCertificateIssuer = null,
    bool? LowIncomeDeclared = null);

public sealed record UpdateRegistrationRequest(
    string? VendorType,
    string? DisplayName,
    string? DeclaredAddress,
    decimal? AddressLatitude,
    decimal? AddressLongitude,
    int? WardUnitId,
    DateOnly? OwnerDateOfBirth = null,
    string? OwnerGender = null,
    string? OwnerEthnicity = null,
    string? OwnerNationality = null,
    string? IdType = null,
    DateOnly? IdIssuedDate = null,
    string? IdIssuedPlace = null,
    string? PermanentAddress = null,
    string? ContactAddress = null,
    string? BusinessLine = null,
    string? BusinessLineCode = null,
    decimal? CapitalAmount = null,
    int? LaborCount = null,
    DateOnly? PlannedStartDate = null,
    bool FoodSafetyCommitment = false,
    IReadOnlyList<HouseholdMemberRequest>? HouseholdMembers = null,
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
    IReadOnlyList<BusinessLineRequest>? BusinessLines = null,
    // ---- Entry route (Bước 2): EXISTING_CERTIFICATE | NEW_REGISTRATION | EXEMPT_ITINERANT ----
    string? EntryRoute = null,
    string? HouseholdBusinessCode = null,
    DateOnly? ExistingCertificateIssuedOn = null,
    string? ExistingCertificateIssuer = null,
    bool? LowIncomeDeclared = null);

public sealed record SubmitEvidenceRequest(
    string? EvidenceType,
    string? FileUrl,
    string? OcrExtractedData,
    bool BiometricConsent = false);

/// <summary>POST /api/vendor/registrations/{id}/locations: a further point of sale of the household.</summary>
public sealed record AddBusinessLocationRequest(string? Address, int? WardUnitId, decimal? Latitude, decimal? Longitude);
