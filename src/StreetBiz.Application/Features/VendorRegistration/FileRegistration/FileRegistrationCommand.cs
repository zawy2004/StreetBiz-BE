using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;

namespace StreetBiz.Application.Features.VendorRegistration.FileRegistration;

/// <summary>REG-01: send a completed draft to the ward. Only now does the officer see it.</summary>
public sealed record FileRegistrationCommand(long RegistrationId) : IRequest<BusinessRegistrationDto>;

public sealed class FileRegistrationCommandHandler(
    IVendorContext vendorContext,
    IBusinessRegistrationRepository repository,
    IRegistrationRulesData rulesData,
    IAdministrativeUnitRepository units,
    IUnitOfWork unitOfWork,
    RegistrationFees? fees = null) : IRequestHandler<FileRegistrationCommand, BusinessRegistrationDto>
{
    public async Task<BusinessRegistrationDto> Handle(FileRegistrationCommand request, CancellationToken cancellationToken)
    {
        var registration = await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);

        if (registration.RegistrationStatus != RegistrationStatuses.Draft)
        {
            throw new DomainRuleException(string.Format(
                RegMessages.IllegalTransition, registration.RegistrationStatus, RegistrationStatuses.Submitted));
        }

        // BR-09: one filed application at a time.
        if (await repository.HasActivePendingAsync(
                registration.VendorId, cancellationToken, excludeRegistrationId: registration.RegistrationId))
        {
            throw new ConflictException(RegMessages.DuplicatePending);
        }

        // One household business per person (BR-06, HKD-03): no number on this file may stand in another live one.
        if (await repository.HasHouseholdIdentityConflictAsync(request.RegistrationId, null, cancellationToken))
        {
            throw new ConflictException(RegistrationMessages.IdentityTaken);
        }

        // BR-07: the required documents (more when household members register together) must be on file.
        // Which ones depends on the entry route: a certificate photo, or only the CCCD for an exempt seller.
        var attached = (await repository.ListEvidenceAsync(request.RegistrationId, cancellationToken))
            .Select(e => e.EvidenceType).ToList();
        // The household head is listed among the members (Mẫu số 1, ghi chú 5) but files the owner's CCCD, not a member ID.
        var missing = EvidenceTypes.Missing(
            registration.HouseholdMembersOrEmpty.Count(m => !m.IsOwner), attached, registration.FormOrDefault.EntryRoute);
        if (missing.Count > 0)
        {
            throw new DomainRuleException(
                string.Format(RegMessages.MissingRequiredEvidence, string.Join(", ", missing)));
        }

        var attachedTypes = attached;
        // Bước 7 (HKD-10): the members' authorisation of the household head, or their meeting minutes.
        if (EvidenceTypes.LacksHouseholdAuthorization(
                registration.HouseholdMembersOrEmpty.Count(m => !m.IsOwner), attachedTypes, registration.FormOrDefault.EntryRoute))
        {
            throw new DomainRuleException(RegistrationMessages.HouseholdAuthorizationMissing);
        }

        // Bước 7 (HKD-11): filed on someone else's behalf -- their written authorisation is on file and
        // the household head has confirmed in their own account.
        var party = await repository.GetFilingPartyAsync(request.RegistrationId, cancellationToken);
        if (party is { FiledOnBehalf: true })
        {
            if (!attachedTypes.Contains(EvidenceTypes.FilerAuthorization))
            {
                throw new DomainRuleException(RegistrationMessages.FilerAuthorizationMissing);
            }

            if (party.OwnerConfirmedAt is null)
            {
                throw new DomainRuleException(RegistrationMessages.OwnerNotConfirmed);
            }
        }

        // Mẫu số 1 (HKD-xx): every blocking finding at once as a 400; warnings travel with the result.
        var notices = (await RegistrationFilingCheck.RunAsync(rulesData, units, registration, cancellationToken))
            .Concat(FoodSafetyNotices.Of(party, BusinessCalendar.Today(DateTime.UtcNow)))
            .ToList();

        // Bước 4: a ward that charges a registration fee (and takes it by payOS) gets the file once
        // the fee is paid. The numbers are claimed now, so nobody takes them while the household pays;
        // the payOS webhook then files it (SUBMITTED).
        if (fees is not null && await fees.DueAsync(registration, cancellationToken) is { } due)
        {
            await unitOfWork.ExecuteInTransactionAsync(async transaction =>
            {
                await repository.ClaimIdentitiesAsync(request.RegistrationId, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }, System.Data.IsolationLevel.ReadCommitted, cancellationToken);

            return registration.ToDto(notices) with { FeeDue = due };
        }

        // The numbers are (re)claimed with the move to SUBMITTED, so a number another file took since the
        // draft was saved -- or one the owner's scan added -- is caught here, not at approval.
        await unitOfWork.ExecuteInTransactionAsync(async transaction =>
        {
            await repository.ClaimIdentitiesAsync(request.RegistrationId, cancellationToken);
            if (!await repository.TryTransitionAsync(request.RegistrationId, RegistrationStatuses.Submitted, cancellationToken))
            {
                throw new ConflictException(RegMessages.ConcurrentChange);
            }

            await transaction.CommitAsync(cancellationToken);
        }, System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        await repository.RecordSubmittedAsync(request.RegistrationId, cancellationToken);

        var filed = await repository.GetByIdAsync(request.RegistrationId, cancellationToken)
            ?? throw new NotFoundException(RegMessages.NotFound);
        return filed.ToDto(notices);
    }
}
