using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Finance;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// WARD-14/WARD-15. Every aggregate here is its own small, separately-executed query rather than
/// one combined projection: an earlier attempt at combining several LEFT JOIN chains into one
/// Select (see the FEE-03 invoice list) hit a query EF Core could not translate. A dozen simple
/// round trips are well inside PER-01/PER-03's pilot budget (50 concurrent users, sub-second reads) and
/// SCA-05 does not ask this to scale past one ward's data.
///
/// A violation is scoped to a ward through its slot (violation.slot.zone.ward_unit_id): every
/// seeded violation carries a slot_id, and "where on the sidewalk" is the natural ward locator for
/// a sidewalk-compliance record, unlike vendor_id alone (nullable, and a vendor's registration can
/// span more than one ward via BR-06's multiple storefronts).
/// </summary>
public sealed class WardReportRepository(StreetBizDbContext db, TimeProvider? clock = null) : IWardReportRepository
{
    public async Task<CollectionReportRow> GetCollectionReportAsync(
        int wardUnitId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        // The period is Vietnamese calendar days: [00:00 on `from`, 00:00 the day after `to`) in
        // Đà Nẵng time, expressed in UTC to match paid_at/issued_at. UTC midnights would push a
        // payment made at 03:00 on the 1st into the previous month.
        var fromUtc = BusinessCalendar.StartOfDayUtc(from);
        var toExclusiveUtc = BusinessCalendar.StartOfDayUtc(to.AddDays(1));

        var feeCollected = await db.FeeScheduleItems.AsNoTracking()
            .Where(item => item.item_status == FeeItemStatuses.Paid
                && item.paid_at >= fromUtc && item.paid_at < toExclusiveUtc
                && item.fee_schedule.contract.slot.zone.ward_unit_id == wardUnitId)
            .SumAsync(item => (decimal?)item.amount, cancellationToken) ?? 0m;

        var feePending = await OwedFeeItems(wardUnitId, FeeItemStatuses.Pending)
            .SumAsync(item => (decimal?)item.amount, cancellationToken) ?? 0m;

        var feeOverdue = await OwedFeeItems(wardUnitId, FeeItemStatuses.Overdue)
            .SumAsync(item => (decimal?)item.amount, cancellationToken) ?? 0m;

        var penaltyCollected = await db.Penalties.AsNoTracking()
            .Where(penalty => penalty.penalty_status == PenaltyStatuses.Paid
                && penalty.paid_at >= fromUtc && penalty.paid_at < toExclusiveUtc
                && penalty.violation.slot != null && penalty.violation.slot.zone.ward_unit_id == wardUnitId)
            .SumAsync(penalty => (decimal?)penalty.amount, cancellationToken) ?? 0m;

        var penaltyPending = await SlotScopedPenalties(wardUnitId, PenaltyStatuses.Unpaid)
            .SumAsync(penalty => (decimal?)penalty.amount, cancellationToken) ?? 0m;

        var invoiceCount = await db.Invoices.AsNoTracking()
            .Where(invoice => invoice.issued_at >= fromUtc && invoice.issued_at < toExclusiveUtc)
            .Where(invoice =>
                (invoice.fee_item != null && invoice.fee_item.fee_schedule.contract.slot.zone.ward_unit_id == wardUnitId)
                || (invoice.penalty != null && invoice.penalty.violation.slot != null
                    && invoice.penalty.violation.slot.zone.ward_unit_id == wardUnitId))
            .CountAsync(cancellationToken);

        var recentViolations = await db.Violations.AsNoTracking()
            .Where(violation => violation.slot != null && violation.slot.zone.ward_unit_id == wardUnitId)
            .OrderByDescending(violation => violation.recorded_at)
            .Take(10)
            .Select(violation => new RecentViolationRow(
                violation.violation_id,
                violation.violation_type,
                violation.violation_typeNavigation.description,
                violation.vendor != null ? violation.vendor.user.full_name : null,
                violation.slot != null ? violation.slot.slot_code : null,
                violation.Penalty != null ? violation.Penalty.amount : (decimal?)null,
                violation.Penalty != null ? violation.Penalty.penalty_status : null,
                violation.recorded_at))
            .ToListAsync(cancellationToken);

        return new CollectionReportRow(
            feeCollected, feePending, feeOverdue, penaltyCollected, penaltyPending, invoiceCount, recentViolations);
    }

