using System.Data;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.CommunityVendors;
using StreetBiz.Application.Features.VendorReports;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// WARD-19: an officer closes a citizen report. Serializable with an expected status, the WardRules
/// pattern, so two officers closing the same report at once cannot both succeed: the second one
/// finds the status moved and gets 409.
/// </summary>
public sealed class VendorReportDecisions(StreetBizDbContext db, TimeProvider clock) : IVendorReportDecisions
{
    public async Task ResolveAsync(
        WardActor actor,
        long reportId,
        ResolveVendorReportRequest request,
        CancellationToken cancellationToken)
    {
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            // Another ward's report answers exactly like a missing one (BR-44/45 scoping).
            if (!await VendorReportRecords.InWard(db, actor.WardId).AnyAsync(report => report.report_id == reportId, cancellationToken))
            {
                throw new NotFoundException(CommunityMessages.ReportNotFound);
            }

            var report = await db.VendorReports.SingleAsync(row => row.report_id == reportId, cancellationToken);
            if (report.report_status != request.ExpectedStatus || report.report_status != VendorReportStatuses.Pending)
            {
                WardRules.Conflict(CommunityMessages.ReportAlreadyClosed);
            }

            if (request.RefundAmount is { } refund)
            {
                if (report.charged_amount is not { } charged)
                {
                    throw new WardException(400, "refund_without_charge",
                        "Chỉ ghi số tiền hoàn cho khiếu nại bán cao hơn giá niêm yết, nơi có số tiền khách bị tính.");
                }

                if (refund > charged)
                {
                    throw new WardException(400, "refund_exceeds_charge",
                        $"Số tiền hoàn không được vượt số tiền khách bị tính ({VendorReportNotices.Money(charged)}).");
                }
            }

            var now = clock.GetUtcNow().UtcDateTime;
            DateOnly? followUpDueOn = request.Outcome == VendorReportResolutions.NotConfirmed
                ? BusinessCalendar.DateOf(now).AddDays(request.FollowUpDays ?? VendorReportRules.FollowUpDays)
                : null;
            await VendorReportRecords.CloseAsync(
                db, report, request.Outcome, request.Note, request.RefundAmount, actor,
                now, violationId: null, cancellationToken, followUpDueOn);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<IReadOnlyList<FollowUpInspectionDto>> ListFollowUpsAsync(WardActor actor, CancellationToken cancellationToken)
    {
        var today = BusinessCalendar.Today(clock);
        var rows = await VendorReportRecords.InWard(db, actor.WardId)
            .Where(report => report.resolution == VendorReportResolutions.NotConfirmed
                && report.follow_up_due_on != null && report.follow_up_due_on >= today)
            .OrderBy(report => report.follow_up_due_on)
            .Select(report => new
            {
                report.report_id,
                report.report_type,
                SlotId = report.slot_id ?? (report.scanned_permit != null ? (long?)report.scanned_permit.contract.slot_id : null),
                report.vendor_id,
                ClosedAt = report.reviewed_at ?? report.created_at,
                DueOn = report.follow_up_due_on!.Value,
            })
            .ToListAsync(cancellationToken);

        var slotIds = rows.Where(row => row.SlotId != null).Select(row => row.SlotId!.Value).Distinct().ToList();
        var slots = await db.SidewalkSlots.AsNoTracking()
            .Where(slot => slotIds.Contains(slot.slot_id))
            .Select(slot => new { slot.slot_id, slot.slot_code })
            .ToDictionaryAsync(slot => slot.slot_id, slot => slot.slot_code, cancellationToken);
        // An officer's QR scan of any permit on the slot is the inspection the list asks for.
        var scans = await db.PermitScanLogs.AsNoTracking()
            .Where(scan => scan.scan_context == "WARD_INSPECTION" && scan.permit != null
                && slotIds.Contains(scan.permit.contract.slot_id))
            .Select(scan => new { scan.permit!.contract.slot_id, scan.scanned_at })
            .ToListAsync(cancellationToken);
        var vendorIds = rows.Where(row => row.vendor_id != null).Select(row => row.vendor_id!.Value).Distinct().ToList();
        var names = (await db.BusinessRegistrations.AsNoTracking()
                .Where(registration => vendorIds.Contains(registration.vendor_id))
                .Select(registration => new
                {
                    registration.vendor_id,
                    registration.display_name,
                    Approved = registration.registration_status == RegistrationStatuses.Approved,
                    registration.registration_id,
                })
                .ToListAsync(cancellationToken))
            .GroupBy(registration => registration.vendor_id)
            .ToDictionary(group => group.Key, group => group
                .OrderByDescending(registration => registration.Approved)
                .ThenByDescending(registration => registration.registration_id)
                .First().display_name);

        return rows.Select(row => new FollowUpInspectionDto(
                row.report_id,
                row.report_type,
                row.SlotId,
                row.SlotId is { } slotId && slots.TryGetValue(slotId, out var code) ? code : null,
                row.vendor_id,
                row.vendor_id is { } vendorId && names.TryGetValue(vendorId, out var name) ? name : null,
                DateTime.SpecifyKind(row.ClosedAt, DateTimeKind.Utc),
                row.DueOn,
                row.DueOn.DayNumber - today.DayNumber,
                scans.Where(scan => scan.slot_id == row.SlotId && scan.scanned_at > row.ClosedAt)
                    .Select(scan => (DateTime?)DateTime.SpecifyKind(scan.scanned_at, DateTimeKind.Utc))
                    .Max()))
            .ToArray();
    }
}
