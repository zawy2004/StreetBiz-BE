using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.DataProtection;
using StreetBiz.Application.Features.VendorLevels;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Security;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Bước 10: every change a signed-in user makes to the registration procedure, the ward's
/// configuration or a vendor's level becomes an AuditLogs row with the values before and after
/// (identification numbers masked) and the caller's IP. Rows written by jobs (no user) are not
/// audited here; the jobs log what they do themselves. Status moves made with ExecuteUpdate are
/// covered by the RegistrationReviews row every ward step adds.
/// </summary>
public sealed class AuditTrailInterceptor(ICurrentUser currentUser, IClientContext? client = null) : SaveChangesInterceptor
{
    private static readonly HashSet<string> Audited =
    [
        nameof(BusinessRegistration), nameof(BusinessRegistrationHouseholdMember), nameof(RegistrationEvidence),
        nameof(RegistrationReview), nameof(SupplementRequest), nameof(RegistrationChangeRequest),
        nameof(VendorLevel), nameof(LevelEvent), nameof(SiteInspection), nameof(PublicNotice),
        nameof(WardStaffFunction), nameof(WorkingCalendarHoliday), nameof(PricingZone), nameof(ZoneFeeComponent),
        nameof(PenaltyFeeSchedule), nameof(SidewalkSlot), nameof(ConsentRecord),
    ];

    /// <summary>Never copied into the log, whatever the table.</summary>
    private static readonly string[] Secret = ["password", "token", "hash", "secret", "ocr_extracted_data", "snapshot", "payload"];

    private sealed record Pending(EntityEntry Entry, string Action, Dictionary<string, object?>? Before, Dictionary<string, object?>? After);

    private readonly List<Pending> pending = [];
    private bool writing;

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Capture(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Capture(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (Flush(eventData.Context))
        {
            eventData.Context!.SaveChanges();
            writing = false;
        }
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (Flush(eventData.Context))
        {
            await eventData.Context!.SaveChangesAsync(cancellationToken);
            writing = false;
        }
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => pending.Clear();

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        pending.Clear();
        return Task.CompletedTask;
    }

    private void Capture(DbContext? context)
    {
        if (writing || context is null || currentUser.UserId is null)
        {
            return;
        }
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (!Audited.Contains(entry.Metadata.ClrType.Name))
            {
                continue;
            }
            switch (entry.State)
            {
                case EntityState.Added:
                    pending.Add(new Pending(entry, "CREATE", null, Values(entry, current: true, changedOnly: false)));
                    break;
                case EntityState.Modified:
                    var after = Values(entry, current: true, changedOnly: true);
                    if (after.Count > 0)
                    {
                        pending.Add(new Pending(entry, "UPDATE", Values(entry, current: false, changedOnly: true), after));
                    }
                    break;
                case EntityState.Deleted:
                    pending.Add(new Pending(entry, "DELETE", Values(entry, current: false, changedOnly: false), null));
                    break;
            }
        }
    }

