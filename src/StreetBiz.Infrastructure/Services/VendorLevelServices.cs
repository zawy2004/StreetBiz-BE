using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.VendorLevels;
using StreetBiz.Application.Features.VendorRegistration;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

/// <summary>Bước 8: reads what the ladder judges about one vendor (<see cref="VendorLevelRules"/> judges it).</summary>
public sealed class VendorLevelFactsReader(StreetBizDbContext db, IOptions<VendorLevelOptions> options)
{
    private static readonly string[] Closed = ["REJECTED", "WITHDRAWN", "TERMINATED"];

    public async Task<IReadOnlyList<Application.Features.VendorLevels.VendorLevelDefinition>> DefinitionsAsync(CancellationToken ct)
    {
        var rows = await db.VendorLevelDefinitions.AsNoTracking().OrderBy(d => d.level).ToListAsync(ct);
        return rows.Count == 0
            ? VendorLevelRules.Defaults
            : rows.Select(d => new Application.Features.VendorLevels.VendorLevelDefinition(
                d.level, d.name, d.description, Application.Features.VendorLevels.VendorLevelDefinition.ParseChecks(d.required_checks))).ToList();
    }

    public async Task<VendorLevelFacts?> FactsAsync(long vendorId, DateTime now, CancellationToken ct)
    {
        var o = options.Value;
        var vendor = await db.Vendors.AsNoTracking()
            .Where(v => v.vendor_id == vendorId)
            .Select(v => new { v.user_id, v.user.account_status })
            .SingleOrDefaultAsync(ct);
        if (vendor is null)
        {
            return null;
        }

        var regs = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.vendor_id == vendorId && r.registration_status != RegistrationStatuses.Draft)
            .OrderByDescending(r => r.created_at)
            .Select(r => new
            {
                r.registration_status, r.identity_verified_at, r.id_expiry_date, r.certificate_issued_at, r.reviewed_at,
                r.post_audit_status,
                Party = new RegistrationFilingParty(
                    r.owner_account_id, r.owner_confirmed_at, r.filer_authorization_evidence_id, r.food_safety_mode,
                    r.food_safety_commitment_at, r.food_safety_certificate_number, r.food_safety_certificate_expires_on),
            })
            .ToListAsync(ct);
        var reg = regs.FirstOrDefault(r => !Closed.Contains(r.registration_status)) ?? regs.FirstOrDefault();

        var kyc = await db.KycVerificationResults.AsNoTracking()
            .Where(k => k.user_id == vendor.user_id)
            .Select(k => new { k.check_type, k.is_match })
            .ToListAsync(ct);
        var ekyc = kyc.Any(k => k.check_type == "LIVENESS" && k.is_match == true) && kyc.Any(k => k.check_type == "ID_CARD_OCR");

        var today = DateOnly.FromDateTime(now.AddHours(7));
        var overdue = await db.Penalties.AsNoTracking()
            .CountAsync(p => p.violation.vendor_id == vendorId && p.penalty_status == "UNPAID"
                && p.payment_due_date != null && p.payment_due_date < today, ct);
        var windowStart = now.AddDays(-o.ViolationWindowDays);
        var reputationStart = now.AddDays(-o.ReputationViolationWindowDays);
        var violations = await db.Violations.AsNoTracking()
            .Where(v => v.vendor_id == vendorId && v.recorded_at >= (windowStart < reputationStart ? windowStart : reputationStart))
            .Select(v => v.recorded_at)
            .ToListAsync(ct);

        var inspection = await db.SiteInspections.AsNoTracking()
            .Where(i => i.vendor_id == vendorId && i.done_at != null)
            .OrderByDescending(i => i.done_at)
            .Select(i => i.result)
            .FirstOrDefaultAsync(ct);
        var notice = await db.PublicNotices.AsNoTracking()
            .Where(n => n.vendor_id == vendorId)
            .OrderByDescending(n => n.starts_at)
            .Select(n => new { n.ends_at, n.objections_count })
            .FirstOrDefaultAsync(ct);

