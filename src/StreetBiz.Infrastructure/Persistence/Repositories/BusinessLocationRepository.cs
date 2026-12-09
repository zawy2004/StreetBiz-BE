using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

public sealed class BusinessLocationRepository(
    StreetBizDbContext dbContext,
    IDateTimeProvider clock) : IBusinessLocationRepository
{
    public async Task<IReadOnlyList<BusinessLocationRow>> ListByRegistrationAsync(long registrationId, CancellationToken cancellationToken) =>
        // Ordered on the columns, before the projection: EF cannot sort on a record's members.
        await Rows(dbContext.BusinessLocations.Where(l => l.registration_id == registrationId)
                .OrderByDescending(l => l.is_head_office).ThenBy(l => l.location_id))
            .ToListAsync(cancellationToken);

    public Task<BusinessLocationRow?> GetAsync(long locationId, CancellationToken cancellationToken) =>
        Rows(dbContext.BusinessLocations.Where(l => l.location_id == locationId)).FirstOrDefaultAsync(cancellationToken);

    public Task<BusinessLocationRow?> FindHeadOfficeAsync(long registrationId, CancellationToken cancellationToken) =>
        Rows(dbContext.BusinessLocations.Where(l => l.registration_id == registrationId && l.is_head_office))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<long> AddAsync(long registrationId, NewBusinessLocation data, CancellationToken cancellationToken)
    {
        var entity = new BusinessLocation
        {
            registration_id = registrationId,
            address = data.Address,
            ward_unit_id = data.WardUnitId,
            latitude = data.Latitude,
            longitude = data.Longitude,
            location_status = LocationStatuses.Pending,
            is_head_office = false,
            created_at = clock.UtcNow,
        };
        dbContext.BusinessLocations.Add(entity);

        // The ward of the location reviews it, which may not be the ward of the household.
        var name = await dbContext.BusinessRegistrations.AsNoTracking()
            .Where(r => r.registration_id == registrationId)
            .Select(r => r.display_name)
            .SingleAsync(cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        await WorkNotices.AddForWardAsync(
            dbContext, data.WardUnitId,
            new(WorkNotificationTypes.WardReview, "Có địa điểm kinh doanh mới cần duyệt",
                $"\"{name}\" đề nghị kinh doanh tại {data.Address}.", "BusinessLocation", entity.location_id),
            clock.UtcNow, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return entity.location_id;
    }

    public async Task<IReadOnlyList<BusinessLocationRow>> ListForWardAsync(int wardUnitId, string? status, CancellationToken cancellationToken)
    {
        var query = dbContext.BusinessLocations.Where(l => l.ward_unit_id == wardUnitId);
        if (status is not null)
        {
            query = query.Where(l => l.location_status == status);
        }

        return await Rows(query.OrderByDescending(l => l.created_at)).ToListAsync(cancellationToken);
    }

    public async Task<bool> DecideAsync(
        long locationId, bool approve, string reason, long officerUserId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var status = approve ? LocationStatuses.Active : LocationStatuses.Rejected;
        var rows = await dbContext.BusinessLocations
            .Where(l => l.location_id == locationId && l.location_status == LocationStatuses.Pending)
            .ExecuteUpdateAsync(set => set
                .SetProperty(l => l.location_status, status)
                .SetProperty(l => l.reviewed_by, officerUserId)
                .SetProperty(l => l.reviewed_at, now)
                .SetProperty(l => l.review_decision_reason, reason), cancellationToken);
        if (rows != 1)
        {
            return false;
        }

        var location = await dbContext.BusinessLocations.AsNoTracking()
            .Where(l => l.location_id == locationId)
            .Select(l => new { l.address, l.registration.display_name, l.registration.vendor.user_id })
            .SingleAsync(cancellationToken);
        dbContext.AuditLogs.Add(new AuditLog
        {
            actor_user_id = officerUserId,
            action = $"BUSINESS_LOCATION_{status}",
            entity_type = "BusinessLocation",
            entity_id = locationId,
            details = $"Địa điểm {location.address}: {status}. Lý do: {reason}",
            created_at = now,
        });
        dbContext.Notifications.Add(new Notification
        {
            user_id = location.user_id,
            notification_type = "BUSINESS_LOCATION_DECIDED",
            title = approve ? "Địa điểm kinh doanh đã được duyệt" : "Địa điểm kinh doanh bị từ chối",
            body = approve
                ? $"UBND phường đã duyệt địa điểm {location.address} của '{location.display_name}'."
                : $"UBND phường từ chối địa điểm {location.address} của '{location.display_name}': {reason}",
            related_entity_type = "BusinessLocation",
            related_entity_id = locationId,
            is_read = false,
            sent_at = now,
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static IQueryable<BusinessLocationRow> Rows(IQueryable<BusinessLocation> query) =>
        query.AsNoTracking().Select(l => new BusinessLocationRow(
            l.location_id, l.registration_id, l.registration.display_name, l.registration.vendor_id,
            l.address, l.ward_unit_id, l.latitude, l.longitude, l.location_status, l.is_head_office,
            l.review_decision_reason, l.reviewed_at, l.created_at));
}
