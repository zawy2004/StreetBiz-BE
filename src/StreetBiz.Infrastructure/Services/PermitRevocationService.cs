using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services.Documents;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Thu hồi ô in two steps, as the contract promises (Điều 6 khoản 4): a notice with the grounds and the
/// money it would settle, the household's explanation, then a numbered decision by the person with
/// authority that revokes the permit, frees the slot and freezes the settlement. A complaint decision
/// may annul it: the slot comes back when it is still free, otherwise the unused days and the deposit do.
/// </summary>
public sealed class PermitRevocationService(StreetBizDbContext db, TimeProvider clock) : IPermitRevocationService
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private DateOnly Today => BusinessCalendar.Today(clock);

    private static string Vnd(decimal amount) => SanctionRecords.Vnd(amount);

    // ================================================================ ward

    public async Task<RevocationSettlementDto> PreviewAsync(WardActor actor, long permitId, string kind, CancellationToken ct)
    {
        var permit = await WardPermitAsync(actor, permitId, ct);
        var settlement = await SettleAsync(db, permit.contract, Today, kind != RevocationKinds.Violation, ct);
        return ToDto(settlement, frozen: false);
    }

    public async Task<ComplaintActionResultDto> NoticeAsync(WardActor actor, NoticeRevocationRequest request, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            var now = Now;
            var today = BusinessCalendar.Today(now);
            var permit = await WardPermitAsync(actor, request.PermitId, ct);
            if (permit.permit_status == PermitStatuses.Revoked
                || permit.contract.contract_status is not (ContractStatuses.Active or ContractStatuses.Suspended)
                || permit.contract.end_date < today)
            {
                throw new ConflictException("Giấy phép đã bị thu hồi hoặc hợp đồng đã kết thúc.");
            }

            if (await db.PermitRevocations.AnyAsync(r => r.contract_id == permit.contract_id
                    && (r.revocation_status == RevocationStatuses.Noticed || r.revocation_status == RevocationStatuses.Decided), ct))
            {
                throw new ConflictException("Hợp đồng này đang có thông báo dự kiến thu hồi chưa xử lý xong.");
            }

            var revocation = new PermitRevocation
            {
                contract_id = permit.contract_id,
                permit_id = permit.permit_id,
                ward_unit_id = actor.WardId,
                ward_unit_type = "WARD",
                revocation_kind = request.Kind,
                grounds = request.Grounds,
                legal_basis = request.LegalBasis,
                based_on_threshold = request.BasedOnThreshold,
                revocation_status = RevocationStatuses.Noticed,
                noticed_by = actor.UserId,
                noticed_at = now,
                explanation_method = request.ExplanationMethod,
                explanation_due_on = RevocationTerms.ExplanationDue(today, request.ExplanationMethod),
            };
            db.PermitRevocations.Add(revocation);
            await db.SaveChangesAsync(ct);

            var settlement = await SettleAsync(db, permit.contract, today, request.Kind != RevocationKinds.Violation, ct);
            Audit(actor.UserId, "PERMIT_REVOCATION_NOTICED", revocation.revocation_id, new
            {
                permit.permit_id, request.Kind, request.BasedOnThreshold, revocation.explanation_due_on,
            }, now);
            await WorkNotices.AddForVendorAsync(db, permit.contract.vendor_id, new WorkNotice(SanctionRecords.RevocationNotice,
                "Thông báo dự kiến thu hồi ô",
                $"UBND phường dự kiến thu hồi giấy phép ô {permit.contract.slot.slot_code} ({RevocationKinds.Label(request.Kind).ToLowerInvariant()}). "
                    + $"Lý do: {request.Grounds} Bạn có quyền giải trình đến hết ngày {revocation.explanation_due_on:dd/MM/yyyy}. "
                    + $"Tiền dự kiến: hoàn tiền thuê {Vnd(settlement.RentRefund)}, hoàn cọc khoảng {Vnd(settlement.DepositRefundEstimate)}.",
                "PermitRevocation", revocation.revocation_id), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto(
                $"Đã gửi thông báo dự kiến thu hồi. Hạn giải trình: {revocation.explanation_due_on:dd/MM/yyyy}.", revocation.revocation_id);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> DecideAsync(WardActor actor, long revocationId, DecideRevocationRequest request, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            var now = Now;
            var today = BusinessCalendar.Today(now);
            var revocation = await db.PermitRevocations
                .Include(r => r.permit)
                .Include(r => r.contract).ThenInclude(c => c.slot)
                .SingleOrDefaultAsync(r => r.revocation_id == revocationId && r.ward_unit_id == actor.WardId, ct)
                ?? throw new NotFoundException(ComplaintMessages.RevocationNotFound);
            if (revocation.revocation_status != RevocationStatuses.Noticed)
            {
                throw new ConflictException("Thông báo này đã được quyết định hoặc đã rút.");
            }

            var blocked = RevocationTerms.DecideBlockedReason(revocation.revocation_kind,
                BusinessCalendar.DateOf(revocation.noticed_at), revocation.explanation_due_on,
                revocation.explained_at is not null, today, request.UrgentReason is not null);
            if (blocked is not null)
            {
                throw new DomainRuleException(blocked);
            }

            var contract = revocation.contract;
            var permit = revocation.permit;
            if (permit.permit_status == PermitStatuses.Revoked
                || contract.contract_status is not (ContractStatuses.Active or ContractStatuses.Suspended))
            {
                throw new ConflictException("Giấy phép đã bị thu hồi hoặc hợp đồng đã kết thúc.");
            }

            var settlement = await SettleAsync(db, contract, today, revocation.revocation_kind != RevocationKinds.Violation, ct);
            permit.permit_status = PermitStatuses.Revoked;
            permit.suspended_until = null;
            permit.revoked_at = now;
            permit.revocation_reason = SanctionRecords.Truncate($"Quyết định thu hồi số {request.DecisionNumber}: {revocation.grounds}", 500);
            contract.contract_status = ContractStatuses.Revoked;
            if (!await db.RentalContracts.AsNoTracking().AnyAsync(c => c.slot_id == contract.slot_id
                    && c.contract_id != contract.contract_id
                    && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended)
                    && c.end_date >= today, ct))
            {
                contract.slot.slot_status = SlotStatuses.Available;
            }

            revocation.revocation_status = RevocationStatuses.Decided;
            revocation.decision_number = request.DecisionNumber;
            revocation.decided_by = actor.UserId;
            revocation.decided_at = now;
            revocation.signer_name = actor.Name;
            revocation.signer_title = actor.SanctionAuthorityTitle;
            revocation.decision_reasoning = request.Reasoning;
            revocation.urgent_reason = request.UrgentReason;
            revocation.effective_on = today;
            revocation.handover_due_on = RevocationTerms.HandoverDue(today);
            Freeze(revocation, settlement);

            Audit(actor.UserId, "PERMIT_REVOKED", revocationId, new
            {
                permit.permit_id, request.DecisionNumber, revocation.revocation_kind, revocation.based_on_threshold,
                basis = revocation.based_on_threshold
                    ? "Thu hồi theo điều kiện giấy phép do đạt ngưỡng vi phạm phường đã cấu hình"
                    : null,
                settlement.RentRefund, settlement.DepositPaid, settlement.OutstandingFees, request.UrgentReason,
            }, now);
            await WorkNotices.AddForVendorAsync(db, contract.vendor_id, new WorkNotice(SanctionRecords.RevocationNotice,
                "Quyết định thu hồi ô",
                $"Quyết định số {request.DecisionNumber}: thu hồi giấy phép ô {contract.slot.slot_code} từ ngày {today:dd/MM/yyyy}. "
                    + $"Bàn giao mặt bằng trước hết ngày {revocation.handover_due_on:dd/MM/yyyy}. "
                    + $"Hoàn tiền thuê {Vnd(settlement.RentRefund)}; hoàn cọc khoảng {Vnd(settlement.DepositRefundEstimate)} trước ngày {settlement.DepositRefundDueOn:dd/MM/yyyy}. "
                    + "Nếu không đồng ý, bạn có quyền khiếu nại trong 90 ngày ở mục Khiếu nại.",
                "PermitRevocation", revocationId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto(
                $"Đã ban hành quyết định thu hồi. Hoàn tiền thuê {Vnd(settlement.RentRefund)}; hoàn cọc (trừ nợ phí) trước ngày "
                + $"{settlement.DepositRefundDueOn:dd/MM/yyyy} ở mục Thu phí → Hợp đồng.", revocationId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> WithdrawAsync(WardActor actor, long revocationId, string reason, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            var now = Now;
            var revocation = await db.PermitRevocations.Include(r => r.contract).ThenInclude(c => c.slot)
                .SingleOrDefaultAsync(r => r.revocation_id == revocationId && r.ward_unit_id == actor.WardId, ct)
                ?? throw new NotFoundException(ComplaintMessages.RevocationNotFound);
            if (revocation.revocation_status != RevocationStatuses.Noticed)
            {
                throw new ConflictException("Chỉ rút được thông báo chưa có quyết định. Quyết định đã ban hành chỉ hủy qua giải quyết khiếu nại.");
            }

            revocation.revocation_status = RevocationStatuses.Withdrawn;
            revocation.closed_by = actor.UserId;
            revocation.closed_at = now;
            revocation.close_reason = reason;
            Audit(actor.UserId, "PERMIT_REVOCATION_WITHDRAWN", revocationId, new { reason }, now);
            await WorkNotices.AddForVendorAsync(db, revocation.contract.vendor_id, new WorkNotice(SanctionRecords.RevocationNotice,
                "Phường không thu hồi ô",
                $"Thông báo dự kiến thu hồi ô {revocation.contract.slot.slot_code} đã được rút. Lý do: {reason}",
                "PermitRevocation", revocationId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã rút thông báo dự kiến thu hồi.", revocationId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> RecordRentRefundAsync(WardActor actor, long revocationId, string reference, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var revocation = await db.PermitRevocations.Include(r => r.contract)
                .SingleOrDefaultAsync(r => r.revocation_id == revocationId && r.ward_unit_id == actor.WardId, ct)
                ?? throw new NotFoundException(ComplaintMessages.RevocationNotFound);
            var owes = revocation.revocation_status == RevocationStatuses.Decided
                || (revocation.revocation_status == RevocationStatuses.Annulled && revocation.restored == false);
            if (!owes || revocation.rent_refund_amount is not > 0)
            {
                throw new DomainRuleException("Quyết định này không có tiền thuê phải hoàn.");
            }

            if (revocation.rent_refunded_at is not null)
            {
                throw new ConflictException("Đã ghi nhận hoàn tiền thuê.");
            }

            revocation.rent_refunded_at = now;
            revocation.rent_refund_reference = reference;
            revocation.rent_refunded_by = actor.UserId;
            Audit(actor.UserId, "REVOCATION_RENT_REFUNDED", revocationId, new { reference, revocation.rent_refund_amount }, now);
            await WorkNotices.AddForVendorAsync(db, revocation.contract.vendor_id, new WorkNotice(SanctionRecords.RevocationNotice,
                "Đã hoàn tiền thuê",
                $"Phường đã hoàn {Vnd(revocation.rent_refund_amount.Value)} tiền thuê chưa sử dụng (chứng từ {reference}).",
                "PermitRevocation", revocationId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã ghi nhận hoàn tiền thuê.", revocationId);
        }, ct);
    }

    public async Task<IReadOnlyList<RevocationDto>> ListForWardAsync(WardActor actor, string? status, CancellationToken ct)
    {
        var query = Revocations().AsNoTracking().Where(r => r.ward_unit_id == actor.WardId);
        if (status is RevocationStatuses.Noticed or RevocationStatuses.Decided or RevocationStatuses.Withdrawn or RevocationStatuses.Annulled)
        {
            query = query.Where(r => r.revocation_status == status);
        }

        return await ToDtosAsync(await query.OrderByDescending(r => r.noticed_at).ToListAsync(ct), ct);
    }

    public async Task<RevocationDto> GetForWardAsync(WardActor actor, long revocationId, CancellationToken ct)
    {
        var row = await Revocations().AsNoTracking()
            .SingleOrDefaultAsync(r => r.revocation_id == revocationId && r.ward_unit_id == actor.WardId, ct)
            ?? throw new NotFoundException(ComplaintMessages.RevocationNotFound);
        return (await ToDtosAsync([row], ct))[0];
    }

    public async Task<ComplaintDocumentDto> WardDocumentAsync(WardActor actor, long revocationId, string kind, CancellationToken ct) =>
        await DocumentAsync(await GetForWardAsync(actor, revocationId, ct), actor.WardId, kind, ct);

    // ================================================================ household

    public async Task<IReadOnlyList<RevocationDto>> ListForVendorAsync(long vendorId, CancellationToken ct) =>
        await ToDtosAsync(await Revocations().AsNoTracking()
            .Where(r => r.contract.vendor_id == vendorId)
            .OrderByDescending(r => r.noticed_at)
            .ToListAsync(ct), ct);

    public async Task<ComplaintActionResultDto> ExplainAsync(long vendorId, long userId, long revocationId, string text, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var revocation = await db.PermitRevocations.Include(r => r.contract).ThenInclude(c => c.slot)
                .SingleOrDefaultAsync(r => r.revocation_id == revocationId && r.contract.vendor_id == vendorId, ct)
                ?? throw new NotFoundException(ComplaintMessages.RevocationNotFound);
            if (revocation.revocation_status != RevocationStatuses.Noticed)
            {
                throw new ConflictException("Phường đã quyết định hoặc đã rút thông báo này. Nếu không đồng ý với quyết định, hãy khiếu nại.");
            }

            if (revocation.explained_at is not null)
            {
                throw new ConflictException("Bạn đã gửi giải trình cho thông báo này.");
            }

            revocation.explanation_text = text;
            revocation.explained_at = now;
            Audit(userId, "PERMIT_REVOCATION_EXPLAINED", revocationId,
                new { late = BusinessCalendar.Today(now) > revocation.explanation_due_on }, now);
            await WorkNotices.AddForWardAsync(db, revocation.ward_unit_id, new WorkNotice(SanctionRecords.RevocationNotice,
                "Hộ kinh doanh đã giải trình về việc thu hồi",
                $"Ô {revocation.contract.slot.slot_code}: hộ kinh doanh đã gửi giải trình. Xem xét trước khi quyết định thu hồi.",
                "PermitRevocation", revocationId), now, ct, authorityOnly: true);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã gửi giải trình. Phường sẽ xem xét trước khi quyết định.", revocationId);
        }, ct);
    }

    public async Task<ComplaintDocumentDto> VendorDocumentAsync(long vendorId, long revocationId, string kind, CancellationToken ct)
    {
        var row = await Revocations().AsNoTracking()
            .SingleOrDefaultAsync(r => r.revocation_id == revocationId && r.contract.vendor_id == vendorId, ct)
            ?? throw new NotFoundException(ComplaintMessages.RevocationNotFound);
        return await DocumentAsync((await ToDtosAsync([row], ct))[0], row.ward_unit_id, kind, ct);
    }

    // ================================================================ annulment (complaint decision)

    /// <summary>
    /// A revocation annulled by a complaint decision. The slot comes back when the contract still runs
    /// and nobody else holds the slot: the contract and permit are in force again and the instalments
    /// from today on are owed again (those of the days the household could not trade stay cancelled).
    /// Otherwise the household gets back the unused days of the period it paid for and its whole deposit
    /// (less fees still owed); actual damages are settled under the contract (Điều 6 khoản 8 điểm c).
    /// </summary>
    internal static async Task<string> AnnulAsync(
        StreetBizDbContext db, long revocationId, WardActor actor, string decisionNumber, string reason, DateTime now, CancellationToken ct)
    {
        var today = BusinessCalendar.Today(now);
        var revocation = await db.PermitRevocations
            .Include(r => r.permit)
            .Include(r => r.contract).ThenInclude(c => c.slot)
            .SingleAsync(r => r.revocation_id == revocationId, ct);
        if (revocation.revocation_status != RevocationStatuses.Decided)
        {
            throw new ConflictException("Quyết định thu hồi này không còn hiệu lực để hủy.");
        }

        var contract = revocation.contract;
        var slotTaken = await db.RentalContracts.AsNoTracking().AnyAsync(c => c.slot_id == contract.slot_id
            && c.contract_id != contract.contract_id
            && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended)
            // The rule of TR_RentalContracts_NoOverlap: any contract in force whose period overlaps this one.
            && c.start_date <= contract.end_date && contract.start_date <= c.end_date, ct);
        var restore = !slotTaken && contract.end_date >= today;

        revocation.revocation_status = RevocationStatuses.Annulled;
        revocation.closed_by = actor.UserId;
        revocation.closed_at = now;
        revocation.close_reason = SanctionRecords.Truncate($"Quyết định số {decisionNumber}: {reason}", 1000);
        revocation.restored = restore;
        string message;
        if (restore)
        {
            contract.contract_status = ContractStatuses.Active;
            revocation.permit.permit_status = PermitStatuses.Active;
            revocation.permit.revoked_at = null;
            revocation.permit.revocation_reason = null;
            contract.slot.slot_status = SlotStatuses.Active;
            var reopened = await db.FeeScheduleItems
                .Where(i => i.fee_schedule.contract_id == contract.contract_id && i.fee_schedule.superseded_at == null
                    && i.item_status == FeeItemStatuses.Cancelled && i.due_date >= today)
                .ToListAsync(ct);
            foreach (var item in reopened)
            {
                item.item_status = FeeItemStatuses.Pending;
            }

            message = $"Quyết định thu hồi đã bị hủy: hộ kinh doanh được dùng lại ô {contract.slot.slot_code}"
                + (reopened.Count > 0 ? $"; {reopened.Count} kỳ phí từ hôm nay được lập lại." : ".")
                + " Các kỳ trong thời gian bị thu hồi không thu.";
        }
        else
        {
            var lastDay = revocation.effective_on ?? today;
            var settlement = await SettleAsync(db, contract, lastDay, refundCurrentPeriod: true, ct);
            Freeze(revocation, settlement);
            message = $"Quyết định thu hồi đã bị hủy nhưng ô {contract.slot.slot_code} đã giao cho người khác (hoặc hợp đồng đã hết hạn): "
                + $"hoàn tiền thuê chưa dùng {Vnd(settlement.RentRefund)} và toàn bộ tiền cọc (trừ nợ phí). "
                + "Thiệt hại thực tế (nếu có) giải quyết theo hợp đồng.";
        }

        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "PERMIT_REVOCATION_ANNULLED",
            entity_type = "PermitRevocation",
            entity_id = revocationId,
            details = JsonSerializer.Serialize(new { decisionNumber, restore, reason }),
            created_at = now,
        });
        return message;
    }

    // ================================================================ helpers

    /// <summary>The settlement of a contract ending on <paramref name="lastDayOfUse"/>, from its current schedule.</summary>
    internal static async Task<RevocationSettlement> SettleAsync(
        StreetBizDbContext db, RentalContract contract, DateOnly lastDayOfUse, bool refundCurrentPeriod, CancellationToken ct)
    {
        var items = await db.FeeScheduleItems.AsNoTracking()
            .Where(i => i.fee_schedule.contract_id == contract.contract_id && i.fee_schedule.superseded_at == null)
            .Select(i => new SettlementInstalment(i.fee_item_id, i.due_date, i.amount, i.deposit_amount, i.item_status))
            .ToListAsync(ct);
        return RevocationSettlementCalculator.Compute(contract.start_date, contract.end_date, lastDayOfUse, items, refundCurrentPeriod);
    }

    private static void Freeze(PermitRevocation revocation, RevocationSettlement settlement)
    {
        revocation.unused_days = settlement.UnusedDays;
        revocation.rent_refund_amount = settlement.RentRefund;
        revocation.deposit_paid = settlement.DepositPaid;
        revocation.outstanding_fees = settlement.OutstandingFees;
        revocation.deposit_refund_due_on = settlement.DepositRefundDueOn;
    }

    private static RevocationSettlementDto ToDto(RevocationSettlement s, bool frozen) =>
        new(s.UnusedDays, s.RentRefund, s.DepositPaid, s.OutstandingFees, s.DepositRefundEstimate, s.DepositRefundDueOn, frozen, s.Notes);

    private IQueryable<PermitRevocation> Revocations() => db.PermitRevocations
        .Include(r => r.contract).ThenInclude(c => c.slot)
        .Include(r => r.contract).ThenInclude(c => c.vendor).ThenInclude(v => v.user);

    private async Task<IReadOnlyList<RevocationDto>> ToDtosAsync(IReadOnlyList<PermitRevocation> rows, CancellationToken ct)
    {
        var today = Today;
        var contractIds = rows.Select(r => r.contract_id).ToList();
        var revocationIds = rows.Select(r => r.revocation_id).ToList();
        var refunded = (await db.DepositRefunds.AsNoTracking().Where(d => contractIds.Contains(d.contract_id))
            .Select(d => d.contract_id).ToListAsync(ct)).ToHashSet();
        var openComplaints = await db.SanctionComplaints.AsNoTracking()
            .Where(c => c.revocation_id != null && revocationIds.Contains(c.revocation_id.Value)
                && (c.complaint_status == SanctionComplaintStatuses.Submitted || c.complaint_status == SanctionComplaintStatuses.Accepted))
            .Select(c => new { c.revocation_id, c.complaint_id })
            .ToListAsync(ct);
        var result = new List<RevocationDto>(rows.Count);
        foreach (var r in rows)
        {
            RevocationSettlementDto settlement;
            if (r.unused_days is { } unused && r.rent_refund_amount is { } rent && r.deposit_paid is { } deposit
                && r.outstanding_fees is { } owed)
            {
                settlement = new RevocationSettlementDto(unused, rent, deposit, owed, Math.Max(0m, deposit - owed),
                    r.deposit_refund_due_on, true, []);
            }
            else
            {
                settlement = ToDto(await SettleAsync(db, r.contract, today, r.revocation_kind != RevocationKinds.Violation, ct), frozen: false);
            }

            var blocked = r.revocation_status == RevocationStatuses.Noticed
                ? RevocationTerms.DecideBlockedReason(r.revocation_kind, BusinessCalendar.DateOf(r.noticed_at),
                    r.explanation_due_on, r.explained_at is not null, today, urgent: false)
                : null;
            var depositRefunded = refunded.Contains(r.contract_id);
            var next = r.revocation_status switch
            {
                RevocationStatuses.Noticed when r.explained_at is null && today <= r.explanation_due_on =>
                    $"Hộ kinh doanh giải trình đến hết ngày {r.explanation_due_on:dd/MM/yyyy}.",
                RevocationStatuses.Noticed => "Người có thẩm quyền xem xét giải trình rồi quyết định thu hồi hoặc rút thông báo.",
                RevocationStatuses.Decided when !depositRefunded && settlement.DepositPaid > 0 =>
                    $"Bàn giao ô trước {r.handover_due_on:dd/MM/yyyy}; phường hoàn cọc trước {r.deposit_refund_due_on:dd/MM/yyyy}.",
                RevocationStatuses.Decided when r.rent_refund_amount > 0 && r.rent_refunded_at is null =>
                    "Phường hoàn tiền thuê chưa dùng và ghi số chứng từ.",
                RevocationStatuses.Annulled when r.restored == true => "Quyết định đã bị hủy; hộ kinh doanh dùng lại ô.",
                RevocationStatuses.Annulled when r.rent_refunded_at is null && r.rent_refund_amount > 0 =>
                    "Quyết định đã bị hủy; phường hoàn tiền thuê chưa dùng và toàn bộ tiền cọc.",
                RevocationStatuses.Withdrawn => "Thông báo đã được rút; không thu hồi.",
                _ => "Đã xử lý xong.",
            };
            result.Add(new RevocationDto(
                r.revocation_id, r.contract_id, r.permit_id, r.contract.slot?.slot_code, r.contract.vendor?.user?.full_name,
                r.revocation_kind, RevocationKinds.Label(r.revocation_kind), r.grounds, r.legal_basis, r.based_on_threshold,
                r.revocation_status, r.noticed_at, r.explanation_method, r.explanation_due_on, r.explanation_text, r.explained_at,
                r.decision_number, r.decided_at, r.signer_name, r.signer_title, r.decision_reasoning, r.effective_on,
                r.handover_due_on, r.urgent_reason, settlement, r.rent_refunded_at, r.rent_refund_reference,
                r.closed_at, r.close_reason, r.restored, depositRefunded, blocked,
                openComplaints.FirstOrDefault(c => c.revocation_id == r.revocation_id)?.complaint_id, next));
        }

        return result;
    }

    private async Task<ComplaintDocumentDto> DocumentAsync(RevocationDto dto, int wardId, string kind, CancellationToken ct)
    {
        var wardName = await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == wardId).Select(u => u.unit_name).SingleOrDefaultAsync(ct) ?? "UBND Phường";
        var vendorId = await db.RentalContracts.AsNoTracking().Where(c => c.contract_id == dto.ContractId)
            .Select(c => c.vendor_id).SingleAsync(ct);
        var registration = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.vendor_id == vendorId)
            .OrderByDescending(r => r.registration_id)
            .Select(r => new { r.contact_address, r.permanent_address, r.display_name })
            .FirstOrDefaultAsync(ct);
        var noticer = await (from r in db.PermitRevocations.AsNoTracking()
                             join u in db.UserAccounts.AsNoTracking() on r.noticed_by equals u.user_id
                             where r.revocation_id == dto.RevocationId
                             select new { u.full_name, u.sanction_authority_title }).SingleOrDefaultAsync(ct);
        var form = new ComplaintDocuments.RevocationForm(wardName, dto,
            registration?.contact_address ?? registration?.permanent_address, registration?.display_name,
            noticer?.full_name, noticer?.sanction_authority_title);
        return kind switch
        {
            ComplaintDocumentKinds.RevocationNotice => new ComplaintDocumentDto(
                ComplaintDocuments.RevocationNotice(form), $"ThongBao_DuKienThuHoi_{dto.RevocationId}.docx"),
            ComplaintDocumentKinds.RevocationDecision when dto.DecisionNumber is not null => new ComplaintDocumentDto(
                ComplaintDocuments.RevocationDecision(form), $"QD_ThuHoi_{dto.DecisionNumber.Replace('/', '-')}.docx"),
            _ => throw new NotFoundException("Văn bản này chưa có ở bước hiện tại."),
        };
    }

    private async Task<DigitalPermit> WardPermitAsync(WardActor actor, long permitId, CancellationToken ct) =>
        await db.DigitalPermits
            .Include(p => p.contract).ThenInclude(c => c.slot).ThenInclude(s => s.zone)
            .SingleOrDefaultAsync(p => p.permit_id == permitId && p.contract.slot.zone.ward_unit_id == actor.WardId, ct)
        ?? throw new NotFoundException("Không tìm thấy giấy phép tại địa bàn phường của bạn.");

    private static void RequireAuthority(WardActor actor)
    {
        if (actor.SanctionAuthorityTitle is null)
        {
            throw new ForbiddenException(ComplaintMessages.NeedsAuthority);
        }
    }

    private void Audit(long userId, string action, long entityId, object details, DateTime now) =>
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = userId,
            action = action,
            entity_type = "PermitRevocation",
            entity_id = entityId,
            details = JsonSerializer.Serialize(details, SanctionRecords.AuditJson),
            created_at = now,
        });

    private async Task<T> Write<T>(Func<Task<T>> work, CancellationToken ct)
    {
        try
        {
            return await db.ExecuteInTransactionAsync(async transaction =>
            {
                var result = await work();
                await transaction.CommitAsync(ct);
                return result;
            }, IsolationLevel.Serializable, ct);
        }
        catch (DbUpdateException ex) when (ex.GetBaseException() is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException("Hồ sơ vừa được người khác cập nhật. Tải lại trang rồi thử lại.");
        }
    }
}
