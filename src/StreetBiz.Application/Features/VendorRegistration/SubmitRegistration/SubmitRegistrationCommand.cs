using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;
using StreetBiz.Application.Features.VendorKyc;

namespace StreetBiz.Application.Features.VendorRegistration.SubmitRegistration;

/// <summary>
/// REG-01: submit a business-registration application.
///
/// Field set mirrors Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC (Giấy đề nghị đăng ký
/// hộ kinh doanh, effective 01/07/2025, replacing the old Nghị định 01/2021/NĐ-CP form) --
/// not just enough fields for the ward sidewalk-use check. This registration record is what
/// stands in for that real government form inside StreetBiz, so it must carry the owner's
/// legal identity, ngành/nghề kinh doanh, vốn, lao động and (for co-owned households) member
/// capital contributions, plus the food-safety commitment street-food vendors must still make
/// even though they are exempt from the formal ATTP certificate.
/// </summary>
public sealed record SubmitRegistrationCommand(
    string VendorType,
    string DisplayName,
    string? DeclaredAddress,
    decimal? AddressLatitude,
    decimal? AddressLongitude,
    int WardUnitId,
    // ---- Chủ hộ kinh doanh. Defaulted to null so older call sites keep compiling; the
    // validator below is what actually requires these on a real submission. ----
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
    /// <summary>Separate, explicit self-declared commitment to food-safety conditions (BR-46
    /// actor_id + timestamp captured at write time). Not a certificate upload -- individual/
    /// household street-food vendors are exempt from the formal Giấy chứng nhận cơ sở đủ điều
    /// kiện ATTP, but must still commit to meeting food-safety conditions.</summary>
    bool FoodSafetyCommitment = false,
    IReadOnlyList<NewHouseholdMember>? HouseholdMembers = null,
    // ---- Mẫu số 1 Phụ lục II, Thông tư 68/2025/TT-BTC: optional, older clients omit them;
    // completeness is checked when the file is submitted (RegistrationFilingRules). ----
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
    IReadOnlyList<RegistrationBusinessLine>? BusinessLines = null,
    // ---- Entry route (Bước 2): EXISTING_CERTIFICATE | NEW_REGISTRATION | EXEMPT_ITINERANT ----
    string? EntryRoute = null,
    string? HouseholdBusinessCode = null,
    DateOnly? ExistingCertificateIssuedOn = null,
    string? ExistingCertificateIssuer = null,
    bool? LowIncomeDeclared = null) : IRequest<BusinessRegistrationDto>, IRegistrationFields;

public sealed class SubmitRegistrationCommandValidator : RegistrationFieldsValidator<SubmitRegistrationCommand>;

public sealed class SubmitRegistrationCommandHandler(
    IVendorContext vendorContext,
    ICurrentUser currentUser,
    IBusinessRegistrationRepository repository,
    IKycResultRepository kycResults,
    IAdministrativeUnitRepository units,
    IRegistrationRulesData rulesData,
    IUnitOfWork unitOfWork) : IRequestHandler<SubmitRegistrationCommand, BusinessRegistrationDto>
{
    public async Task<BusinessRegistrationDto> Handle(SubmitRegistrationCommand request, CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        await units.EnsureWardAsync(request.WardUnitId, cancellationToken);

        // BR-09: at most one active (SUBMITTED/UNDER_REVIEW) registration per vendor.
        if (await repository.HasActivePendingAsync(vendorId, cancellationToken))
        {
            throw new ConflictException(RegMessages.DuplicatePending);
        }

        // BR-06: one live registration per account. A second point of sale is a business location
        // of the household, not a second file.
        if (await repository.FindLiveRegistrationAsync(vendorId, cancellationToken) is { } liveId)
        {
            throw new ConflictException(string.Format(RegistrationMessages.VendorHasLiveRegistration, liveId));
        }

        // A new registration is a draft: only the format of the Mẫu số 1 fields is checked here.
        var data = await RegistrationInput.BuildAsync(request, rulesData, cancellationToken);

        // Created, given its scans and its people's numbers in one transaction: if another live
        // registration already holds a number (HKD-03), nothing of this draft is kept.
        var id = await unitOfWork.ExecuteInTransactionAsync(async transaction =>
        {
            var created = await repository.CreateAsync(vendorId, data, cancellationToken);

            // The eKYC scans ran while this form was still being filled in, so they had no
            // registration to belong to yet. Attach them now, so the reviewing officer sees the
            // scores that were recorded server-side (never ones the client claimed).
            if (currentUser.UserId is { } userId)
            {
                await kycResults.LinkPendingResultsAsync(userId, created, cancellationToken);
            }

            await repository.ClaimIdentitiesAsync(created, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return created;
        }, System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        var created = await repository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException(RegMessages.NotFound);

        return created.ToDto();
    }
}