        return new VendorLevelFacts(
            AccountActive: vendor.account_status == AccountStatuses.Active,
            IdentityVerified: reg?.identity_verified_at != null || ekyc,
            IdExpiry: reg?.id_expiry_date,
            // Bước 10: a post-audit that found a violation counts as a file no longer in good standing.
            RegistrationStatus: reg?.post_audit_status == "VIOLATION" ? "POST_AUDIT_VIOLATION" : reg?.registration_status,
            FoodSafetyOk: reg is not null && FoodSafetyNotices.Satisfied(reg.Party, today),
            OverduePenalties: overdue,
            ViolationsInWindow: violations.Count(v => v >= windowStart),
            ViolationsInReputationWindow: violations.Count(v => v >= reputationStart),
            SiteInspectionPassed: inspection == InspectionResults.Pass,
            NoticeEndsAt: notice?.ends_at,
            NoticeObjections: notice?.objections_count,
            ApprovedAt: reg?.registration_status == RegistrationStatuses.Approved ? reg.certificate_issued_at ?? reg.reviewed_at : null);
    }
}

public sealed class VendorLevelService(
    StreetBizDbContext db,
    VendorLevelFactsReader reader,
    IVendorContext vendors,
    IOptions<VendorLevelOptions> options,
    TimeProvider clock) : IVendorLevelService
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<VendorLevelDto> GetMineAsync(CancellationToken ct) =>
        await EvaluateAsync(await vendors.RequireVendorIdAsync(ct), ct);

    public async Task<VendorLevelDto> EvaluateAsync(long vendorId, CancellationToken ct)
    {
        var now = Now;
        var facts = await reader.FactsAsync(vendorId, now, ct)
            ?? throw new NotFoundException(VendorLevelMessages.NotVendor);
        var stored = await db.VendorLevels.AsNoTracking()
            .Where(l => l.vendor_id == vendorId).Select(l => (int?)l.current_level).SingleOrDefaultAsync(ct);
        return VendorLevelRules.Evaluate(vendorId, facts, await reader.DefinitionsAsync(ct), options.Value, now, stored);
    }

    public async Task<VendorLevelDto> RecalculateAsync(long vendorId, string reasonCode, long? actorId, CancellationToken ct)
    {
        var evaluation = await EvaluateAsync(vendorId, ct);
        var now = Now;
        var row = await db.VendorLevels.SingleOrDefaultAsync(l => l.vendor_id == vendorId, ct);
        if (!await db.VendorLevelDefinitions.AnyAsync(ct))
        {
            // VendorLevels.current_level references the ladder: store the built-in one if the
            // database was created without it (the evaluator already falls back to it).
            db.VendorLevelDefinitions.AddRange(VendorLevelRules.Defaults.Select(d => new Persistence.ScaffoldedModels.VendorLevelDefinition
            {
                level = (byte)d.Level, name = d.Name, description = d.Description,
                required_checks = JsonSerializer.Serialize(d.RequiredChecks),
            }));
        }
        var from = row?.current_level ?? 0;
        var to = evaluation.CurrentLevel;
        if (row is null)
        {
            db.VendorLevels.Add(new VendorLevel { vendor_id = vendorId, current_level = (byte)to, updated_at = now });
        }
        else if (from != to)
        {
            row.current_level = (byte)to;
            row.updated_at = now;
        }

        if (from != to)
        {
            var reason = to < from
                ? LevelChecks.DemotionReason(VendorLevelRules.FirstFailedBelow(evaluation, from) ?? reasonCode)
                : reasonCode;
            db.LevelEvents.Add(new LevelEvent
            {
                vendor_id = vendorId,
                from_level = (byte)from,
                to_level = (byte)to,
                reason_code = reason.Length > 60 ? reason[..60] : reason,
                actor_id = actorId,
                created_at = now,
            });
            var userId = await db.Vendors.Where(v => v.vendor_id == vendorId).Select(v => v.user_id).SingleAsync(ct);
            db.Notifications.Add(new Notification
            {
                user_id = userId,
                notification_type = "VENDOR_LEVEL",
                title = to > from ? $"Bạn đã lên cấp {to}: {evaluation.CurrentName}" : $"Cấp độ người bán giảm xuống cấp {to}",
                body = to > from
                    ? "Mở mục Cấp độ của bạn để xem quyền mới và việc cần làm cho cấp tiếp theo."
                    : "Một điều kiện không còn đáp ứng: " + string.Join("; ", VendorLevelRules.MissingFor(evaluation, from).Select(c => c.Label)),
                related_entity_type = "VendorLevel",
                related_entity_id = vendorId,
                is_read = false,
                sent_at = now,
            });
        }

        await db.SaveChangesAsync(ct);
        return evaluation with { StoredLevel = to };
    }

    public async Task RequireAsync(string feature, CancellationToken ct)
    {
        if (!options.Value.Enforce)
        {
            return;
        }
        await RequireAsync(await vendors.RequireVendorIdAsync(ct), feature, ct);
    }

    public async Task RequireForSlotAsync(long slotId, CancellationToken ct)
    {
        if (options.Value.Enforce && await db.SidewalkSlots.AsNoTracking().AnyAsync(s => s.slot_id == slotId && s.is_prime, ct))
        {
            await RequireAsync(VendorFeatures.PrimeSlot, ct);
        }
    }

    public async Task RequireAsync(long vendorId, string feature, CancellationToken ct)
    {
        if (!options.Value.Enforce)
        {
            return;
        }
        var required = options.Value.LevelFor(feature);
        var evaluation = await EvaluateAsync(vendorId, ct);
        if (evaluation.CurrentLevel < required)
        {
            throw new VendorLevelRequiredException(feature, required, evaluation.CurrentLevel, VendorLevelRules.MissingFor(evaluation, required));
        }
    }
}

