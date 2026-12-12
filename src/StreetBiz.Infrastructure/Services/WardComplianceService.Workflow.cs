using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.TaxRegistration;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Bước 5: the registration procedure in four steps. Reception (RECEPTION) receives a complete
/// file or asks for a supplement; an approver assigns it to a specialist (or the least-loaded one is
/// chosen); the specialist records an opinion; the approver decides or returns it. Every step is an
/// append-only RegistrationReviews row, every write is conditional on the status the officer saw
/// (409 otherwise), and a function the officer does not hold is a 403.
/// </summary>
public sealed partial class WardComplianceService : IRegistrationWorkflowService
{
    private static readonly JsonSerializerOptions ItemsJson = new(JsonSerializerDefaults.Web);

    private sealed record WardOfficer(long UserId, string Name, IReadOnlySet<string> Functions);

    #region Functions
    /// <summary>The functions an officer holds; none recorded = an officer from before Bước 5, who holds all three.</summary>
    internal static async Task<IReadOnlySet<string>> FunctionsOfAsync(StreetBizDbContext db, long userId, CancellationToken ct)
    {
        var rows = await db.WardStaffFunctions.AsNoTracking()
            .Where(f => f.account_id == userId)
            .Select(f => f.function_code)
            .ToListAsync(ct);
        return rows.Count == 0 ? WardFunctions.All.ToHashSet() : rows.ToHashSet();
    }

    private async Task<IReadOnlyList<WardOfficer>> WardOfficersAsync(int wardId, CancellationToken ct)
    {
        var officers = await db.UserAccounts.AsNoTracking()
            .Where(u => u.ward_unit_id == wardId
                && u.role_code == RoleCodes.WardAuthority
                && u.account_status == AccountStatuses.Active)
            .Select(u => new { u.user_id, u.full_name, u.phone_number })
            .ToListAsync(ct);
        var ids = officers.Select(o => o.user_id).ToList();
        var functions = await db.WardStaffFunctions.AsNoTracking()
            .Where(f => ids.Contains(f.account_id))
            .Select(f => new { f.account_id, f.function_code })
            .ToListAsync(ct);
        return officers
            .Select(o =>
            {
                var held = functions.Where(f => f.account_id == o.user_id).Select(f => f.function_code).ToHashSet();
                return new WardOfficer(o.user_id, o.full_name ?? o.phone_number, held.Count == 0 ? WardFunctions.All.ToHashSet() : held);
            })
            .OrderBy(o => o.UserId)
            .ToList();
    }

    /// <summary>Review and decision are kept apart when at least two officers can review or decide.</summary>
    private static bool SeparatesDuties(IReadOnlyList<WardOfficer> officers) =>
        officers.Count(o => o.Functions.Contains(WardFunctions.Approver) || o.Functions.Contains(WardFunctions.Specialist)) >= 2;

    private static void Require(IReadOnlySet<string> held, string function, string message)
    {
        if (!held.Contains(function))
        {
            throw new ForbiddenException(message);
        }
    }

    public async Task<WardStaffFunctionsDto> GetStaffFunctionsAsync(WardActor actor, CancellationToken ct)
    {
        var officers = await WardOfficersAsync(actor.WardId, ct);
        var mine = officers.FirstOrDefault(o => o.UserId == actor.UserId)?.Functions
            ?? await FunctionsOfAsync(db, actor.UserId, ct);
        var load = await OpenLoadAsync(actor.WardId, ct);
        var specialists = officers
            .Where(o => o.Functions.Contains(WardFunctions.Specialist))
            .Select(o => new WardStaffMemberDto(o.UserId, o.Name, load.GetValueOrDefault(o.UserId)))
            .ToList();
        return new WardStaffFunctionsDto(
            actor.UserId, WardFunctions.All.Where(mine.Contains).ToList(), SeparatesDuties(officers), specialists);
    }