    public async Task<WardDashboardRow> GetDashboardAsync(int wardUnitId, DateOnly today, CancellationToken cancellationToken)
    {
        var slotTotal = await db.SidewalkSlots.AsNoTracking()
            .CountAsync(slot => slot.zone.ward_unit_id == wardUnitId, cancellationToken);
        var slotRented = await db.SidewalkSlots.AsNoTracking()
            .CountAsync(slot => slot.zone.ward_unit_id == wardUnitId && slot.slot_status == SlotStatuses.Active, cancellationToken);

        var pendingRegistrations = await db.BusinessRegistrations.AsNoTracking()
            .CountAsync(registration => registration.ward_unit_id == wardUnitId
                && (registration.registration_status == RegistrationStatuses.Submitted
                    || registration.registration_status == RegistrationStatuses.UnderReview
                    || registration.registration_status == RegistrationStatuses.MoreInformationRequired),
                cancellationToken);

        // Every application still waiting for the ward, the same three statuses Hộp duyệt lists
        // (and the same set as pendingRegistrations above). Counting PENDING alone left the
        // dashboard below the inbox as soon as an officer opened or sent back an application.
        var openApplicationStatuses = ApplicationStatuses.Open;
        var pendingApplications = await db.RentalApplications.AsNoTracking()
            .CountAsync(application => application.slot.zone.ward_unit_id == wardUnitId
                && openApplicationStatuses.Contains(application.application_status),
                cancellationToken);

        // In force today: the hourly sweep may not have closed a contract that ended yesterday.
        var activeContracts = await db.RentalContracts.AsNoTracking()
            .CountAsync(contract => contract.slot.zone.ward_unit_id == wardUnitId
                && contract.contract_status == ContractStatuses.Active
                && contract.start_date <= today && contract.end_date >= today,
                cancellationToken);

        var feeRevenue = await WardFeeItems(wardUnitId)
            .Where(item => item.item_status == FeeItemStatuses.Paid)
            .SumAsync(item => (decimal?)item.amount, cancellationToken) ?? 0m;
        var penaltyRevenue = await SlotScopedPenalties(wardUnitId, PenaltyStatuses.Paid)
            .SumAsync(penalty => (decimal?)penalty.amount, cancellationToken) ?? 0m;

        var feeOutstanding = (await OwedFeeItems(wardUnitId, FeeItemStatuses.Pending)
                .SumAsync(item => (decimal?)item.amount, cancellationToken) ?? 0m)
            + (await OwedFeeItems(wardUnitId, FeeItemStatuses.Overdue)
                .SumAsync(item => (decimal?)item.amount, cancellationToken) ?? 0m);
        var penaltyOutstanding = await SlotScopedPenalties(wardUnitId, PenaltyStatuses.Unpaid)
            .SumAsync(penalty => (decimal?)penalty.amount, cancellationToken) ?? 0m;

        // "Open" = still needs ward attention: no penalty issued yet, or one issued but unpaid.
        var openViolations = await db.Violations.AsNoTracking()
            .CountAsync(violation => violation.slot != null && violation.slot.zone.ward_unit_id == wardUnitId
                && (violation.Penalty == null || violation.Penalty.penalty_status == PenaltyStatuses.Unpaid),
                cancellationToken);

        // WARD-19: citizen reports still waiting, how many are past their internal due time, and how
        // long closing one took over the last 30 days (filing to the officer's decision).
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var wardReports = VendorReportRecords.InWard(db, wardUnitId);
        var openReports = await wardReports
            .CountAsync(report => report.report_status == VendorReportStatuses.Pending, cancellationToken);
        var overdueReports = await wardReports
            .CountAsync(report => report.report_status == VendorReportStatuses.Pending
                && report.due_at != null && report.due_at < now, cancellationToken);
        var closed = await wardReports
            .Where(report => report.report_status != VendorReportStatuses.Pending
                && report.reviewed_at != null && report.reviewed_at >= now.AddDays(-30))
            .Select(report => new { report.created_at, ReviewedAt = report.reviewed_at!.Value })
            .ToListAsync(cancellationToken);
        double? averageHours = closed.Count == 0
            ? null
            : Math.Round(closed.Average(report => (report.ReviewedAt - report.created_at).TotalHours), 1);

        return new WardDashboardRow(
            slotTotal,
            slotRented,
            pendingRegistrations,
            pendingApplications,
            activeContracts,
            feeRevenue + penaltyRevenue,
            feeOutstanding + penaltyOutstanding,
            openViolations,
            openReports,
            overdueReports,
            averageHours);
    }

