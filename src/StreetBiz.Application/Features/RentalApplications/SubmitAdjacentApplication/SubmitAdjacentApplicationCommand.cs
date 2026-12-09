using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.RentalApplications;
using StreetBiz.Application.Features.SlotHolds;

namespace StreetBiz.Application.Features.RentalApplications.SubmitAdjacentApplication;

/// <summary>SIDE-03A: submit a storefront-adjacent rental application.</summary>
public sealed record SubmitAdjacentApplicationCommand(
    long RegistrationId,
    long SlotId,
    int RequestedTermDays,
    /// <summary>
    /// The business location the slot is next to (Bước 2). Null = the household's head office, as
    /// older clients assumed when a registration had one address.
    /// </summary>
    long? LocationId = null) : IRequest<RentalApplicationDto>;

public sealed class SubmitAdjacentApplicationCommandValidator : AbstractValidator<SubmitAdjacentApplicationCommand>
{
    public SubmitAdjacentApplicationCommandValidator()
    {
        RuleFor(x => x.SlotId).GreaterThan(0);
        RuleFor(x => x.RequestedTermDays).GreaterThan(0);
    }
}

public sealed class SubmitAdjacentApplicationCommandHandler(
    IVendorContext vendorContext,
    ISidewalkSlotRepository slots,
    IRentalApplicationRepository applications,
    IRentalContractRepository contracts,
    ISidewalkPolicy sidewalkPolicy,
    ISlotHoldRepository holds,
    IDateTimeProvider clock,
    IBusinessLocationRepository locations)
    : IRequestHandler<SubmitAdjacentApplicationCommand, RentalApplicationDto>
{
    public async Task<RentalApplicationDto> Handle(SubmitAdjacentApplicationCommand request, CancellationToken cancellationToken)
    {
        var registration = await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);

        // Only a fixed-storefront registration has a declared address to be adjacent to.
        if (registration.VendorType != VendorTypes.FixedStorefront)
        {
            throw new DomainRuleException(SideMessages.NotEligibleForAdjacent);
        }

        // Adjacent to which business location: the one named, else the head office. A registration
        // confirmed before locations existed (or not yet confirmed) falls back to its own address.
        var location = await ResolveLocationAsync(request, cancellationToken);
        var latitude = location?.Latitude ?? registration.AddressLatitude;
        var longitude = location?.Longitude ?? registration.AddressLongitude;
        if (latitude is null || longitude is null)
        {
            throw new DomainRuleException(SideMessages.RegistrationMissingAddress);
        }

        var slot = await slots.GetByIdAsync(request.SlotId, cancellationToken)
            ?? throw new NotFoundException(SideMessages.SlotNotFound);

        if (slot.SlotStatus != SlotStatuses.Available)
        {
            throw new ConflictException(SideMessages.SlotNotAvailable);
        }

        // WARD-02: a ward can close a zone to new applications by dating its deadline in the
        // past, without touching existing applications, renewals or contracts on it.
        if (slot.ApplicationDeadline is { } deadline && BusinessCalendar.Today(clock.UtcNow) > deadline)
        {
            throw new DomainRuleException(SideMessages.ZoneApplicationDeadlinePassed);
        }

        // BR-11: the slot must be within the configured radius of the registered address.
        var distanceMeters = GeoMath.DistanceMeters(
            (double)latitude.Value, (double)longitude.Value,
            (double)slot.Latitude, (double)slot.Longitude);
        if (distanceMeters > sidewalkPolicy.AdjacentRadiusMeters)
        {
            throw new DomainRuleException(SideMessages.OutsideAdjacentRadius);
        }

        // BR-12: at most one active adjacent contract per business location (per registration when it has none).
        var hasAdjacent = location is not null
            ? await contracts.HasActiveAdjacentContractAtLocationAsync(location.LocationId, cancellationToken)
            : await contracts.HasActiveAdjacentContractAsync(request.RegistrationId, cancellationToken);
        if (hasAdjacent)
        {
            throw new ConflictException(SideMessages.AlreadyHasActiveAdjacentContract);
        }

        if (await applications.HasOpenApplicationForSlotAsync(request.SlotId, cancellationToken))
        {
            throw new ConflictException(SideMessages.ApplicationAlreadyOpenForSlot);
        }

        // A vendor holding the slot has reserved it -- an adjacent application must not jump the hold.
        await SlotHoldRules.RequireNotHeldByAnotherAsync(
            holds, clock.UtcNow, request.SlotId, request.RegistrationId, cancellationToken);

        var applicationId = await applications.CreateAdjacentAsync(
            request.RegistrationId, location?.LocationId, request.SlotId, request.RequestedTermDays, cancellationToken)
            ?? throw new ConflictException(SideMessages.ApplicationAlreadyOpenForSlot);

        await holds.ReleaseAsync(request.SlotId, request.RegistrationId, cancellationToken);

        var created = await applications.GetByIdAsync(applicationId, cancellationToken)
            ?? throw new NotFoundException(SideMessages.ApplicationNotFound);

        return created.ToDto();
    }

    private async Task<BusinessLocationRow?> ResolveLocationAsync(
        SubmitAdjacentApplicationCommand request, CancellationToken cancellationToken)
    {
        if (request.LocationId is not { } locationId)
        {
            var headOffice = await locations.FindHeadOfficeAsync(request.RegistrationId, cancellationToken);
            return headOffice?.Status == LocationStatuses.Active ? headOffice : null;
        }

        var location = await locations.GetAsync(locationId, cancellationToken);
        if (location is null || location.RegistrationId != request.RegistrationId)
        {
            throw new NotFoundException(RegistrationMessages.LocationNotFound);
        }

        return location.Status == LocationStatuses.Active
            ? location
            : throw new DomainRuleException(RegistrationMessages.LocationNotActive);
    }
}