/// <summary>Bước 8, ward side: site inspections (level 4) and the public notice that follows a pass.</summary>
public sealed class WardVendorLevelService(
    StreetBizDbContext db,
    IWardActorContext actors,
    IVendorLevelService levels,
    IOptions<VendorLevelOptions> options,
    TimeProvider clock) : IWardVendorLevelService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private async Task<WardActor> RequireVendorInWardAsync(long vendorId, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        if (!await db.BusinessRegistrations.AsNoTracking().AnyAsync(r => r.vendor_id == vendorId && r.ward_unit_id == actor.WardId
                && r.registration_status != RegistrationStatuses.Draft, ct))
        {
            throw new NotFoundException(VendorLevelMessages.VendorNotInWard);
        }
        return actor;
    }

    public async Task<VendorLevelDto> GetVendorLevelAsync(long vendorId, CancellationToken ct)
    {
        await RequireVendorInWardAsync(vendorId, ct);
        return await levels.EvaluateAsync(vendorId, ct);
    }

    public async Task<IReadOnlyList<InspectionCandidateDto>> CandidatesAsync(CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var approved = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && r.registration_status == RegistrationStatuses.Approved
                && !db.SiteInspections.Any(i => i.vendor_id == r.vendor_id && i.done_at == null))
            .OrderBy(r => r.registration_id)
            .Select(r => new
            {
                r.vendor_id,
                r.display_name,
                Location = db.BusinessLocations.Where(l => l.registration_id == r.registration_id)
                    .OrderByDescending(l => l.is_head_office).Select(l => new { l.location_id, l.address }).FirstOrDefault(),
            })
            .Take(200)
            .ToListAsync(ct);
        var result = new List<InspectionCandidateDto>();
        foreach (var r in approved)
        {
            var level = await levels.EvaluateAsync(r.vendor_id, ct);
            if (level.CurrentLevel == 3)
            {
                result.Add(new InspectionCandidateDto(r.vendor_id, r.display_name, r.Location?.location_id, r.Location?.address, level.CurrentLevel));
            }
        }
        return result;
    }

    public async Task<IReadOnlyList<SiteInspectionDto>> InspectionsAsync(bool open, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var ids = await db.SiteInspections.AsNoTracking()
            .Where(i => i.ward_unit_id == actor.WardId && (open ? i.done_at == null : i.done_at != null))
            .OrderBy(i => open ? i.scheduled_at : DateTime.MinValue).ThenByDescending(i => i.done_at)
            .Select(i => i.id)
            .Take(200)
            .ToListAsync(ct);
        var list = new List<SiteInspectionDto>();
        foreach (var id in ids)
        {
            list.Add(await DtoAsync(id, ct));
        }
        return list;
    }

    public async Task<SiteInspectionDto> ScheduleAsync(ScheduleInspectionRequest request, CancellationToken ct)
    {
        var actor = await RequireVendorInWardAsync(request.VendorId, ct);
        if (request.LocationId is { } locationId && !await db.BusinessLocations.AsNoTracking()
                .AnyAsync(l => l.location_id == locationId && l.registration.vendor_id == request.VendorId, ct))
        {
            throw new NotFoundException(VendorLevelMessages.VendorNotInWard);
        }
        var row = new SiteInspection
        {
            vendor_id = request.VendorId,
            ward_unit_id = actor.WardId,
            location_id = request.LocationId,
            scheduled_at = request.ScheduledAt,
            note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            created_by = actor.UserId,
            created_at = Now,
        };
        db.SiteInspections.Add(row);
        var vendorUser = await db.Vendors.Where(v => v.vendor_id == request.VendorId).Select(v => v.user_id).SingleAsync(ct);
        db.Notifications.Add(new Notification
        {
            user_id = vendorUser,
            notification_type = "SITE_INSPECTION",
            title = "Phường hẹn kiểm tra thực địa",
            body = "Cán bộ phường sẽ kiểm tra điểm kinh doanh của bạn vào "
                + request.ScheduledAt.AddHours(7).ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture) + ".",
            related_entity_type = "SiteInspection",
            is_read = false,
            sent_at = Now,
        });
        await db.SaveChangesAsync(ct);
        return await DtoAsync(row.id, ct);
    }

    public async Task<SiteInspectionDto> RecordResultAsync(long inspectionId, InspectionResultRequest request, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var row = await db.SiteInspections.SingleOrDefaultAsync(i => i.id == inspectionId && i.ward_unit_id == actor.WardId, ct)
            ?? throw new NotFoundException(VendorLevelMessages.InspectionNotFound);
        if (row.done_at is not null)
        {
            throw new ConflictException(VendorLevelMessages.AlreadyDone);
        }
        var pass = request.Result == InspectionResults.Pass;
        if (pass && !request.Checklist.AllPassed)
        {
            throw new DomainRuleException(VendorLevelMessages.PassNeedsAllChecks);
        }

        var now = Now;
        row.done_at = now;
        row.inspector_id = actor.UserId;
        row.result = pass ? InspectionResults.Pass : InspectionResults.Fail;
        row.checklist = JsonSerializer.Serialize(request.Checklist, Json);
        row.photos = JsonSerializer.Serialize(request.Photos ?? [], Json);
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            row.note = request.Note.Trim();
        }

        if (pass)
        {
            var name = await db.BusinessRegistrations.AsNoTracking()
                .Where(r => r.vendor_id == row.vendor_id && r.registration_status == RegistrationStatuses.Approved)
                .Select(r => r.household_business_name ?? r.display_name).FirstOrDefaultAsync(ct) ?? $"Người bán #{row.vendor_id}";
            var days = Math.Max(1, options.Value.PublicNoticeDays);
            db.PublicNotices.Add(new PublicNotice
            {
                vendor_id = row.vendor_id,
                ward_unit_id = row.ward_unit_id,
                inspection_id = row.id,
                content = $"Niêm yết công khai: hộ kinh doanh \"{name}\" đã được phường kiểm tra thực địa đạt và đề nghị công nhận cấp 4. "
                    + $"Ý kiến phản đối gửi UBND phường trong {days} ngày.",
                starts_at = now,
                ends_at = now.AddDays(days),
                objections_count = 0,
                created_at = now,
            });
        }
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "SITE_INSPECTION_RECORDED",
            entity_type = "SiteInspection",
            entity_id = row.id,
            details = row.result,
            created_at = now,
        });
        await db.SaveChangesAsync(ct);
        await levels.RecalculateAsync(row.vendor_id, pass ? "SITE_INSPECTION_PASSED" : "SITE_INSPECTION_FAILED", actor.UserId, ct);
        return await DtoAsync(row.id, ct);
    }

    public async Task<IReadOnlyList<PublicNoticeDto>> NoticesAsync(bool runningOnly, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        return await NoticeQuery(db, Now, runningOnly).Where(n => n.ward_unit_id == actor.WardId)
            .Take(200).Select(NoticeProjection(db, Now)).ToListAsync(ct);
    }

    public async Task<PublicNoticeDto> RecordObjectionAsync(long noticeId, RecordObjectionRequest request, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var now = Now;
        var row = await db.PublicNotices.SingleOrDefaultAsync(n => n.id == noticeId && n.ward_unit_id == actor.WardId, ct)
            ?? throw new NotFoundException(VendorLevelMessages.NoticeNotFound);
        if (row.ends_at <= now)
        {
            throw new DomainRuleException(VendorLevelMessages.NoticeEnded);
        }
        row.objections_count++;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "PUBLIC_NOTICE_OBJECTION",
            entity_type = "PublicNotice",
            entity_id = row.id,
            details = request.Note.Trim(),
            created_at = now,
        });
        await db.SaveChangesAsync(ct);
        return await db.PublicNotices.AsNoTracking().Where(n => n.id == noticeId).Select(NoticeProjection(db, now)).SingleAsync(ct);
    }

    /// <summary>Running notices of a ward, for the public page (no personal data beyond the business name).</summary>
    public async Task<IReadOnlyList<PublicNoticeDto>> PublicRunningAsync(int wardUnitId, CancellationToken ct) =>
        await NoticeQuery(db, Now, runningOnly: true).Where(n => n.ward_unit_id == wardUnitId)
            .Take(100).Select(NoticeProjection(db, Now)).ToListAsync(ct);

    private static IQueryable<PublicNotice> NoticeQuery(StreetBizDbContext db, DateTime now, bool runningOnly) =>
        db.PublicNotices.AsNoTracking()
            .Where(n => !runningOnly || (n.starts_at <= now && n.ends_at > now))
            .OrderByDescending(n => n.starts_at);

    private static System.Linq.Expressions.Expression<Func<PublicNotice, PublicNoticeDto>> NoticeProjection(StreetBizDbContext db, DateTime now) =>
        n => new PublicNoticeDto(
            n.id,
            n.vendor_id,
            db.BusinessRegistrations.Where(r => r.vendor_id == n.vendor_id && r.ward_unit_id == n.ward_unit_id)
                .OrderByDescending(r => r.created_at).Select(r => r.household_business_name ?? r.display_name).FirstOrDefault() ?? "",
            n.content,
            n.starts_at,
            n.ends_at,
            n.objections_count,
            n.starts_at <= now && n.ends_at > now);

    private async Task<SiteInspectionDto> DtoAsync(long id, CancellationToken ct)
    {
        var i = await db.SiteInspections.AsNoTracking().SingleAsync(x => x.id == id, ct);
        var vendorName = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.vendor_id == i.vendor_id && r.ward_unit_id == i.ward_unit_id)
            .OrderByDescending(r => r.created_at)
            .Select(r => r.household_business_name ?? r.display_name).FirstOrDefaultAsync(ct) ?? "";
        var address = i.location_id is null ? null : await db.BusinessLocations.AsNoTracking()
            .Where(l => l.location_id == i.location_id).Select(l => l.address).SingleOrDefaultAsync(ct);
        var inspector = i.inspector_id is null ? null : await db.UserAccounts.AsNoTracking()
            .Where(u => u.user_id == i.inspector_id).Select(u => u.full_name ?? u.phone_number).SingleOrDefaultAsync(ct);
        return new SiteInspectionDto(
            i.id, i.vendor_id, vendorName, i.location_id, address, i.scheduled_at, i.done_at, i.result,
            i.checklist is null ? null : JsonSerializer.Deserialize<InspectionChecklist>(i.checklist, Json),
            i.photos is null ? [] : JsonSerializer.Deserialize<string[]>(i.photos, Json) ?? [],
            inspector, i.note);
    }
}