    private bool Flush(DbContext? context)
    {
        if (writing || context is null || pending.Count == 0 || currentUser.UserId is not { } actor)
        {
            pending.Clear();
            return false;
        }
        var now = DateTime.UtcNow;
        foreach (var p in pending)
        {
            var key = p.Entry.Metadata.FindPrimaryKey()?.Properties.FirstOrDefault();
            var id = key is null ? 0L : Convert.ToInt64(p.Entry.Property(key.Name).CurrentValue ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
            context.Set<AuditLog>().Add(new AuditLog
            {
                actor_user_id = actor,
                action = $"{p.Action}_{p.Entry.Metadata.ClrType.Name}".ToUpperInvariant()[..Math.Min(100, $"{p.Action}_{p.Entry.Metadata.ClrType.Name}".Length)],
                entity_type = p.Entry.Metadata.ClrType.Name.Length > 50 ? p.Entry.Metadata.ClrType.Name[..50] : p.Entry.Metadata.ClrType.Name,
                entity_id = id,
                before_json = p.Before is null ? null : JsonSerializer.Serialize(p.Before),
                after_json = p.After is null ? null : JsonSerializer.Serialize(p.After),
                ip_address = client?.IpAddress is { Length: > 45 } ip ? ip[..45] : client?.IpAddress,
                created_at = now,
            });
        }
        pending.Clear();
        writing = true;
        return true;
    }

    private static Dictionary<string, object?> Values(EntityEntry entry, bool current, bool changedOnly)
    {
        var values = new Dictionary<string, object?>();
        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;
            if (Secret.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (changedOnly && (!property.IsModified || Equals(property.OriginalValue, property.CurrentValue)))
            {
                continue;
            }
            var value = current ? property.CurrentValue : property.OriginalValue;
            if (!changedOnly && value is null)
            {
                continue;
            }
            values[name] = name.Contains("id_number", StringComparison.OrdinalIgnoreCase) ? PersonalData.MaskId(value as string) : value;
        }
        return values;
    }
}

/// <summary>HMAC-signed, short-lived links for ID photos (no public URL ever points at one).</summary>
public sealed class FileLinkSigner(IOptions<PermitSettings> settings, TimeProvider clock) : IFileLinkSigner
{
    private byte[] Key => SHA256.HashData(Encoding.UTF8.GetBytes("file-link:" + settings.Value.SigningKey));

    public string Sign(string storagePath, DateTime expiresAt)
    {
        var payload = $"{storagePath}|{new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc)).ToUnixTimeSeconds()}";
        var body = Base64Url(Encoding.UTF8.GetBytes(payload));
        return body + "." + Base64Url(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(body)));
    }

    public string? Verify(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 2)
        {
            return null;
        }
        var expected = Base64Url(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(parts[0])));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(parts[1])))
        {
            return null;
        }
        string payload;
        try
        {
            payload = Encoding.UTF8.GetString(FromBase64Url(parts[0]));
        }
        catch (FormatException)
        {
            return null;
        }
        var bar = payload.LastIndexOf('|');
        if (bar < 0 || !long.TryParse(payload[(bar + 1)..], out var exp)
            || DateTimeOffset.FromUnixTimeSeconds(exp) < clock.GetUtcNow())
        {
            return null;
        }
        return payload[..bar];
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