    public async Task<ReportPeriodFacts> GetPeriodFactsAsync(
        int wardUnitId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var fromUtc = BusinessCalendar.StartOfDayUtc(from);
        var toExclusiveUtc = BusinessCalendar.StartOfDayUtc(to.AddDays(1));

        // The period's violations, scoped to the ward through the slot like the rest of this class.
        var violations = await db.Violations.AsNoTracking()
            .Where(violation => violation.slot != null && violation.slot.zone.ward_unit_id == wardUnitId
                && violation.recorded_at >= fromUtc && violation.recorded_at < toExclusiveUtc)
            .Select(violation => new
            {
                violation.violation_type,
                Label = violation.violation_typeNavigation.description,
                PenaltyStatus = violation.Penalty != null ? violation.Penalty.penalty_status : null,
                PenaltyAmount = violation.Penalty != null ? violation.Penalty.amount : (decimal?)null,
            })
            .ToListAsync(cancellationToken);

        // A waived or cancelled penalty is not a decision that stands, so it is not "issued".
        var issued = violations
            .Where(v => v.PenaltyStatus == PenaltyStatuses.Unpaid || v.PenaltyStatus == PenaltyStatuses.Paid)
            .ToList();
        var topTypes = violations
            .GroupBy(v => v.violation_type)
            .Select(g => new ViolationTypeCountRow(g.Key, g.First().Label, g.Count()))
            .OrderByDescending(row => row.Count).ThenBy(row => row.Label)
            .Take(3)
            .ToList();

        // On time = paid on or before the due day, judged on the Vietnamese calendar date.
        var paid = await WardFeeItems(wardUnitId)
            .Where(item => item.item_status == FeeItemStatuses.Paid
                && item.paid_at >= fromUtc && item.paid_at < toExclusiveUtc)
            .Select(item => new { item.due_date, item.paid_at })
            .ToListAsync(cancellationToken);
        var paidOnTime = paid.Count(item =>
            BusinessCalendar.Today(DateTime.SpecifyKind(item.paid_at!.Value, DateTimeKind.Utc)) <= item.due_date);

        var overdue = await OwedFeeItems(wardUnitId, FeeItemStatuses.Overdue)
            .Select(item => new
            {
                item.fee_schedule.contract.vendor_id,
                VendorName = item.fee_schedule.contract.vendor.user.full_name,
                item.amount,
            })
            .ToListAsync(cancellationToken);
        var debtor = overdue
            .GroupBy(item => item.vendor_id)
            .Select(g => new OverdueDebtorRow(g.First().VendorName ?? "Hộ kinh doanh", g.Sum(item => item.amount)))
            .OrderByDescending(row => row.Amount)
            .FirstOrDefault();

        return new ReportPeriodFacts(
            violations.Count,
            issued.Count,
            issued.Sum(v => v.PenaltyAmount ?? 0m),
            topTypes,
            paid.Count,
            paidOnTime,
            overdue.Count,
            overdue.Select(item => item.vendor_id).Distinct().Count(),
            debtor);
    }

