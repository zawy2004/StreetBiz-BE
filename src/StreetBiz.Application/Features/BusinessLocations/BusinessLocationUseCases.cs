using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.BusinessLocations;
using StreetBiz.Application.Features.VendorRegistration;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.BusinessLocations;

// BR-06 (Nghị định 168/2025/NĐ-CP): one person, one household business nationwide. A household that
// sells at several places adds business locations to its one registration instead of filing again.

/// <summary>GET /api/vendor/registrations/{id}/locations.</summary>
public sealed record ListRegistrationLocationsQuery(long RegistrationId) : IRequest<IReadOnlyList<BusinessLocationDto>>;

public sealed class ListRegistrationLocationsQueryHandler(
    IVendorContext vendorContext,
    IBusinessLocationRepository locations) : IRequestHandler<ListRegistrationLocationsQuery, IReadOnlyList<BusinessLocationDto>>
{
    public async Task<IReadOnlyList<BusinessLocationDto>> Handle(
        ListRegistrationLocationsQuery request, CancellationToken cancellationToken)
    {
        await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);
        return (await locations.ListByRegistrationAsync(request.RegistrationId, cancellationToken))
            .Select(l => l.ToDto()).ToList();
    }
}

/// <summary>
/// POST /api/vendor/registrations/{id}/locations: a further point of sale. It waits for the ward of
/// the location, which need not be the ward that confirmed the household.
/// </summary>
public sealed record AddBusinessLocationCommand(
    long RegistrationId,
    string Address,
    int WardUnitId,
    decimal? Latitude,
    decimal? Longitude) : IRequest<BusinessLocationDto>;

public sealed class AddBusinessLocationCommandValidator : AbstractValidator<AddBusinessLocationCommand>
{
    public AddBusinessLocationCommandValidator()
    {
        RuleFor(x => x.Address)
            .NotEmpty().WithMessage(RegMessages.FixedNeedsAddress)
            .MaximumLength(RegistrationFieldLimits.LocationAddress).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.WardUnitId).GreaterThan(0).WithMessage(AppMessages.InvalidWard);
        RuleFor(x => x.Latitude).InclusiveBetween(-90m, 90m).When(x => x.Latitude is not null)
            .WithMessage(RegMessages.CoordinatesInvalid);
        RuleFor(x => x.Longitude).InclusiveBetween(-180m, 180m).When(x => x.Longitude is not null)
            .WithMessage(RegMessages.CoordinatesInvalid);
    }
}

public sealed class AddBusinessLocationCommandHandler(
    IVendorContext vendorContext,
    IBusinessLocationRepository locations,
    IAdministrativeUnitRepository units) : IRequestHandler<AddBusinessLocationCommand, BusinessLocationDto>
{
    public async Task<BusinessLocationDto> Handle(AddBusinessLocationCommand request, CancellationToken cancellationToken)
    {
        var registration = await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);

        if (!EntryRoutes.IsHousehold(registration.FormOrDefault.EntryRoute))
        {
            throw new DomainRuleException(RegistrationMessages.LocationNotForSeller);
        }
        if (registration.RegistrationStatus != RegistrationStatuses.Approved)
        {
            throw new DomainRuleException(RegistrationMessages.LocationNeedsApprovedHousehold);
        }

        // HKD-05, every finding at once: the ward must exist and the address be written two-level.
        var errors = new Dictionary<string, string[]>();
        if (!await units.IsWardAsync(request.WardUnitId, cancellationToken))
        {
            errors["WardUnitId"] = [RegistrationMessages.WardNotInEffect];
        }
        if (RegistrationFilingRules.NamesOldAdministrativeLevel(request.Address))
        {
            errors["Address"] = [RegistrationMessages.AddressHasOldLevel];
        }
        if (errors.Count > 0)
        {
            throw new ValidationAppException(errors);
        }

        var address = request.Address.Trim();
        var key = HkdProcedure.Fold(address);
        var listed = await locations.ListByRegistrationAsync(request.RegistrationId, cancellationToken);
        if (listed.Any(l => l.Status is LocationStatuses.Pending or LocationStatuses.Active
                            && HkdProcedure.Fold(l.Address) == key))
        {
            throw new ConflictException(RegistrationMessages.LocationAlreadyListed);
        }

        var id = await locations.AddAsync(
            request.RegistrationId,
            new Common.Models.NewBusinessLocation(address, request.WardUnitId, request.Latitude, request.Longitude),
            cancellationToken);
        return (await locations.GetAsync(id, cancellationToken)
                ?? throw new NotFoundException(RegistrationMessages.LocationNotFound)).ToDto();
    }
}

/// <summary>GET /api/ward/locations?status=: the locations in the officer's ward (PENDING by default).</summary>
public sealed record ListWardLocationsQuery(string? Status) : IRequest<IReadOnlyList<BusinessLocationDto>>;

public sealed class ListWardLocationsQueryValidator : AbstractValidator<ListWardLocationsQuery>
{
    public ListWardLocationsQueryValidator() =>
        RuleFor(x => x.Status)
            .Must(s => s == "ALL" || LocationStatuses.All.Contains(s)).When(x => x.Status is not null)
            .WithMessage("Trạng thái địa điểm không hợp lệ.");
}

public sealed class ListWardLocationsQueryHandler(
    IWardActorContext actorContext,
    IBusinessLocationRepository locations) : IRequestHandler<ListWardLocationsQuery, IReadOnlyList<BusinessLocationDto>>
{
    public async Task<IReadOnlyList<BusinessLocationDto>> Handle(ListWardLocationsQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var status = request.Status switch { null => LocationStatuses.Pending, "ALL" => null, var s => s };
        return (await locations.ListForWardAsync(actor.WardId, status, cancellationToken))
            .Select(l => l.ToDto()).ToList();
    }
}

/// <summary>POST /api/ward/locations/{id}/approve|reject: the ward of the location decides.</summary>
public sealed record DecideWardLocationCommand(long LocationId, bool Approve, string Reason) : IRequest<BusinessLocationDto>;

public sealed class DecideWardLocationCommandValidator : AbstractValidator<DecideWardLocationCommand>
{
    public DecideWardLocationCommandValidator()
    {
        RuleFor(x => x.LocationId).GreaterThan(0);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public sealed class DecideWardLocationCommandHandler(
    IWardActorContext actorContext,
    IBusinessLocationRepository locations) : IRequestHandler<DecideWardLocationCommand, BusinessLocationDto>
{
    public async Task<BusinessLocationDto> Handle(DecideWardLocationCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var location = await locations.GetAsync(request.LocationId, cancellationToken);
        if (location is null || location.WardUnitId != actor.WardId)
        {
            throw new NotFoundException(RegistrationMessages.LocationNotFound);
        }

        if (!await locations.DecideAsync(request.LocationId, request.Approve, request.Reason.Trim(), actor.UserId, cancellationToken))
        {
            throw new ConflictException(RegistrationMessages.LocationNotPending);
        }

        return (await locations.GetAsync(request.LocationId, cancellationToken))!.ToDto();
    }
}
