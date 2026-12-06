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
    IReadOnlyList<NewHouseholdMember>? HouseholdMembers = null) : IRequest<BusinessRegistrationDto>, IRegistrationFields;

public sealed class UpdateRegistrationCommandValidator : RegistrationFieldsValidator<UpdateRegistrationCommand>;

public sealed class UpdateRegistrationCommandHandler(
    IVendorContext vendorContext,
    ICurrentUser currentUser,
    IBusinessRegistrationRepository repository,
    IKycResultRepository kycResults,
    IAdministrativeUnitRepository units) : IRequestHandler<UpdateRegistrationCommand, BusinessRegistrationDto>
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

        // One household business per person. A draft stays private and is checked when filed; any
        // other edit is a re-submission, so the members about to be saved are checked now.
        if (registration.RegistrationStatus != RegistrationStatuses.Draft
            && await repository.HasHouseholdIdentityConflictAsync(
                request.RegistrationId,
                (request.HouseholdMembers ?? []).Select(m => m.IdNumber).ToList(),
                cancellationToken))
        {
            throw new ConflictException(RegMessages.OneHouseholdPerPerson);
        }

        var data = new NewBizRegistration(
            request.VendorType, request.DisplayName, request.DeclaredAddress,
            request.AddressLatitude, request.AddressLongitude, request.WardUnitId,
            request.OwnerDateOfBirth, request.OwnerGender, request.OwnerEthnicity, request.OwnerNationality,
            request.IdType, request.IdIssuedDate, request.IdIssuedPlace, request.PermanentAddress, request.ContactAddress,
            request.BusinessLine, request.BusinessLineCode, request.CapitalAmount, request.LaborCount, request.PlannedStartDate,
            request.FoodSafetyCommitment, request.HouseholdMembers);

        await repository.UpdateAndResubmitAsync(request.RegistrationId, data, cancellationToken);

        // A card scanned while editing (the vendor swapped a blurry photo) belongs to this registration too.
        if (currentUser.UserId is { } userId)
        {
            await kycResults.LinkPendingResultsAsync(userId, request.RegistrationId, cancellationToken);
        }

        var updated = await repository.GetByIdAsync(request.RegistrationId, cancellationToken)
            ?? throw new NotFoundException(RegMessages.NotFound);
        return updated.ToDto();
    }
}