    /// <summary>Files each specialist is reviewing now (UNDER_REVIEW), for the least-loaded choice.</summary>
    private async Task<Dictionary<long, int>> OpenLoadAsync(int wardId, CancellationToken ct) =>
        await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == wardId
                && r.assigned_to != null
                && r.registration_status == RegistrationStatuses.UnderReview)
            .GroupBy(r => r.assigned_to!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
    #endregion

    #region Reads
    private async Task<BusinessRegistration> LoadForStepAsync(WardActor actor, long registrationId, string expectedStatus, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);
        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException(RegistrationWorkflowMessages.NotInWard);
        }
        if (!string.Equals(reg.registration_status, expectedStatus, StringComparison.OrdinalIgnoreCase))
        {
            throw new ConflictException(RegistrationWorkflowMessages.StatusChanged);
        }
        return reg;
    }

    private static void RequireStatus(BusinessRegistration reg, string status, string next)
    {
        if (reg.registration_status != status)
        {
            throw new DomainRuleException(string.Format(RegMessages.IllegalTransition, reg.registration_status, next));
        }
    }

    public async Task<RegistrationWorkflowDto> GetWorkflowAsync(WardActor actor, long registrationId, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);
        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException(RegistrationWorkflowMessages.NotInWard);
        }

        var reviews = await db.RegistrationReviews.AsNoTracking()
            .Where(r => r.registration_id == registrationId)
            .OrderBy(r => r.review_id)
            .ToListAsync(ct);
        var people = reviews.Select(r => r.officer_id).Append(reg.assigned_to ?? 0).Distinct().ToList();
        var names = await db.UserAccounts.AsNoTracking()
            .Where(u => people.Contains(u.user_id))
            .ToDictionaryAsync(u => u.user_id, u => u.full_name ?? u.phone_number, ct);
        var requests = await db.SupplementRequests.AsNoTracking()
            .Where(s => s.registration_id == registrationId)
            .OrderBy(s => s.supplement_request_id)
            .Select(s => new SupplementRequestDto(s.supplement_request_id, s.item_code, s.item_label, s.reason, s.created_at, s.resolved_at))
            .ToListAsync(ct);

        var officers = await WardOfficersAsync(actor.WardId, ct);
        var mine = officers.FirstOrDefault(o => o.UserId == actor.UserId)?.Functions
            ?? await FunctionsOfAsync(db, actor.UserId, ct);
        var lastReviewer = reviews.LastOrDefault(r => r.step == ReviewSteps.Review)?.officer_id;

        var actions = new List<string>();
        switch (reg.registration_status)
        {
            case RegistrationStatuses.Submitted when mine.Contains(WardFunctions.Reception):
                actions.Add("receive");
                break;
            case RegistrationStatuses.Received:
                if (mine.Contains(WardFunctions.Approver)) actions.Add("assign");
                if (mine.Contains(WardFunctions.Specialist)) actions.Add("claim");
                break;
            case RegistrationStatuses.UnderReview
                when mine.Contains(WardFunctions.Specialist) && (reg.assigned_to is null || reg.assigned_to == actor.UserId):
                actions.Add("opinion");
                break;
            case RegistrationStatuses.PendingApproval when mine.Contains(WardFunctions.Approver):
                if (lastReviewer != actor.UserId || !SeparatesDuties(officers)) actions.Add("decide");
                actions.Add("return");
                break;
        }
        if (RegistrationStatuses.IsWithWard(reg.registration_status) && reg.identity_verified_at is null
            && (mine.Contains(WardFunctions.Reception) || mine.Contains(WardFunctions.Specialist)))
        {
            actions.Add("confirm-identity");
        }
        // Bước 7: household members registering together -- the officer ticks the authorisation checklist.
        if (RegistrationStatuses.IsWithWard(reg.registration_status) && reg.registration_form == RegistrationForms.Household
            && (mine.Contains(WardFunctions.Reception) || mine.Contains(WardFunctions.Specialist)))
        {
            actions.Add("authorization-check");
        }

        return new RegistrationWorkflowDto(
            reg.registration_status,
            reg.assigned_to,
            reg.assigned_to is { } a ? names.GetValueOrDefault(a) : null,
            reg.assigned_at,
            reviews.Select(r => new RegistrationTimelineEntryDto(
                r.review_id,
                r.step,
                StepLabel(r.step),
                r.outcome,
                OutcomeLabel(r.outcome),
                r.officer_id,
                names.GetValueOrDefault(r.officer_id) ?? $"#{r.officer_id}",
                r.opinion,
                ReadItems(r.items),
                r.single_officer_decision,
                r.created_at)).ToList(),
            requests,
            actions);
    }

    private static string StepLabel(string step) => step switch
    {
        ReviewSteps.Reception => "Tiếp nhận",
        ReviewSteps.Assign => "Phân công",
        ReviewSteps.Review => "Thẩm định",
        ReviewSteps.Decision => "Quyết định",
        ReviewSteps.Identity => "Xác nhận danh tính",
        ReviewSteps.Tax => "Cấp mã số hộ kinh doanh",
        ReviewSteps.Authorization => "Kiểm tra văn bản ủy quyền",
        _ => step,
    };

    private static string OutcomeLabel(string outcome) => outcome switch
    {
        ReviewOutcomes.Complete => "Hồ sơ đầy đủ, đã tiếp nhận",
        ReviewOutcomes.Incomplete => "Hồ sơ chưa đầy đủ, yêu cầu bổ sung",
        ReviewOutcomes.Assigned => "Đã phân công",
        ReviewOutcomes.Approve => "Đồng ý",
        ReviewOutcomes.Reject => "Từ chối",
        ReviewOutcomes.MoreInfo => "Yêu cầu bổ sung",
        ReviewOutcomes.Returned => "Trả lại chuyên viên",
        ReviewOutcomes.IdentityConfirmed => "Đã đối chiếu CCCD",
        ReviewOutcomes.TaxCodeIssued => "Đã cấp mã số",
        ReviewOutcomes.TaxCodeFailed => "Cấp mã số không thành công",
        ReviewOutcomes.AuthorizationChecked => "Đủ chữ ký thành viên, có công chứng/chứng thực",
        ReviewOutcomes.AuthorizationDeficient => "Văn bản ủy quyền chưa đạt",
        _ => outcome,
    };

    private static IReadOnlyList<SupplementItemDto> ReadItems(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<List<SupplementItemDto>>(json, ItemsJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<SupplementItemDto> NormalizeItems(IReadOnlyList<SupplementItemInput>? items) =>
        (items ?? [])
            .Where(i => SupplementItems.IsValid(i.Code))
            .Select(i => new SupplementItemDto(
                i.Code,
                string.IsNullOrWhiteSpace(i.Label) ? SupplementItems.Labels[i.Code] : i.Label.Trim(),
                string.IsNullOrWhiteSpace(i.Reason) ? null : i.Reason.Trim()))
            .GroupBy(i => (i.Code, i.Label))
            .Select(g => g.First())
            .ToList();

    private static string? ItemsJsonOf(IReadOnlyList<SupplementItemDto> items) =>
        items.Count == 0 ? null : JsonSerializer.Serialize(items, ItemsJson);
    #endregion

    #region Step 1: reception
    public async Task<RegistrationWorkflowDto> ReceiveAsync(
        WardActor actor, long registrationId, ReceiveRegistrationRequest request, CancellationToken ct)
    {
        await ReceiveCoreAsync(actor, registrationId, request, ct);
        return await GetWorkflowAsync(actor, registrationId, ct);
    }

    private async Task ReceiveCoreAsync(WardActor actor, long registrationId, ReceiveRegistrationRequest request, CancellationToken ct)
    {
        var reg = await LoadForStepAsync(actor, registrationId, request.ExpectedStatus, ct);
        Require(await FunctionsOfAsync(db, actor.UserId, ct), WardFunctions.Reception, RegistrationWorkflowMessages.NeedsReception);
        RequireStatus(reg, RegistrationStatuses.Submitted,
            request.Complete ? RegistrationStatuses.Received : RegistrationStatuses.MoreInformationRequired);

        // The endpoint requires the items (validator); the old one-officer decision may ask without them,
        // and then nothing of the file is locked for the vendor.
        var items = NormalizeItems(request.Items);

        var now = Now;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            var next = request.Complete ? RegistrationStatuses.Received : RegistrationStatuses.MoreInformationRequired;
            var moved = await db.BusinessRegistrations
                .Where(x => x.registration_id == registrationId && x.registration_status == RegistrationStatuses.Submitted)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.registration_status, next)
                    .SetProperty(x => x.updated_at, now), ct);
            if (moved != 1)
            {
                throw new ConflictException(RegistrationWorkflowMessages.StatusChanged);
            }

            var tracked = await db.BusinessRegistrations.SingleAsync(x => x.registration_id == registrationId, ct);
            if (request.Complete)
            {
                await RegistrationReception.ReceiveAsync(db, tracked, now, ct);
            }
            else
            {
                AddSupplementRequests(registrationId, items, actor.UserId, now);
                tracked.reviewed_by = actor.UserId;
                tracked.reviewed_at = now;
                tracked.review_decision_reason = reason ?? "Hồ sơ chưa đầy đủ.";
            }

            AddReview(registrationId, ReviewSteps.Reception, actor.UserId,
                request.Complete ? ReviewOutcomes.Complete : ReviewOutcomes.Incomplete, reason, items, now);
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actor.UserId,
                action = request.Complete ? "ENROLLMENT_RECEIVED" : "ENROLLMENT_RECEPTION_INCOMPLETE",
                entity_type = "BusinessRegistration",
                entity_id = registrationId,
                details = request.Complete
                    ? $"Cán bộ {actor.Name} tiếp nhận hồ sơ, số biên nhận {tracked.receipt_number}, hạn xử lý {tracked.due_date:dd/MM/yyyy}."
                    : $"Cán bộ {actor.Name} yêu cầu bổ sung khi tiếp nhận: {string.Join("; ", items.Select(i => i.Label))}.",
                created_at = now,
            });
            await NotifyVendorAsync(tracked,
                request.Complete ? "Phường đã tiếp nhận hồ sơ" : "Hồ sơ điểm bán cần bổ sung",
                request.Complete
                    ? $"Hồ sơ '{tracked.display_name}' đã được tiếp nhận, số biên nhận {tracked.receipt_number}. "
                        + $"Hạn trả kết quả: {tracked.due_date:dd/MM/yyyy}."
                    : $"Bộ phận tiếp nhận của phường yêu cầu bổ sung hồ sơ '{tracked.display_name}': "
                        + $"{string.Join("; ", items.Select(i => i.Label))}. Chỉ những nội dung này được mở để sửa.",
                now, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.ReadCommitted, ct);
        db.ChangeTracker.Clear();
        await IssueDocumentAsync(registrationId,
            request.Complete ? RegistrationDocumentKinds.Receipt : RegistrationDocumentKinds.SupplementNotice, actor.UserId, ct);
    }
    #endregion

    #region Step 2: assignment
    public async Task<RegistrationWorkflowDto> AssignAsync(
        WardActor actor, long registrationId, AssignRegistrationRequest request, CancellationToken ct)
    {
        await AssignCoreAsync(actor, registrationId, request, ct);
        return await GetWorkflowAsync(actor, registrationId, ct);
    }

    private async Task AssignCoreAsync(WardActor actor, long registrationId, AssignRegistrationRequest request, CancellationToken ct)
    {
        var reg = await LoadForStepAsync(actor, registrationId, request.ExpectedStatus, ct);
        var officers = await WardOfficersAsync(actor.WardId, ct);
        var mine = officers.FirstOrDefault(o => o.UserId == actor.UserId)?.Functions
            ?? await FunctionsOfAsync(db, actor.UserId, ct);

        // An approver assigns anyone; a specialist may only take the file themselves ("nhận xử lý").
        var selfClaim = request.AssigneeId == actor.UserId && mine.Contains(WardFunctions.Specialist);
        if (!selfClaim)
        {
            Require(mine, WardFunctions.Approver, RegistrationWorkflowMessages.NeedsApprover);
        }
        RequireStatus(reg, RegistrationStatuses.Received, RegistrationStatuses.UnderReview);

        var specialists = officers.Where(o => o.Functions.Contains(WardFunctions.Specialist)).ToList();
        WardOfficer assignee;
        var automatic = request.AssigneeId is null;
        if (automatic)
        {
            if (specialists.Count == 0)
            {
                throw new DomainRuleException(RegistrationWorkflowMessages.NoSpecialist);
            }
            var load = await OpenLoadAsync(actor.WardId, ct);
            assignee = specialists.OrderBy(s => load.GetValueOrDefault(s.UserId)).ThenBy(s => s.UserId).First();
        }
        else
        {
            assignee = specialists.FirstOrDefault(s => s.UserId == request.AssigneeId)
                ?? throw new DomainRuleException(RegistrationWorkflowMessages.AssigneeInvalid);
        }

        var now = Now;
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            var moved = await db.BusinessRegistrations
                .Where(x => x.registration_id == registrationId && x.registration_status == RegistrationStatuses.Received)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.registration_status, RegistrationStatuses.UnderReview)
                    .SetProperty(x => x.assigned_to, assignee.UserId)
                    .SetProperty(x => x.assigned_at, now)
                    .SetProperty(x => x.updated_at, now), ct);
            if (moved != 1)
            {
                throw new ConflictException(RegistrationWorkflowMessages.StatusChanged);
            }

            var how = selfClaim ? "tự nhận xử lý" : automatic ? "phân công tự động (ít hồ sơ nhất)" : "phân công";
            AddReview(registrationId, ReviewSteps.Assign, actor.UserId, ReviewOutcomes.Assigned,
                $"{how}: {assignee.Name}", [], now);
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actor.UserId,
                action = "ENROLLMENT_UNDER_REVIEW",
                entity_type = "BusinessRegistration",
                entity_id = registrationId,
                details = $"Cán bộ {actor.Name} {how} thẩm định hồ sơ cho {assignee.Name}.",
                created_at = now,
            });
            if (assignee.UserId != actor.UserId)
            {
                db.Notifications.Add(new Notification
                {
                    user_id = assignee.UserId,
                    notification_type = "WARD_WORK",
                    title = "Hồ sơ mới được phân công thẩm định",
                    body = $"Bạn được phân công thẩm định hồ sơ '{reg.display_name}' (số biên nhận {reg.receipt_number}).",
                    related_entity_type = "BusinessRegistration",
                    related_entity_id = registrationId,
                    is_read = false,
                    sent_at = now,
                });
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.ReadCommitted, ct);
        db.ChangeTracker.Clear();
    }
    #endregion

    #region Step 3: the specialist's opinion
    public async Task<RegistrationWorkflowDto> RecordOpinionAsync(
        WardActor actor, long registrationId, RegistrationOpinionRequest request, CancellationToken ct)
    {
        await OpinionCoreAsync(actor, registrationId, request, ct);
        return await GetWorkflowAsync(actor, registrationId, ct);
    }

    private async Task OpinionCoreAsync(WardActor actor, long registrationId, RegistrationOpinionRequest request, CancellationToken ct)
    {
        var reg = await LoadForStepAsync(actor, registrationId, request.ExpectedStatus, ct);
        Require(await FunctionsOfAsync(db, actor.UserId, ct), WardFunctions.Specialist, RegistrationWorkflowMessages.NeedsSpecialist);
        RequireStatus(reg, RegistrationStatuses.UnderReview, RegistrationStatuses.PendingApproval);
        if (reg.assigned_to is { } assignee && assignee != actor.UserId)
        {
            throw new ForbiddenException(RegistrationWorkflowMessages.NotAssignee);
        }

        var opinion = request.Opinion.ToUpperInvariant();
        if (!ReviewOutcomes.Opinions.Contains(opinion))
        {
            throw new DomainRuleException("Ý kiến thẩm định không hợp lệ.");
        }
        var items = opinion == ReviewOutcomes.MoreInfo ? NormalizeItems(request.Items) : [];
        var now = Now;
        var reason = request.Reason.Trim();

        await db.ExecuteInTransactionAsync(async transaction =>
        {
            var moved = await db.BusinessRegistrations
                .Where(x => x.registration_id == registrationId && x.registration_status == RegistrationStatuses.UnderReview)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.registration_status, RegistrationStatuses.PendingApproval)
                    .SetProperty(x => x.assigned_to, actor.UserId)
                    .SetProperty(x => x.assigned_at, x => x.assigned_at ?? now)
                    .SetProperty(x => x.updated_at, now), ct);
            if (moved != 1)
            {
                throw new ConflictException(RegistrationWorkflowMessages.StatusChanged);
            }
            AddReview(registrationId, ReviewSteps.Review, actor.UserId, opinion, reason, items, now);
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actor.UserId,
                action = "ENROLLMENT_REVIEW_OPINION",
                entity_type = "BusinessRegistration",
                entity_id = registrationId,
                details = $"Chuyên viên {actor.Name} đề xuất {opinion}: {reason}",
                created_at = now,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.ReadCommitted, ct);
        db.ChangeTracker.Clear();
    }
    #endregion

    #region Step 4: the approver's decision, or a return to the specialist
    public async Task<RegistrationWorkflowDto> DecideAsync(
        WardActor actor, long registrationId, RegistrationDecisionRequest request, CancellationToken ct)
    {
        await DecideCoreAsync(actor, registrationId, request, ct);
        return await GetWorkflowAsync(actor, registrationId, ct);
    }

    private async Task DecideCoreAsync(WardActor actor, long registrationId, RegistrationDecisionRequest request, CancellationToken ct)
    {
        var reg = await LoadForStepAsync(actor, registrationId, request.ExpectedStatus, ct);
        var officers = await WardOfficersAsync(actor.WardId, ct);
        var mine = officers.FirstOrDefault(o => o.UserId == actor.UserId)?.Functions
            ?? await FunctionsOfAsync(db, actor.UserId, ct);
        Require(mine, WardFunctions.Approver, RegistrationWorkflowMessages.NeedsApprover);

        var decision = request.Decision.ToUpperInvariant();
        var next = decision switch
        {
            ReviewOutcomes.Approve => EntryRoutes.IssuesCertificate(reg.entry_route)
                ? RegistrationStatuses.AwaitingTaxCode
                : RegistrationStatuses.Approved,
            ReviewOutcomes.Reject => RegistrationStatuses.Rejected,
            ReviewOutcomes.MoreInfo => RegistrationStatuses.MoreInformationRequired,
            _ => throw new DomainRuleException("Quyết định không hợp lệ."),
        };
        RequireStatus(reg, RegistrationStatuses.PendingApproval, next);

        // Segregation of duties: whoever wrote the review opinion does not decide, unless the ward
        // has a single officer -- then the decision is allowed and flagged.
        var lastReview = await db.RegistrationReviews.AsNoTracking()
            .Where(r => r.registration_id == registrationId && r.step == ReviewSteps.Review)
            .OrderByDescending(r => r.review_id)
            .FirstOrDefaultAsync(ct);
        var singleOfficer = false;
        if (lastReview?.officer_id == actor.UserId)
        {
            if (SeparatesDuties(officers))
            {
                throw new ForbiddenException(RegistrationWorkflowMessages.SelfApproval);
            }
            singleOfficer = true;
        }

        if (decision == ReviewOutcomes.Approve)
        {
            await EnsureApprovableAsync(reg, ct);
        }

        var items = decision == ReviewOutcomes.MoreInfo
            ? NormalizeItems(request.Items) is { Count: > 0 } given ? given : ReadItems(lastReview?.items).ToList()
            : [];
        var now = Now;
        var reason = request.Reason.Trim();
        // Bước 6, route A: the officer confirms the household's real code against the original certificate.
        var external = decision == ReviewOutcomes.Approve && reg.entry_route == EntryRoutes.ExistingCertificate;
        var confirmedCode = external && !string.IsNullOrWhiteSpace(request.ConfirmedHouseholdCode)
            ? request.ConfirmedHouseholdCode.Trim().ToUpperInvariant()
            : null;
        string? source = external ? CertificateSources.External : null;

        await db.ExecuteInTransactionAsync(async transaction =>
        {
            var moved = await db.BusinessRegistrations
                .Where(x => x.registration_id == registrationId && x.registration_status == RegistrationStatuses.PendingApproval)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.registration_status, next)
                    .SetProperty(x => x.reviewed_by, actor.UserId)
                    .SetProperty(x => x.reviewed_at, now)
                    .SetProperty(x => x.review_decision_reason, reason)
                    .SetProperty(x => x.certificate_source, x => source ?? x.certificate_source)
                    .SetProperty(x => x.household_business_code, x => confirmedCode ?? x.household_business_code)
                    .SetProperty(x => x.updated_at, now), ct);
            if (moved != 1)
            {
                throw new ConflictException(RegistrationWorkflowMessages.StatusChanged);
            }
            if (next == RegistrationStatuses.MoreInformationRequired)
            {
                AddSupplementRequests(registrationId, items, actor.UserId, now);
            }
            var review = AddReview(registrationId, ReviewSteps.Decision, actor.UserId, decision, reason, items, now);
            review.single_officer_decision = singleOfficer;
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actor.UserId,
                action = $"ENROLLMENT_{next}",
                entity_type = "BusinessRegistration",
                entity_id = registrationId,
                details = $"Lãnh đạo {actor.Name} quyết định: {decision}. Lý do: {reason}"
                    + (singleOfficer ? " (phường một cán bộ: cùng người thẩm định và quyết định)" : ""),
                created_at = now,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.ReadCommitted, ct);
        db.ChangeTracker.Clear();

        reg.registration_status = next;
        if (confirmedCode is not null)
        {
            reg.household_business_code = confirmedCode;
        }
        await AfterDecisionAsync(reg, actor.UserId, next, reason, items, now, ct);
        if (next == RegistrationStatuses.MoreInformationRequired)
        {
            await IssueDocumentAsync(registrationId, RegistrationDocumentKinds.SupplementNotice, actor.UserId, ct);
        }
        if (next == RegistrationStatuses.Approved && vendorLevels is not null)
        {
            // Bước 8: an approval (route A / exempt) can lift the vendor's level at once.
            await vendorLevels.RecalculateAsync(reg.vendor_id, "REGISTRATION_APPROVED", actor.UserId, ct);
        }
    }

    /// <summary>Bước 6: a document failing to render never undoes the step already taken; it is logged instead.</summary>
    private async Task IssueDocumentAsync(long registrationId, string kind, long actorId, CancellationToken ct)
    {
        if (officialDocuments is null)
        {
            return;
        }
        try
        {
            await officialDocuments.IssueAsync(registrationId, kind, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actorId,
                action = "REGISTRATION_DOCUMENT_FAILED",
                entity_type = "BusinessRegistration",
                entity_id = registrationId,
                details = $"Không tạo được văn bản {kind}: {ex.GetType().Name}.",
                created_at = Now,
            });
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<RegistrationWorkflowDto> ReturnAsync(
        WardActor actor, long registrationId, ReturnRegistrationRequest request, CancellationToken ct)
    {
        var reg = await LoadForStepAsync(actor, registrationId, request.ExpectedStatus, ct);
        Require(await FunctionsOfAsync(db, actor.UserId, ct), WardFunctions.Approver, RegistrationWorkflowMessages.NeedsApprover);
        RequireStatus(reg, RegistrationStatuses.PendingApproval, RegistrationStatuses.UnderReview);

        var now = Now;
        var reason = request.Reason.Trim();
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            var moved = await db.BusinessRegistrations
                .Where(x => x.registration_id == registrationId && x.registration_status == RegistrationStatuses.PendingApproval)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(x => x.registration_status, RegistrationStatuses.UnderReview)
                    .SetProperty(x => x.updated_at, now), ct);
            if (moved != 1)
            {
                throw new ConflictException(RegistrationWorkflowMessages.StatusChanged);
            }
            AddReview(registrationId, ReviewSteps.Decision, actor.UserId, ReviewOutcomes.Returned, reason, [], now);
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actor.UserId,
                action = "ENROLLMENT_RETURNED_TO_SPECIALIST",
                entity_type = "BusinessRegistration",
                entity_id = registrationId,
                details = $"Lãnh đạo {actor.Name} trả lại chuyên viên: {reason}",
                created_at = now,
            });
            if (reg.assigned_to is { } assignee && assignee != actor.UserId)
            {
                db.Notifications.Add(new Notification
                {
                    user_id = assignee,
                    notification_type = "WARD_WORK",
                    title = "Hồ sơ được trả lại để thẩm định thêm",
                    body = $"Hồ sơ '{reg.display_name}': {reason}",
                    related_entity_type = "BusinessRegistration",
                    related_entity_id = registrationId,
                    is_read = false,
                    sent_at = now,
                });
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.ReadCommitted, ct);
        db.ChangeTracker.Clear();
        return await GetWorkflowAsync(actor, registrationId, ct);
    }

    /// <summary>
    /// Bước 7: the officer's checklist on the household authorisation (or meeting minutes): every member
    /// in the table signed, and it carries a notary's or certifier's stamp. The system never verifies a
    /// signature; it records that the officer checked, as an AUTHORIZATION row of RegistrationReviews.
    /// </summary>
    public async Task<RegistrationWorkflowDto> RecordAuthorizationCheckAsync(
        WardActor actor, long registrationId, AuthorizationCheckRequest request, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);
        if (reg is null || reg.ward_unit_id != actor.WardId || !RegistrationStatuses.IsWithWard(reg.registration_status))
        {
            throw new NotFoundException(RegistrationWorkflowMessages.NotInWard);
        }
        var held = await FunctionsOfAsync(db, actor.UserId, ct);
        if (!held.Contains(WardFunctions.Reception) && !held.Contains(WardFunctions.Specialist))
        {
            throw new ForbiddenException(RegistrationWorkflowMessages.NeedsIdentityFunction);
        }
        if (reg.registration_form != RegistrationForms.Household)
        {
            throw new DomainRuleException(RegistrationWorkflowMessages.NotHousehold);
        }

        var passed = request.AllMembersSigned && request.Notarized;
        var checklist = new List<string>
        {
            (request.AllMembersSigned ? "Đủ" : "Chưa đủ") + " chữ ký các thành viên trong bảng",
            (request.Notarized ? "Có" : "Không có") + " dấu công chứng/chứng thực",
        };
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            checklist.Add(request.Note.Trim());
        }
        var now = Now;
        AddReview(registrationId, ReviewSteps.Authorization, actor.UserId,
            passed ? ReviewOutcomes.AuthorizationChecked : ReviewOutcomes.AuthorizationDeficient,
            string.Join("; ", checklist), [], now);
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "ENROLLMENT_AUTHORIZATION_CHECK",
            entity_type = "BusinessRegistration",
            entity_id = registrationId,
            details = $"Cán bộ {actor.Name} kiểm tra văn bản ủy quyền: {string.Join("; ", checklist)}",
            created_at = now,
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return await GetWorkflowAsync(actor, registrationId, ct);
    }

    /// <summary>What every APPROVE needs (BR-41 identity, BR-07 documents, the procedure checks, BR-06 one household per person).</summary>
    private async Task EnsureApprovableAsync(BusinessRegistration reg, CancellationToken ct)
    {
        var registrationId = reg.registration_id;
        // BR-41 KYC gate: AI-OCR never proves who the applicant is; reception or the specialist must
        // have confirmed the identity against the CCCD first.
        if (reg.identity_verified_at is null)
        {
            throw new DomainRuleException(RegMessages.IdentityVerificationRequiredForApproval);
        }

        var present = await db.RegistrationEvidences.AsNoTracking()
            .Where(e => e.registration_id == registrationId)
            .Select(e => e.evidence_type)
            .ToListAsync(ct);
        var memberCount = await db.BusinessRegistrationHouseholdMembers.AsNoTracking()
            .CountAsync(m => m.registration_id == registrationId && !m.is_owner, ct);
        var missing = EvidenceTypes.Missing(memberCount, present, reg.entry_route);
        if (missing.Count > 0)
        {
            throw new DomainRuleException(string.Format(RegMessages.MissingRequiredEvidence, string.Join(", ", missing)));
        }

        if (EvidenceTypes.LacksHouseholdAuthorization(memberCount, present, reg.entry_route))
        {
            throw new DomainRuleException(RegistrationMessages.HouseholdAuthorizationMissing);
        }

        var failed = (await ProcedureChecksAsync(reg, ct))
            .Where(c => !c.Passed && c.Key is "NAME" or "BUSINESS_LINE" or "FEE")
            .ToList();
        if (failed.Count > 0)
        {
            throw new DomainRuleException(
                "Chưa đủ điều kiện cấp Giấy chứng nhận đăng ký hộ kinh doanh: "
                + string.Join(" ", failed.Select(c => c.Detail)));
        }

        var taken = await Persistence.Repositories.IdentityClaims.SyncAsync(db, registrationId, ct);
        if (taken.Count == 0)
        {
            var identities = await HouseholdIdentityConflicts.IdentitiesOfAsync(db, registrationId, ct);
            if (identities is not null)
            {
                taken = await HouseholdIdentityConflicts.FindAsync(
                    db, registrationId, identities.All, HouseholdIdentityConflicts.Live, ct);
            }
        }
        if (taken.Count > 0)
        {
            throw new DomainRuleException(string.Format(
                RegistrationMessages.IdentityTakenApproval, string.Join(", ", taken.Select(id => $"#{id}"))));
        }
    }

    /// <summary>The household is told the decision; an approval without a new certificate takes effect now.</summary>
    private async Task AfterDecisionAsync(
        BusinessRegistration reg, long officerId, string next, string reason,
        IReadOnlyList<SupplementItemDto> items, DateTime now, CancellationToken ct)
    {
        if (next == RegistrationStatuses.Approved)
        {
            await AddHeadOfficeAsync(db, reg, officerId, now, ct);
        }
        else if (RegistrationStatuses.Ended.Contains(next))
        {
            await Persistence.Repositories.IdentityClaims.SyncAsync(db, reg.registration_id, ct);
        }

        var (title, body) = next switch
        {
            RegistrationStatuses.AwaitingTaxCode => (
                "Hồ sơ đã được phê duyệt",
                $"Lãnh đạo UBND Phường đã phê duyệt hồ sơ '{reg.display_name}'. Hệ thống đang cấp mã số hộ kinh doanh và Giấy chứng nhận."),
            RegistrationStatuses.Approved when reg.entry_route == EntryRoutes.ExistingCertificate => (
                "Phường đã xác nhận Giấy chứng nhận đăng ký hộ kinh doanh",
                $"UBND Phường đã đối chiếu Giấy chứng nhận đăng ký hộ kinh doanh số {reg.household_business_code} của '{reg.display_name}' với bản chính. "
                    + "Hộ có thể thuê ô vỉa hè và mở gian hàng."),
            RegistrationStatuses.Approved when reg.entry_route == EntryRoutes.ExemptItinerant => (
                "Phường đã xác nhận hồ sơ người bán",
                $"UBND Phường đã xác nhận hồ sơ người bán '{reg.display_name}' (thuộc diện không phải đăng ký hộ kinh doanh, khoản 3 Điều 82 Nghị định 168/2025/NĐ-CP). "
                    + "Đây không phải Giấy chứng nhận đăng ký hộ kinh doanh."),
            RegistrationStatuses.Approved => (
                "Hồ sơ đã được phê duyệt",
                $"Hồ sơ '{reg.display_name}' đã được phê duyệt."),
            RegistrationStatuses.MoreInformationRequired => (
                "Hồ sơ điểm bán cần bổ sung",
                $"UBND Phường yêu cầu bổ sung hồ sơ '{reg.display_name}': {reason}"
                    + (items.Count > 0 ? $" Nội dung cần bổ sung: {string.Join("; ", items.Select(i => i.Label))}." : "")
                    + " Hãy cập nhật và nộp lại hồ sơ để Phường xét tiếp. Thông báo bằng văn bản có trong chi tiết hồ sơ."),
            _ => (
                "Hồ sơ đăng ký hộ kinh doanh bị từ chối",
                $"UBND Phường từ chối hồ sơ '{reg.display_name}': {reason}. Thông báo bằng văn bản có trong chi tiết hồ sơ."),
        };
        await NotifyVendorAsync(reg, title, body, now, ct);
        await db.SaveChangesAsync(ct);
    }
    #endregion

    #region Helpers
    private RegistrationReview AddReview(
        long registrationId, string step, long officerId, string outcome, string? opinion,
        IReadOnlyList<SupplementItemDto> items, DateTime now)
    {
        var review = new RegistrationReview
        {
            registration_id = registrationId,
            step = step,
            officer_id = officerId,
            outcome = outcome,
            opinion = opinion is { Length: > 1000 } ? opinion[..1000] : opinion,
            items = ItemsJsonOf(items),
            created_at = now,
        };
        db.RegistrationReviews.Add(review);
        return review;
    }

    private void AddSupplementRequests(long registrationId, IReadOnlyList<SupplementItemDto> items, long officerId, DateTime now)
    {
        foreach (var item in items)
        {
            db.SupplementRequests.Add(new SupplementRequest
            {
                registration_id = registrationId,
                item_code = item.Code,
                item_label = item.Label,
                reason = item.Reason,
                created_by = officerId,
                created_at = now,
            });
        }
    }

    private async Task NotifyVendorAsync(BusinessRegistration reg, string title, string body, DateTime now, CancellationToken ct)
    {
        var vendorUser = await db.Vendors.AsNoTracking()
            .Where(v => v.vendor_id == reg.vendor_id)
            .Select(v => v.user_id)
            .FirstOrDefaultAsync(ct);
        if (vendorUser <= 0)
        {
            return;
        }
        db.Notifications.Add(new Notification
        {
            user_id = vendorUser,
            notification_type = "ENROLLMENT_STATUS_UPDATE",
            title = title,
            body = body,
            related_entity_type = "BusinessRegistration",
            related_entity_id = reg.registration_id,
            is_read = false,
            sent_at = now,
        });
    }
    #endregion

    #region The one-officer endpoints from before Bước 5, mapped onto the four steps
    /// <summary>
    /// The old "decision" endpoint: walks the file through the steps this officer may take
    /// (receive, take it, give the opinion, decide). In a ward that separates review from decision
    /// it stops at PENDING_APPROVAL for an approver to decide.
    /// </summary>
    private async Task DecideThroughStepsAsync(WardActor actor, long registrationId, WardEnrollmentDecision decision, CancellationToken ct)
    {
        var current = await LoadForStepAsync(actor, registrationId, decision.ExpectedStatus, ct);
        var target = decision.Decision.ToUpperInvariant();
        if (!ReviewOutcomes.Opinions.Contains(target))
        {
            throw new DomainRuleException("Quyết định không hợp lệ.");
        }
        var reason = decision.Reason.Trim();
        var officers = await WardOfficersAsync(actor.WardId, ct);
        var mine = officers.FirstOrDefault(o => o.UserId == actor.UserId)?.Functions
            ?? await FunctionsOfAsync(db, actor.UserId, ct);

        // An approval this officer will carry to the end is checked before any step is taken, so a
        // refused APPROVE leaves the file where it was (as the one-step decision did).
        if (target == ReviewOutcomes.Approve && mine.Contains(WardFunctions.Approver) && !SeparatesDuties(officers))
        {
            await EnsureApprovableAsync(current, ct);
        }

        var first = true;
        for (var guard = 0; guard < 6; guard++)
        {
            var status = current.registration_status;
            // After the first step, stop quietly where this officer has no say.
            bool Can(string function) => first || mine.Contains(function);
            switch (status)
            {
                case RegistrationStatuses.Submitted when Can(WardFunctions.Reception):
                    var incomplete = target == ReviewOutcomes.MoreInfo;
                    await ReceiveCoreAsync(actor, registrationId,
                        new ReceiveRegistrationRequest(!incomplete, null, reason, status), ct);
                    if (incomplete) return;
                    break;
                case RegistrationStatuses.Received when Can(WardFunctions.Specialist):
                    await AssignCoreAsync(actor, registrationId, new AssignRegistrationRequest(actor.UserId, status), ct);
                    break;
                case RegistrationStatuses.UnderReview when Can(WardFunctions.Specialist):
                    await OpinionCoreAsync(actor, registrationId, new RegistrationOpinionRequest(target, reason, null, status), ct);
                    break;
                case RegistrationStatuses.PendingApproval when Can(WardFunctions.Approver):
                    var lastReviewer = await db.RegistrationReviews.AsNoTracking()
                        .Where(r => r.registration_id == registrationId && r.step == ReviewSteps.Review)
                        .OrderByDescending(r => r.review_id)
                        .Select(r => (long?)r.officer_id)
                        .FirstOrDefaultAsync(ct);
                    if (!first && lastReviewer == actor.UserId && SeparatesDuties(officers))
                    {
                        return; // An approver other than the reviewer decides.
                    }
                    await DecideCoreAsync(actor, registrationId, new RegistrationDecisionRequest(target, reason, null, status), ct);
                    return;
                default:
                    if (first)
                    {
                        // Nothing this officer can do from here: say why.
                        throw status switch
                        {
                            RegistrationStatuses.Submitted => new ForbiddenException(RegistrationWorkflowMessages.NeedsReception),
                            RegistrationStatuses.Received or RegistrationStatuses.UnderReview => new ForbiddenException(RegistrationWorkflowMessages.NeedsSpecialist),
                            RegistrationStatuses.PendingApproval => new ForbiddenException(RegistrationWorkflowMessages.NeedsApprover),
                            _ => new DomainRuleException(string.Format(RegMessages.IllegalTransition, status, target)),
                        };
                    }
                    return;
            }
            first = false;
            current = await db.BusinessRegistrations.AsNoTracking().SingleAsync(x => x.registration_id == registrationId, ct);
        }
    }
    #endregion
}
