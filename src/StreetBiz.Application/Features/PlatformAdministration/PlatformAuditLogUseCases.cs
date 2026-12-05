using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.PlatformAdministration;

namespace StreetBiz.Application.Features.PlatformAdministration;

/// <summary>"Who did what, and when": the audit trail filtered by person, role, action, record and day range (Vietnam days).</summary>
public sealed record ListAuditLogsQuery(
    long? ActorUserId,
    string? ActorRole,
    string? Actor,
    string? Action,
    string? EntityType,
    long? EntityId,
    DateOnly? From,
    DateOnly? To,
    bool IncludeSignIns = false,
    int Page = 1,
    int PageSize = 50) : IRequest<PlatformPageDto<AuditLogDto>>;

public sealed class ListAuditLogsQueryValidator : AbstractValidator<ListAuditLogsQuery>
{
    private static readonly string[] Roles =
        [RoleCodes.Customer, RoleCodes.Vendor, RoleCodes.WardAuthority, RoleCodes.PlatformAdmin];

    public ListAuditLogsQueryValidator()
    {
        RuleFor(x => x.ActorUserId).GreaterThan(0).When(x => x.ActorUserId.HasValue);
        RuleFor(x => x.EntityId).GreaterThan(0).When(x => x.EntityId.HasValue);
        RuleFor(x => x.ActorRole)
            .Must(role => string.IsNullOrWhiteSpace(role) || Roles.Contains(role.Trim().ToUpperInvariant()))
            .WithMessage("Unsupported role.");
        RuleFor(x => x.Actor).MaximumLength(100);
        RuleFor(x => x.Action).MaximumLength(100);
        RuleFor(x => x.EntityType).MaximumLength(50);
        RuleFor(x => x)
            .Must(x => x.From is null || x.To is null || x.From <= x.To)
            .WithName("To")
            .WithMessage("Ngày kết thúc phải sau ngày bắt đầu.");
        RuleFor(x => x.Page).InclusiveBetween(1, 10_000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ListAuditLogsQueryHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository)
    : IRequestHandler<ListAuditLogsQuery, PlatformPageDto<AuditLogDto>>
{
    public async Task<PlatformPageDto<AuditLogDto>> Handle(
        ListAuditLogsQuery request,
        CancellationToken cancellationToken)
    {
        await actorContext.RequireAsync(cancellationToken);
        var filter = new AuditLogFilter(
            request.ActorUserId,
            Clean(request.ActorRole)?.ToUpperInvariant(),
            Clean(request.Actor),
            Clean(request.Action)?.ToUpperInvariant(),
            Clean(request.EntityType),
            request.EntityId,
            request.From is { } from ? BusinessCalendar.StartOfDayUtc(from) : null,
            request.To is { } to ? BusinessCalendar.EndOfDayUtc(to) : null,
            request.IncludeSignIns);
        var page = await repository.ListAuditLogsAsync(filter, request.Page, request.PageSize, cancellationToken);
        return page.ToDto(row => new AuditLogDto(
            row.AuditId,
            row.CreatedAt,
            row.ActorUserId,
            row.ActorName,
            PhoneMask.Mask(row.ActorPhone),
            row.ActorRole,
            row.ActorWardName,
            row.Action,
            row.EntityType,
            row.EntityId,
            row.Details));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record GetAuditLogFacetsQuery(bool IncludeSignIns = false) : IRequest<AuditLogFacetsDto>;

public sealed class GetAuditLogFacetsQueryHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository)
    : IRequestHandler<GetAuditLogFacetsQuery, AuditLogFacetsDto>
{
    public async Task<AuditLogFacetsDto> Handle(GetAuditLogFacetsQuery request, CancellationToken cancellationToken)
    {
        await actorContext.RequireAsync(cancellationToken);
        var facets = await repository.GetAuditLogFacetsAsync(request.IncludeSignIns, cancellationToken);
        return new AuditLogFacetsDto(
            facets.Actions.Select(f => new AuditFacetDto(f.Value, f.Count)).ToArray(),
            facets.EntityTypes.Select(f => new AuditFacetDto(f.Value, f.Count)).ToArray());
    }
}
