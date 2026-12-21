using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.RegistrationChanges;
using StreetBiz.Application.Features.TaxRegistration;
using StreetBiz.Application.Features.VendorLevels;
using StreetBiz.Application.Features.VendorRegistration;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services.Documents;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentModel;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Bước 9: the procedures after the certificate (Mẫu số 2–6, Thông tư 68/2025) on the ward's Bước 5
/// steps. Notices (suspend, resume, terminate) take effect at reception; a change or a re-issue is
/// reviewed and decided; stopping a procedure takes effect when filed.
/// </summary>
public sealed class RegistrationChangeService(
    StreetBizDbContext db,
    IVendorContext vendors,
    ICurrentUser currentUser,
    IWardActorContext actors,
    TimeProvider clock,
    IRegistrationOfficialDocuments? officialDocuments = null,
    IVendorLevelService? vendorLevels = null) : IRegistrationChangeService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private DateOnly Today => BusinessCalendar.Today(Now);

    /// <summary>What a request stores: the changes as filed (old and new) and the notice's dates and reason.</summary>
    private sealed record Payload(
        IReadOnlyList<FieldChangeDto>? Changes,
        ChangeInput? Input,
        DateOnly? FromDate,
        DateOnly? ToDate,
        string? Reason,
        long? TargetChangeRequestId);

    #region Vendor
    public async Task<IReadOnlyList<ChangeRequestDto>> ListMineAsync(long registrationId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        var ids = await db.RegistrationChangeRequests.AsNoTracking()
            .Where(r => r.registration_id == registrationId).OrderByDescending(r => r.id).Select(r => r.id).ToListAsync(ct);
        var list = new List<ChangeRequestDto>();
        foreach (var id in ids)
        {
            list.Add(await DtoAsync(id, null, ct));
        }
        return list;
    }

    public async Task<ChangeRequestDto> FileAsync(long registrationId, FileChangeRequest request, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        var userId = currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);
        var kind = (request.Kind ?? "").Trim().ToUpperInvariant();
        if (!ChangeKinds.All.Contains(kind))
        {
            throw new DomainRuleException("Loại thủ tục không hợp lệ.");
        }
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Include(r => r.vendor).ThenInclude(v => v.user)
            .Include(r => r.HouseholdMembers)
            .SingleAsync(r => r.registration_id == registrationId, ct);
        if (kind != ChangeKinds.WithdrawProcedure && await db.RegistrationChangeRequests.AsNoTracking().AnyAsync(r =>
                r.registration_id == registrationId && r.kind == kind
                && (r.status == ChangeStatuses.Submitted || r.status == ChangeStatuses.Received || r.status == ChangeStatuses.PendingApproval), ct))
        {
            throw new ConflictException(ChangeMessages.OpenAlready);
        }

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        var ward = reg.ward_unit_id;
        Payload payload;
        switch (kind)
        {
            case ChangeKinds.Change:
                RequireStatus(reg, RegistrationStatuses.Approved);
                var (changes, newWard) = await ChangesAsync(reg, request.Change ?? new ChangeInput(), ct);
                ward = newWard ?? ward;
                payload = new Payload(changes, request.Change, null, null, reason, null);
                break;
            case ChangeKinds.Suspend:
                RequireStatus(reg, RegistrationStatuses.Approved);
                if (request.FromDate is not { } from || request.ToDate is not { } to || from < Today || to < from)
                {
                    throw new DomainRuleException(ChangeMessages.SuspendDates);
                }
                payload = new Payload(null, null, from, to, RequireReason(reason), null);
                break;
            case ChangeKinds.Resume:
                if (reg.registration_status != RegistrationStatuses.Suspended && reg.suspended_from is null)
                {
                    throw new DomainRuleException(ChangeMessages.NeedsSuspended);
                }
                payload = new Payload(null, null, request.FromDate ?? Today, null, reason, null);
                break;
            case ChangeKinds.Terminate:
                RequireStatus(reg, RegistrationStatuses.Approved, RegistrationStatuses.Suspended);
                await EnsureCanTerminateAsync(reg.vendor_id, ct);
                payload = new Payload(null, null, request.FromDate ?? Today, null, RequireReason(reason), null);
                break;
            case ChangeKinds.Reissue:
                RequireStatus(reg, RegistrationStatuses.Approved, RegistrationStatuses.Suspended);
                payload = new Payload(null, null, null, null, RequireReason(reason), null);
                break;
            default:
                payload = new Payload(null, null, null, null, reason, request.TargetChangeRequestId);
                break;
        }

        var now = Now;
        var row = new RegistrationChangeRequest
        {
            registration_id = registrationId,
            kind = kind,
            payload = JsonSerializer.Serialize(payload, Json),
            status = ChangeStatuses.Submitted,
            ward_unit_id = ward,
            requested_by = userId,
            created_at = now,
        };
        db.RegistrationChangeRequests.Add(row);
        await db.SaveChangesAsync(ct);

        if (kind == ChangeKinds.WithdrawProcedure)
        {
            await WithdrawProcedureAsync(row, reg, request.TargetChangeRequestId, ct);
        }
        else
        {
            await NotifyWardAsync(row, reg, ct);
        }
        return await DtoAsync(row.id, null, ct);
    }

    public async Task<GeneratedForm> VendorFormAsync(long registrationId, long requestId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        var row = await db.RegistrationChangeRequests.AsNoTracking()
            .SingleOrDefaultAsync(r => r.id == requestId && r.registration_id == registrationId, ct)
            ?? throw new NotFoundException(ChangeMessages.NotFound);
        return await FormAsync(row, ct);
    }

    public async Task<IReadOnlyList<RegistrationHistoryDto>> VendorHistoryAsync(long registrationId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        return await HistoryAsync(registrationId, ct);
    }
    #endregion

    #region Ward
    public async Task<IReadOnlyList<ChangeRequestDto>> WardListAsync(bool open, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        string[] openStatuses = [ChangeStatuses.Submitted, ChangeStatuses.Received, ChangeStatuses.PendingApproval];
        var ids = await db.RegistrationChangeRequests.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && openStatuses.Contains(r.status) == open)
            .OrderBy(r => r.created_at).Select(r => r.id).Take(200).ToListAsync(ct);
        var list = new List<ChangeRequestDto>();
        foreach (var id in ids)
        {
            list.Add(await DtoAsync(id, actor, ct));
        }
        return list;
    }

    public async Task<ChangeRequestDto> WardGetAsync(long requestId, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        await LoadForWardAsync(actor, requestId, ct);
        return await DtoAsync(requestId, actor, ct);
    }

    public async Task<ChangeRequestDto> ReceiveAsync(long requestId, ReceiveChangeRequest request, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        RequireFunction(await WardComplianceService.FunctionsOfAsync(db, actor.UserId, ct), WardFunctions.Reception,
            RegistrationWorkflowMessages.NeedsReception);
        var row = await LoadForWardAsync(actor, requestId, ct);
        RequireRequestStatus(row, ChangeStatuses.Submitted);
        var now = Now;

        if (!request.Complete)
        {
            var reason = RequireReason(request.Reason);
            await MoveAsync(row, ChangeStatuses.Submitted, ChangeStatuses.Rejected, new ChangeDecisionStamp(now, actor.UserId, reason), ct);
            AddStep(row, ReviewSteps.Reception, actor.UserId, ReviewOutcomes.Incomplete, reason, now);
            await NotifyVendorAsync(row, $"{ChangeKinds.Label(row.kind)}: chưa được tiếp nhận", reason, ct);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(row.id, actor, ct);
        }

        if (row.kind == ChangeKinds.Terminate)
        {
            var vendorId = await db.BusinessRegistrations.AsNoTracking()
                .Where(r => r.registration_id == row.registration_id).Select(r => r.vendor_id).SingleAsync(ct);
            await EnsureCanTerminateAsync(vendorId, ct);
        }

        await db.ExecuteInTransactionAsync(async transaction =>
        {
            var today = BusinessCalendar.Today(now);
            var sequence = await RegistrationReception.NextSequenceAsync(db, row.ward_unit_id, today, ct);
            var receipt = HkdProcedure.ReceiptNumber(row.ward_unit_id, today, sequence) + "/TĐ";
            var notice = ChangeKinds.IsNotice(row.kind);
            DateOnly? due = notice ? null : HkdProcedure.DueDate(today, ChangeKinds.ProcessingDays(row.kind));
            var moved = await db.RegistrationChangeRequests
                .Where(r => r.id == row.id && r.status == ChangeStatuses.Submitted)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.status, notice ? ChangeStatuses.Recorded : ChangeStatuses.Received)
                    .SetProperty(r => r.receipt_number, receipt)
                    .SetProperty(r => r.due_date, due)
                    .SetProperty(r => r.received_at, now)
                    .SetProperty(r => r.decided_at, notice ? now : null)
                    .SetProperty(r => r.decided_by, notice ? actor.UserId : null), ct);
            if (moved != 1)
            {
                throw new ConflictException(ChangeMessages.StatusChanged);
            }
            AddStep(row, ReviewSteps.Reception, actor.UserId, ReviewOutcomes.Complete, request.Reason?.Trim(), now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.ReadCommitted, ct);

        if (ChangeKinds.IsNotice(row.kind))
        {
            await ApplyNoticeAsync(row, actor.UserId, ct);
        }
        else
        {
            await NotifyVendorAsync(row, $"Đã tiếp nhận: {ChangeKinds.Label(row.kind)}", "Phường đã tiếp nhận và đang xử lý yêu cầu.", ct);
            await db.SaveChangesAsync(ct);
        }
        return await DtoAsync(row.id, actor, ct);
    }

    public async Task<ChangeRequestDto> OpinionAsync(long requestId, ChangeOpinionRequest request, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        RequireFunction(await WardComplianceService.FunctionsOfAsync(db, actor.UserId, ct), WardFunctions.Specialist,
            RegistrationWorkflowMessages.NeedsSpecialist);
        var row = await LoadForWardAsync(actor, requestId, ct);
        if (!ChangeKinds.IsDecided(row.kind))
        {
            throw new DomainRuleException(ChangeMessages.NotDecided);
        }
        RequireRequestStatus(row, ChangeStatuses.Received);
        var opinion = Verdict(request.Opinion);
        var now = Now;
        await MoveAsync(row, ChangeStatuses.Received, ChangeStatuses.PendingApproval, null, ct);
        AddStep(row, ReviewSteps.Review, actor.UserId, opinion, RequireReason(request.Reason), now);
        await db.SaveChangesAsync(ct);
        return await DtoAsync(row.id, actor, ct);
    }

    public async Task<ChangeRequestDto> DecideAsync(long requestId, ChangeDecisionRequest request, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        RequireFunction(await WardComplianceService.FunctionsOfAsync(db, actor.UserId, ct), WardFunctions.Approver,
            RegistrationWorkflowMessages.NeedsApprover);
        var row = await LoadForWardAsync(actor, requestId, ct);
        RequireRequestStatus(row, ChangeStatuses.PendingApproval);
        var decision = Verdict(request.Decision);
        var reason = RequireReason(request.Reason);

        // Segregation of duties, as for a registration: the reviewer does not decide while the
        // ward has another officer who can.
        var reviewer = await db.RegistrationReviews.AsNoTracking()
            .Where(r => r.change_request_id == row.id && r.step == ReviewSteps.Review)
            .OrderByDescending(r => r.review_id).Select(r => (long?)r.officer_id).FirstOrDefaultAsync(ct);
        if (reviewer == actor.UserId && await OtherDecidersAsync(actor, ct))
        {
            throw new ForbiddenException(ChangeMessages.SelfApproval);
        }

        var now = Now;
        var next = decision == ReviewOutcomes.Approve ? ChangeStatuses.Approved : ChangeStatuses.Rejected;
        await MoveAsync(row, ChangeStatuses.PendingApproval, next, new ChangeDecisionStamp(now, actor.UserId, reason), ct);
        AddStep(row, ReviewSteps.Decision, actor.UserId, decision, reason, now);
        await db.SaveChangesAsync(ct);

        if (next == ChangeStatuses.Approved)
        {
            if (row.kind == ChangeKinds.Change)
            {
                await ApplyChangeAsync(row, actor.UserId, ct);
            }
            else
            {
                await db.BusinessRegistrations.Where(r => r.registration_id == row.registration_id)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(r => r.certificate_reissue_count, r => r.certificate_reissue_count + 1)
                        .SetProperty(r => r.updated_at, now), ct);
            }
            await IssueCertificateAsync(row.registration_id, ct);
        }
        await NotifyVendorAsync(row,
            next == ChangeStatuses.Approved ? $"Đã duyệt: {ChangeKinds.Label(row.kind)}" : $"Không chấp thuận: {ChangeKinds.Label(row.kind)}",
            next == ChangeStatuses.Approved ? "Giấy chứng nhận mới có trong mục Văn bản của hồ sơ." : reason, ct);
        await db.SaveChangesAsync(ct);
        return await DtoAsync(row.id, actor, ct);
    }

    public async Task<GeneratedForm> WardFormAsync(long requestId, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        return await FormAsync(await LoadForWardAsync(actor, requestId, ct), ct);
    }

    public async Task<IReadOnlyList<RegistrationHistoryDto>> WardHistoryAsync(long registrationId, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var inWard = await db.BusinessRegistrations.AsNoTracking().AnyAsync(r => r.registration_id == registrationId && r.ward_unit_id == actor.WardId, ct)
            || await db.RegistrationChangeRequests.AsNoTracking().AnyAsync(r => r.registration_id == registrationId && r.ward_unit_id == actor.WardId, ct);
        if (!inWard)
        {
            throw new NotFoundException(ChangeMessages.NotFound);
        }
        return await HistoryAsync(registrationId, ct);
    }
    #endregion

    #region Applying
    /// <summary>Suspend, resume, terminate: what the ward recorded takes effect.</summary>
    private async Task ApplyNoticeAsync(RegistrationChangeRequest row, long actorId, CancellationToken ct)
    {
        var p = Read(row);
        var now = Now;
        var reg = await db.BusinessRegistrations.SingleAsync(r => r.registration_id == row.registration_id, ct);
        string title;
        switch (row.kind)
        {
            case ChangeKinds.Suspend:
                reg.suspended_from = p.FromDate;
                reg.suspended_to = p.ToDate;
                if (p.FromDate <= Today && reg.registration_status == RegistrationStatuses.Approved)
                {
                    reg.registration_status = RegistrationStatuses.Suspended;
                }
                title = $"Đã ghi nhận tạm ngừng kinh doanh từ {p.FromDate:dd/MM/yyyy} đến {p.ToDate:dd/MM/yyyy}";
                break;
            case ChangeKinds.Resume:
                reg.registration_status = reg.registration_status == RegistrationStatuses.Suspended
                    ? RegistrationStatuses.Approved
                    : reg.registration_status;
                reg.suspended_from = null;
                reg.suspended_to = null;
                title = "Đã ghi nhận tiếp tục kinh doanh trước thời hạn";
                break;
            default:
                reg.registration_status = RegistrationStatuses.Terminated;
                reg.terminated_at = now;
                await db.BusinessLocations.Where(l => l.registration_id == reg.registration_id
                        && (l.location_status == "ACTIVE" || l.location_status == "PENDING"))
                    .ExecuteUpdateAsync(set => set.SetProperty(l => l.location_status, "CLOSED"), ct);
                title = "Đã ghi nhận chấm dứt hoạt động hộ kinh doanh";
                break;
        }
        reg.updated_at = now;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actorId,
            action = $"REGISTRATION_{row.kind}",
            entity_type = "BusinessRegistration",
            entity_id = reg.registration_id,
            details = $"Yêu cầu #{row.id} ({ChangeKinds.Form(row.kind)}). {p.Reason}",
            created_at = now,
        });
        await NotifyVendorAsync(row, title, p.Reason ?? ChangeKinds.Label(row.kind), ct);
        await db.SaveChangesAsync(ct);
        if (row.kind == ChangeKinds.Terminate)
        {
            // BR-06: an ended household no longer holds its members' identification numbers.
            await IdentityClaims.SyncAsync(db, reg.registration_id, ct);
        }
        await RecalculateAsync(reg.vendor_id, "REGISTRATION_" + row.kind, actorId, ct);
    }

    /// <summary>Mẫu số 2 approved: the old content into RegistrationHistory, the new one on the record.</summary>
    private async Task ApplyChangeAsync(RegistrationChangeRequest row, long actorId, CancellationToken ct)
    {
        var p = Read(row);
        var input = p.Input ?? new ChangeInput();
        var now = Now;
        var reg = await db.BusinessRegistrations
            .Include(r => r.vendor).ThenInclude(v => v.user)
            .Include(r => r.HouseholdMembers)
            .SingleAsync(r => r.registration_id == row.registration_id, ct);
        var version = (await db.RegistrationHistories.Where(h => h.registration_id == reg.registration_id)
            .MaxAsync(h => (int?)h.version, ct) ?? 0) + 1;
        db.RegistrationHistories.Add(new RegistrationHistory
        {
            registration_id = reg.registration_id,
            change_request_id = row.id,
            version = version,
            snapshot = JsonSerializer.Serialize(Snapshot(reg), Json),
            created_by = actorId,
            created_at = now,
        });

        var fields = (p.Changes ?? []).Select(c => c.Field).ToHashSet();
        if (fields.Contains(ChangeFields.Name) && input.Name is { } name)
        {
            reg.display_name = HouseholdBusinessName.Tidy(name);
            reg.household_business_name = HouseholdBusinessName.Normalize(name);
        }
        if (fields.Contains(ChangeFields.Address) && input.Address is { } address)
        {
            reg.declared_address = address.Trim();
        }
        if (fields.Contains(ChangeFields.Ward) && input.WardUnitId is { } ward)
        {
            reg.ward_unit_id = ward;
        }
        if (fields.Contains(ChangeFields.Address) || fields.Contains(ChangeFields.Ward))
        {
            await db.BusinessLocations.Where(l => l.registration_id == reg.registration_id && l.is_head_office)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(l => l.address, l => reg.declared_address ?? l.address)
                    .SetProperty(l => l.ward_unit_id, reg.ward_unit_id), ct);
        }
        if (fields.Contains(ChangeFields.BusinessLine) && input.BusinessLine is { } line)
        {
            reg.business_line = line.Trim();
            reg.business_line_code = string.IsNullOrWhiteSpace(input.BusinessLineCode) ? reg.business_line_code : input.BusinessLineCode.Trim();
        }
        if (fields.Contains(ChangeFields.Capital) && input.CapitalAmount is { } capital)
        {
            reg.capital_amount = capital;
        }
        if (fields.Contains(ChangeFields.Owner))
        {
            reg.owner_name = string.IsNullOrWhiteSpace(input.OwnerName) ? reg.owner_name : input.OwnerName.Trim();
            reg.id_number = string.IsNullOrWhiteSpace(input.OwnerIdNumber) ? reg.id_number : input.OwnerIdNumber.Trim();
        }
        if (fields.Contains(ChangeFields.Members) && input.Members is { } members)
        {
            db.BusinessRegistrationHouseholdMembers.RemoveRange(reg.HouseholdMembers.Where(m => !m.is_owner));
            foreach (var m in members)
            {
                db.BusinessRegistrationHouseholdMembers.Add(new BusinessRegistrationHouseholdMember
                {
                    registration_id = reg.registration_id,
                    full_name = m.FullName.Trim(),
                    id_number = string.IsNullOrWhiteSpace(m.IdNumber) ? null : m.IdNumber.Trim(),
                    relationship_to_owner = m.RelationshipToOwner?.Trim(),
                    date_of_birth = m.DateOfBirth,
                    is_owner = false,
                    created_at = now,
                });
            }
        }
        reg.certificate_change_count++;
        reg.certificate_changed_at = now;
        reg.updated_at = now;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actorId,
            action = "REGISTRATION_CHANGED",
            entity_type = "BusinessRegistration",
            entity_id = reg.registration_id,
            details = string.Join("; ", (p.Changes ?? []).Select(c => $"{c.Label}: {c.OldValue} → {c.NewValue}")),
            created_at = now,
        });
        await db.SaveChangesAsync(ct);
        if (fields.Contains(ChangeFields.Owner) || fields.Contains(ChangeFields.Members))
        {
            await IdentityClaims.SyncAsync(db, reg.registration_id, ct);
        }
    }

    /// <summary>Mẫu số 6: stops a procedure not yet decided -- the registration itself, or a request.</summary>
    private async Task WithdrawProcedureAsync(RegistrationChangeRequest row, BusinessRegistration reg, long? targetId, CancellationToken ct)
    {
        var now = Now;
        int moved;
        if (targetId is { } target)
        {
            moved = await db.RegistrationChangeRequests
                .Where(r => r.id == target && r.registration_id == reg.registration_id && r.kind != ChangeKinds.WithdrawProcedure
                    && (r.status == ChangeStatuses.Submitted || r.status == ChangeStatuses.Received || r.status == ChangeStatuses.PendingApproval))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.status, ChangeStatuses.Withdrawn)
                    .SetProperty(r => r.decided_at, now)
                    .SetProperty(r => r.decision_reason, "Người nộp đề nghị dừng thủ tục (Mẫu số 6)."), ct);
        }
        else
        {
            string[] undecided =
            [
                RegistrationStatuses.Submitted, RegistrationStatuses.Received, RegistrationStatuses.UnderReview,
                RegistrationStatuses.PendingApproval, RegistrationStatuses.MoreInformationRequired,
            ];
            moved = await db.BusinessRegistrations
                .Where(r => r.registration_id == reg.registration_id && undecided.Contains(r.registration_status))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.registration_status, RegistrationStatuses.Withdrawn)
                    .SetProperty(r => r.updated_at, now), ct);
        }
        if (moved != 1)
        {
            db.RegistrationChangeRequests.Remove(row);
            await db.SaveChangesAsync(ct);
            throw new DomainRuleException(ChangeMessages.NothingToWithdraw);
        }

        await db.RegistrationChangeRequests.Where(r => r.id == row.id)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.status, ChangeStatuses.Recorded).SetProperty(r => r.decided_at, now), ct);
        if (targetId is null)
        {
            await IdentityClaims.SyncAsync(db, reg.registration_id, ct);
        }
        await NotifyWardAsync(row, reg, ct);
    }

    /// <summary>HKD-14: no slot still rented, no slot fee still owed.</summary>
    private async Task EnsureCanTerminateAsync(long vendorId, CancellationToken ct)
    {
        var today = Today;
        if (await db.RentalContracts.AsNoTracking().AnyAsync(c => c.vendor_id == vendorId
                && (c.contract_status == "ACTIVE" || c.contract_status == "SUSPENDED") && c.end_date >= today, ct))
        {
            throw new DomainRuleException(ChangeMessages.HasActiveRental);
        }
        if (await db.FeeScheduleItems.AsNoTracking().AnyAsync(i => i.fee_schedule.contract.vendor_id == vendorId
                && (i.item_status == "OVERDUE" || (i.item_status == "PENDING" && i.due_date < today)), ct))
        {
            throw new DomainRuleException(ChangeMessages.HasFeeDebt);
        }
    }

    private async Task<(IReadOnlyList<FieldChangeDto> Changes, int? NewWard)> ChangesAsync(BusinessRegistration reg, ChangeInput input, CancellationToken ct)
    {
        var changes = new List<FieldChangeDto>();
        void Add(string field, string? old, string? value)
        {
            if (value is not null && !string.Equals(old?.Trim(), value.Trim(), StringComparison.Ordinal))
            {
                changes.Add(new FieldChangeDto(field, ChangeFields.Label(field), old, value.Trim()));
            }
        }

        Add(ChangeFields.Name, reg.household_business_name ?? reg.display_name,
            string.IsNullOrWhiteSpace(input.Name) ? null : HouseholdBusinessName.Normalize(input.Name));
        Add(ChangeFields.Address, reg.declared_address, string.IsNullOrWhiteSpace(input.Address) ? null : input.Address);
        int? newWard = null;
        if (input.WardUnitId is { } ward && ward != reg.ward_unit_id)
        {
            var wardName = await db.AdministrativeUnits.AsNoTracking()
                .Where(u => u.unit_id == ward && u.unit_type == "WARD").Select(u => u.unit_name).SingleOrDefaultAsync(ct)
                ?? throw new DomainRuleException(ChangeMessages.WardNotFound);
            var oldName = await db.AdministrativeUnits.AsNoTracking()
                .Where(u => u.unit_id == reg.ward_unit_id).Select(u => u.unit_name).SingleOrDefaultAsync(ct);
            changes.Add(new FieldChangeDto(ChangeFields.Ward, ChangeFields.Label(ChangeFields.Ward), oldName, wardName));
            newWard = ward;
        }
        Add(ChangeFields.BusinessLine, reg.business_line, string.IsNullOrWhiteSpace(input.BusinessLine) ? null : input.BusinessLine);
        if (input.CapitalAmount is { } capital && capital != reg.capital_amount)
        {
            changes.Add(new FieldChangeDto(ChangeFields.Capital, ChangeFields.Label(ChangeFields.Capital),
                reg.capital_amount?.ToString("N0", Vi), capital.ToString("N0", Vi)));
        }
        var ownerOld = $"{reg.owner_name ?? reg.vendor?.user?.full_name} ({reg.id_number})";
        if (!string.IsNullOrWhiteSpace(input.OwnerName) || !string.IsNullOrWhiteSpace(input.OwnerIdNumber))
        {
            var ownerNew = $"{(string.IsNullOrWhiteSpace(input.OwnerName) ? reg.owner_name ?? reg.vendor?.user?.full_name : input.OwnerName.Trim())} "
                + $"({(string.IsNullOrWhiteSpace(input.OwnerIdNumber) ? reg.id_number : input.OwnerIdNumber.Trim())})";
            Add(ChangeFields.Owner, ownerOld, ownerNew);
        }
        if (input.Members is { } members)
        {
            static string Join(IEnumerable<string> names) => string.Join(", ", names);
            Add(ChangeFields.Members, Join(reg.HouseholdMembers.Where(m => !m.is_owner).Select(m => m.full_name)),
                Join(members.Select(m => m.FullName.Trim())));
        }
        if (changes.Count == 0)
        {
            throw new DomainRuleException(ChangeMessages.NothingChanged);
        }

        if (changes.Any(c => c.Field is ChangeFields.Owner or ChangeFields.Members))
        {
            // A new household head or new members need the household's new minutes or authorisation.
            var issued = reg.certificate_issued_at ?? DateTime.MinValue;
            var ok = input.AuthorizationEvidenceId is { } evidenceId && await db.RegistrationEvidences.AsNoTracking().AnyAsync(e =>
                e.evidence_id == evidenceId && e.registration_id == reg.registration_id
                && (e.evidence_type == EvidenceTypes.HouseholdAuthorization || e.evidence_type == EvidenceTypes.HouseholdMeetingMinutes)
                && e.uploaded_at >= issued, ct);
            if (!ok)
            {
                throw new DomainRuleException(ChangeMessages.OwnerNeedsAuthorization);
            }
        }
        return (changes, newWard);
    }

    private static object Snapshot(BusinessRegistration r) => new
    {
        r.display_name,
        r.household_business_name,
        r.declared_address,
        r.ward_unit_id,
        r.business_line,
        r.business_line_code,
        r.capital_amount,
        owner_name = r.owner_name ?? r.vendor?.user?.full_name,
        r.id_number,
        members = r.HouseholdMembers.Where(m => !m.is_owner)
            .Select(m => new { m.full_name, m.id_number, m.relationship_to_owner }).ToList(),
        r.household_business_code,
        r.certificate_number,
        r.certificate_change_count,
    };
    #endregion

    #region Helpers
    private async Task IssueCertificateAsync(long registrationId, CancellationToken ct)
    {
        if (officialDocuments is null)
        {
            return;
        }
        try
        {
            await officialDocuments.IssueAsync(registrationId, RegistrationDocumentKinds.Certificate, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The decision stands; the officer can issue the document again from the file.
            db.ChangeTracker.Clear();
        }
    }

    private async Task RecalculateAsync(long vendorId, string reason, long actorId, CancellationToken ct)
    {
        if (vendorLevels is not null)
        {
            await vendorLevels.RecalculateAsync(vendorId, reason, actorId, ct);
        }
    }

    private async Task MoveAsync(
        RegistrationChangeRequest row,
        string from,
        string to,
        ChangeDecisionStamp? decision,
        CancellationToken ct)
    {
        // EF can only translate SetProperty chains written out in the expression itself, so the
        // two shapes are spelled out rather than composed through a delegate.
        var query = db.RegistrationChangeRequests.Where(r => r.id == row.id && r.status == from);
        var moved = decision is { } d
            ? await query.ExecuteUpdateAsync(set => set
                .SetProperty(r => r.status, to)
                .SetProperty(r => r.decided_at, d.At)
                .SetProperty(r => r.decided_by, d.By)
                .SetProperty(r => r.decision_reason, d.Reason), ct)
            : await query.ExecuteUpdateAsync(set => set.SetProperty(r => r.status, to), ct);
        if (moved != 1)
        {
            throw new ConflictException(ChangeMessages.StatusChanged);
        }
        row.status = to;
        if (decision is { } stamp)
        {
            row.decided_at = stamp.At;
            row.decided_by = stamp.By;
            row.decision_reason = stamp.Reason;
        }
    }

    private sealed record ChangeDecisionStamp(DateTime? At, long? By, string? Reason);

    private void AddStep(RegistrationChangeRequest row, string step, long officerId, string outcome, string? opinion, DateTime now) =>
        db.RegistrationReviews.Add(new RegistrationReview
        {
            registration_id = row.registration_id,
            change_request_id = row.id,
            step = step,
            officer_id = officerId,
            outcome = outcome,
            opinion = opinion,
            created_at = now,
        });

    private async Task<bool> OtherDecidersAsync(WardActor actor, CancellationToken ct)
    {
        var others = await db.UserAccounts.AsNoTracking()
            .Where(u => u.ward_unit_id == actor.WardId && u.role_code == RoleCodes.WardAuthority
                && u.account_status == AccountStatuses.Active && u.user_id != actor.UserId)
            .Select(u => u.user_id).ToListAsync(ct);
        foreach (var other in others)
        {
            if ((await WardComplianceService.FunctionsOfAsync(db, other, ct)).Contains(WardFunctions.Approver))
            {
                return true;
            }
        }
        return false;
    }

    private async Task<RegistrationChangeRequest> LoadForWardAsync(WardActor actor, long requestId, CancellationToken ct) =>
        await db.RegistrationChangeRequests.AsNoTracking().SingleOrDefaultAsync(r => r.id == requestId && r.ward_unit_id == actor.WardId, ct)
        ?? throw new NotFoundException(ChangeMessages.NotFound);

    private static void RequireStatus(BusinessRegistration reg, params string[] statuses)
    {
        if (!statuses.Contains(reg.registration_status))
        {
            throw new DomainRuleException(ChangeMessages.NeedsCertificate);
        }
    }

    private static void RequireRequestStatus(RegistrationChangeRequest row, string status)
    {
        if (row.status != status)
        {
            throw new ConflictException(ChangeMessages.StatusChanged);
        }
    }

    private static void RequireFunction(IReadOnlySet<string> held, string function, string message)
    {
        if (!held.Contains(function))
        {
            throw new ForbiddenException(message);
        }
    }

    private static string RequireReason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? throw new DomainRuleException(ChangeMessages.ReasonRequired) : reason.Trim();

    private static string Verdict(string? value) => (value ?? "").Trim().ToUpperInvariant() switch
    {
        ReviewOutcomes.Approve => ReviewOutcomes.Approve,
        ReviewOutcomes.Reject => ReviewOutcomes.Reject,
        _ => throw new DomainRuleException("Ý kiến phải là APPROVE hoặc REJECT."),
    };

    private static Payload Read(RegistrationChangeRequest row) =>
        JsonSerializer.Deserialize<Payload>(row.payload, Json) ?? new Payload(null, null, null, null, null, null);

    private async Task NotifyVendorAsync(RegistrationChangeRequest row, string title, string body, CancellationToken ct)
    {
        var userId = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.registration_id == row.registration_id).Select(r => r.vendor.user_id).SingleAsync(ct);
        db.Notifications.Add(new Notification
        {
            user_id = userId,
            notification_type = "ENROLLMENT_STATUS_UPDATE",
            title = title,
            body = body,
            related_entity_type = "BusinessRegistration",
            related_entity_id = row.registration_id,
            is_read = false,
            sent_at = Now,
        });
    }

    private async Task NotifyWardAsync(RegistrationChangeRequest row, BusinessRegistration reg, CancellationToken ct)
    {
        var officers = await db.UserAccounts.AsNoTracking()
            .Where(u => u.ward_unit_id == row.ward_unit_id && u.role_code == RoleCodes.WardAuthority && u.account_status == AccountStatuses.Active)
            .Select(u => u.user_id).ToListAsync(ct);
        foreach (var officer in officers)
        {
            db.Notifications.Add(new Notification
            {
                user_id = officer,
                notification_type = "WARD_WORK",
                title = $"{ChangeKinds.Form(row.kind)}: {ChangeKinds.Label(row.kind)}",
                body = $"Hộ kinh doanh '{reg.household_business_name ?? reg.display_name}' vừa nộp yêu cầu.",
                related_entity_type = "RegistrationChangeRequest",
                related_entity_id = row.id,
                is_read = false,
                sent_at = Now,
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<IReadOnlyList<RegistrationHistoryDto>> HistoryAsync(long registrationId, CancellationToken ct) =>
        await db.RegistrationHistories.AsNoTracking()
            .Where(h => h.registration_id == registrationId)
            .OrderByDescending(h => h.version)
            .Select(h => new RegistrationHistoryDto(h.id, h.version, h.change_request_id, h.snapshot, h.created_at))
            .ToListAsync(ct);

    private async Task<ChangeRequestDto> DtoAsync(long id, WardActor? actor, CancellationToken ct)
    {
        var row = await db.RegistrationChangeRequests.AsNoTracking().SingleAsync(r => r.id == id, ct);
        var name = await db.BusinessRegistrations.AsNoTracking().Where(r => r.registration_id == row.registration_id)
            .Select(r => r.household_business_name ?? r.display_name).SingleAsync(ct);
        var p = Read(row);
        var steps = await db.RegistrationReviews.AsNoTracking()
            .Where(r => r.change_request_id == id)
            .OrderBy(r => r.review_id)
            .Select(r => new ChangeStepDto(r.step, r.outcome,
                db.UserAccounts.Where(u => u.user_id == r.officer_id).Select(u => u.full_name ?? u.phone_number).FirstOrDefault() ?? "",
                r.opinion, r.created_at))
            .ToListAsync(ct);
        var allowed = new List<string>();
        if (actor is not null)
        {
            var held = await WardComplianceService.FunctionsOfAsync(db, actor.UserId, ct);
            if (row.status == ChangeStatuses.Submitted && held.Contains(WardFunctions.Reception)) allowed.Add("receive");
            if (row.status == ChangeStatuses.Received && ChangeKinds.IsDecided(row.kind) && held.Contains(WardFunctions.Specialist)) allowed.Add("opinion");
            if (row.status == ChangeStatuses.PendingApproval && held.Contains(WardFunctions.Approver)) allowed.Add("decide");
        }
        return new ChangeRequestDto(
            row.id, row.registration_id, name, row.kind, ChangeKinds.Label(row.kind), ChangeKinds.Form(row.kind),
            row.status, ChangeStatuses.Label(row.status), row.ward_unit_id, row.receipt_number, row.due_date,
            row.created_at, row.decided_at, row.decision_reason, p.Changes ?? [], p.FromDate, p.ToDate, p.Reason,
            allowed, steps);
    }

    /// <summary>The filed form (Mẫu số 2–6) as a PDF, with the simulation note.</summary>
    private async Task<GeneratedForm> FormAsync(RegistrationChangeRequest row, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Include(r => r.vendor).ThenInclude(v => v.user)
            .SingleAsync(r => r.registration_id == row.registration_id, ct);
        var wardName = await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == row.ward_unit_id).Select(u => u.unit_name).SingleOrDefaultAsync(ct) ?? "Phường";
        var p = Read(row);
        var vn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(row.created_at, DateTimeKind.Utc), BusinessCalendar.TimeZone);
        var model = new OfficialDocumentModel
        {
            Issuer = reg.household_business_name ?? reg.display_name,
            Number = row.receipt_number ?? $"YC-{row.id}",
            PlaceAndDate = $"Đà Nẵng, ngày {vn:dd} tháng {vn:MM} năm {vn:yyyy}",
        };
        model.Add(new Title(ChangeKinds.Label(row.kind).ToUpper(Vi), $"({ChangeKinds.Form(row.kind)}, Phụ lục II Thông tư 68/2025/TT-BTC)"))
            .Add(new Para($"Kính gửi: Ủy ban nhân dân {wardName}", Center: true))
            .Add(new Para($"Tên hộ kinh doanh: {reg.household_business_name ?? reg.display_name}", Bold: true))
            .Add(new Para($"Mã số hộ kinh doanh: {reg.household_business_code ?? "(chưa có)"}"))
            .Add(new Para($"Giấy chứng nhận số: {reg.certificate_number ?? "(chưa cấp)"}"))
            .Add(new Para($"Chủ hộ kinh doanh: {reg.owner_name ?? reg.vendor?.user?.full_name ?? reg.display_name}"))
            // The forms of Phụ lục II name the household by its trụ sở and a contact number as well.
            .Add(new Para($"Địa chỉ trụ sở: {reg.declared_address ?? reg.current_address ?? reg.contact_address ?? reg.permanent_address ?? "(chưa kê khai)"}"))
            .Add(new Para($"Điện thoại: {reg.hq_phone ?? reg.vendor?.user?.phone_number ?? "(chưa kê khai)"}"));
        switch (row.kind)
        {
            case ChangeKinds.Change:
                model.Add(new Para("Đăng ký thay đổi các nội dung sau:", Bold: true))
                    .Add(new Grid(["Nội dung", "Đã đăng ký", "Thay đổi thành"],
                        (p.Changes ?? []).Select(c => (IReadOnlyList<string>)[c.Label, c.OldValue ?? "", c.NewValue ?? ""]).ToList()));
                break;
            case ChangeKinds.Suspend:
                model.Add(new Para($"Thông báo tạm ngừng kinh doanh từ ngày {p.FromDate:dd/MM/yyyy} đến hết ngày {p.ToDate:dd/MM/yyyy}."));
                break;
            case ChangeKinds.Resume:
                model.Add(new Para($"Thông báo tiếp tục kinh doanh từ ngày {p.FromDate:dd/MM/yyyy}, trước thời hạn tạm ngừng đã thông báo."));
                break;
            case ChangeKinds.Terminate:
                model.Add(new Para($"Thông báo chấm dứt hoạt động hộ kinh doanh kể từ ngày {p.FromDate:dd/MM/yyyy}."))
                    .Add(new Para("Hộ kinh doanh cam kết đã thanh toán đủ các khoản nợ, kể cả nợ phí thuê ô vỉa hè, và đã trả lại ô đang thuê."));
                break;
            case ChangeKinds.Reissue:
                model.Add(new Para("Đề nghị cấp lại Giấy chứng nhận đăng ký hộ kinh doanh do bị mất, cháy, rách, nát hoặc tiêu hủy."));
                break;
            default:
                model.Add(new Para("Đề nghị dừng thực hiện thủ tục đăng ký hộ kinh doanh đã nộp và chưa có kết quả giải quyết."));
                break;
        }
        if (!string.IsNullOrWhiteSpace(p.Reason))
        {
            model.Add(new Para($"Lý do: {p.Reason}"));
        }
        model.Add(new Para("Chủ hộ kinh doanh cam kết về tính hợp pháp, chính xác, trung thực của nội dung thông báo này.", Italic: true))
            .Add(new Signatures(null, new OfficialDocumentBuilder.Signer("CHỦ HỘ KINH DOANH", "(Ký điện tử trên hệ thống)",
                reg.owner_name ?? reg.vendor?.user?.full_name)))
            .Add(new Para(""))
            .Add(new Para(RegistrationOfficialDocuments.SimulationNote, Italic: true));
        var stem = row.kind switch
        {
            ChangeKinds.Change => "Mau02_ThayDoi",
            ChangeKinds.Suspend or ChangeKinds.Resume => "Mau03_TamNgung",
            ChangeKinds.Terminate => "Mau04_ChamDut",
            ChangeKinds.Reissue => "Mau05_CapLai",
            _ => "Mau06_DungThuTuc",
        };
        return new GeneratedForm(model.ToPdf(), "application/pdf", $"{stem}_{row.registration_id}_{row.id}.pdf");
    }
    #endregion
}

/// <summary>
/// Bước 9, daily: a notified suspension starts on its first day and ends by itself the day after
/// its last (SUSPENDED → APPROVED); the vendor is told and their level re-judged.
/// </summary>
public sealed class RegistrationSuspensionSweeper(StreetBizDbContext db, TimeProvider clock, IVendorLevelService? vendorLevels = null)
{
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = BusinessCalendar.Today(now);
        var starting = await db.BusinessRegistrations
            .Where(r => r.registration_status == RegistrationStatuses.Approved && r.suspended_from != null
                && r.suspended_from <= today && (r.suspended_to == null || r.suspended_to >= today))
            .ToListAsync(ct);
        var ending = await db.BusinessRegistrations.Include(r => r.vendor)
            .Where(r => r.registration_status == RegistrationStatuses.Suspended && r.suspended_to != null && r.suspended_to < today)
            .ToListAsync(ct);
        foreach (var r in starting)
        {
            r.registration_status = RegistrationStatuses.Suspended;
            r.updated_at = now;
        }
        foreach (var r in ending)
        {
            r.registration_status = RegistrationStatuses.Approved;
            r.suspended_from = null;
            r.suspended_to = null;
            r.updated_at = now;
            db.Notifications.Add(new Notification
            {
                user_id = r.vendor.user_id,
                notification_type = "ENROLLMENT_STATUS_UPDATE",
                title = "Hộ kinh doanh tự động tiếp tục kinh doanh",
                body = "Thời hạn tạm ngừng đã thông báo đã kết thúc; quầy của bạn hiển thị và nhận đơn trở lại.",
                related_entity_type = "BusinessRegistration",
                related_entity_id = r.registration_id,
                is_read = false,
                sent_at = now,
            });
        }
        await db.SaveChangesAsync(ct);
        if (vendorLevels is not null)
        {
            foreach (var vendorId in starting.Concat(ending).Select(r => r.vendor_id).Distinct())
            {
                await vendorLevels.RecalculateAsync(vendorId, "SUSPENSION_WINDOW", null, ct);
            }
        }
        return starting.Count + ending.Count;
    }
}
