using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// The audit trail every module already writes (registrations, permits, penalties, fees, accounts,
/// exports, sign-ins), read back for the platform administrator: who did what, to what, and when.
/// </summary>
public sealed partial class PlatformAdministrationRepository
{
    /// <summary>A row can carry a long JSON payload; the list never sends more than this of it.</summary>
    private const int AuditDetailsLimit = 2000;

    public async Task<PlatformPage<AuditLogRow>> ListAuditLogsAsync(
        AuditLogFilter filter,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = AuditQuery(filter.IncludeSignIns);
        if (filter.ActorUserId is not null)
        {
            query = query.Where(log => log.actor_user_id == filter.ActorUserId);
        }

        if (filter.ActorRole is not null)
        {
            query = query.Where(log => log.actor_user.role_code == filter.ActorRole);
        }

        if (filter.ActorSearch is not null)
        {
            var like = $"%{EscapeLike(filter.ActorSearch)}%";
            query = query.Where(log =>
                EF.Functions.Like(log.actor_user.phone_number, like, "\\")
                || (log.actor_user.full_name != null && EF.Functions.Like(log.actor_user.full_name, like, "\\")));
        }

        if (filter.Action is not null)
        {
            query = query.Where(log => log.action == filter.Action);
        }

        if (filter.EntityType is not null)
        {
            query = query.Where(log => log.entity_type == filter.EntityType);
        }

        if (filter.EntityId is not null)
        {
            query = query.Where(log => log.entity_id == filter.EntityId);
        }

        if (filter.FromUtc is not null)
        {
            query = query.Where(log => log.created_at >= filter.FromUtc);
        }

        if (filter.ToUtc is not null)
        {
            query = query.Where(log => log.created_at < filter.ToUtc);
        }

        var total = await query.CountAsync(cancellationToken);
        // audit_id grows with time and is the clustered key: newest first without a sort on created_at.
        var rows = await query
            .OrderByDescending(log => log.audit_id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(log => new AuditLogRow(
                log.audit_id,
                log.created_at,
                log.actor_user_id,
                log.actor_user.full_name,
                log.actor_user.phone_number,
                log.actor_user.role_code,
                log.actor_user.AdministrativeUnit == null ? null : log.actor_user.AdministrativeUnit.unit_name,
                log.action,
                log.entity_type,
                log.entity_id,
                log.details))
            .ToListAsync(cancellationToken);
        var items = rows
            .Select(row => row.Details is { Length: > AuditDetailsLimit }
                ? row with { Details = row.Details[..AuditDetailsLimit] + "…" }
                : row)
            .ToArray();
        return new PlatformPage<AuditLogRow>(items, page, pageSize, total);
    }

    public async Task<AuditLogFacets> GetAuditLogFacetsAsync(
        bool includeSignIns,
        CancellationToken cancellationToken)
    {
        var query = AuditQuery(includeSignIns);
        var actions = await query
            .GroupBy(log => log.action)
            .Select(group => new AuditFacetRow(group.Key, group.Count()))
            .ToListAsync(cancellationToken);
        var entityTypes = await query
            .GroupBy(log => log.entity_type)
            .Select(group => new AuditFacetRow(group.Key, group.Count()))
            .ToListAsync(cancellationToken);
        return new AuditLogFacets(
            actions.OrderBy(facet => facet.Value, StringComparer.Ordinal).ToArray(),
            entityTypes.OrderBy(facet => facet.Value, StringComparer.Ordinal).ToArray());
    }

    private IQueryable<ScaffoldedModels.AuditLog> AuditQuery(bool includeSignIns)
    {
        var query = db.AuditLogs.AsNoTracking();
        if (!includeSignIns)
        {
            // Every sign-in writes a row; left in, they bury the decisions the page exists to show.
            var signIns = SecurityActions.All;
            query = query.Where(log => !signIns.Contains(log.action));
        }

        return query;
    }
}