    /// <summary>The export's "bảng kê thu" is the receipt list, oldest first.</summary>
    public async Task<IReadOnlyList<WardInvoiceRow>> ListWardInvoicesAsync(
        int wardUnitId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        [.. (await ListWardReceiptsAsync(wardUnitId, from, to, cancellationToken))
            .OrderBy(row => row.IssuedAt)
            .ThenBy(row => row.InvoiceNumber, StringComparer.Ordinal)
            .Select(row => new WardInvoiceRow(
                row.InvoiceNumber, row.IssuedAt, row.Kind, row.PayerName, row.SlotCode, row.Description,
                row.Amount, row.PaymentProvider))];

    /// <summary>
    /// Payments that put money in the ward's hands: applied (SUCCESS), or applied and since owed
    /// back or returned (a fine whose decision was annulled). A FAILED or PENDING attempt never
    /// stands behind a receipt.
    /// </summary>
    private static readonly string[] ReceiptPaymentStatuses =
        [PaymentStatuses.Success, PaymentStatuses.RefundRequired, PaymentStatuses.Refunded];

    /// <summary>
    /// Fee and penalty receipts are read by two separate queries, and the payments behind them by
    /// a third, then merged in memory, for the same reason as everything else here; penalties are
    /// placed in a ward through the violation's slot, as the report's own penalty totals are. An
    /// instalment or fine can carry more than one payment (a second one paid for money owed back):
    /// the applied one stands behind the receipt, else the first owed back.
    /// </summary>
    public async Task<IReadOnlyList<WardReceiptRow>> ListWardReceiptsAsync(
        int wardUnitId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var fromUtc = BusinessCalendar.StartOfDayUtc(from);
        var toExclusiveUtc = BusinessCalendar.StartOfDayUtc(to.AddDays(1));

        var fees = await db.Invoices.AsNoTracking()
            .Where(invoice => invoice.fee_item != null
                && invoice.issued_at >= fromUtc && invoice.issued_at < toExclusiveUtc
                && invoice.fee_item.fee_schedule.contract.slot.zone.ward_unit_id == wardUnitId)
            .Select(invoice => new
            {
                invoice.invoice_id,
                invoice.invoice_number,
                invoice.issued_at,
                invoice.amount,
                FeeItemId = invoice.fee_item_id!.Value,
                Payer = invoice.vendor.user.full_name,
                Phone = invoice.vendor.user.phone_number,
                SlotCode = invoice.fee_item!.fee_schedule.contract.slot.slot_code,
                invoice.fee_item.due_date,
                invoice.fee_item.deposit_amount,
                Ordinal = invoice.fee_item.fee_schedule.FeeScheduleItems
                    .Count(sibling => sibling.due_date < invoice.fee_item.due_date) + 1,
                OfCount = invoice.fee_item.fee_schedule.FeeScheduleItems.Count(),
            })
            .ToListAsync(cancellationToken);

        var penalties = await db.Invoices.AsNoTracking()
            .Where(invoice => invoice.penalty != null
                && invoice.issued_at >= fromUtc && invoice.issued_at < toExclusiveUtc
                && invoice.penalty.violation.slot != null
                && invoice.penalty.violation.slot.zone.ward_unit_id == wardUnitId)
            .Select(invoice => new
            {
                invoice.invoice_id,
                invoice.invoice_number,
                invoice.issued_at,
                invoice.amount,
                PenaltyId = invoice.penalty_id!.Value,
                Payer = invoice.vendor.user.full_name,
                Phone = invoice.vendor.user.phone_number,
                SlotCode = invoice.penalty!.violation.slot!.slot_code,
                ViolationLabel = invoice.penalty.violation.violation_typeNavigation.description,
                invoice.penalty.decision_number,
            })
            .ToListAsync(cancellationToken);

        var feeItemIds = fees.Select(row => row.FeeItemId).Distinct().ToList();
        var penaltyIds = penalties.Select(row => row.PenaltyId).Distinct().ToList();
        var payments = feeItemIds.Count + penaltyIds.Count == 0
            ? []
            : await db.PaymentTransactions.AsNoTracking()
                .Where(payment => ReceiptPaymentStatuses.Contains(payment.transaction_status)
                    && ((payment.fee_item_id != null && feeItemIds.Contains(payment.fee_item_id.Value))
                        || (payment.penalty_id != null && penaltyIds.Contains(payment.penalty_id.Value))))
                .Select(payment => new
                {
                    payment.transaction_id,
                    payment.fee_item_id,
                    payment.penalty_id,
                    payment.provider,
                    payment.provider_reference,
                    payment.transaction_status,
                })
                .ToListAsync(cancellationToken);

        (string? Provider, string? Reference, string? Status) PaymentBehind(long? feeItemId, long? penaltyId)
        {
            var payment = payments
                .Where(row => (feeItemId is not null && row.fee_item_id == feeItemId)
                    || (penaltyId is not null && row.penalty_id == penaltyId))
                .OrderBy(row => row.transaction_status == PaymentStatuses.Success ? 0 : 1)
                .ThenBy(row => row.transaction_id)
                .FirstOrDefault();
            return (payment?.provider, payment?.provider_reference, payment?.transaction_status);
        }

        return fees
            .Select(row =>
            {
                var payment = PaymentBehind(row.FeeItemId, null);
                return new WardReceiptRow(
                    row.invoice_id,
                    row.invoice_number,
                    DateTime.SpecifyKind(row.issued_at, DateTimeKind.Utc),
                    "FEE",
                    row.Payer,
                    row.Phone,
                    row.SlotCode,
                    $"Phí thuê ô {row.SlotCode} — {FinanceMapper.PeriodLabel(row.Ordinal, row.OfCount, row.due_date)}",
                    row.amount,
                    payment.Provider,
                    payment.Reference,
                    payment.Status,
                    row.deposit_amount);
            })
            .Concat(penalties.Select(row =>
            {
                var payment = PaymentBehind(null, row.PenaltyId);
                return new WardReceiptRow(
                    row.invoice_id,
                    row.invoice_number,
                    DateTime.SpecifyKind(row.issued_at, DateTimeKind.Utc),
                    "PENALTY",
                    row.Payer,
                    row.Phone,
                    row.SlotCode,
                    row.decision_number is null
                        ? $"Tiền phạt: {row.ViolationLabel}"
                        : $"Tiền phạt: {row.ViolationLabel} (QĐ {row.decision_number})",
                    row.amount,
                    payment.Provider,
                    payment.Reference,
                    payment.Status);
            }))
            .OrderByDescending(row => row.IssuedAt)
            .ThenByDescending(row => row.InvoiceNumber, StringComparer.Ordinal)
            .ToList();
    }

    public Task<long?> GetReceiptVendorAsync(int wardUnitId, long invoiceId, CancellationToken cancellationToken) =>
        db.Invoices.AsNoTracking()
            .Where(invoice => invoice.invoice_id == invoiceId
                && ((invoice.fee_item != null
                        && invoice.fee_item.fee_schedule.contract.slot.zone.ward_unit_id == wardUnitId)
                    || (invoice.penalty != null && invoice.penalty.violation.slot != null
                        && invoice.penalty.violation.slot.zone.ward_unit_id == wardUnitId)))
            .Select(invoice => (long?)invoice.vendor_id)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<string?> GetWardNameAsync(int wardUnitId, CancellationToken cancellationToken) =>
        db.AdministrativeUnits.AsNoTracking()
            .Where(unit => unit.unit_id == wardUnitId)
            .Select(unit => unit.unit_name)
            .FirstOrDefaultAsync(cancellationToken);

    private IQueryable<ScaffoldedModels.FeeScheduleItem> WardFeeItems(int wardUnitId) =>
        db.FeeScheduleItems.AsNoTracking()
            .Where(item => item.fee_schedule.contract.slot.zone.ward_unit_id == wardUnitId);

    /// <summary>
    /// Instalments still owed. A superseded revision keeps its items as PENDING/OVERDUE (the
    /// CHECK constraint has no "superseded" status), so counting them would bill the vendor twice
    /// for the same period. Paid items are never filtered this way: money received stays revenue.
    /// </summary>
    private IQueryable<ScaffoldedModels.FeeScheduleItem> OwedFeeItems(int wardUnitId, string status) =>
        WardFeeItems(wardUnitId)
            .Where(item => item.item_status == status && item.fee_schedule.superseded_at == null);

    private IQueryable<ScaffoldedModels.Penalty> SlotScopedPenalties(int wardUnitId, string status) =>
        db.Penalties.AsNoTracking()
            .Where(penalty => penalty.penalty_status == status
                && penalty.violation.slot != null && penalty.violation.slot.zone.ward_unit_id == wardUnitId);
}
