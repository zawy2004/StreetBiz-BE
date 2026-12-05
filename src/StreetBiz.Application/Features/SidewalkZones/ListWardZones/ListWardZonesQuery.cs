using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.DTOs.Sidewalk;

namespace StreetBiz.Application.Features.SidewalkZones.ListWardZones;

/// <summary>Every pricing zone (street) of a ward, by name: a vendor's list of the ward's streets,
/// including a street with no slot yet.</summary>
public sealed record ListWardZonesQuery(int WardUnitId) : IRequest<IReadOnlyList<ZoneOptionDto>>;

public sealed class ListWardZonesQueryValidator : AbstractValidator<ListWardZonesQuery>
{
    public ListWardZonesQueryValidator()
    {
        RuleFor(x => x.WardUnitId).GreaterThan(0);
    }
}

public sealed class ListWardZonesQueryHandler(ISidewalkZoneRepository zones)
    : IRequestHandler<ListWardZonesQuery, IReadOnlyList<ZoneOptionDto>>
{
    public async Task<IReadOnlyList<ZoneOptionDto>> Handle(ListWardZonesQuery request, CancellationToken cancellationToken) =>
        (await zones.ListByWardAsync(request.WardUnitId, cancellationToken))
            .Select(z => new ZoneOptionDto(z.ZoneId, z.ZoneName))
            .ToList();
}
