using System.Data;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Sidewalk;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

public sealed class RentalContractRepository(StreetBizDbContext dbContext) : IRentalContractRepository
{
    public Task<bool> HasActiveAdjacentContractAsync(long registrationId, CancellationToken cancellationToken) =>
        dbContext.RentalContracts.AsNoTracking()
            .AnyAsync(c => c.contract_status == ContractStatuses.Active
                        && c.application.registration_id == registrationId
                        && c.application.application_method == ApplicationMethods.AutoAdjacent,
                cancellationToken);

    public async Task<IReadOnlyList<RentalContractRow>> ListByVendorAsync(
        long vendorId, string? status, CancellationToken cancellationToken)
    {
        var query = dbContext.RentalContracts.AsNoTracking().Where(c => c.vendor_id == vendorId);
        if (status is not null)
        {
            query = query.Where(c => c.contract_status == status);
        }

        var rows = await query
            .OrderByDescending(c => c.created_at)
            .Select(ToRowExpression)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return rows;
        }

        var ids = rows.Select(r => r.ContractId).ToList();
        var withPermit = (await dbContext.DigitalPermits.AsNoTracking()
                .Where(p => ids.Contains(p.contract_id))
                .Select(p => p.contract_id)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet();
        return rows.Select(r => r with { HasPermit = withPermit.Contains(r.ContractId) }).ToList();
    }

    public Task<RentalContractRow?> GetByIdAsync(long contractId, CancellationToken cancellationToken) =>
        dbContext.RentalContracts.AsNoTracking()
            .Where(c => c.contract_id == contractId)
            .Select(ToRowExpression)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<SlotSurveyDto?> GetSlotSurveyAsync(long contractId, CancellationToken cancellationToken) =>
        SlotSurveys.ForContractAsync(dbContext, contractId, cancellationToken);

    public async Task<bool> HasOutstandingDebtAsync(long contractId, CancellationToken cancellationToken)
    {
        var hasOverdueFee = await dbContext.FeeScheduleItems.AsNoTracking()
            .AnyAsync(i => i.fee_schedule.contract_id == contractId && i.item_status == DebtStatuses.FeeItemOverdue,
                cancellationToken);
        if (hasOverdueFee)
        {
            return true;
        }

        return await dbContext.Penalties.AsNoTracking()
            .AnyAsync(p => p.violation.contract_id == contractId && p.penalty_status == DebtStatuses.PenaltyUnpaid,
                cancellationToken);
    }

