using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.DTOs.VendorRegistration;

namespace StreetBiz.Application.Features.VendorRegistration.SearchBusinessLines;

/// <summary>
/// The business-line picker of the registration form: level-4 codes of the Hệ thống ngành kinh tế
/// Việt Nam whose code starts with, or whose name or everyday keywords contain, the query (accents
/// and case ignored). An empty query lists the catalogue, so the picker can open on a tap.
/// </summary>
public sealed record SearchBusinessLinesQuery(string? Query) : IRequest<IReadOnlyList<BusinessLineDto>>;

public sealed class SearchBusinessLinesQueryHandler(IRegistrationRulesData data)
    : IRequestHandler<SearchBusinessLinesQuery, IReadOnlyList<BusinessLineDto>>
{
    /// <summary>Above the catalogue's size (a few dozen codes), so an empty query lists all of it.</summary>
    public const int MaxResults = 200;
    public const int MaxQueryLength = 100;

    public async Task<IReadOnlyList<BusinessLineDto>> Handle(SearchBusinessLinesQuery request, CancellationToken cancellationToken)
    {
        var query = request.Query?.Trim();
        if (query is { Length: > MaxQueryLength })
        {
            query = query[..MaxQueryLength];
        }

        var entries = await data.SearchBusinessLinesAsync(query, MaxResults, cancellationToken);
        return entries.Select(e => new BusinessLineDto(e.Code, e.Name, e.IsConditional, e.IsFoodRelated, e.Keywords)).ToList();
    }
}