/// <summary>Bước 10: the full identification number and ID photos for the officer handling a file; consents.</summary>
public sealed class PersonalDataService(
    StreetBizDbContext db,
    ICurrentUser currentUser,
    IWardActorContext actors,
    IFileStorage storage,
    IFileLinkSigner signer,
    TimeProvider clock,
    IClientContext? client = null) : IPersonalDataService
{
    /// <summary>A link to an ID photo lives this long (the requirement is at most 5 minutes).</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(5);

    private static readonly string[] IdentityFiles =
        [EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack, EvidenceTypes.PortraitSelfie, EvidenceTypes.HouseholdMemberId];

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<RevealedIdNumberDto> RevealIdNumberAsync(long registrationId, RevealRequest request, CancellationToken ct)
    {
        var purpose = Purpose(request);
        var (actor, reg) = await HandlingAsync(registrationId, ct);
        Log(actor.UserId, registrationId, PersonalData.FullIdNumber, purpose);
        await db.SaveChangesAsync(ct);
        return new RevealedIdNumberDto(registrationId, reg.id_number ?? "");
    }

    public async Task<SignedLinkDto> EvidenceLinkAsync(long registrationId, long evidenceId, RevealRequest request, CancellationToken ct)
    {
        var purpose = Purpose(request);
        var (actor, _) = await HandlingAsync(registrationId, ct);
        var evidence = await db.RegistrationEvidences.AsNoTracking()
            .SingleOrDefaultAsync(e => e.evidence_id == evidenceId && e.registration_id == registrationId, ct);
        if (evidence is null || !EvidenceFiles.TryParseUrl(evidence.file_url, out var owner, out var fileName))
        {
            throw new NotFoundException(DataProtectionMessages.EvidenceNotFound);
        }
        Log(actor.UserId, registrationId, evidence.evidence_type, purpose);
        await db.SaveChangesAsync(ct);
        var expires = Now.Add(LinkLifetime);
        return new SignedLinkDto($"/api/files/signed/{signer.Sign(EvidenceFiles.StoragePath(owner, fileName), expires)}", expires);
    }

    /// <summary>The old authorised download, when an officer opens a CCCD photo or portrait through it.</summary>
    public async Task LogFileOpenedAsync(long ownerUserId, string fileName, CancellationToken ct)
    {
        if (currentUser.UserId is not { } actor || currentUser.RoleCode != RoleCodes.WardAuthority)
        {
            return;
        }
        var url = $"/api/uploads/evidence/{ownerUserId}/{fileName}";
        var evidence = await db.RegistrationEvidences.AsNoTracking()
            .Where(e => e.file_url == url && IdentityFiles.Contains(e.evidence_type))
            .Select(e => new { e.registration_id, e.evidence_type })
            .FirstOrDefaultAsync(ct);
        if (evidence is null)
        {
            return;
        }
        Log(actor, evidence.registration_id, evidence.evidence_type, "Thẩm định hồ sơ (mở giấy tờ trong màn hình hồ sơ)");
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ConsentDto>> ConsentsAsync(CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);
        var rows = await db.ConsentRecords.AsNoTracking().Where(c => c.account_id == userId)
            .OrderByDescending(c => c.granted_at).ToListAsync(ct);
        return ConsentPurposes.All.Select(p =>
        {
            var active = rows.FirstOrDefault(r => r.purpose == p && r.withdrawn_at == null);
            var last = active ?? rows.FirstOrDefault(r => r.purpose == p);
            return new ConsentDto(p, ConsentPurposes.Label(p), active is not null, last?.consent_text_version, last?.granted_at, active is null ? last?.withdrawn_at : null);
        }).ToList();
    }

    public async Task<IReadOnlyList<ConsentDto>> GrantAsync(string purpose, CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);
        var p = Known(purpose);
        await ConsentLedger.GrantAsync(db, userId, p, Now, ct);
        await db.SaveChangesAsync(ct);
        return await ConsentsAsync(ct);
    }

    public async Task<IReadOnlyList<ConsentDto>> WithdrawAsync(string purpose, CancellationToken ct)
    {
        var userId = currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);
        var p = Known(purpose);
        var now = Now;
        var active = await db.ConsentRecords.Where(c => c.account_id == userId && c.purpose == p && c.withdrawn_at == null).ToListAsync(ct);
        foreach (var row in active)
        {
            row.withdrawn_at = now;
        }
        var registrations = await db.BusinessRegistrations
            .Where(r => r.vendor.user_id == userId || r.owner_account_id == userId).ToListAsync(ct);
        if (p == ConsentPurposes.Ethnicity)
        {
            // Sensitive data: the value goes; Mẫu số 1 then prints the box empty.
            foreach (var r in registrations)
            {
                r.owner_ethnicity = null;
            }
        }
        else if (p == ConsentPurposes.Selfie)
        {
            var ids = registrations.Select(r => r.registration_id).ToList();
            var portraits = await db.RegistrationEvidences
                .Where(e => ids.Contains(e.registration_id) && e.evidence_type == EvidenceTypes.PortraitSelfie
                    && e.file_url != EvidenceFiles.DisposedUrl)
                .ToListAsync(ct);
            foreach (var e in portraits)
            {
                await DataRetention.DisposeAsync(storage, e, ct);
                db.PersonalDataAccessLogs.Add(new PersonalDataAccessLog
                {
                    actor_id = userId, registration_id = e.registration_id, field_or_file = e.evidence_type,
                    purpose = "Xóa theo yêu cầu rút lại đồng ý (SELFIE)", ip_address = Ip, created_at = now,
                });
            }
            foreach (var r in registrations)
            {
                r.biometric_consent_at = null;
            }
        }
        await db.SaveChangesAsync(ct);
        return await ConsentsAsync(ct);
    }

    private string? Ip => client?.IpAddress is { Length: > 45 } ip ? ip[..45] : client?.IpAddress;

    private void Log(long actorId, long registrationId, string field, string purpose) =>
        db.PersonalDataAccessLogs.Add(new PersonalDataAccessLog
        {
            actor_id = actorId, registration_id = registrationId, field_or_file = field, purpose = purpose,
            ip_address = Ip, created_at = Now,
        });

    private static string Purpose(RevealRequest request) =>
        request.Purpose is { } p && p.Trim().Length >= 10
            ? (p.Trim().Length > 500 ? p.Trim()[..500] : p.Trim())
            : throw new DomainRuleException(DataProtectionMessages.PurposeRequired);

    private static string Known(string purpose)
    {
        var p = (purpose ?? "").Trim().ToUpperInvariant();
        return ConsentPurposes.All.Contains(p) ? p : throw new DomainRuleException(DataProtectionMessages.UnknownPurpose);
    }

    /// <summary>
    /// The officer handling the file: of the registration's ward, and either its assigned specialist,
    /// an approver, or reception while the file is at reception.
    /// </summary>
    private async Task<(WardActor Actor, BusinessRegistration Reg)> HandlingAsync(long registrationId, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(r => r.registration_id == registrationId && r.ward_unit_id == actor.WardId
                && r.registration_status != RegistrationStatuses.Draft, ct)
            ?? throw new NotFoundException(DataProtectionMessages.NotFound);
        var held = await WardComplianceService.FunctionsOfAsync(db, actor.UserId, ct);
        var handling = reg.assigned_to == actor.UserId
            || held.Contains(WardFunctions.Approver)
            || (held.Contains(WardFunctions.Reception)
                && (reg.registration_status == RegistrationStatuses.Submitted || reg.registration_status == RegistrationStatuses.Received))
            || (held.Contains(WardFunctions.Specialist) && reg.assigned_to is null);
        if (!handling)
        {
            throw new ForbiddenException(DataProtectionMessages.NotHandling);
        }
        return (actor, reg);
    }
}