/// <summary>
/// Bước 8: re-judges every vendor. Demotes on an expired CCCD or food safety certificate, a
/// suspended/terminated registration, or too many violations; promotes when a public notice ends
/// without objection. Each move is a LevelEvent plus a notification.
/// </summary>
public sealed class VendorLevelSweeper(StreetBizDbContext db, IVendorLevelService levels)
{
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var vendorIds = await db.Vendors.AsNoTracking().OrderBy(v => v.vendor_id).Select(v => v.vendor_id).ToListAsync(ct);
        var moved = 0;
        foreach (var id in vendorIds)
        {
            var before = await db.VendorLevels.AsNoTracking().Where(l => l.vendor_id == id).Select(l => (int?)l.current_level).SingleOrDefaultAsync(ct);
            var after = await levels.RecalculateAsync(id, "DAILY_REVIEW", null, ct);
            if (before is not null && before != after.CurrentLevel)
            {
                moved++;
            }
        }
        return moved;
    }
}

public sealed class VendorLevelJob(
    IServiceScopeFactory scopeFactory,
    IOptions<VendorLevelOptions> options,
    TimeProvider clock,
    ILogger<VendorLevelJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.JobEnabled)
        {
            return;
        }
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(15, options.Value.JobIntervalMinutes)), clock);
            do
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var moved = await scope.ServiceProvider.GetRequiredService<VendorLevelSweeper>().SweepAsync(stoppingToken);
                    if (moved > 0)
                    {
                        logger.LogInformation("Vendor levels changed for {Count} vendor(s).", moved.ToString(CultureInfo.InvariantCulture));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Vendor level sweep deferred ({ErrorType}); retrying on the next tick.", ex.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
