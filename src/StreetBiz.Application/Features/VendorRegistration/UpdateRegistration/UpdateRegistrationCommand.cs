using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;
using StreetBiz.Application.Features.VendorKyc;

namespace StreetBiz.Application.Features.VendorRegistration.UpdateRegistration;

/// <summary>REG-04: edit an editable registration and re-submit it for review. Field set mirrors
/// SubmitRegistrationCommand -- see its remarks for why (Mẫu số 01 Phụ lục II, Thông tư
/// 68/2025/TT-BTC).</summary>
public sealed record UpdateRegistrationCommand(
    long RegistrationId,
    string VendorType,
    string DisplayName,
    string? DeclaredAddress,
    decimal? AddressLatitude,
    decimal? AddressLongitude,
    int WardUnitId,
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

public sealed class UpdateRegistrationCommandValidator : RegistrationFieldsValidator<UpdateRegistrationCommand>;

public sealed class UpdateRegistrationCommandHandler(
    IVendorContext vendorContext,
    ICurrentUser currentUser,
    IBusinessRegistrationRepository repository,
    IKycResultRepository kycResults,
    IAdministrativeUnitRepository units,
    IRegistrationRulesData rulesData,
    IUnitOfWork unitOfWork) : IRequestHandler<UpdateRegistrationCommand, BusinessRegistrationDto>
{
    public async Task<BusinessRegistrationDto> Handle(UpdateRegistrationCommand request, CancellationToken cancellationToken)
    {
        var registration = await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);

        // BR-62: only DRAFT / SUBMITTED / MORE_INFORMATION_REQUIRED may be edited.
        if (!RegistrationStatuses.Editable.Contains(registration.RegistrationStatus))
        {
            throw new DomainRuleException(
                string.Format(RegMessages.NotEditable, RegMessages.StatusWord(registration.RegistrationStatus)));
        }

        await units.EnsureWardAsync(request.WardUnitId, cancellationToken);

        // BR-09: re-submitting (e.g. from MORE_INFORMATION_REQUIRED) must not leave the
        // vendor with a second application in review.
        if (await repository.HasActivePendingAsync(
                registration.VendorId, cancellationToken, excludeRegistrationId: registration.RegistrationId))
        {
            throw new ConflictException(RegMessages.DuplicatePending);
        }

        // One household business per person (BR-06, HKD-03), drafts included: the members about to be
        // saved are checked now, and claimed with the save below.
        if (await repository.HasHouseholdIdentityConflictAsync(
                request.RegistrationId,
                (request.HouseholdMembers ?? []).Select(m => m.IdNumber).ToList(),
                cancellationToken))
        {
            throw new ConflictException(RegMessages.OneHouseholdPerPerson);
        }

        var data = await RegistrationInput.BuildAsync(request, rulesData, cancellationToken);

        // Editing a filed registration re-files it, so the Mẫu số 1 filing check runs on the data about to
        // be saved (all findings at once); a draft keeps the format-only check.
        IReadOnlyList<RegistrationIssue> notices = [];
        if (registration.RegistrationStatus != RegistrationStatuses.Draft)
        {
            notices = await RegistrationFilingCheck.RunAsync(
                rulesData, units, RegistrationInput.Project(registration, data, DateTime.UtcNow), cancellationToken);
        }

        await unitOfWork.ExecuteInTransactionAsync(async transaction =>
        {
            await repository.UpdateAndResubmitAsync(request.RegistrationId, data, cancellationToken);

            // A card scanned while editing (the vendor swapped a blurry photo) belongs to this registration too.
            if (currentUser.UserId is { } userId)
            {
                await kycResults.LinkPendingResultsAsync(userId, request.RegistrationId, cancellationToken);
            }

            // The numbers on the saved file replace what it held before; a race for one of them is HKD-03.
            await repository.ClaimIdentitiesAsync(request.RegistrationId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }, System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        var updated = await repository.GetByIdAsync(request.RegistrationId, cancellationToken)
            ?? throw new NotFoundException(RegMessages.NotFound);
        return updated.ToDto(notices);
    }
}