/// <summary>Consent rows: one active row per account and purpose.</summary>
public static class ConsentLedger
{
    public static async Task GrantAsync(StreetBizDbContext db, long accountId, string purpose, DateTime now, CancellationToken ct)
    {
        if (await db.ConsentRecords.AnyAsync(c => c.account_id == accountId && c.purpose == purpose && c.withdrawn_at == null, ct)
            || db.ConsentRecords.Local.Any(c => c.account_id == accountId && c.purpose == purpose && c.withdrawn_at == null))
        {
            return;
        }
        db.ConsentRecords.Add(new ConsentRecord
        {
            account_id = accountId, purpose = purpose, consent_text_version = DataPolicy.Version, granted_at = now,
        });
    }

    /// <summary>Filing a registration: processing and ID photos; ethnicity and the portrait only if given.</summary>
    public static async Task RecordFilingAsync(StreetBizDbContext db, long registrationId, DateTime now, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.registration_id == registrationId)
            .Select(r => new { r.vendor.user_id, r.owner_ethnicity, r.biometric_consent_at })
            .SingleOrDefaultAsync(ct);
        if (reg is null)
        {
            return;
        }
        await GrantAsync(db, reg.user_id, ConsentPurposes.RegistrationProcessing, now, ct);
        await GrantAsync(db, reg.user_id, ConsentPurposes.IdImageStorage, now, ct);
        if (!string.IsNullOrWhiteSpace(reg.owner_ethnicity))
        {
            await GrantAsync(db, reg.user_id, ConsentPurposes.Ethnicity, now, ct);
        }
        if (reg.biometric_consent_at is not null)
        {
            await GrantAsync(db, reg.user_id, ConsentPurposes.Selfie, now, ct);
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Bước 10, daily: the CCCD photos and portraits of a file REJECTED or WITHDRAWN more than N days
/// ago (default 90), and of a DRAFT abandoned for more than 30 days, are deleted; each deletion is
/// logged in PersonalDataAccessLogs (no actor, purpose RETENTION_PURGE).
/// </summary>
public sealed class DataRetention(StreetBizDbContext db, IFileStorage storage, IOptions<DataRetentionOptions> options, TimeProvider clock)
{
    private static readonly string[] Photos =
        [EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack, EvidenceTypes.PortraitSelfie, EvidenceTypes.HouseholdMemberId];

    public static async Task DisposeAsync(IFileStorage storage, RegistrationEvidence evidence, CancellationToken ct)
    {
        if (EvidenceFiles.TryParseUrl(evidence.file_url, out var owner, out var fileName))
        {
            await storage.DeleteAsync(EvidenceFiles.StoragePath(owner, fileName), ct);
        }
        evidence.file_url = EvidenceFiles.DisposedUrl;
        evidence.ocr_extracted_data = null;
    }

    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var closedBefore = now.AddDays(-Math.Max(1, options.Value.ClosedFileDays));
        var draftBefore = now.AddDays(-Math.Max(1, options.Value.AbandonedDraftDays));
        var expired = await db.RegistrationEvidences
            .Where(e => Photos.Contains(e.evidence_type) && e.file_url != EvidenceFiles.DisposedUrl
                && (((e.registration.registration_status == RegistrationStatuses.Rejected
                        || e.registration.registration_status == RegistrationStatuses.Withdrawn)
                        && (e.registration.updated_at ?? e.registration.created_at) <= closedBefore)
                    || (e.registration.registration_status == RegistrationStatuses.Draft
                        && (e.registration.updated_at ?? e.registration.created_at) <= draftBefore)))
            .OrderBy(e => e.evidence_id)
            .Take(500)
            .ToListAsync(ct);
        foreach (var e in expired)
        {
            await DisposeAsync(storage, e, ct);
            db.PersonalDataAccessLogs.Add(new PersonalDataAccessLog
            {
                registration_id = e.registration_id, field_or_file = e.evidence_type,
                purpose = PersonalData.RetentionPurge, created_at = now,
            });
        }
        await db.SaveChangesAsync(ct);
        return expired.Count;
    }
}

/// <summary>Bước 10, weekly: X% (default 5) of the files approved in a week, drawn with a fixed seed.</summary>
public sealed class PostAuditSampler(StreetBizDbContext db, IOptions<PostAuditOptions> options, TimeProvider clock)
{
    /// <summary>Samples the week starting <paramref name="weekStart"/> (a Monday, Vietnam time); returns the ids drawn.</summary>
    public async Task<IReadOnlyList<long>> SampleAsync(DateOnly weekStart, CancellationToken ct)
    {
        var from = weekStart.ToDateTime(TimeOnly.MinValue).AddHours(-7);
        var to = from.AddDays(7);
        // One draw per week: the job runs several times a day and must not draw again.
        if (await db.BusinessRegistrations.AnyAsync(r => r.post_audit_status != null
                && r.certificate_issued_at >= from && r.certificate_issued_at < to, ct))
        {
            return [];
        }
        var candidates = await db.BusinessRegistrations
            .Where(r => r.registration_status == RegistrationStatuses.Approved && r.post_audit_status == null
                && r.certificate_issued_at != null && r.certificate_issued_at >= from && r.certificate_issued_at < to)
            .OrderBy(r => r.registration_id)
            .ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return [];
        }
        var take = Math.Max(1, (int)Math.Ceiling(candidates.Count * Math.Clamp(options.Value.SamplePercent, 0, 100) / 100.0));
        var rng = new Random(options.Value.Seed ^ weekStart.DayNumber);
        for (var i = 0; i < take; i++)
        {
            var j = rng.Next(i, candidates.Count);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }
        var now = clock.GetUtcNow().UtcDateTime;
        var drawn = candidates.Take(take).ToList();
        foreach (var r in drawn)
        {
            r.post_audit_status = PostAuditResults.Pending;
            r.post_audit_selected_at = now;
        }
        await db.SaveChangesAsync(ct);
        return drawn.Select(r => r.registration_id).OrderBy(id => id).ToList();
    }

