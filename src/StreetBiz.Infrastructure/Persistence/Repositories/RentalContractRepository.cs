using System.Data;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Sidewalk;
using StreetBiz.Domain.RentalContracts;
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

    public Task<bool> HasActiveAdjacentContractAtLocationAsync(long locationId, CancellationToken cancellationToken) =>
        dbContext.RentalContracts.AsNoTracking()
            .AnyAsync(c => c.contract_status == ContractStatuses.Active
                        && c.application.location_id == locationId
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

    public async Task<RentalContractDocumentData?> GetDocumentDataAsync(long contractId, CancellationToken cancellationToken)
    {
        var c = await dbContext.RentalContracts.AsNoTracking()
            .Where(x => x.contract_id == contractId)
            .Select(x => new
            {
                x.contract_id, x.vendor_id, x.contract_status, x.start_date, x.end_date, x.created_at,
                x.revocation_threshold_count, x.revocation_threshold_days,
                x.application.reviewed_by, x.application.commitments_accepted_at,
                ApplicationRegistrationId = x.application.registration_id,
                ApplicationRegistrationVendorId = x.application.registration.vendor_id,
                VendorUserId = x.vendor.user_id,
                Slot = x.slot,
                Zone = x.slot.zone,
                Components = x.slot.zone.ZoneFeeComponents
                    .OrderBy(k => k.sort_order).ThenBy(k => k.component_id)
                    .Select(k => new FeeComponentRow(k.component_id, k.component_name, k.calc_basis, k.unit_amount, k.sort_order, k.legal_basis))
                    .ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (c is null)
        {
            return null;
        }

        var ward = await dbContext.AdministrativeUnits.AsNoTracking()
            .FirstOrDefaultAsync(u => u.unit_id == c.Zone.ward_unit_id, cancellationToken);

        // Rent is paid into the ward's own fee account (PayeeAccounts), never the Treasury account of fines.
        var feeAccount = await dbContext.PayeeAccounts.AsNoTracking()
            .Where(p => p.ward_unit_id == c.Zone.ward_unit_id)
            .Select(p => new { p.account_number, p.account_name, p.bank_name })
            .FirstOrDefaultAsync(cancellationToken);

        // The ward officer who approved the application signs for Bên A.
        var approver = c.reviewed_by is { } reviewerId
            ? await dbContext.UserAccounts.AsNoTracking()
                .Where(u => u.user_id == reviewerId)
                .Select(u => new { u.full_name, u.sanction_authority_title })
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        // After a transfer the contract belongs to another household than the application's.
        var registrations = dbContext.BusinessRegistrations.AsNoTracking();
        var registration = c.ApplicationRegistrationVendorId == c.vendor_id
            ? await registrations.FirstOrDefaultAsync(r => r.registration_id == c.ApplicationRegistrationId, cancellationToken)
            : await registrations
                .Where(r => r.vendor_id == c.vendor_id)
                .OrderByDescending(r => r.registration_status == RegistrationStatuses.Approved)
                .ThenByDescending(r => r.created_at)
                .FirstOrDefaultAsync(cancellationToken);

        var owner = await dbContext.UserAccounts.AsNoTracking()
            .Where(u => u.user_id == c.VendorUserId)
            .Select(u => new { u.full_name, u.phone_number, u.email })
            .FirstOrDefaultAsync(cancellationToken);

        var instalments = await dbContext.FeeScheduleItems.AsNoTracking()
            .Where(i => i.fee_schedule.contract_id == contractId && i.fee_schedule.superseded_at == null)
            .OrderBy(i => i.due_date).ThenBy(i => i.fee_item_id)
            .Select(i => new RentalContractInstalment(i.due_date, i.amount, i.deposit_amount))
            .ToListAsync(cancellationToken);

        var pricing = new ZonePricing(c.Zone.price_per_day, c.Zone.price_per_month, c.Zone.rental_mode, c.Zone.quarter_discount_percent)
            .WithOverride(c.Slot.price_override);

        return new RentalContractDocumentData(
            c.contract_id,
            c.vendor_id,
            c.contract_status,
            c.start_date,
            c.end_date,
            // Both ends count; a renewal moves the end, so the term is read from the dates.
            c.end_date.DayNumber - c.start_date.DayNumber + 1,
            c.created_at,
            new RentalContractLessor(
                ward?.unit_name ?? "Ủy ban nhân dân phường",
                approver?.full_name ?? ward?.contact_name,
                approver?.sanction_authority_title,
                ward?.contact_phone,
                feeAccount?.account_number,
                feeAccount?.account_name,
                feeAccount?.bank_name),
            new RentalContractLessee(
                registration?.display_name ?? owner?.full_name ?? $"Hộ kinh doanh #{c.vendor_id}",
                owner?.full_name,
                registration?.owner_date_of_birth,
                registration?.owner_gender,
                registration?.id_type,
                registration?.id_number,
                registration?.id_issued_date,
                registration?.id_issued_place,
                registration?.permanent_address,
                registration?.contact_address ?? registration?.declared_address,
                owner?.phone_number,
                owner?.email,
                registration?.business_line),
            new RentalContractSlot(
                c.Slot.slot_code,
                c.Zone.zone_name,
                c.Zone.zone_code,
                c.Zone.segment_from,
                c.Zone.segment_to,
                c.Slot.latitude,
                c.Slot.longitude,
                c.Slot.width_meters,
                c.Slot.length_meters,
                c.Zone.available_from,
                c.Zone.available_to,
                c.Slot.has_power,
                c.Slot.has_water,
                c.Slot.has_trash_bin,
                c.Slot.business_category,
                c.Zone.regulation_ref,
                c.Zone.fee_legal_basis),
            pricing,
            c.Slot.price_override is not null,
            c.Components,
            instalments,
            c.commitments_accepted_at,
            c.revocation_threshold_count,
            c.revocation_threshold_days);
    }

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

        contract.Apply(ContractAction.Cancel);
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

                contract.Apply(ContractAction.Expire);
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