    public async Task CancelAsync(long contractId, long cancelledByUserId, string? reason, CancellationToken cancellationToken)
    {
        var contract = await dbContext.RentalContracts
            .Include(c => c.slot)
            .FirstOrDefaultAsync(c => c.contract_id == contractId, cancellationToken);
        if (contract is null)
        {
            return;
        }

        contract.contract_status = ContractStatuses.Cancelled;
        contract.cancelled_by = cancelledByUserId;
        contract.cancellation_reason = reason;
        contract.cancelled_at = DateTime.UtcNow;
        contract.slot.slot_status = SlotStatuses.Available;

        // Phase D policy: a voluntary cancellation never refunds instalments already PAID, but
        // future instalments that have not come due yet are dropped -- the vendor owes nothing
        // more for periods they will not occupy the slot for.
        var futureItems = await dbContext.FeeScheduleItems
            .Where(i => i.fee_schedule.contract_id == contractId
                && i.fee_schedule.superseded_at == null
                && i.item_status == DebtStatuses.FeeItemPending)
            .ToListAsync(cancellationToken);
        foreach (var item in futureItems)
        {
            item.item_status = DebtStatuses.FeeItemCancelled;
        }

        var about = await dbContext.RentalContracts.AsNoTracking()
            .Where(c => c.contract_id == contractId)
            .Select(c => new { c.slot.zone.ward_unit_id, c.vendor.user.full_name })
            .SingleAsync(cancellationToken);
        await WorkNotices.AddForWardAsync(
            dbContext, about.ward_unit_id,
            new(WorkNotificationTypes.SlotReturned, $"Ô {contract.slot.slot_code} đã được trả",
                $"{about.full_name} đã trả ô {contract.slot.slot_code}; ô được mở lại cho hộ khác. Kiểm tra tiền cọc cần hoàn (nếu có).",
                "RentalContract", contractId),
            DateTime.UtcNow, cancellationToken);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // TR_RentalContracts_NoCancelWithDebt is the safety net behind the handler's own
            // HasOutstandingDebtAsync pre-check, for the race where a fee turns OVERDUE between
            // the check and this write.
            var translated = SqlErrorTranslator.TryTranslate(ex);
            if (translated is not null)
            {
                throw translated;
            }

            throw;
        }
    }

    public async Task<int> ExpireEndedAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var ended = dbContext.RentalContracts.Where(c =>
            (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended)
            && c.end_date < today
            && !dbContext.RenewalRequests.Any(r => r.contract_id == c.contract_id && RenewalStatuses.Open.Contains(r.renewal_status)));

        var closed = 0;
        foreach (var contractId in await ended.OrderBy(c => c.contract_id).Select(c => c.contract_id).ToListAsync(cancellationToken))
        {
            // One transaction each, reading the contract again: the ward may have just renewed it.
            closed += await dbContext.ExecuteInTransactionAsync(async transaction =>
            {
                var contract = await ended.Include(c => c.slot).Include(c => c.vendor)
                    .SingleOrDefaultAsync(c => c.contract_id == contractId, cancellationToken);
                if (contract is null)
                {
                    return 0;
                }

                contract.contract_status = ContractStatuses.Expired;
                if (contract.slot.slot_status == SlotStatuses.Active
                    && !await dbContext.RentalContracts.AnyAsync(c => c.slot_id == contract.slot_id
                        && c.contract_id != contractId
                        && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended)
                        && c.end_date >= today, cancellationToken))
                {
                    contract.slot.slot_status = SlotStatuses.Available;
                }

                var now = DateTime.UtcNow;
                var slotCode = contract.slot.slot_code;
                dbContext.Notifications.Add(new Notification
                {
                    user_id = contract.vendor.user_id,
                    notification_type = "CONTRACT_EXPIRED",
                    title = "Hợp đồng thuê ô đã hết hạn",
                    body = $"Hợp đồng ô {slotCode} đã hết hạn ngày {contract.end_date:dd/MM/yyyy} và ô được mở lại cho các hộ khác. "
                        + "Muốn bán tiếp tại đây, bạn hãy nộp đơn thuê mới. Khoản phí còn nợ (nếu có) vẫn cần thanh toán.",
                    related_entity_type = "RentalContract",
                    related_entity_id = contractId,
                    sent_at = now,
                });
                // AuditLogs needs an account: the contract's own household, and the text says who acted.
                dbContext.AuditLogs.Add(new AuditLog
                {
                    actor_user_id = contract.vendor.user_id,
                    action = "CONTRACT_EXPIRED",
                    entity_type = "RentalContract",
                    entity_id = contractId,
                    details = $"Hệ thống tự kết thúc hợp đồng hết hạn ngày {contract.end_date:dd/MM/yyyy} tại ô {slotCode}.",
                    created_at = now,
                });
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return 1;
            }, IsolationLevel.Serializable, cancellationToken);
        }

        return closed;
    }

    private static readonly System.Linq.Expressions.Expression<Func<RentalContract, RentalContractRow>> ToRowExpression =
        c => new RentalContractRow(
            c.contract_id, c.application_id, c.slot_id, c.slot.slot_code, c.slot.zone.zone_name, c.vendor_id,
            c.start_date, c.end_date, c.contract_status, c.cancelled_by, c.cancellation_reason,
            c.cancelled_at, c.created_at, c.updated_at, false);
}