    /// <summary>The Monday (Vietnam time) of the week before <paramref name="now"/>.</summary>
    public static DateOnly LastWeek(DateTime now)
    {
        var today = DateOnly.FromDateTime(now.AddHours(7));
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return monday.AddDays(-7);
    }
}

public sealed class PostAuditService(
    StreetBizDbContext db,
    IWardActorContext actors,
    TimeProvider clock,
    IVendorLevelService? vendorLevels = null) : IPostAuditService
{
    public async Task<IReadOnlyList<PostAuditDto>> ListAsync(bool open, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var rows = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && r.post_audit_status != null
                && (r.post_audit_status == PostAuditResults.Passed) != open)
            .OrderByDescending(r => r.post_audit_selected_at)
            .Take(200)
            .Select(r => new
            {
                r.registration_id, Name = r.household_business_name ?? r.display_name, r.household_business_code,
                r.certificate_issued_at, r.post_audit_status, r.post_audit_selected_at, r.post_audit_at, r.post_audit_note,
            })
            .ToListAsync(ct);
        return rows.Select(r => new PostAuditDto(r.registration_id, r.Name, r.household_business_code, r.certificate_issued_at,
            r.post_audit_status!, PostAuditResults.Label(r.post_audit_status), r.post_audit_selected_at, r.post_audit_at, r.post_audit_note)).ToList();
    }

    public async Task<PostAuditDto> RecordAsync(long registrationId, RecordPostAuditRequest request, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var held = await WardComplianceService.FunctionsOfAsync(db, actor.UserId, ct);
        if (!held.Contains(WardFunctions.Specialist) && !held.Contains(WardFunctions.Approver))
        {
            throw new ForbiddenException(DataProtectionMessages.NotHandling);
        }
        var result = (request.Result ?? "").Trim().ToUpperInvariant();
        if (!PostAuditResults.Recordable.Contains(result))
        {
            throw new DomainRuleException(DataProtectionMessages.ResultInvalid);
        }
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (result != PostAuditResults.Passed && note is null)
        {
            throw new DomainRuleException(DataProtectionMessages.NoteRequired);
        }
        var reg = await db.BusinessRegistrations.Include(r => r.vendor)
            .SingleOrDefaultAsync(r => r.registration_id == registrationId && r.ward_unit_id == actor.WardId, ct)
            ?? throw new NotFoundException(DataProtectionMessages.NotFound);
        if (reg.post_audit_status is null)
        {
            throw new DomainRuleException(DataProtectionMessages.NotSampled);
        }
        var now = clock.GetUtcNow().UtcDateTime;
        reg.post_audit_status = result;
        reg.post_audit_by = actor.UserId;
        reg.post_audit_at = now;
        reg.post_audit_note = note is { Length: > 500 } ? note[..500] : note;
        if (result != PostAuditResults.Passed)
        {
            // A violation demotes the vendor (the level reader treats the file as not in good
            // standing) and asks for a correction, which the household files as a change (Mẫu số 2).
            db.Notifications.Add(new Notification
            {
                user_id = reg.vendor.user_id,
                notification_type = "ENROLLMENT_STATUS_UPDATE",
                title = result == PostAuditResults.Violation ? "Hậu kiểm: phát hiện sai phạm, yêu cầu bổ sung" : "Hậu kiểm: hồ sơ cần điều chỉnh",
                body = note!,
                related_entity_type = "BusinessRegistration",
                related_entity_id = reg.registration_id,
                is_read = false,
                sent_at = now,
            });
        }
        await db.SaveChangesAsync(ct);
        if (vendorLevels is not null)
        {
            await vendorLevels.RecalculateAsync(reg.vendor_id, "POST_AUDIT_" + result, actor.UserId, ct);
        }
        return (await ListAsync(result != PostAuditResults.Passed, ct)).Single(r => r.RegistrationId == registrationId);
    }
}

