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
/// Khiếu nại lần đầu against a sanction or revocation decision, and the return of a fine through the
/// State Treasury when a decision is annulled or lowered. Every change is serializable and leaves an
/// audit row and a notice; the household's own files are kept and shown, never treated as verified.
/// </summary>
public sealed class SanctionComplaintService(StreetBizDbContext db, TimeProvider clock)
    : ISanctionComplaintService, ISanctionEvidenceAccess
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private DateOnly Today => BusinessCalendar.Today(clock);

    private static string Vnd(decimal amount) => SanctionRecords.Vnd(amount);

    // ================================================================ household: complaints

    public async Task<IReadOnlyList<ComplaintTargetDto>> ListTargetsAsync(long vendorId, CancellationToken ct)
    {
        var today = Today;
        var penalties = await db.Penalties.AsNoTracking()
            .Where(p => (p.violation.vendor_id == vendorId
                    || (p.violation.vendor_id == null && p.violation.contract!.vendor_id == vendorId))
                && (p.penalty_status == PenaltyStatuses.Unpaid || p.penalty_status == PenaltyStatuses.Paid
                    || p.penalty_status == PenaltyStatuses.Warned))
            .Select(p => new
            {
                p.penalty_id,
                p.decision_number,
                p.created_at,
                p.amount,
                p.penalty_status,
                p.sanction_form,
                Type = p.violation.violation_typeNavigation.description,
            })
            .ToListAsync(ct);
        var revocations = await db.PermitRevocations.AsNoTracking()
            .Where(r => r.contract.vendor_id == vendorId && r.revocation_status == RevocationStatuses.Decided)
            .Select(r => new { r.revocation_id, r.decision_number, r.decided_at, SlotCode = r.contract.slot.slot_code })
            .ToListAsync(ct);
        var complaints = await db.SanctionComplaints.AsNoTracking()
            .Where(c => c.vendor_id == vendorId)
            .Select(c => new { c.complaint_id, c.penalty_id, c.revocation_id, c.complaint_status })
            .ToListAsync(ct);

        ComplaintTargetDto Target(string type, long id, string title, string? number, DateOnly decidedOn, decimal? amount, string status)
        {
            var mine = complaints.Where(c => type == ComplaintTargets.Penalty ? c.penalty_id == id : c.revocation_id == id).ToList();
            var open = mine.FirstOrDefault(c => SanctionComplaintStatuses.IsOpen(c.complaint_status));
            var lastDay = ComplaintDeadlines.LastDayToComplain(decidedOn);
            var blocked = open is not null ? ComplaintMessages.AlreadyOpen
                : mine.Any(c => c.complaint_status == SanctionComplaintStatuses.Resolved) ? ComplaintMessages.AlreadyResolved
                : today > lastDay ? ComplaintMessages.Late
                : null;
            return new ComplaintTargetDto(type, id, title, number, decidedOn, amount, status, lastDay,
                blocked is null, blocked, open?.complaint_id);
        }

        return penalties
            .Select(p => Target(ComplaintTargets.Penalty, p.penalty_id,
                $"Quyết định xử phạt{(p.decision_number is null ? "" : $" số {p.decision_number}")}: {p.Type}",
                p.decision_number, BusinessCalendar.DateOf(p.created_at),
                p.sanction_form == SanctionForms.Warning ? null : p.amount, p.penalty_status))
            .Concat(revocations.Select(r => Target(ComplaintTargets.Revocation, r.revocation_id,
                $"Quyết định thu hồi ô {r.SlotCode} số {r.decision_number}", r.decision_number,
                BusinessCalendar.DateOf(r.decided_at!.Value), null, RevocationStatuses.Decided)))
            .OrderByDescending(t => t.DecisionDate)
            .ToList();
    }

    public async Task<IReadOnlyList<ComplaintDto>> ListForVendorAsync(long vendorId, CancellationToken ct) =>
        await ToDtosAsync(await Complaints().AsNoTracking().Where(c => c.vendor_id == vendorId)
            .OrderByDescending(c => c.submitted_at).ToListAsync(ct), ct);

    public async Task<ComplaintDto> GetForVendorAsync(long vendorId, long complaintId, CancellationToken ct)
    {
        var complaint = await Complaints().AsNoTracking()
            .SingleOrDefaultAsync(c => c.complaint_id == complaintId && c.vendor_id == vendorId, ct)
            ?? throw new NotFoundException(ComplaintMessages.ComplaintNotFound);
        return (await ToDtosAsync([complaint], ct))[0];
    }

    public async Task<ComplaintActionResultDto> FileAsync(long vendorId, long userId, FileComplaintRequest request, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var today = BusinessCalendar.Today(now);
            DateOnly decidedOn;
            int wardId;
            string title;
            if (request.TargetType == ComplaintTargets.Penalty)
            {
                var penalty = await db.Penalties.AsNoTracking()
                    .Where(p => p.penalty_id == request.TargetId
                        && (p.violation.vendor_id == vendorId
                            || (p.violation.vendor_id == null && p.violation.contract!.vendor_id == vendorId)))
                    .Select(p => new { p.penalty_status, p.created_at, p.amount, p.sanction_form, p.decision_number })
                    .SingleOrDefaultAsync(ct)
                    ?? throw new NotFoundException(ComplaintMessages.TargetNotFound);
                if (penalty.penalty_status is not (PenaltyStatuses.Unpaid or PenaltyStatuses.Paid or PenaltyStatuses.Warned))
                {
                    throw new DomainRuleException("Quyết định này đã bị hủy hoặc tiền phạt đã được miễn, không cần khiếu nại.");
                }

                if (request.RequestedOutcome == ComplaintOutcomes.Amend
                    && (penalty.sanction_form == SanctionForms.Warning
                        || (request.RequestedAmount is { } wanted && wanted >= penalty.amount)))
                {
                    throw new DomainRuleException(penalty.sanction_form == SanctionForms.Warning
                        ? "Quyết định cảnh cáo không có tiền phạt để giảm: chọn yêu cầu hủy quyết định."
                        : $"Số tiền đề nghị phải nhỏ hơn số tiền phạt hiện tại ({Vnd(penalty.amount)}).");
                }

                decidedOn = BusinessCalendar.DateOf(penalty.created_at);
                wardId = await SanctionRecords.WardOfPenaltyAsync(db, request.TargetId, ct)
                    ?? throw new NotFoundException(ComplaintMessages.TargetNotFound);
                title = $"quyết định xử phạt{(penalty.decision_number is null ? "" : $" số {penalty.decision_number}")}";
            }
            else
            {
                var revocation = await db.PermitRevocations.AsNoTracking()
                    .Where(r => r.revocation_id == request.TargetId && r.contract.vendor_id == vendorId)
                    .Select(r => new { r.revocation_status, r.decided_at, r.ward_unit_id, r.decision_number })
                    .SingleOrDefaultAsync(ct)
                    ?? throw new NotFoundException(ComplaintMessages.TargetNotFound);
                if (revocation.revocation_status != RevocationStatuses.Decided)
                {
                    throw new DomainRuleException(revocation.revocation_status == RevocationStatuses.Noticed
                        ? "Đây mới là thông báo dự kiến thu hồi, chưa phải quyết định: hãy gửi giải trình trước hạn."
                        : "Quyết định thu hồi này đã được rút hoặc đã bị hủy.");
                }

                if (request.RequestedOutcome != ComplaintOutcomes.Annul)
                {
                    throw new DomainRuleException("Với quyết định thu hồi, yêu cầu là hủy quyết định.");
                }

                decidedOn = BusinessCalendar.DateOf(revocation.decided_at!.Value);
                wardId = revocation.ward_unit_id;
                title = $"quyết định thu hồi số {revocation.decision_number}";
            }

            var existing = await db.SanctionComplaints.AsNoTracking()
                .Where(c => request.TargetType == ComplaintTargets.Penalty
                    ? c.penalty_id == request.TargetId
                    : c.revocation_id == request.TargetId)
                .Select(c => c.complaint_status)
                .ToListAsync(ct);
            if (existing.Any(SanctionComplaintStatuses.IsOpen))
            {
                throw new ConflictException(ComplaintMessages.AlreadyOpen);
            }

            if (existing.Contains(SanctionComplaintStatuses.Resolved))
            {
                throw new DomainRuleException(ComplaintMessages.AlreadyResolved);
            }

            if (today > ComplaintDeadlines.LastDayToComplain(decidedOn))
            {
                throw new DomainRuleException(ComplaintMessages.Late);
            }

            var attachments = (request.AttachmentUrls ?? []).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToList();
            var complaint = new SanctionComplaint
            {
                target_type = request.TargetType,
                penalty_id = request.TargetType == ComplaintTargets.Penalty ? request.TargetId : null,
                revocation_id = request.TargetType == ComplaintTargets.Revocation ? request.TargetId : null,
                vendor_id = vendorId,
                filed_by = userId,
                ward_unit_id = wardId,
                ward_unit_type = "WARD",
                decision_date = decidedOn,
                content = request.Content.Trim(),
                requested_outcome = request.RequestedOutcome,
                requested_amount = request.RequestedAmount is { } amount ? decimal.Truncate(amount) : null,
                attachment_urls = attachments.Count == 0 ? null : JsonSerializer.Serialize(attachments),
                complaint_status = SanctionComplaintStatuses.Submitted,
                submitted_at = now,
                acceptance_due_on = ComplaintDeadlines.AcceptanceDue(today),
            };
            db.SanctionComplaints.Add(complaint);
            await db.SaveChangesAsync(ct);

            Audit(userId, "SANCTION_COMPLAINT_FILED", complaint.complaint_id, new
            {
                complaint.target_type, request.TargetId, complaint.requested_outcome, complaint.requested_amount,
                attachments = attachments.Count,
            }, now);
            await WorkNotices.AddForWardAsync(db, wardId, new WorkNotice(SanctionRecords.ComplaintNotice,
                "Đơn khiếu nại mới",
                $"Hộ kinh doanh khiếu nại {title}. Xem xét thụ lý trước hết ngày {complaint.acceptance_due_on:dd/MM/yyyy} "
                    + $"({ComplaintDeadlines.AcceptanceWorkingDays} ngày làm việc, Điều 27 Luật Khiếu nại).",
                "SanctionComplaint", complaint.complaint_id), now, ct);
            await WorkNotices.AddForVendorAsync(db, vendorId, new WorkNotice(SanctionRecords.ComplaintNotice,
                "Đã gửi đơn khiếu nại",
                $"Phường đã nhận đơn khiếu nại {title} và sẽ trả lời việc thụ lý trước hết ngày {complaint.acceptance_due_on:dd/MM/yyyy}. "
                    + "Trong lúc chờ, quyết định vẫn có hiệu lực, trừ khi phường quyết định tạm đình chỉ thi hành.",
                "SanctionComplaint", complaint.complaint_id), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto(
                $"Đã gửi đơn khiếu nại. Hạn thụ lý: {complaint.acceptance_due_on:dd/MM/yyyy}.", complaint.complaint_id);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> WithdrawAsync(long vendorId, long userId, long complaintId, string? reason, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var complaint = await db.SanctionComplaints.Include(c => c.penalty)
                .SingleOrDefaultAsync(c => c.complaint_id == complaintId && c.vendor_id == vendorId, ct)
                ?? throw new NotFoundException(ComplaintMessages.ComplaintNotFound);
            if (!SanctionComplaintStatuses.IsOpen(complaint.complaint_status))
            {
                throw new ConflictException(ComplaintMessages.NotOpen);
            }

            complaint.complaint_status = SanctionComplaintStatuses.Withdrawn;
            complaint.withdrawn_at = now;
            if (complaint.penalty is { } penalty)
            {
                SanctionRecords.ResumeExecution(penalty, BusinessCalendar.Today(now));
            }

            Audit(userId, "SANCTION_COMPLAINT_WITHDRAWN", complaintId, new { reason }, now);
            await WorkNotices.AddForWardAsync(db, complaint.ward_unit_id, new WorkNotice(SanctionRecords.ComplaintNotice,
                "Hộ kinh doanh rút đơn khiếu nại",
                $"Đơn khiếu nại số {complaintId} đã được rút{(reason is null ? "" : $". Lý do: {reason}")}. Quyết định tiếp tục được thi hành.",
                "SanctionComplaint", complaintId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã rút đơn khiếu nại. Quyết định tiếp tục được thi hành.", complaintId);
        }, ct);
    }

    public async Task<ComplaintDocumentDto> VendorDocumentAsync(long vendorId, long complaintId, string kind, CancellationToken ct)
    {
        var complaint = await Complaints().AsNoTracking()
            .SingleOrDefaultAsync(c => c.complaint_id == complaintId && c.vendor_id == vendorId, ct)
            ?? throw new NotFoundException(ComplaintMessages.ComplaintNotFound);
        return await DocumentAsync(complaint, kind, ct);
    }

    // ================================================================ household: refunds

    public async Task<IReadOnlyList<PenaltyRefundDto>> ListRefundsForVendorAsync(long vendorId, CancellationToken ct) =>
        await RefundDtosAsync(db.PenaltyRefunds.AsNoTracking().Where(r => r.vendor_id == vendorId), ct);

    public async Task<ComplaintActionResultDto> SubmitRefundAccountAsync(
        long vendorId, long userId, long refundId, RefundAccountRequest request, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var refund = await VendorRefundAsync(vendorId, refundId, ct);
            if (refund.refund_status is not (PenaltyRefundStatuses.AwaitingAccount or PenaltyRefundStatuses.AwaitingOrder))
            {
                throw new ConflictException("Phường đã lập Lệnh hoàn trả theo tài khoản bạn nhập trước đó, không đổi được nữa. Liên hệ phường nếu cần.");
            }

            refund.account_holder = request.AccountHolder;
            refund.account_number = request.AccountNumber;
            refund.bank_name = request.BankName;
            refund.account_submitted_at = now;
            refund.order_due_on = ComplaintDeadlines.RefundOrderDue(BusinessCalendar.Today(now));
            refund.refund_status = PenaltyRefundStatuses.AwaitingOrder;
            Audit(userId, "PENALTY_REFUND_ACCOUNT_SUBMITTED", refundId, new { request.BankName }, now, "PenaltyRefund");
            await WorkNotices.AddForWardAsync(db, refund.ward_unit_id, new WorkNotice(SanctionRecords.RefundNotice,
                "Có khoản hoàn tiền phạt chờ lập Lệnh hoàn trả",
                $"Hộ kinh doanh đã nhập tài khoản nhận hoàn {Vnd(refund.fine_amount + refund.late_amount)}. "
                    + $"Lập Lệnh hoàn trả gửi Kho bạc trước ngày {refund.order_due_on:dd/MM/yyyy}.",
                "PenaltyRefund", refundId), now, ct, authorityOnly: true);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto(
                $"Đã lưu tài khoản nhận hoàn. Phường lập Lệnh hoàn trả trước ngày {refund.order_due_on:dd/MM/yyyy}; "
                + "Kho bạc hoàn trong 1 ngày làm việc kể từ khi nhận lệnh.", refundId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> ConfirmRefundAsync(long vendorId, long userId, long refundId, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var refund = await VendorRefundAsync(vendorId, refundId, ct);
            if (refund.refund_status is not (PenaltyRefundStatuses.Refunded or PenaltyRefundStatuses.Disputed)
                || refund.treasury_reference is null)
            {
                throw new ConflictException("Phường chưa ghi nhận Kho bạc đã hoàn khoản này.");
            }

            refund.refund_status = PenaltyRefundStatuses.Confirmed;
            refund.vendor_confirmed_at = now;
            Audit(userId, "PENALTY_REFUND_CONFIRMED", refundId, new { refund.treasury_reference }, now, "PenaltyRefund");
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Cảm ơn bạn đã xác nhận đã nhận tiền hoàn.", refundId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> DisputeRefundAsync(long vendorId, long userId, long refundId, string note, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var refund = await VendorRefundAsync(vendorId, refundId, ct);
            if (refund.refund_status != PenaltyRefundStatuses.Refunded)
            {
                throw new ConflictException("Chỉ báo chưa nhận được tiền sau khi phường ghi nhận Kho bạc đã hoàn.");
            }

            refund.refund_status = PenaltyRefundStatuses.Disputed;
            refund.disputed_at = now;
            refund.dispute_note = note;
            Audit(userId, "PENALTY_REFUND_DISPUTED", refundId, new { note }, now, "PenaltyRefund");
            await WorkNotices.AddForWardAsync(db, refund.ward_unit_id, new WorkNotice(SanctionRecords.RefundNotice,
                "Hộ kinh doanh báo chưa nhận được tiền hoàn",
                $"Khoản hoàn {Vnd(refund.fine_amount + refund.late_amount)} (chứng từ {refund.treasury_reference}): {note}. "
                    + "Đối chiếu với Kho bạc rồi ghi nhận lại chứng từ hoàn.",
                "PenaltyRefund", refundId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã báo phường. Phường sẽ đối chiếu với Kho bạc và trả lời bạn.", refundId);
        }, ct);
    }

    // ================================================================ ward: complaints

    public async Task<IReadOnlyList<ComplaintDto>> ListForWardAsync(WardActor actor, string? status, CancellationToken ct)
    {
        var query = Complaints().AsNoTracking().Where(c => c.ward_unit_id == actor.WardId);
        if (SanctionComplaintStatuses.IsValid(status))
        {
            query = query.Where(c => c.complaint_status == status);
        }

        var rows = await ToDtosAsync(await query.ToListAsync(ct), ct);
        // Open ones first, the nearest deadline first; closed ones after, newest first.
        return rows
            .OrderByDescending(c => SanctionComplaintStatuses.IsOpen(c.Status))
            .ThenBy(c => c.CurrentDueOn ?? DateOnly.MaxValue)
            .ThenByDescending(c => c.SubmittedAt)
            .ToList();
    }

    public async Task<ComplaintDto> GetForWardAsync(WardActor actor, long complaintId, CancellationToken ct)
    {
        var complaint = await Complaints().AsNoTracking()
            .SingleOrDefaultAsync(c => c.complaint_id == complaintId && c.ward_unit_id == actor.WardId, ct)
            ?? throw new NotFoundException(ComplaintMessages.ComplaintNotFound);
        return (await ToDtosAsync([complaint], ct))[0];
    }

    public async Task<ComplaintActionResultDto> DecideAcceptanceAsync(
        WardActor actor, long complaintId, ComplaintAcceptanceRequest request, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            var now = Now;
            var today = BusinessCalendar.Today(now);
            var complaint = await WardComplaintAsync(actor, complaintId, ct);
            if (complaint.complaint_status != SanctionComplaintStatuses.Submitted)
            {
                throw new ConflictException(ComplaintMessages.NotSubmitted);
            }

            complaint.accepted_by = actor.UserId;
            complaint.accepted_at = now;
            complaint.acceptance_note = request.Note;
            string body;
            if (request.Accept)
            {
                complaint.complaint_status = SanctionComplaintStatuses.Accepted;
                complaint.is_complex = request.IsComplex;
                complaint.resolution_due_on = ComplaintDeadlines.ResolutionDue(today, request.IsComplex);
                body = $"Đơn khiếu nại của bạn đã được thụ lý ngày {today:dd/MM/yyyy}. Hạn giải quyết: {complaint.resolution_due_on:dd/MM/yyyy}"
                    + $" ({(request.IsComplex ? ComplaintDeadlines.ComplexResolutionDays : ComplaintDeadlines.ResolutionDays)} ngày, Điều 28 Luật Khiếu nại). "
                    + "Phường có thể mời bạn đối thoại; bạn có quyền đưa thêm chứng cứ.";
            }
            else
            {
                complaint.complaint_status = SanctionComplaintStatuses.NotAccepted;
                body = $"Đơn khiếu nại của bạn không được thụ lý. Lý do: {request.Note}. Bạn có thể bổ sung và gửi lại đơn nếu còn thời hiệu.";
            }

            Audit(actor.UserId, request.Accept ? "SANCTION_COMPLAINT_ACCEPTED" : "SANCTION_COMPLAINT_NOT_ACCEPTED", complaintId, new
            {
                request.IsComplex, request.Note, complaint.resolution_due_on,
                late = today > complaint.acceptance_due_on,
            }, now);
            await WorkNotices.AddForVendorAsync(db, complaint.vendor_id, new WorkNotice(SanctionRecords.ComplaintNotice,
                request.Accept ? "Đơn khiếu nại đã được thụ lý" : "Đơn khiếu nại không được thụ lý", body,
                "SanctionComplaint", complaintId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto(request.Accept
                ? $"Đã thụ lý. Hạn giải quyết: {complaint.resolution_due_on:dd/MM/yyyy}."
                : "Đã ghi nhận không thụ lý và báo cho hộ kinh doanh.", complaintId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> RecordDialogueAsync(
        WardActor actor, long complaintId, ComplaintDialogueRequest request, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var complaint = await WardComplaintAsync(actor, complaintId, ct);
            if (complaint.complaint_status != SanctionComplaintStatuses.Accepted)
            {
                throw new ConflictException(ComplaintMessages.NotAccepted);
            }

            var heldAt = DateTime.SpecifyKind(request.HeldAt, DateTimeKind.Utc);
            if (heldAt > now.AddMinutes(5) || (complaint.accepted_at is { } accepted && heldAt < accepted.AddDays(-1)))
            {
                throw new DomainRuleException("Thời điểm đối thoại phải sau khi thụ lý và không ở tương lai.");
            }

            complaint.dialogue_at = heldAt;
            complaint.dialogue_minutes = request.Minutes;
            Audit(actor.UserId, "SANCTION_COMPLAINT_DIALOGUE", complaintId, new { heldAt }, now);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã ghi biên bản đối thoại.", complaintId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> SuspendExecutionAsync(
        WardActor actor, long complaintId, string decisionNumber, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            var now = Now;
            var complaint = await WardComplaintAsync(actor, complaintId, ct);
            if (complaint.complaint_status != SanctionComplaintStatuses.Accepted)
            {
                throw new ConflictException(ComplaintMessages.NotAccepted);
            }

            if (complaint.execution_suspended_at is not null)
            {
                throw new ConflictException("Quyết định đã được tạm đình chỉ thi hành rồi.");
            }

            if (complaint.penalty is not { } penalty)
            {
                throw new DomainRuleException(
                    "Tạm đình chỉ thi hành trên hệ thống chỉ áp dụng cho quyết định xử phạt. Với quyết định thu hồi, "
                    + "nếu thấy có căn cứ thì giải quyết sớm và hủy quyết định.");
            }

            if (penalty.penalty_status != PenaltyStatuses.Unpaid)
            {
                throw new DomainRuleException("Tiền phạt không còn ở trạng thái chưa nộp nên không có gì để tạm đình chỉ thi hành.");
            }

            complaint.execution_suspended_at = now;
            complaint.suspension_decision_number = decisionNumber;
            penalty.execution_suspended_on = BusinessCalendar.Today(now);
            Audit(actor.UserId, "SANCTION_EXECUTION_SUSPENDED", complaintId, new { decisionNumber, penalty.penalty_id }, now);
            await WorkNotices.AddForVendorAsync(db, complaint.vendor_id, new WorkNotice(SanctionRecords.ComplaintNotice,
                "Tạm đình chỉ thi hành quyết định xử phạt",
                $"Theo quyết định số {decisionNumber}, quyết định xử phạt{(penalty.decision_number is null ? "" : $" số {penalty.decision_number}")} "
                    + "tạm dừng thi hành trong lúc giải quyết khiếu nại: chưa phải nộp, không tính tiền chậm nộp, "
                    + "và số ngày tạm dừng không tính vào thời hạn nộp.",
                "SanctionComplaint", complaintId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã tạm đình chỉ thi hành. Hệ thống dừng nhắc nộp và dừng tính tiền chậm nộp.", complaintId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> ResolveAsync(
        WardActor actor, long complaintId, ResolveComplaintRequest request, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            var now = Now;
            var today = BusinessCalendar.Today(now);
            var complaint = await WardComplaintAsync(actor, complaintId, ct);
            if (complaint.complaint_status != SanctionComplaintStatuses.Accepted)
            {
                throw new ConflictException(ComplaintMessages.NotAccepted);
            }

            var effect = "";
            if (complaint.target_type == ComplaintTargets.Penalty)
            {
                var penaltyId = complaint.penalty_id!.Value;
                if (request.Outcome == ComplaintOutcomes.Upheld)
                {
                    if (complaint.penalty is { } penalty)
                    {
                        SanctionRecords.ResumeExecution(penalty, today);
                        effect = penalty.penalty_status == PenaltyStatuses.Unpaid
                            ? $" Quyết định xử phạt tiếp tục được thi hành; hạn nộp: {penalty.payment_due_date:dd/MM/yyyy}."
                            : "";
                    }
                }
                else
                {
                    var (message, _) = await SanctionRecords.ApplyPenaltyChangeAsync(db, penaltyId,
                        new PenaltyDecisionChange(
                            request.Outcome == ComplaintOutcomes.Annulled ? ComplaintOutcomes.Annul : ComplaintOutcomes.Amend,
                            request.AmendedAmount, request.DecisionNumber,
                            $"Giải quyết khiếu nại số {complaintId}: {request.Summary}", complaintId),
                        actor, complaint.ward_unit_id, now, ct);
                    effect = " " + message;
                }
            }
            else
            {
                if (request.Outcome == ComplaintOutcomes.Amended)
                {
                    throw new DomainRuleException("Quyết định thu hồi chỉ giữ nguyên hoặc hủy.");
                }

                if (request.Outcome == ComplaintOutcomes.Annulled)
                {
                    effect = " " + await PermitRevocationService.AnnulAsync(db, complaint.revocation_id!.Value, actor,
                        request.DecisionNumber, $"Giải quyết khiếu nại số {complaintId}: {request.Summary}", now, ct);
                }
            }

            complaint.complaint_status = SanctionComplaintStatuses.Resolved;
            complaint.outcome = request.Outcome;
            complaint.resolution_decision_number = request.DecisionNumber;
            complaint.resolution_summary = request.Summary;
            complaint.amended_amount = request.Outcome == ComplaintOutcomes.Amended ? request.AmendedAmount : null;
            complaint.resolved_by = actor.UserId;
            complaint.resolved_at = now;
            complaint.resolver_name = actor.Name;
            complaint.resolver_title = actor.SanctionAuthorityTitle;
            Audit(actor.UserId, "SANCTION_COMPLAINT_RESOLVED", complaintId, new
            {
                request.Outcome, request.DecisionNumber, request.AmendedAmount,
                late = complaint.resolution_due_on is { } due && today > due,
            }, now);
            await WorkNotices.AddForVendorAsync(db, complaint.vendor_id, new WorkNotice(SanctionRecords.ComplaintNotice,
                "Đã có quyết định giải quyết khiếu nại",
                $"Quyết định số {request.DecisionNumber}: {ComplaintOutcomes.Label(request.Outcome)}.{effect} "
                    + $"Nếu không đồng ý, trong {ComplaintDeadlines.SecondComplaintDays} ngày kể từ khi nhận quyết định này, bạn có thể "
                    + "khiếu nại lần hai đến Chủ tịch UBND thành phố hoặc khởi kiện tại Tòa án (Điều 33 Luật Khiếu nại).",
                "SanctionComplaint", complaintId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto(
                $"Đã ban hành quyết định giải quyết khiếu nại: {ComplaintOutcomes.Label(request.Outcome)}.{effect} "
                + $"Gửi quyết định cho hộ kinh doanh trong {ComplaintDeadlines.SendDecisionWorkingDays} ngày làm việc (tải tệp ở mục Văn bản).",
                complaintId);
        }, ct);
    }

    public async Task<ComplaintDocumentDto> WardDocumentAsync(WardActor actor, long complaintId, string kind, CancellationToken ct)
    {
        var complaint = await Complaints().AsNoTracking()
            .SingleOrDefaultAsync(c => c.complaint_id == complaintId && c.ward_unit_id == actor.WardId, ct)
            ?? throw new NotFoundException(ComplaintMessages.ComplaintNotFound);
        return await DocumentAsync(complaint, kind, ct);
    }

    // ================================================================ ward: refunds and corrections

    public async Task<IReadOnlyList<PenaltyRefundDto>> ListRefundsForWardAsync(WardActor actor, string? status, CancellationToken ct)
    {
        var query = db.PenaltyRefunds.AsNoTracking().Where(r => r.ward_unit_id == actor.WardId);
        if (PenaltyRefundStatuses.IsValid(status))
        {
            query = query.Where(r => r.refund_status == status);
        }

        return await RefundDtosAsync(query, ct);
    }

    public async Task<ComplaintActionResultDto> RecordRefundOrderAsync(
        WardActor actor, long refundId, RefundOrderRequest request, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            var now = Now;
            var today = BusinessCalendar.Today(now);
            var refund = await WardRefundAsync(actor, refundId, ct);
            if (refund.refund_status != PenaltyRefundStatuses.AwaitingOrder)
            {
                throw new ConflictException(refund.refund_status == PenaltyRefundStatuses.AwaitingAccount
                    ? "Hộ kinh doanh chưa nhập tài khoản nhận hoàn."
                    : "Đã ghi Lệnh hoàn trả cho khoản này.");
            }

            if (request.IssuedOn > today || request.IssuedOn < BusinessCalendar.DateOf(refund.basis_decided_at))
            {
                throw new DomainRuleException("Ngày lập Lệnh hoàn trả phải từ ngày có quyết định hủy/sửa đến hôm nay.");
            }

            refund.order_number = request.OrderNumber;
            refund.order_issued_on = request.IssuedOn;
            refund.order_recorded_by = actor.UserId;
            refund.refund_status = PenaltyRefundStatuses.OrderSent;
            Audit(actor.UserId, "PENALTY_REFUND_ORDER_ISSUED", refundId, new
            {
                request.OrderNumber, request.IssuedOn, late = refund.order_due_on is { } due && request.IssuedOn > due,
            }, now, "PenaltyRefund");
            await WorkNotices.AddForVendorAsync(db, refund.vendor_id, new WorkNotice(SanctionRecords.RefundNotice,
                "Phường đã gửi Lệnh hoàn trả tới Kho bạc",
                $"Lệnh hoàn trả số {request.OrderNumber} ngày {request.IssuedOn:dd/MM/yyyy}: hoàn {Vnd(refund.fine_amount + refund.late_amount)} "
                    + $"vào tài khoản {refund.account_number} ({refund.bank_name}). Kho bạc hoàn trong 1 ngày làm việc kể từ khi nhận lệnh.",
                "PenaltyRefund", refundId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã ghi Lệnh hoàn trả. Khi Kho bạc báo đã hoàn, ghi số chứng từ hoàn.", refundId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> RecordTreasuryRefundAsync(
        WardActor actor, long refundId, TreasuryRefundRequest request, CancellationToken ct)
    {
        return await Write(async () =>
        {
            var now = Now;
            var refund = await WardRefundAsync(actor, refundId, ct);
            if (refund.refund_status is not (PenaltyRefundStatuses.OrderSent or PenaltyRefundStatuses.Disputed))
            {
                throw new ConflictException("Chỉ ghi chứng từ hoàn sau khi đã gửi Lệnh hoàn trả (hoặc khi hộ báo chưa nhận được tiền).");
            }

            if (request.RefundedOn > BusinessCalendar.Today(now) || request.RefundedOn < refund.order_issued_on)
            {
                throw new DomainRuleException("Ngày Kho bạc hoàn phải từ ngày lập Lệnh hoàn trả đến hôm nay.");
            }

            refund.treasury_reference = request.Reference;
            refund.treasury_refunded_on = request.RefundedOn;
            refund.treasury_recorded_by = actor.UserId;
            refund.refund_status = PenaltyRefundStatuses.Refunded;
            if (refund.payment_transaction_id is { } paymentId)
            {
                var payment = await db.PaymentTransactions.SingleOrDefaultAsync(t => t.transaction_id == paymentId, ct);
                if (payment?.transaction_status == PaymentStatuses.RefundRequired)
                {
                    payment.transaction_status = PaymentStatuses.Refunded;
                }
            }

            Audit(actor.UserId, "PENALTY_REFUNDED_BY_TREASURY", refundId, new { request.Reference, request.RefundedOn }, now, "PenaltyRefund");
            await WorkNotices.AddForVendorAsync(db, refund.vendor_id, new WorkNotice(SanctionRecords.RefundNotice,
                "Kho bạc đã hoàn tiền phạt",
                $"Kho bạc đã hoàn {Vnd(refund.fine_amount + refund.late_amount)} ngày {request.RefundedOn:dd/MM/yyyy} (chứng từ {request.Reference}) "
                    + $"vào tài khoản {refund.account_number}. Kiểm tra tài khoản rồi xác nhận đã nhận, hoặc báo nếu chưa thấy tiền.",
                "PenaltyRefund", refundId), now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto("Đã ghi nhận Kho bạc đã hoàn. Chờ hộ kinh doanh xác nhận.", refundId);
        }, ct);
    }

    public async Task<ComplaintActionResultDto> CorrectPenaltyAsync(
        WardActor actor, long penaltyId, CorrectPenaltyRequest request, CancellationToken ct)
    {
        RequireAuthority(actor);
        return await Write(async () =>
        {
            if (await SanctionRecords.WardOfPenaltyAsync(db, penaltyId, ct) != actor.WardId)
            {
                throw new NotFoundException("Không tìm thấy khoản phạt này.");
            }

            if (await db.SanctionComplaints.AnyAsync(c => c.penalty_id == penaltyId
                    && (c.complaint_status == SanctionComplaintStatuses.Submitted || c.complaint_status == SanctionComplaintStatuses.Accepted), ct))
            {
                throw new ConflictException("Quyết định này đang bị khiếu nại: hủy hoặc sửa bằng quyết định giải quyết khiếu nại ở mục Khiếu nại.");
            }

            var (message, refund) = await SanctionRecords.ApplyPenaltyChangeAsync(db, penaltyId,
                new PenaltyDecisionChange(request.Change, request.NewAmount, request.DecisionNumber, request.Reason, null),
                actor, actor.WardId, Now, ct);
            await db.SaveChangesAsync(ct);
            return new ComplaintActionResultDto(message, refund?.refund_id);
        }, ct);
    }

    // ================================================================ evidence access

    public async Task<bool> BelongsToWardAsync(string fileUrl, int wardId, CancellationToken ct)
    {
        var inWard = db.Violations.Where(SanctionRecords.ViolationInWard(wardId));
        return await inWard.AnyAsync(v => v.evidence_url == fileUrl, ct)
            || await db.PermitScanLogs.AnyAsync(s => s.photo_url == fileUrl && s.permit != null
                && s.permit.contract.slot.zone.ward_unit_id == wardId, ct)
            || await db.SanctionComplaints.AnyAsync(c => c.ward_unit_id == wardId
                && c.attachment_urls != null && c.attachment_urls.Contains(fileUrl), ct);
    }

    public async Task<bool> VisibleToVendorUserAsync(string fileUrl, long userId, CancellationToken ct) =>
        await db.Violations.AnyAsync(v => v.vendor != null && v.vendor.user_id == userId
            && (v.evidence_url == fileUrl || (v.inspection_scan != null && v.inspection_scan.photo_url == fileUrl)), ct);

    // ================================================================ helpers

    private IQueryable<SanctionComplaint> Complaints() => db.SanctionComplaints
        .Include(c => c.penalty).ThenInclude(p => p!.violation).ThenInclude(v => v.violation_typeNavigation)
        .Include(c => c.penalty).ThenInclude(p => p!.violation).ThenInclude(v => v.slot)
        .Include(c => c.revocation).ThenInclude(r => r!.contract).ThenInclude(k => k.slot)
        .Include(c => c.vendor).ThenInclude(v => v.user);

    private async Task<SanctionComplaint> WardComplaintAsync(WardActor actor, long complaintId, CancellationToken ct) =>
        await db.SanctionComplaints.Include(c => c.penalty)
            .SingleOrDefaultAsync(c => c.complaint_id == complaintId && c.ward_unit_id == actor.WardId, ct)
        ?? throw new NotFoundException(ComplaintMessages.ComplaintNotFound);

    private async Task<PenaltyRefund> VendorRefundAsync(long vendorId, long refundId, CancellationToken ct) =>
        await db.PenaltyRefunds.SingleOrDefaultAsync(r => r.refund_id == refundId && r.vendor_id == vendorId, ct)
        ?? throw new NotFoundException(ComplaintMessages.RefundNotFound);

    private async Task<PenaltyRefund> WardRefundAsync(WardActor actor, long refundId, CancellationToken ct) =>
        await db.PenaltyRefunds.SingleOrDefaultAsync(r => r.refund_id == refundId && r.ward_unit_id == actor.WardId, ct)
        ?? throw new NotFoundException(ComplaintMessages.RefundNotFound);

    private static void RequireAuthority(WardActor actor)
    {
        if (actor.SanctionAuthorityTitle is null)
        {
            throw new ForbiddenException(ComplaintMessages.NeedsAuthority);
        }
    }

    private void Audit(long userId, string action, long entityId, object details, DateTime now, string entityType = "SanctionComplaint") =>
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = userId,
            action = action,
            entity_type = entityType,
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
            // UQ_SanctionComplaints_OpenPer*, UQ_PenaltyRefunds_OpenPerPenalty: two requests at once.
            throw new ConflictException("Hồ sơ vừa được người khác cập nhật. Tải lại trang rồi thử lại.");
        }
    }

    private async Task<IReadOnlyList<PenaltyRefundDto>> RefundDtosAsync(IQueryable<PenaltyRefund> query, CancellationToken ct)
    {
        var today = Today;
        var rows = await query
            .OrderByDescending(r => r.created_at)
            .Select(r => new
            {
                Refund = r,
                PenaltyDecision = r.penalty.decision_number,
                VendorName = db.Vendors.Where(v => v.vendor_id == r.vendor_id).Select(v => v.user.full_name).FirstOrDefault(),
            })
            .ToListAsync(ct);
        return rows.Select(row => ToRefundDto(row.Refund, row.PenaltyDecision, row.VendorName, today)).ToList();
    }

    private static PenaltyRefundDto ToRefundDto(PenaltyRefund r, string? penaltyDecision, string? vendorName, DateOnly today)
    {
        var next = r.refund_status switch
        {
            PenaltyRefundStatuses.AwaitingAccount => "Hộ kinh doanh nhập tài khoản ngân hàng đứng tên chủ hộ để nhận hoàn.",
            PenaltyRefundStatuses.AwaitingOrder => $"Phường lập Lệnh hoàn trả gửi Kho bạc trước ngày {r.order_due_on:dd/MM/yyyy}.",
            PenaltyRefundStatuses.OrderSent => "Kho bạc hoàn trong 1 ngày làm việc kể từ khi nhận Lệnh; phường ghi số chứng từ hoàn.",
            PenaltyRefundStatuses.Refunded => "Hộ kinh doanh kiểm tra tài khoản và xác nhận đã nhận tiền.",
            PenaltyRefundStatuses.Disputed => "Phường đối chiếu với Kho bạc và ghi nhận lại chứng từ hoàn.",
            _ => "Đã hoàn xong.",
        };
        return new PenaltyRefundDto(
            r.refund_id, r.penalty_id, r.complaint_id, penaltyDecision, r.basis_decision_number, r.basis_decided_at,
            r.fine_amount, r.late_amount, r.fine_amount + r.late_amount, r.refund_status,
            PenaltyRefundStatuses.Label(r.refund_status),
            r.account_holder, r.account_number, r.bank_name, r.account_submitted_at,
            r.order_due_on, r.order_number, r.order_issued_on, r.treasury_reference, r.treasury_refunded_on,
            r.vendor_confirmed_at, r.disputed_at, r.dispute_note, r.created_at, vendorName,
            r.refund_status == PenaltyRefundStatuses.AwaitingOrder && r.order_due_on is { } due && today > due,
            next);
    }

    private async Task<IReadOnlyList<ComplaintDto>> ToDtosAsync(IReadOnlyList<SanctionComplaint> complaints, CancellationToken ct)
    {
        var today = Today;
        var ids = complaints.Select(c => c.complaint_id).ToList();
        var refunds = await db.PenaltyRefunds.AsNoTracking()
            .Where(r => r.complaint_id != null && ids.Contains(r.complaint_id.Value))
            .ToListAsync(ct);
        return complaints.Select(c =>
        {
            var refund = refunds.Where(r => r.complaint_id == c.complaint_id).MaxBy(r => r.refund_id);
            var due = c.complaint_status switch
            {
                SanctionComplaintStatuses.Submitted => c.acceptance_due_on,
                SanctionComplaintStatuses.Accepted => c.resolution_due_on,
                _ => (DateOnly?)null,
            };
            var daysLeft = due is { } d ? ComplaintDeadlines.DaysLeft(d, today) : (int?)null;
            var penalty = c.penalty;
            var title = penalty is not null
                ? $"Quyết định xử phạt{(penalty.decision_number is null ? "" : $" số {penalty.decision_number}")}: "
                  + (penalty.violation.violation_typeNavigation?.description ?? penalty.violation.violation_type)
                : $"Quyết định thu hồi ô {c.revocation?.contract.slot.slot_code} số {c.revocation?.decision_number}";
            var next = c.complaint_status switch
            {
                SanctionComplaintStatuses.Submitted => $"Phường xem xét thụ lý trước hết ngày {c.acceptance_due_on:dd/MM/yyyy}.",
                SanctionComplaintStatuses.Accepted => $"Phường xác minh, đối thoại và ra quyết định giải quyết trước hết ngày {c.resolution_due_on:dd/MM/yyyy}.",
                SanctionComplaintStatuses.NotAccepted => "Đơn không được thụ lý. Có thể bổ sung và gửi lại nếu còn thời hiệu.",
                SanctionComplaintStatuses.Withdrawn => "Đơn đã rút.",
                _ => refund is not null && refund.refund_status != PenaltyRefundStatuses.Confirmed
                    ? ToRefundDto(refund, penalty?.decision_number, null, today).NextStep
                    : "Đã giải quyết lần đầu. Nếu không đồng ý: khiếu nại lần hai đến Chủ tịch UBND thành phố hoặc khởi kiện, trong 30 ngày.",
            };
            return new ComplaintDto(
                c.complaint_id, c.target_type, c.penalty_id, c.revocation_id, penalty?.violation_id,
                title, penalty?.decision_number ?? c.revocation?.decision_number,
                penalty is null || penalty.sanction_form == SanctionForms.Warning ? null : penalty.amount_before_relief ?? penalty.amount,
                c.decision_date, c.complaint_status, c.content, c.requested_outcome, c.requested_amount,
                Attachments(c.attachment_urls), c.submitted_at, c.acceptance_due_on, c.accepted_at, c.acceptance_note,
                c.is_complex, c.resolution_due_on, c.dialogue_at, c.dialogue_minutes, c.execution_suspended_at,
                c.suspension_decision_number, c.outcome, c.resolution_decision_number, c.resolution_summary,
                c.amended_amount, c.resolved_at, c.resolver_name, c.resolver_title, c.withdrawn_at,
                c.vendor?.user?.full_name,
                penalty?.violation.slot?.slot_code ?? c.revocation?.contract.slot.slot_code,
                due, daysLeft, daysLeft < 0, next,
                refund is null ? null : ToRefundDto(refund, penalty?.decision_number, c.vendor?.user?.full_name, today));
        }).ToList();
    }

    private static IReadOnlyList<string> Attachments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<ComplaintDocumentDto> DocumentAsync(SanctionComplaint c, string kind, CancellationToken ct)
    {
        var wardName = await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == c.ward_unit_id).Select(u => u.unit_name).SingleOrDefaultAsync(ct) ?? "UBND Phường";
        var dto = (await ToDtosAsync([c], ct))[0];
        var vendorAddress = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.vendor_id == c.vendor_id)
            .OrderByDescending(r => r.registration_id)
            .Select(r => new { r.contact_address, r.permanent_address, r.display_name, r.id_number, r.id_issued_date, r.id_issued_place })
            .FirstOrDefaultAsync(ct);
        var acceptor = c.accepted_by is { } acceptorId
            ? await db.UserAccounts.AsNoTracking().Where(u => u.user_id == acceptorId)
                .Select(u => new { u.full_name, u.sanction_authority_title }).SingleOrDefaultAsync(ct)
            : null;
        var form = new ComplaintDocuments.ComplaintForm(wardName, dto,
            vendorAddress?.contact_address ?? vendorAddress?.permanent_address, vendorAddress?.display_name,
            vendorAddress?.id_number, vendorAddress?.id_issued_date, vendorAddress?.id_issued_place,
            acceptor?.full_name, acceptor?.sanction_authority_title);
        return kind switch
        {
            ComplaintDocumentKinds.Application => new ComplaintDocumentDto(
                ComplaintDocuments.Application(form), $"DonKhieuNai_{c.complaint_id}.docx"),
            ComplaintDocumentKinds.Acceptance when c.accepted_at is not null => new ComplaintDocumentDto(
                ComplaintDocuments.Acceptance(form), $"ThongBaoThuLy_{c.complaint_id}.docx"),
            ComplaintDocumentKinds.Resolution when c.complaint_status == SanctionComplaintStatuses.Resolved => new ComplaintDocumentDto(
                ComplaintDocuments.Resolution(form), $"QD_GiaiQuyetKhieuNai_{c.complaint_id}.docx"),
            _ => throw new NotFoundException("Văn bản này chưa có ở bước hiện tại của đơn."),
        };
    }
}