/// <summary>Bước 10: the ward's KPIs, from the database as it is (nothing estimated).</summary>
public sealed class WardKpiService(StreetBizDbContext db, IWardActorContext actors, TimeProvider clock) : IWardKpiService
{
    public async Task<WardKpiDto> GetAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var actor = await actors.RequireAsync(ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddHours(7));
        var end = to ?? today;
        var start = from ?? end.AddDays(-29);
        var startUtc = start.ToDateTime(TimeOnly.MinValue).AddHours(-7);
        var endUtc = end.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-7);

        var byStatus = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && r.registration_status != RegistrationStatuses.Draft)
            .GroupBy(r => r.registration_status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var decided = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && r.received_at != null && r.reviewed_at != null
                && r.reviewed_at >= startUtc && r.reviewed_at < endUtc)
            .Select(r => new { r.received_at, r.reviewed_at, r.due_date })
            .ToListAsync(ct);
        var onTime = decided.Count(r => r.due_date is { } due && DateOnly.FromDateTime(r.reviewed_at!.Value.AddHours(7)) <= due);

        var received = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && r.received_at >= startUtc && r.received_at < endUtc)
            .Select(r => r.registration_id)
            .ToListAsync(ct);
        var supplements = await db.SupplementRequests.AsNoTracking()
            .Where(s => s.created_at >= startUtc && s.created_at < endUtc
                && db.BusinessRegistrations.Any(r => r.registration_id == s.registration_id && r.ward_unit_id == actor.WardId))
            .Select(s => new { s.registration_id, s.item_code, s.item_label })
            .ToListAsync(ct);

        var audits = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && r.post_audit_at >= startUtc && r.post_audit_at < endUtc)
            .Select(r => r.post_audit_status)
            .ToListAsync(ct);
        var passed = audits.Count(a => a == PostAuditResults.Passed);

        static string StatusLabel(string status) => status switch
        {
            RegistrationStatuses.Submitted => "Chờ tiếp nhận",
            RegistrationStatuses.Received => "Đã tiếp nhận",
            RegistrationStatuses.UnderReview => "Đang thẩm định",
            RegistrationStatuses.PendingApproval => "Chờ phê duyệt",
            RegistrationStatuses.AwaitingTaxCode => "Chờ cấp mã số",
            RegistrationStatuses.MoreInformationRequired => "Chờ bổ sung",
            RegistrationStatuses.Approved => "Đã cấp Giấy chứng nhận",
            RegistrationStatuses.Suspended => "Tạm ngừng",
            RegistrationStatuses.Terminated => "Chấm dứt",
            RegistrationStatuses.Rejected => "Từ chối",
            RegistrationStatuses.Withdrawn => "Đã rút",
            _ => status,
        };
        static double? Rate(int part, int whole) => whole == 0 ? null : Math.Round(100.0 * part / whole, 1);
        return new WardKpiDto(
            start, end,
            byStatus.OrderByDescending(s => s.Count)
                .Select(s => new KpiCount(s.Key, StatusLabel(s.Key), s.Count)).ToList(),
            decided.Count, onTime, Rate(onTime, decided.Count),
            decided.Count == 0 ? null : Math.Round(decided.Average(r => (r.reviewed_at!.Value - r.received_at!.Value).TotalDays), 1),
            received.Count,
            supplements.GroupBy(s => s.item_code)
                .Select(g => new KpiCount(g.Key, g.First().item_label, g.Select(s => s.registration_id).Distinct().Count()))
                .OrderByDescending(k => k.Count).ToList(),
            Rate(supplements.Select(s => s.registration_id).Distinct().Count(r => received.Contains(r)), received.Count),
            audits.Count, passed, Rate(passed, audits.Count));
    }
}

/// <summary>Runs the post-audit sampler once a week (Monday, for the week before).</summary>
public sealed class PostAuditJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PostAuditOptions> options,
    TimeProvider clock,
    ILogger<PostAuditJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.JobEnabled)
        {
            return;
        }
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5), clock, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(6), clock);
            do
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var drawn = await scope.ServiceProvider.GetRequiredService<PostAuditSampler>()
                        .SampleAsync(PostAuditSampler.LastWeek(clock.GetUtcNow().UtcDateTime), stoppingToken);
                    if (drawn.Count > 0)
                    {
                        logger.LogInformation("Post-audit sampled {Count} file(s).", drawn.Count);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Post-audit sampling deferred ({ErrorType}).", ex.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
