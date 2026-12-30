using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Linq.Expressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentBuilder;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.Features.Finance;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Features.SidewalkSlots.GetSlotQuote;
using StreetBiz.Application.Features.VendorKyc;
using StreetBiz.Application.Features.DataProtection;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardConfiguration;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Domain.RentalContracts;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

public sealed partial class WardComplianceService(
    StreetBizDbContext db,
    IPermitTokenService permitTokens,
    IAiComplianceService aiService,
    IKycResultRepository kycResults,
    IAiAssistanceLogs aiLogs,
    TimeProvider clock,
    IRegistrationDocumentGenerator registrationDocuments,
    DocumentCheckFailures documentCheckFailures,
    Application.Features.TaxRegistration.IRegistrationOfficialDocuments? officialDocuments = null,
    Application.Features.VendorLevels.IVendorLevelService? vendorLevels = null)
    : IWardComplianceService
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static readonly TimeZoneInfo VietnamTimeZone = TimeZoneInfo.CreateCustomTimeZone(
        "Asia/Ho_Chi_Minh", TimeSpan.FromHours(7), "Asia/Ho_Chi_Minh", "Asia/Ho_Chi_Minh");

    private DateOnly TodayVn => ToVnDate(Now);

    private static DateTime ToVnTime(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), VietnamTimeZone);

    private static DateOnly ToVnDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), VietnamTimeZone));

    /// <summary>NĐ 241/2026 Điều 21: a renewal is decided within 3 working days of being filed,
    /// counted from the next day and running to the end of the third (BusinessCalendar).</summary>
    private static DateTime RenewalSlaDueAt(DateTime createdAtUtc) =>
        BusinessCalendar.EndOfDayUtc(BusinessCalendar.AddWorkingDays(ToVnDate(createdAtUtc), RenewalStatuses.DecisionSlaDays));

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// A violation has no ward column: it belongs to the ward of its slot, else of its
    /// contract's slot, else of the officer who recorded it (BR-45).
    private static Expression<Func<Violation, bool>> InWard(int wardId) => v =>
        (v.slot_id != null && v.slot!.zone.ward_unit_id == wardId)
        || (v.slot_id == null && v.contract_id != null && v.contract!.slot.zone.ward_unit_id == wardId)
        || (v.slot_id == null && v.contract_id == null && v.UserAccount!.ward_unit_id == wardId);

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    /// Serializable decisions prevent double review and, critically, two officers
    /// approving two different applications for the same slot at once (see
    /// WardSlots.Write, whose pattern this mirrors for the same reason).
    private async Task Write(Func<Task> action, CancellationToken ct)
    {
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            await action();
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.Serializable, ct);
    }

    #region Enrollment / Registration Review
    public async Task<WardViolationTargetsDto> SearchViolationTargetsAsync(WardActor actor, string? query, CancellationToken ct)
    {
        var today = TodayVn;
        var registrations = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == actor.WardId && r.registration_status == RegistrationStatuses.Approved)
            .Select(r => new { r.vendor_id, r.display_name, Owner = r.vendor.user.full_name, Phone = r.vendor.user.phone_number })
            .ToListAsync(ct);
        var contracts = await db.RentalContracts.AsNoTracking()
            .Where(c => c.slot.zone.ward_unit_id == actor.WardId
                && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended)
                && c.end_date >= today)
            .Select(c => new
            {
                c.vendor_id, c.contract_id, c.slot_id, c.slot.slot_code, c.slot.zone.zone_name, c.contract_status,
                StoreName = c.application.registration.display_name,
                Owner = c.vendor.user.full_name, Phone = c.vendor.user.phone_number,
            })
            .ToListAsync(ct);

        var households = registrations.Select(r => (r.vendor_id, r.Owner, r.Phone, Store: r.display_name))
            .Concat(contracts.Select(c => (c.vendor_id, c.Owner, c.Phone, Store: c.StoreName)))
            .GroupBy(x => x.vendor_id)
            .Select(g => new WardViolationTargetDto(
                g.Key,
                g.First().Owner ?? "",
                g.First().Phone,
                g.Select(x => x.Store).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Order(StringComparer.CurrentCulture).ToList(),
                contracts.Where(c => c.vendor_id == g.Key).OrderBy(c => c.slot_code)
                    .Select(c => new WardViolationTargetSlotDto(c.contract_id, c.slot_id, c.slot_code, c.zone_name, c.contract_status))
                    .ToList()))
            .ToList();

        var words = Fold(query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = households
            .Select(h =>
            {
                var codes = h.Slots.Select(s => Fold(s.SlotCode)).ToList();
                // "bd01" finds BD-01: on a phone keyboard the dash is the part people skip.
                var compactCodes = codes.Select(Compact).ToList();
                var text = Fold(string.Join(' ', h.StoreNames.Append(h.OwnerName).Append(h.Phone).Concat(codes).Concat(compactCodes).Concat(h.Slots.Select(s => s.ZoneName))));
                // A slot code typed in full is what an officer standing at the stall reads off its plate.
                var exact = words.Length > 0 && words.All(w => codes.Contains(w) || compactCodes.Contains(Compact(w)));
                return (h, exact, hit: words.All(text.Contains));
            })
            .Where(x => x.hit)
            .OrderByDescending(x => x.exact)
            .ThenByDescending(x => x.h.Slots.Count > 0)
            .ThenBy(x => x.h.StoreNames.FirstOrDefault() ?? x.h.OwnerName, StringComparer.CurrentCulture)
            .Select(x => x.h)
            .ToList();
        return new WardViolationTargetsDto(matches.Take(WardViolationTargets.MaxItems).ToList(), matches.Count);
    }

    /// <summary>Lower case, no Vietnamese accents (đ → d), single spaces: "Bánh mì  Cô Lan" → "banh mi co lan".</summary>
    private static string Fold(string text)
    {
        var decomposed = text.Trim().ToLowerInvariant().Replace('đ', 'd').Normalize(System.Text.NormalizationForm.FormD);
        var kept = decomposed.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark);
        return string.Join(' ', new string(kept.ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Letters and digits only: "bd-01" → "bd01".</summary>
    private static string Compact(string folded) => new(folded.Where(char.IsLetterOrDigit).ToArray());

    public async Task<IReadOnlyList<WardEnrollmentListItemDto>> ListEnrollmentsAsync(
        WardActor actor,
        string? status,
        int page,
        CancellationToken ct,
        string? vendorType = null,
        bool assignedToMe = false)
    {
        var query = db.BusinessRegistrations.AsNoTracking()
            .Include(x => x.vendor).ThenInclude(v => v.user)
            // A draft is still the vendor's private work; the ward only sees filed registrations.
            .Where(x => x.ward_unit_id == actor.WardId && x.registration_status != RegistrationStatuses.Draft);

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.registration_status == status);
        }

        if (!string.IsNullOrWhiteSpace(vendorType))
        {
            query = query.Where(x => x.vendor_type == vendorType);
        }

        if (assignedToMe)
        {
            // Bước 5: the specialist's tab -- files assigned to them (and old ones assigned to no one).
            query = query.Where(x => x.assigned_to == actor.UserId || x.assigned_to == null);
        }

        var withWard = RegistrationStatuses.ActivePending;
        var offset = (page - 1) * 20;
        var today = TodayVn;
        var items = await query
            // The pending queue is worked oldest-first with fast-track files ahead (REG-06); history stays newest-first.
            // Bước 4: files with the ward first, the nearest "Hạn xử lý" first (received ones carry due_date).
            .OrderByDescending(x => withWard.Contains(x.registration_status))
            .ThenByDescending(x => x.fast_track_flag && withWard.Contains(x.registration_status))
            .ThenBy(x => withWard.Contains(x.registration_status) ? (x.due_date ?? x.result_due_on ?? DateOnly.MaxValue) : DateOnly.MaxValue)
            .ThenBy(x => withWard.Contains(x.registration_status) ? x.created_at : DateTime.MaxValue)
            .ThenByDescending(x => x.created_at)
            .Skip(offset)
            .Take(20)
            .Select(x => new WardEnrollmentListItemDto(
                Id(x.registration_id),
                x.display_name,
                x.vendor.user.full_name ?? x.display_name,
                PersonalData.MaskId(x.id_number),
                x.vendor_type,
                x.registration_status,
                x.declared_address ?? "Chưa có địa chỉ",
                x.created_at,
                x.fast_track_flag,
                x.vendor_id,
                x.submitted_at,
                x.due_date ?? x.result_due_on,
                (x.due_date ?? x.result_due_on) != null && (x.due_date ?? x.result_due_on) < today
                    && withWard.Contains(x.registration_status))
            {
                ReceiptNumber = x.receipt_number,
                ReceivedAt = x.received_at,
                AssignedTo = x.assigned_to,
            })
            .ToListAsync(ct);

        // The working days left are counted on the calendar (holidays included), not in SQL.
        return items
            .Select(i => i.ResultDueOn is { } due && RegistrationStatuses.IsWithWard(i.Status)
                ? i with { WorkingDaysLeft = HkdProcedure.WorkingDaysLeft(today, due) }
                : i)
            .ToList();
    }

    public async Task<WardEnrollmentDetailDto> GetEnrollmentDetailAsync(
        WardActor actor,
        long registrationId,
        CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations
            .Include(x => x.vendor).ThenInclude(v => v.user)
            .Include(x => x.RegistrationEvidences)
            .Include(x => x.HouseholdMembers)
            // Two collections in one JOIN return evidence x members rows; split them.
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);

        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }

        var evidence = reg.RegistrationEvidences
            .Select(e => new WardEvidenceDto(e.evidence_id, e.evidence_type, EvidenceTypes.Label(e.evidence_type), e.file_url))
            .ToList();

        var ownerName = reg.vendor?.user?.full_name ?? reg.display_name;

        // AI Document Inspector [BR-41/42]: opening a record never calls the AI provider. It shows
        // the stored check while its inputs are unchanged, or nothing ("not run yet") until the
        // officer asks for one (ReRunDocumentCheckAsync). Calling the provider here put a slow or
        // exhausted provider on the page load: 4-45 s per open, and a retry on every open because
        // failures were never stored.
        var aiCheck = DocumentCheckPrecondition(reg, evidence)
            ?? TryReadCachedDocumentCheck(reg.ai_check_result, DocumentCheckKey(reg, evidence, ownerName));

        return new WardEnrollmentDetailDto(
            Id(reg.registration_id),
            reg.display_name,
            ownerName,
            PersonalData.MaskId(reg.id_number),
            reg.vendor_type,
            reg.registration_status,
            reg.declared_address ?? "",
            reg.address_latitude.HasValue ? (double)reg.address_latitude.Value : null,
            reg.address_longitude.HasValue ? (double)reg.address_longitude.Value : null,
            reg.created_at,
            reg.review_decision_reason,
            reg.reviewed_by?.ToString(CultureInfo.InvariantCulture),
            reg.reviewed_at,
            evidence,
            aiCheck,
            new WardOwnerProfileDto(
                reg.owner_date_of_birth, reg.owner_gender, reg.owner_ethnicity, reg.owner_nationality,
                reg.id_type, reg.id_issued_date, reg.id_issued_place, reg.permanent_address, reg.contact_address),
            new WardBusinessProfileDto(
                reg.business_line, reg.business_line_code, reg.capital_amount, reg.labor_count, reg.planned_start_date),
            reg.food_safety_commitment_at,
            reg.HouseholdMembers.Select(m => new WardHouseholdMemberDto(
                m.full_name, m.date_of_birth, PersonalData.MaskId(m.id_number), m.relationship_to_owner, m.capital_contribution)).ToList(),
            reg.identity_verified_at.HasValue,
            reg.identity_verified_at,
            reg.identity_verified_by?.ToString(CultureInfo.InvariantCulture),
            reg.identity_verification_note,
            await kycResults.ListForRegistrationAsync(reg.registration_id, ct),
            await db.AIAssistanceLogs.AsNoTracking().AnyAsync(x =>
                x.feature_code == StreetBiz.Application.Features.AiAssistance.AiFeatureCodes.VoiceRegistration
                && x.entity_type == StreetBiz.Application.Features.AiAssistance.AiLogEntities.Registration
                && x.entity_id == reg.registration_id
                && x.accepted == true, ct),
            await ProcedureAsync(reg, ct))
        {
            EntryRoute = reg.entry_route,
            HouseholdBusinessCode = reg.household_business_code,
            CertificateSource = reg.certificate_source,
            ManagingTaxOffice = reg.managing_tax_office,
        };
    }

    /// <summary>Where the file stands in the registration procedure (HkdProcedure), with every condition checked.</summary>
    private async Task<WardEnrollmentProcedureDto> ProcedureAsync(BusinessRegistration reg, CancellationToken ct)
    {
        var feeRecordedBy = reg.fee_recorded_by is { } recorderId
            ? await db.UserAccounts.AsNoTracking().Where(u => u.user_id == recorderId).Select(u => u.full_name).SingleOrDefaultAsync(ct)
            : null;
        var due = reg.due_date ?? reg.result_due_on;
        return new WardEnrollmentProcedureDto(
            reg.receipt_number
                ?? (reg.submitted_at is null ? null : HkdProcedure.ReceiptNumber(reg.registration_id, Math.Max(reg.filing_count, 1))),
            reg.submitted_at,
            due,
            HkdProcedure.IsOverdue(reg.registration_status, due, TodayVn),
            reg.fee_status is null || reg.fee_recorded_at is null
                ? null
                : new WardEnrollmentFeeDto(reg.fee_status, reg.fee_amount, reg.fee_receipt_number, reg.fee_recorded_at.Value, feeRecordedBy),
            reg.certificate_number,
            reg.certificate_issued_at,
            await ProcedureChecksAsync(reg, ct))
        {
            ReceivedAt = reg.received_at,
            WorkingDaysLeft = due is { } d && RegistrationStatuses.IsWithWard(reg.registration_status)
                ? HkdProcedure.WorkingDaysLeft(TodayVn, d)
                : null,
        };
    }

    /// <summary>
    /// The conditions the office verifies before issuing a certificate: the documents, the
    /// officer's identity check, the name (no other household business in the ward already
    /// registered under it), the business line (not banned by Điều 6 Luật Đầu tư) and the fee.
    /// </summary>
    private async Task<IReadOnlyList<WardProcedureCheckDto>> ProcedureChecksAsync(BusinessRegistration reg, CancellationToken ct)
    {
        var present = await db.RegistrationEvidences.AsNoTracking()
            .Where(e => e.registration_id == reg.registration_id).Select(e => e.evidence_type).ToListAsync(ct);
        var members = await db.BusinessRegistrationHouseholdMembers.AsNoTracking()
            .CountAsync(m => m.registration_id == reg.registration_id && !m.is_owner, ct);
        var missing = EvidenceTypes.Missing(members, present, reg.entry_route).ToList();
        if (EvidenceTypes.LacksHouseholdAuthorization(members, present, reg.entry_route))
        {
            missing.Add("văn bản ủy quyền hoặc biên bản họp thành viên hộ gia đình (HKD-10)");
        }

        // A household that already holds its certificate, or an exempt street vendor, goes through no
        // issuing procedure: the name, line and fee checks do not apply to them (Bước 2).
        if (!EntryRoutes.IssuesCertificate(reg.entry_route))
        {
            const string NotApplicable = "Không áp dụng: hồ sơ không đề nghị cấp Giấy chứng nhận đăng ký hộ kinh doanh.";
            return
            [
                new("DOCUMENTS", "Thành phần hồ sơ đầy đủ", missing.Count == 0,
                    missing.Count == 0 ? "Đủ giấy tờ theo lối vào đã chọn." : $"Còn thiếu: {string.Join(", ", missing)}."),
                new("IDENTITY", "Đã đối chiếu giấy tờ tùy thân", reg.identity_verified_at is not null,
                    reg.identity_verified_at is not null ? "Cán bộ đã xác nhận đối chiếu CCCD." : "Cán bộ chưa xác nhận đối chiếu CCCD."),
                new("NAME", "Tên hộ kinh doanh không trùng trong phường", true, NotApplicable),
                new("BUSINESS_LINE", "Ngành, nghề không thuộc danh mục cấm", true, NotApplicable),
                new("FEE", "Đã nộp lệ phí đăng ký", true, NotApplicable),
            ];
        }

        var key = HkdProcedure.NameKey(reg.display_name);
        var namesInWard = await db.BusinessRegistrations.AsNoTracking()
            .Where(x => x.ward_unit_id == reg.ward_unit_id
                && x.registration_id != reg.registration_id
                && x.registration_status == RegistrationStatuses.Approved)
            .Select(x => new { x.registration_id, x.display_name })
            .ToListAsync(ct);
        var sameName = namesInWard.FirstOrDefault(x => HkdProcedure.NameKey(x.display_name) == key);

        var banned = HkdProcedure.BannedLine(reg.business_line);

        return
        [
            new("DOCUMENTS", "Thành phần hồ sơ đầy đủ", missing.Count == 0,
                missing.Count == 0 ? "Đủ giấy tờ theo loại hộ kinh doanh." : $"Còn thiếu: {string.Join(", ", missing)}."),
            new("IDENTITY", "Đã đối chiếu giấy tờ tùy thân", reg.identity_verified_at is not null,
                reg.identity_verified_at is not null ? "Cán bộ đã xác nhận đối chiếu CCCD." : "Cán bộ chưa xác nhận đối chiếu CCCD."),
            new("NAME", "Tên hộ kinh doanh không trùng trong phường", sameName is null,
                sameName is null
                    ? "Không có hộ kinh doanh đã đăng ký nào trong phường mang tên này."
                    : $"Trùng tên với hộ kinh doanh đã đăng ký (hồ sơ #{sameName.registration_id}). Yêu cầu hộ đổi tên."),
            new("BUSINESS_LINE", "Ngành, nghề không thuộc danh mục cấm", banned is null,
                banned is null
                    ? "Ngành, nghề kê khai không thuộc danh mục cấm đầu tư kinh doanh (Điều 6 Luật Đầu tư)."
                    : $"Ngành, nghề kê khai có dấu hiệu thuộc danh mục cấm: {banned}."),
            new("FEE", "Đã nộp lệ phí đăng ký", reg.fee_status is not null,
                reg.fee_status switch
                {
                    HkdProcedure.FeePaid => $"Đã nộp {reg.fee_amount:N0} đồng, biên lai số {reg.fee_receipt_number}.",
                    HkdProcedure.FeeExempt => "Miễn lệ phí.",
                    _ => "Chưa ghi nhận lệ phí.",
                }),
        ];
    }

    public async Task<WardEnrollmentDetailDto> RecordEnrollmentFeeAsync(
        WardActor actor, long registrationId, RecordEnrollmentFee request, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);
        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }
        if (!RegistrationStatuses.IsWithWard(reg.registration_status))
        {
            throw new DomainRuleException("Chỉ ghi nhận lệ phí cho hồ sơ đang chờ xử lý.");
        }
        if (!EntryRoutes.IssuesCertificate(reg.entry_route))
        {
            throw new DomainRuleException(
                "Hồ sơ này không thu lệ phí: hộ đã có Giấy chứng nhận, hoặc là người bán hàng rong không phải đăng ký.");
        }

        var now = Now;
        reg.fee_status = request.Exempt ? HkdProcedure.FeeExempt : HkdProcedure.FeePaid;
        reg.fee_amount = request.Exempt ? null : request.Amount;
        reg.fee_receipt_number = request.Exempt ? NullIfBlank(request.ReceiptNumber) : request.ReceiptNumber!.Trim();
        reg.fee_recorded_by = actor.UserId;
        reg.fee_recorded_at = now;
        reg.updated_at = now;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "ENROLLMENT_FEE_RECORDED",
            entity_type = "BusinessRegistration",
            entity_id = reg.registration_id,
            details = request.Exempt
                ? $"Cán bộ {actor.Name} ghi nhận miễn lệ phí."
                : $"Cán bộ {actor.Name} ghi nhận lệ phí {request.Amount:N0} đồng, biên lai {reg.fee_receipt_number}.",
            created_at = now,
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return await GetEnrollmentDetailAsync(actor, registrationId, ct);
    }

    public Task<(byte[] Content, string FileName)> GenerateEnrollmentProcedureDocumentAsync(
        WardActor actor, long registrationId, string kind, CancellationToken ct) =>
        new Services.Documents.HkdProcedureDocuments(db, clock).BuildAsync(registrationId, kind, null, actor.WardId, ct);

    public async Task<(byte[] Content, string FileName)> GenerateEnrollmentDocumentAsync(
        WardActor actor, long registrationId, string format, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Include(x => x.vendor).ThenInclude(v => v.user)
            .Include(x => x.HouseholdMembers)
            .Include(x => x.BusinessLines)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);

        if (reg is null || reg.ward_unit_id != actor.WardId)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }

        var wardName = await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == actor.WardId).Select(u => u.unit_name).SingleOrDefaultAsync(ct)
            ?? "UBND Phường";
        var reviewedByName = reg.reviewed_by is { } reviewerId
            ? await db.UserAccounts.AsNoTracking().Where(u => u.user_id == reviewerId)
                .Select(u => u.full_name).SingleOrDefaultAsync(ct)
            : null;

        var data = new RegistrationDocumentData(
            reg.registration_id,
            wardName,
            reg.vendor?.user?.full_name ?? reg.display_name,
            // Mẫu số 1 prints the official "HỘ KINH DOANH …" name; a seller's file has only its own name.
            reg.household_business_name ?? reg.display_name,
            reg.vendor_type,
            reg.declared_address,
            reg.registration_status,
            reg.owner_date_of_birth,
            reg.owner_gender,
            reg.owner_ethnicity,
            reg.owner_nationality,
            reg.id_number,
            reg.id_type,
            reg.id_issued_date,
            reg.id_issued_place,
            reg.permanent_address,
            reg.contact_address,
            reg.business_line,
            reg.business_line_code,
            reg.capital_amount,
            reg.labor_count,
            reg.planned_start_date,
            reg.food_safety_commitment_at,
            reg.HouseholdMembers.Select(m => new RegistrationDocumentHouseholdMember(
                m.full_name, m.date_of_birth, m.id_number, m.relationship_to_owner, m.capital_contribution,
                m.gender, m.nationality, m.ethnicity, m.permanent_address, m.current_address, m.is_owner)).ToList(),
            reg.reviewed_at,
            reviewedByName,
            new RegistrationDocumentForm68(
                reg.registration_form, reg.vendor?.user?.phone_number, reg.vendor?.user?.email,
                reg.business_name_foreign, reg.business_name_short, reg.hq_phone, reg.no_fixed_location,
                reg.tax_notice_address, reg.vat_method,
                reg.BusinessLines.OrderByDescending(l => l.is_main).ThenBy(l => l.line_id)
                    .Select(l => new Application.Common.Models.RegistrationBusinessLine(l.line_code?.Trim(), l.line_name, l.is_main)).ToList(),
                reg.capital_amount is { } capital and >= 0 ? VietnameseMoneyWords.Of(capital) : null,
                reg.current_address),
            SubmittedAt: reg.received_at ?? reg.submitted_at);

        return await registrationDocuments.GenerateAsync(data, format, ct);
    }

    public async Task<WardEnrollmentDetailDto> ConfirmIdentityAsync(
        WardActor actor,
        long registrationId,
        ConfirmEnrollmentIdentity request,
        CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);

        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }

        // Confirming identity only makes sense for a file still open for review.
        if (!RegistrationStatuses.IsWithWard(reg.registration_status))
        {
            throw new DomainRuleException(string.Format(
                RegMessages.IllegalTransition, reg.registration_status, RegistrationStatuses.UnderReview));
        }

        // Bước 5: a reception or specialist task; the approver relies on it, never does it.
        var functions = await FunctionsOfAsync(db, actor.UserId, ct);
        if (!functions.Contains(WardFunctions.Reception) && !functions.Contains(WardFunctions.Specialist))
        {
            throw new ForbiddenException(RegistrationWorkflowMessages.NeedsIdentityFunction);
        }

        // The household may decline the AI scan, so the file can reach the ward with no number. The
        // officer holding the original CCCD records it here; the tax gateway (Bước 6) needs it.
        var typed = request.IdNumber?.Trim();
        var recordsNumber = !string.IsNullOrEmpty(typed) && string.IsNullOrWhiteSpace(reg.id_number);
        if (!string.IsNullOrEmpty(typed) && !recordsNumber && reg.id_number!.Trim() != typed)
        {
            throw new DomainRuleException(RegMessages.OfficerIdNumberDiffers);
        }

        var note = request.Note.Trim();
        var at = Now;
        // One unit: the recorded number, its BR-06 claim and the confirmation commit or roll back together.
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            if (recordsNumber)
            {
                reg.id_number = typed;
                await db.SaveChangesAsync(ct);
                // BR-06: one live household per person -- the number may already stand in another file.
                if ((await IdentityClaims.SyncAsync(db, reg.registration_id, ct)).Count > 0)
                {
                    throw new ConflictException(RegistrationMessages.IdentityTaken);
                }
            }

            reg.identity_verified_by = actor.UserId;
            reg.identity_verified_at = at;
            reg.identity_verification_note = note;
            db.RegistrationReviews.Add(new RegistrationReview
            {
                registration_id = reg.registration_id,
                step = ReviewSteps.Identity,
                officer_id = actor.UserId,
                outcome = ReviewOutcomes.IdentityConfirmed,
                opinion = note,
                created_at = at,
            });

            // Audit Log [BR-46]: this confirmation is what actually satisfies BR-41's human-in-
            // the-loop requirement for the APPROVE decision, so it must be independently auditable.
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actor.UserId,
                action = "ENROLLMENT_IDENTITY_VERIFIED",
                entity_type = "BusinessRegistration",
                entity_id = reg.registration_id,
                details = $"Cán bộ {actor.Name} xác nhận đã đối chiếu CCCD thủ công"
                    + (recordsNumber ? " và ghi số định danh từ CCCD gốc" : "")
                    + $". Ghi chú: {note}",
                created_at = at
            });

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, IsolationLevel.ReadCommitted, ct, clearTracker: false);
        if (vendorLevels is not null)
        {
            await vendorLevels.RecalculateAsync(reg.vendor_id, "IDENTITY_VERIFIED", actor.UserId, ct);
        }
        return await GetEnrollmentDetailAsync(actor, registrationId, ct);
    }

    public async Task<FastTrackCheckDto> CheckFastTrackAsync(WardActor actor, long registrationId, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Include(x => x.RegistrationEvidences)
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);

        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }

        var types = reg.RegistrationEvidences.Select(e => e.evidence_type).ToHashSet();
        var criteria = new List<FastTrackCriterionDto>
        {
            new("FIXED_STOREFRONT", "Cửa hàng cố định", reg.vendor_type == VendorTypes.FixedStorefront),
            new("BUSINESS_LICENSE", "Có giấy phép kinh doanh (ngành có điều kiện) đính kèm", types.Contains(EvidenceTypes.BusinessLicense)),
            new("ADDRESS", "Có địa chỉ kinh doanh", !string.IsNullOrWhiteSpace(reg.declared_address)),
            new("IDENTITY_DOCUMENTS", "Có đủ hai mặt CCCD",
                types.Contains(EvidenceTypes.IdentityDocument) && types.Contains(EvidenceTypes.IdentityDocumentBack)),
            new("FOOD_SAFETY_COMMITMENT", "Đã cam kết an toàn thực phẩm", reg.food_safety_commitment_at is not null),
        };

        // Advisory only: it explains why a file was queued ahead, it decides nothing.
        return new FastTrackCheckDto(criteria.All(c => c.Passed), criteria);
    }

    /// <summary>
    /// "Nhận xử lý": a SUBMITTED file is received first (reception), then the officer takes it for
    /// review themselves (RECEIVED -> UNDER_REVIEW, assigned to them). Taking a file already under
    /// review is not an error.
    /// </summary>
    public async Task<WardEnrollmentDetailDto> ClaimEnrollmentAsync(
        WardActor actor,
        long registrationId,
        CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);

        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }

        if (reg.registration_status is RegistrationStatuses.UnderReview or RegistrationStatuses.PendingApproval)
        {
            return await GetEnrollmentDetailAsync(actor, registrationId, ct);
        }

        if (reg.registration_status is not (RegistrationStatuses.Submitted or RegistrationStatuses.Received))
        {
            throw new DomainRuleException(string.Format(
                RegMessages.IllegalTransition, reg.registration_status, RegistrationStatuses.UnderReview));
        }

        var functions = await FunctionsOfAsync(db, actor.UserId, ct);
        if (reg.registration_status == RegistrationStatuses.Submitted)
        {
            await ReceiveCoreAsync(actor, registrationId,
                new ReceiveRegistrationRequest(true, null, null, RegistrationStatuses.Submitted), ct);
            if (!functions.Contains(WardFunctions.Specialist))
            {
                return await GetEnrollmentDetailAsync(actor, registrationId, ct);
            }
        }

        await AssignCoreAsync(actor, registrationId,
            new AssignRegistrationRequest(actor.UserId, RegistrationStatuses.Received), ct);
        return await GetEnrollmentDetailAsync(actor, registrationId, ct);
    }

    /// <summary>
    /// Bước 4: the ward receives a filed registration (SUBMITTED → RECEIVED): it gets its receipt
    /// number and due day, and the household is told. Receiving it again is not an error.
    /// </summary>
    public async Task<WardEnrollmentDetailDto> ReceiveEnrollmentAsync(
        WardActor actor, long registrationId, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);
        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }
        if (reg.receipt_number is null)
        {
            try
            {
                await ReceiveCoreAsync(actor, registrationId,
                    new ReceiveRegistrationRequest(true, null, null, reg.registration_status), ct);
            }
            catch (ConflictException)
            {
                // Another desk received it at the same moment: that receipt stands.
                var now = await db.BusinessRegistrations.AsNoTracking()
                    .Where(x => x.registration_id == registrationId)
                    .Select(x => x.receipt_number)
                    .SingleAsync(ct);
                if (now is null)
                {
                    throw;
                }
            }
        }
        db.ChangeTracker.Clear();
        return await GetEnrollmentDetailAsync(actor, registrationId, ct);
    }

    public async Task<AiDocumentCheckResult> ReRunDocumentCheckAsync(
        WardActor actor,
        long registrationId,
        CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations
            .Include(x => x.vendor).ThenInclude(v => v.user)
            .Include(x => x.RegistrationEvidences)
            .SingleOrDefaultAsync(x => x.registration_id == registrationId, ct);

        if (reg is null || reg.ward_unit_id != actor.WardId || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException("Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.");
        }

        var evidence = reg.RegistrationEvidences
            .Select(e => new WardEvidenceDto(e.evidence_id, e.evidence_type, EvidenceTypes.Label(e.evidence_type), e.file_url))
            .ToList();
        var ownerName = reg.vendor?.user?.full_name ?? reg.display_name;

        // An explicit re-run is the officer asking for a fresh answer: skip the stored one.
        return await RunDocumentCheckAsync(reg, evidence, ownerName, ct);
    }

    /// <summary>Longest the officer waits for one AI document check (OCR + compare) before getting a
    /// "check by hand" answer: room for a hung model (10 s) and its fallback. The web client waits
    /// 45 s for this call.</summary>
    private static readonly TimeSpan DocumentCheckBudget = TimeSpan.FromSeconds(30);

    /// <summary>After a failed check, how long the same inputs are not sent to the provider again.</summary>
    private static readonly TimeSpan DocumentCheckFailureCooldown = TimeSpan.FromMinutes(10);

    /// <summary>The non-AI answers given without calling a provider: no biometric consent, or no
    /// photo to read. Null when an AI check may run.</summary>
    private static AiDocumentCheckResult? DocumentCheckPrecondition(
        BusinessRegistration reg, IReadOnlyList<WardEvidenceDto> evidence)
    {
        if (reg.biometric_consent_at is null)
        {
            return new AiDocumentCheckResult(
                MatchPercentage: 0,
                IsMatch: false,
                NeedsManualVerification: true,
                Summary: "[Hệ thống — chưa xác minh bằng AI] Hộ kinh doanh chưa đồng ý riêng biệt cho việc dùng OCR đối soát CCCD. Cán bộ cần đối chiếu thủ công.",
                Discrepancies: new[] { "Chưa có sự đồng ý xử lý dữ liệu sinh trắc học (Luật Bảo vệ dữ liệu cá nhân 2025)." },
                IsAiGenerated: false);
        }

        if (evidence.Count == 0)
        {
            return new AiDocumentCheckResult(
                MatchPercentage: 0,
                IsMatch: false,
                NeedsManualVerification: true,
                Summary: "[Hệ thống — chưa xác minh bằng AI] Hồ sơ chưa có ảnh minh chứng để đối soát.",
                Discrepancies: new[] { "Chưa có ảnh CCCD đính kèm." },
                IsAiGenerated: false);
        }

        return null;
    }

    private static AiDocumentCheckResult DocumentCheckUnavailable(string summary, string discrepancy) =>
        new(
            MatchPercentage: 0,
            IsMatch: false,
            NeedsManualVerification: true,
            Summary: summary,
            Discrepancies: new[] { discrepancy },
            IsAiGenerated: false);

    /// <summary>
    /// [BR-41/42] + biometric-data consent gate: refuses with an honest, non-AI result while
    /// BusinessRegistrations.biometric_consent_at is unset (Luat Bao ve du lieu ca nhan 2025 /
    /// Nghi dinh 356/2025/ND-CP requires this consent to be separate and explicit -- captured at
    /// REG-02 evidence upload, not assumed here).
    /// </summary>
    private async Task<AiDocumentCheckResult> RunDocumentCheckAsync(
        BusinessRegistration reg,
        IReadOnlyList<WardEvidenceDto> evidence,
        string ownerName,
        CancellationToken ct)
    {
        if (DocumentCheckPrecondition(reg, evidence) is { } precondition)
        {
            return precondition;
        }

        // A check that just failed on these same inputs is not sent to the provider again for a
        // while: the officer gets the answer at once instead of another 15 s wait and lost quota.
        var failureKey = $"{reg.registration_id}:{DocumentCheckKey(reg, evidence, ownerName)}";
        if (documentCheckFailures.TryGet(failureKey, Now, out var failure))
        {
            return DocumentCheckUnavailable(
                $"[Hệ thống — chưa xác minh bằng AI] Lần đối soát AI lúc {ToVnTime(failure.FailedAt):HH:mm} không thành công. "
                + $"Có thể chạy lại sau {ToVnTime(failure.RetryAfter):HH:mm}; trong lúc chờ, cán bộ đối chiếu CCCD thủ công.",
                "Chưa có kết quả đối soát AI cho hồ sơ này.");
        }

        var changed = false;
        AiDocumentCheckResult result;
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            budget.CancelAfter(DocumentCheckBudget);
            try
            {
                var extraction = await aiService.ExtractIdDocumentAsync(evidence, budget.Token);

                // Only a real provider reading may fill in the CCCD number.
                if (extraction.IsAiGenerated
                    && string.IsNullOrWhiteSpace(reg.id_number) && !string.IsNullOrWhiteSpace(extraction.IdNumber)
                    && extraction.ConfidencePercent >= 85)
                {
                    reg.id_number = extraction.IdNumber;
                    changed = true;
                }

                result = await aiService.CompareDeclaredProfileAsync(
                    ownerName, reg.id_number, reg.declared_address ?? "", extraction, budget.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                result = DocumentCheckUnavailable(
                    $"[Hệ thống — chưa xác minh bằng AI] Dịch vụ AI phản hồi quá {DocumentCheckBudget.TotalSeconds:0} giây. "
                    + "Cán bộ đối chiếu CCCD thủ công hoặc chạy lại sau.",
                    "Dịch vụ AI không phản hồi kịp.");
            }
        }

        if (!result.IsAiGenerated)
        {
            // Nothing is stored for a failed check; it is remembered for a while instead.
            documentCheckFailures.Record(failureKey, Now, Now + DocumentCheckFailureCooldown);
        }
        else
        {
            documentCheckFailures.Clear(failureKey);

            // Only a real provider answer is stored. The key is taken after the id_number backfill
            // so the next open, which sees the stored id_number, matches it.
            var key = DocumentCheckKey(reg, evidence, ownerName);
            // BR-41: log the suggestion before it is cached, so a cache hit (the common case --
            // every later view of this record until something changes) still carries the id an
            // officer needs to accept/reject it.
            var logId = await aiLogs.RecordAsync(
                AiFeatureCodes.DocumentCheck, AiLogEntities.Registration, reg.registration_id, key, result, result.MatchPercentage, ct);
            result = result with { AiLogId = logId };

            reg.ai_check_result = JsonSerializer.Serialize(new CachedDocumentCheck(key, result));
            reg.ai_checked_at = Now;
            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
            // A number read off the card now holds the person's place (BR-06). Best effort: if another
            // live file holds it, the officer sees HKD-03 when approving instead of a failed check here.
            await Persistence.Repositories.IdentityClaims.SyncAsync(db, reg.registration_id, ct);
        }

        return result;
    }

    private sealed record CachedDocumentCheck(string Key, AiDocumentCheckResult Result);

    /// <summary>Fingerprint of everything the AI check reads; any change forces a fresh check.</summary>
    private static string DocumentCheckKey(
        BusinessRegistration reg, IReadOnlyList<WardEvidenceDto> evidence, string ownerName)
    {
        var parts = new StringBuilder()
            .Append(ownerName).Append('\n')
            .Append(reg.id_number).Append('\n')
            .Append(reg.declared_address).Append('\n');
        foreach (var e in evidence.OrderBy(e => e.EvidenceId))
        {
            parts.Append(e.EvidenceId).Append('|').Append(e.Type).Append('|').Append(e.FileUrl).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parts.ToString())));
    }

    /// <summary>Fingerprint of everything ClassifyAndDraftAsync reads -- a later edit to the
    /// ward's own penalty schedule (amount, legal basis, which types are active) forces a fresh
    /// draft instead of silently keeping a citation that no longer matches.</summary>
    private static string LegalDraftKey(string? description, IReadOnlyList<PenaltyScheduleItemDto> schedules)
    {
        var parts = new StringBuilder().Append(description).Append('\n');
        foreach (var s in schedules.OrderBy(s => s.ScheduleId))
        {
            parts.Append(s.ScheduleId).Append('|').Append(s.PenaltyAmount).Append('|').Append(s.LegalBasis).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parts.ToString())));
    }

    private static AiDocumentCheckResult? TryReadCachedDocumentCheck(string? json, string key)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            var cached = JsonSerializer.Deserialize<CachedDocumentCheck>(json);
            return cached is not null && cached.Key == key ? cached.Result : null;
        }
        catch (JsonException)
        {
            // An unreadable cache entry is just a miss; the check runs again and overwrites it.
            return null;
        }
    }

    /// <summary>
    /// The one-officer decision from before Bước 5, mapped onto reception -> assignment -> review ->
    /// decision (WardComplianceService.Workflow): the officer takes every step their functions allow.
    /// </summary>
    public async Task<WardEnrollmentDetailDto> DecideEnrollmentAsync(
        WardActor actor,
        long registrationId,
        WardEnrollmentDecision decision,
        CancellationToken ct)
    {
        await DecideThroughStepsAsync(actor, registrationId, decision, ct);
        db.ChangeTracker.Clear();
        return await GetEnrollmentDetailAsync(actor, registrationId, ct);
    }
    #endregion

    /// <summary>
    /// A confirmed household that trades at its registered address gets that address as its first
    /// business location, ACTIVE (Bước 2): adjacent slots and address changes then refer to it.
    /// </summary>
    internal static async Task AddHeadOfficeAsync(StreetBizDbContext db, BusinessRegistration reg, long officerUserId, DateTime now, CancellationToken ct)
    {
        if (reg.vendor_type != VendorTypes.FixedStorefront || string.IsNullOrWhiteSpace(reg.declared_address)
            || !EntryRoutes.IsHousehold(reg.entry_route)
            || await db.BusinessLocations.AnyAsync(l => l.registration_id == reg.registration_id && l.is_head_office, ct))
        {
            return;
        }

        db.BusinessLocations.Add(new BusinessLocation
        {
            registration_id = reg.registration_id,
            address = reg.declared_address,
            ward_unit_id = reg.ward_unit_id,
            latitude = reg.address_latitude,
            longitude = reg.address_longitude,
            location_status = LocationStatuses.Active,
            is_head_office = true,
            reviewed_by = officerUserId,
            reviewed_at = now,
            review_decision_reason = "Trụ sở hộ kinh doanh, xác nhận cùng hồ sơ.",
            created_at = now,
        });
        await db.SaveChangesAsync(ct);
    }

    #region Rental Applications & Temporary Usage Permits
    public async Task<IReadOnlyList<WardRentalApplicationListItemDto>> ListRentalApplicationsAsync(
        WardActor actor,
        string? status,
        int page,
        CancellationToken ct)
    {
        var query = db.RentalApplications.AsNoTracking()
            .Include(x => x.slot).ThenInclude(x => x.zone)
            .Include(x => x.registration)
            .Where(x => x.slot.zone.ward_unit_id == actor.WardId);

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.application_status == status);
        }

        var offset = (page - 1) * 20;
        var items = await query
            .OrderByDescending(x => x.created_at)
            .Skip(offset)
            .Take(20)
            .Select(x => new WardRentalApplicationListItemDto(
                Id(x.application_id),
                x.application_method,
                x.requested_term_days,
                x.application_status,
                x.registration.display_name,
                x.slot.slot_code,
                x.slot.zone.zone_code ?? x.slot.zone.zone_name,
                x.slot.zone.price_per_day,
                x.created_at))
            .ToListAsync(ct);

        return items;
    }

    public async Task<WardRentalApplicationDetailDto> GetRentalApplicationDetailAsync(
        WardActor actor,
        long applicationId,
        CancellationToken ct)
    {
        var app = await db.RentalApplications.AsNoTracking()
            .Include(x => x.slot).ThenInclude(x => x.zone)
            .Include(x => x.registration).ThenInclude(x => x.vendor).ThenInclude(x => x.user)
            .SingleOrDefaultAsync(x => x.application_id == applicationId, ct);

        if (app is null || app.slot.zone.ward_unit_id != actor.WardId)
        {
            throw new NotFoundException("Không tìm thấy đơn xin cấp phép hè phố tại địa bàn của bạn.");
        }

        var blockers = new List<string>();

        // BR-16: Linked registration must be APPROVED
        if (app.registration.registration_status != "APPROVED")
        {
            blockers.Add("Hồ sơ đăng ký điểm kinh doanh liên kết chưa được phê duyệt (BR-16).");
        }

        var eventBlocker = EventZoneBlocker(app.slot.zone, app.requested_term_days, TodayVn);
        if (eventBlocker is not null)
        {
            blockers.Add(eventBlocker);
        }

        if (app.slot.slot_status != "AVAILABLE" && app.slot.slot_status != "PENDING_APPLICATION")
        {
            blockers.Add($"Vị trí vỉa hè hiện không khả dụng (Trạng thái: {app.slot.slot_status}).");
        }

        // A SUSPENDED contract is still legally in force (not cancelled/expired/revoked) --
        // counting only ACTIVE here let a second application be approved for a slot whose
        // existing occupant was merely under suspension, not actually vacated.
        var hasOccupant = await db.RentalContracts.AsNoTracking()
            .AnyAsync(c => c.slot_id == app.slot_id
                && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended)
                && c.end_date >= TodayVn, ct);

        if (hasOccupant)
        {
            blockers.Add("Vị trí vỉa hè đã có giấy phép khác đang có hiệu lực hoạt động.");
        }

        var canApprove = app.application_status is "PENDING" or "UNDER_REVIEW" && blockers.Count == 0;

        var appComponents = await FeeComponentsByZoneAsync([app.slot.zone.zone_id], ct);
        var quote = QuoteTerm(app.slot, appComponents[app.slot.zone.zone_id], app.requested_term_days, isRenewal: false);

        return new WardRentalApplicationDetailDto(
            Id(app.application_id),
            app.application_method,
            app.requested_term_days,
            app.application_status,
            app.registration_id,
            app.registration.registration_status,
            app.registration.display_name,
            app.registration.vendor.user.phone_number,
            app.slot_id,
            app.slot.slot_code,
            app.slot.zone.zone_code ?? app.slot.zone.zone_name,
            app.slot.width_meters ?? 0,
            app.slot.length_meters ?? 0,
            app.slot.zone.price_per_day,
            app.created_at,
            app.review_decision_reason,
            app.reviewed_by?.ToString(CultureInfo.InvariantCulture),
            app.reviewed_at,
            canApprove,
            blockers,
            quote.Total,
            quote.BaseFee,
            quote.Deposit);
    }

    public async Task<WardRentalApplicationDetailDto> DecideRentalApplicationAsync(
        WardActor actor,
        long applicationId,
        WardRentalApplicationDecision decision,
        CancellationToken ct)
    {
        // Everything below runs inside one Serializable transaction (see Write())
        // so two officers approving two different applications for the same slot
        // cannot both pass the "occupied" check before either commits.
        await Write(async () =>
        {
            var app = await db.RentalApplications
                .Include(x => x.slot).ThenInclude(x => x.zone)
                .Include(x => x.registration).ThenInclude(x => x.vendor)
                .SingleOrDefaultAsync(x => x.application_id == applicationId, ct);

            if (app is null || app.slot.zone.ward_unit_id != actor.WardId)
            {
                throw new NotFoundException("Không tìm thấy đơn xin cấp phép hè phố tại địa bàn của bạn.");
            }

            if (!string.Equals(app.application_status, decision.ExpectedStatus, StringComparison.OrdinalIgnoreCase))
            {
                throw new ConflictException("Đơn đã được xử lý hoặc thay đổi trạng thái trước đó. Vui lòng tải lại.");
            }

            // ExpectedStatus only proves the officer saw the current status, not that the
            // application is still open: without this, "REJECT" with ExpectedStatus=APPROVED
            // marked an approved application rejected while its contract and permit stayed
            // ACTIVE, and a rejected or withdrawn one could be approved after the fact.
            if (app.application_status is not ("PENDING" or "UNDER_REVIEW"))
            {
                throw new ConflictException("Đơn này đã được xử lý xong, không thể quyết định lại.");
            }

            var isApprove = string.Equals(decision.Decision, "APPROVE", StringComparison.OrdinalIgnoreCase);

            if (isApprove)
            {
                if (app.registration.registration_status != "APPROVED")
                {
                    throw new DomainRuleException("Không thể cấp phép khi hồ sơ điểm bán liên kết chưa được phê duyệt (BR-16).");
                }

                var eventBlocker = EventZoneBlocker(app.slot.zone, app.requested_term_days, TodayVn);
                if (eventBlocker is not null)
                {
                    throw new DomainRuleException(eventBlocker);
                }

                // See the same fix in GetRentalApplicationDetailAsync above.
                var occupied = await db.RentalContracts
                    .AnyAsync(c => c.slot_id == app.slot_id
                        && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended)
                        && c.end_date >= TodayVn, ct);

                if (occupied)
                {
                    throw new ConflictException("Vị trí vỉa hè đã có giấy phép đang hoạt động.");
                }

                var startDate = TodayVn;
                // end_date is inclusive: a 90-day term runs start .. start+89 (same as EventZoneBlocker).
                var endDate = startDate.AddDays(app.requested_term_days - 1);

                app.application_status = "APPROVED";
                app.reviewed_by = actor.UserId;
                app.reviewer_role = RoleCodes.WardAuthority;
                app.reviewed_at = Now;
                app.review_decision_reason = decision.Reason.Trim();

                app.slot.slot_status = "ACTIVE";

                var stretches = (await db.ZoneStreetSegments.AsNoTracking()
                        .Where(z => z.zone_id == app.slot.zone_id)
                        .ToListAsync(ct))
                    .Select(z => new StreetStretch(
                        (double)z.start_latitude, (double)z.start_longitude, (double)z.end_latitude, (double)z.end_longitude));
                var bearing = SlotFootprint.EffectiveBearing(
                    (double?)app.slot.bearing_degrees, (double)app.slot.latitude, (double)app.slot.longitude, stretches);
                // Điều 6 khoản 2 điểm c of the contract names the threshold as it stands today.
                var threshold = await db.WardCompliancePolicies.AsNoTracking()
                    .Where(p => p.ward_unit_id == actor.WardId
                        && p.violation_threshold_count != null && p.violation_window_days != null)
                    .Select(p => new { p.violation_threshold_count, p.violation_window_days })
                    .SingleOrDefaultAsync(ct);

                var contract = new RentalContract
                {
                    application_id = app.application_id,
                    slot_id = app.slot_id,
                    vendor_id = app.registration.vendor_id,
                    start_date = startDate,
                    end_date = endDate,
                    contract_status = ContractLifecycle.Initial,
                    created_at = Now,
                    // The ground as it is let (see RentalContracts.slot_*): the evidence in a dispute.
                    slot_latitude = app.slot.latitude,
                    slot_longitude = app.slot.longitude,
                    slot_width_meters = app.slot.width_meters,
                    slot_length_meters = app.slot.length_meters,
                    slot_bearing_degrees = bearing is { } degrees ? SlotBearing.Normalize((decimal)degrees) : null,
                    revocation_threshold_count = threshold?.violation_threshold_count,
                    revocation_threshold_days = threshold?.violation_window_days,
                };
                db.RentalContracts.Add(contract);
                // Flush within the same transaction to obtain contract_id for the
                // permit/fee rows below (OUTPUT is disabled for this table --
                // see StreetBizDbContext -- so this performs a follow-up SELECT).
                await db.SaveChangesAsync(ct);

                var qrToken = permitTokens.Create(contract.contract_id, Now);
                db.DigitalPermits.Add(new DigitalPermit
                {
                    contract_id = contract.contract_id,
                    qr_payload = qrToken,
                    permit_status = "ACTIVE",
                    issued_at = Now
                });

                // Billed with the same calculator the vendor was quoted with (rent, quarterly
                // discount, fees and deposit), split into 30-day instalments (SYS-03).
                var plan = await PlanTermAsync(app.slot, app.requested_term_days, startDate, isRenewal: false, ct);
                var feeSchedule = new FeeSchedule
                {
                    contract_id = contract.contract_id,
                    revision = 1,
                    total_amount = plan.Total,
                    generated_at = Now
                };
                AddInstalments(feeSchedule, plan);
                db.FeeSchedules.Add(feeSchedule);

                db.AuditLogs.Add(new AuditLog
                {
                    actor_user_id = actor.UserId,
                    action = "PERMIT_GRANTED",
                    entity_type = "RentalApplication",
                    entity_id = app.application_id,
                    details = $"Cán bộ {actor.Name} cấp Giấy phép sử dụng tạm thời hè phố (Luật Đường bộ 2024, Điều 77; Nghị định 165/2024/NĐ-CP) tại ô {app.slot.slot_code} từ {startDate} đến {endDate}.",
                    created_at = Now
                });

                db.Notifications.Add(new Notification
                {
                    user_id = app.registration.vendor.user_id,
                    notification_type = "PERMIT_ISSUED",
                    title = "Đã được cấp phép sử dụng tạm thời hè phố",
                    body = $"UBND Phường đã phê duyệt và cấp Giấy phép sử dụng tạm thời lòng đường, vỉa hè cho ô {app.slot.slot_code}. Quý hộ kinh doanh có thể xem và tải mã QR giấy phép.",
                    related_entity_type = "RentalContract",
                    related_entity_id = contract.contract_id,
                    is_read = false,
                    sent_at = Now
                });
            }
            else
            {
                app.application_status = "REJECTED";
                app.reviewed_by = actor.UserId;
                app.reviewer_role = RoleCodes.WardAuthority;
                app.reviewed_at = Now;
                app.review_decision_reason = decision.Reason.Trim();

                if (app.slot.slot_status == "PENDING_APPLICATION")
                {
                    app.slot.slot_status = "AVAILABLE";
                }

                db.AuditLogs.Add(new AuditLog
                {
                    actor_user_id = actor.UserId,
                    action = "PERMIT_REJECTED",
                    entity_type = "RentalApplication",
                    entity_id = app.application_id,
                    details = $"Cán bộ {actor.Name} từ chối cấp phép. Lý do: {decision.Reason.Trim()}",
                    created_at = Now
                });

                db.Notifications.Add(new Notification
                {
                    user_id = app.registration.vendor.user_id,
                    notification_type = "PERMIT_APPLICATION_REJECTED",
                    title = "Đơn xin cấp phép hè phố bị từ chối",
                    body = $"UBND Phường đã từ chối cấp phép cho ô {app.slot.slot_code}. Lý do: {decision.Reason.Trim()}",
                    related_entity_type = "RentalApplication",
                    related_entity_id = app.application_id,
                    is_read = false,
                    sent_at = Now
                });
            }
        }, ct);

        return await GetRentalApplicationDetailAsync(actor, applicationId, ct);
    }

    /// <summary>Prices a term exactly as the vendor's quote did (FeeQuoteCalculator) and splits it
    /// into instalments (FeeInstalmentPlanner), so an approved contract never costs more or less
    /// than what was quoted. A renewal skips ONE_TIME fees and the deposit.</summary>
    private async Task<FeePlan> PlanTermAsync(
        SidewalkSlot slot, int termDays, DateOnly startDate, bool isRenewal, CancellationToken ct)
    {
        var components = await FeeComponentsByZoneAsync([slot.zone.zone_id], ct);
        return FeeInstalmentPlanner.Plan(QuoteTerm(slot, components[slot.zone.zone_id], termDays, isRenewal), startDate);
    }

    /// <summary>Priced at the slot's own price when the ward set one, else its zone's.</summary>
    private static StreetBiz.Application.DTOs.Sidewalk.FeeQuoteDto QuoteTerm(
        SidewalkSlot slot, IReadOnlyList<FeeComponentRow> components, int termDays, bool isRenewal) =>
        FeeQuoteCalculator.Calculate(
            0,
            new ZonePricing(
                slot.zone.price_per_day, slot.zone.price_per_month, slot.zone.rental_mode, slot.zone.quarter_discount_percent)
                .WithOverride(slot.price_override),
            termDays,
            components,
            isRenewal);

    /// <summary>Every listed zone gets an entry, empty when it has no fee components.</summary>
    private async Task<Dictionary<int, IReadOnlyList<FeeComponentRow>>> FeeComponentsByZoneAsync(
        IReadOnlyCollection<int> zoneIds, CancellationToken ct)
    {
        var rows = await db.ZoneFeeComponents.AsNoTracking()
            .Where(c => zoneIds.Contains(c.zone_id))
            .OrderBy(c => c.sort_order).ThenBy(c => c.component_id)
            .Select(c => new
            {
                c.zone_id,
                Row = new FeeComponentRow(c.component_id, c.component_name, c.calc_basis, c.unit_amount, c.sort_order, c.legal_basis),
            })
            .ToListAsync(ct);
        return zoneIds.Distinct().ToDictionary(
            id => id,
            id => (IReadOnlyList<FeeComponentRow>)rows.Where(r => r.zone_id == id).Select(r => r.Row).ToList());
    }

    private static void AddInstalments(FeeSchedule schedule, FeePlan plan)
    {
        foreach (var instalment in plan.Instalments.OrderBy(i => i.Ordinal))
        {
            schedule.FeeScheduleItems.Add(new FeeScheduleItem
            {
                due_date = instalment.DueDate,
                amount = instalment.Amount,
                deposit_amount = instalment.Deposit,
                item_status = DebtStatuses.FeeItemPending,
            });
        }
    }

    /// <summary>EVENT zones (Phase C) only accept a term that fits within their event window --
    /// unlike STANDARD zones, which have no such end date. Returns null when the zone is
    /// STANDARD or the term fits.</summary>
    private static string? EventZoneBlocker(PricingZone zone, int requestedTermDays, DateOnly startDate)
    {
        if (zone.rental_mode != RentalModes.Event)
        {
            return null;
        }

        if (zone.event_end_date is not { } eventEnd)
        {
            return "Khu vực sự kiện chưa cấu hình ngày kết thúc.";
        }

        var termEnd = startDate.AddDays(requestedTermDays - 1);
        return termEnd > eventEnd
            ? $"Thời hạn thuê vượt quá ngày kết thúc sự kiện ({eventEnd:dd/MM/yyyy})."
            : null;
    }
    #endregion

    #region Renewal Applications (WARD-09)
    private sealed record RenewalComplianceSnapshot(
        IReadOnlyList<string> Blockers,
        WardVendorComplianceScorecardDto Scorecard);

    private static bool IsUnpaidPenalty(Penalty penalty) =>
        penalty.penalty_status == DebtStatuses.PenaltyUnpaid;

    private static DigitalPermit? SelectCurrentPermit(IEnumerable<DigitalPermit> permits) =>
        permits
            .OrderBy(p => p.permit_status == PermitStatuses.Revoked ? 1 : 0)
            .ThenByDescending(p => p.issued_at)
            .FirstOrDefault();

    private async Task<RenewalComplianceSnapshot> BuildRenewalComplianceSnapshotAsync(
        RenewalRequest renewal,
        BusinessRegistration registration,
        CancellationToken ct)
    {
        var contract = renewal.contract;
        var blockers = new List<string>();

        if (registration.registration_status != "APPROVED")
        {
            blockers.Add("Hồ sơ đăng ký điểm kinh doanh liên kết chưa được phê duyệt hoặc đã hết hiệu lực (BR-16).");
        }

        if (contract.contract_status != ContractStatuses.Active)
        {
            blockers.Add($"Hợp đồng hiện tại không ở trạng thái ACTIVE (Trạng thái hiện tại: {contract.contract_status}).");
        }

        if (contract.slot.slot_status == SlotStatuses.Suspended)
        {
            blockers.Add("Ô hè phố đang bị tạm dừng khai thác hoặc điều chỉnh quy hoạch.");
        }

        var violations = await db.Violations.AsNoTracking()
            .Include(v => v.Penalty)
            .Where(v => v.contract_id == contract.contract_id || v.vendor_id == contract.vendor_id)
            .ToListAsync(ct);

        var penalties = violations.Where(v => v.Penalty != null).Select(v => v.Penalty!).ToList();
        var unpaidPenalties = penalties.Where(IsUnpaidPenalty).ToList();
        if (unpaidPenalties.Count > 0)
        {
            blockers.Add($"Điểm bán đang có {unpaidPenalties.Count} quyết định xử phạt vi phạm chưa hoàn thành nộp phạt.");
        }

        // Same debt definition as IRentalContractRepository.HasOutstandingDebtAsync (which
        // already blocks SIDE-07 return-slot and BR-27 slot transfer): an OVERDUE fee item is
        // unpaid rent for the current term, not a violation penalty, so it needs its own blocker
        // here -- a vendor who owes the ward money for the term they're on should not have that
        // term automatically extended.
        var hasOverdueFee = await db.FeeScheduleItems.AsNoTracking()
            .AnyAsync(i => i.fee_schedule.contract_id == contract.contract_id
                && i.item_status == DebtStatuses.FeeItemOverdue, ct);
        if (hasOverdueFee)
        {
            blockers.Add("Hợp đồng đang có khoản phí thuê hè phố quá hạn chưa thanh toán cho kỳ hiện tại.");
        }

        var permit = SelectCurrentPermit(await db.DigitalPermits.AsNoTracking()
            .Where(p => p.contract_id == contract.contract_id)
            .ToListAsync(ct));
        var permitStatus = permit?.permit_status ?? "NO_PERMIT";
        if (permit is null)
        {
            blockers.Add("Hợp đồng chưa có giấy phép số QR để gia hạn hiệu lực.");
        }
        else if (permit.permit_status == PermitStatuses.Revoked)
        {
            blockers.Add("Giấy phép sử dụng hè phố đã bị thu hồi (REVOKED).");
        }
        else if (permit.permit_status == PermitStatuses.Suspended)
        {
            blockers.Add("Giấy phép sử dụng hè phố đang bị tạm đình chỉ (SUSPENDED).");
        }

        var reports = await db.VendorReports.AsNoTracking()
            .Where(r => r.vendor_id == contract.vendor_id
                || (permit != null && r.scanned_permit_id == permit.permit_id)
                || r.slot_id == contract.slot_id)
            .ToListAsync(ct);

        var inspections = permit is not null
            ? await db.PermitScanLogs.AsNoTracking()
                .Where(s => s.permit_id == permit.permit_id && s.scan_context == "WARD_INSPECTION")
                .CountAsync(ct)
            : 0;

        var isClean = violations.Count == 0
            && unpaidPenalties.Count == 0
            && !hasOverdueFee
            && reports.Count == 0
            && registration.registration_status == "APPROVED"
            && contract.contract_status == ContractStatuses.Active
            && contract.slot.slot_status != SlotStatuses.Suspended
            && permitStatus == PermitStatuses.Active;

        var scorecard = new WardVendorComplianceScorecardDto(
            TotalInspections: inspections,
            ViolationCount: violations.Count,
            UnpaidPenaltyCount: unpaidPenalties.Count,
            TotalPenaltyAmount: penalties.Sum(p => p.amount),
            ReportCount: reports.Count,
            CurrentPermitStatus: permitStatus,
            IsCleanRecord: isClean);

        return new RenewalComplianceSnapshot(blockers, scorecard);
    }

    public async Task<IReadOnlyList<WardRenewalListItemDto>> ListRenewalsAsync(
        WardActor actor,
        string? status,
        int page,
        CancellationToken ct)
    {
        var query = db.RenewalRequests.AsNoTracking()
            .Include(x => x.contract).ThenInclude(c => c.slot).ThenInclude(s => s.zone)
            .Include(x => x.contract).ThenInclude(c => c.application).ThenInclude(a => a.registration)
            .Where(x => x.contract.slot.zone.ward_unit_id == actor.WardId);

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(x => x.renewal_status == status);
        }

        var offset = (page - 1) * 20;
        var renewals = await query
            .OrderByDescending(x => x.created_at)
            .Skip(offset)
            .Take(20)
            .ToListAsync(ct);

        var contractIds = renewals.Select(r => r.contract_id).Distinct().ToList();
        var vendorIds = renewals.Select(r => r.contract.vendor_id).Distinct().ToList();
        var slotIds = renewals.Select(r => r.contract.slot_id).Distinct().ToList();

        var violations = await db.Violations.AsNoTracking()
            .Include(v => v.Penalty)
            .Where(v => (v.contract_id.HasValue && contractIds.Contains(v.contract_id.Value))
                || (v.vendor_id.HasValue && vendorIds.Contains(v.vendor_id.Value)))
            .ToListAsync(ct);

        var permits = await db.DigitalPermits.AsNoTracking()
            .Where(p => contractIds.Contains(p.contract_id))
            .ToListAsync(ct);
        var permitByContract = permits
            .GroupBy(p => p.contract_id)
            .ToDictionary(g => g.Key, g => SelectCurrentPermit(g)!);

        var permitIds = permitByContract.Values.Select(p => p.permit_id).ToList();
        var reports = await db.VendorReports.AsNoTracking()
            .Where(r => (r.vendor_id.HasValue && vendorIds.Contains(r.vendor_id.Value))
                || (r.slot_id.HasValue && slotIds.Contains(r.slot_id.Value))
                || (r.scanned_permit_id.HasValue && permitIds.Contains(r.scanned_permit_id.Value)))
            .ToListAsync(ct);

        // Same debt definition as BuildRenewalComplianceSnapshotAsync / HasOutstandingDebtAsync.
        var contractIdsWithOverdueFee = (await db.FeeScheduleItems.AsNoTracking()
            .Where(i => contractIds.Contains(i.fee_schedule.contract_id) && i.item_status == DebtStatuses.FeeItemOverdue)
            .Select(i => i.fee_schedule.contract_id)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        var componentsByZone = await FeeComponentsByZoneAsync(
            renewals.Select(r => r.contract.slot.zone.zone_id).ToList(), ct);

        var result = new List<WardRenewalListItemDto>();
        foreach (var r in renewals)
        {
            var reg = r.contract.application.registration;
            var vendorName = reg.display_name;
            var currentEnd = r.contract.end_date;
            var proposedEnd = currentEnd.AddDays(r.requested_term_days);
            var zone = r.contract.slot.zone;
            var pricePerDay = zone.price_per_day;
            // What approving it will bill: the renewal quote (no one-time fee, no new deposit).
            var totalFee = QuoteTerm(r.contract.slot, componentsByZone[zone.zone_id], r.requested_term_days, isRenewal: true).Total;

            var vList = violations.Where(v => v.contract_id == r.contract_id || v.vendor_id == r.contract.vendor_id).ToList();
            var vCount = vList.Count;
            var hasUnpaidPenalty = vList.Any(v => v.Penalty != null && IsUnpaidPenalty(v.Penalty));
            permitByContract.TryGetValue(r.contract_id, out var permit);
            var reportCount = reports.Count(report => report.vendor_id == r.contract.vendor_id
                || report.slot_id == r.contract.slot_id
                || (permit != null && report.scanned_permit_id == permit.permit_id));

            var isClean = vCount == 0
                && !hasUnpaidPenalty
                && !contractIdsWithOverdueFee.Contains(r.contract_id)
                && reportCount == 0
                && reg.registration_status == "APPROVED"
                && r.contract.contract_status == ContractStatuses.Active
                && r.contract.slot.slot_status != SlotStatuses.Suspended
                && permit?.permit_status == PermitStatuses.Active;

            var slaDueAt = RenewalSlaDueAt(r.created_at);
            var isOverdue = RenewalStatuses.Open.Contains(r.renewal_status) && Now > slaDueAt;

            result.Add(new WardRenewalListItemDto(
                Id(r.renewal_id),
                r.contract_id,
                r.contract.slot.slot_code,
                r.contract.slot.zone.zone_code ?? r.contract.slot.zone.zone_name,
                vendorName,
                r.renewal_status,
                r.requested_term_days,
                currentEnd,
                proposedEnd,
                pricePerDay,
                totalFee,
                isClean,
                vCount,
                r.created_at,
                slaDueAt,
                isOverdue));
        }

        return result;
    }

    public async Task<WardRenewalDetailDto> GetRenewalDetailAsync(
        WardActor actor,
        long renewalId,
        CancellationToken ct)
    {
        var renewal = await db.RenewalRequests.AsNoTracking()
            .Include(x => x.contract).ThenInclude(c => c.slot).ThenInclude(s => s.zone)
            .Include(x => x.contract).ThenInclude(c => c.vendor).ThenInclude(v => v.user)
            .Include(x => x.contract).ThenInclude(c => c.application).ThenInclude(a => a.registration)
            .SingleOrDefaultAsync(x => x.renewal_id == renewalId, ct);

        if (renewal is null || renewal.contract.slot.zone.ward_unit_id != actor.WardId)
        {
            throw new NotFoundException("Không tìm thấy đơn xin gia hạn tại địa bàn của bạn.");
        }

        var contract = renewal.contract;
        var reg = contract.application.registration;
        var regId = reg.registration_id;
        var regStatus = reg.registration_status;
        var vendorName = reg.display_name;
        var vendorPhone = contract.vendor.user.phone_number;
        var vendorType = reg.vendor_type;

        var today = TodayVn;
        var currentEndDate = contract.end_date;
        var remainingDays = currentEndDate.DayNumber - today.DayNumber;
        var proposedEndDate = currentEndDate.AddDays(renewal.requested_term_days);

        var pricePerDay = contract.slot.zone.price_per_day;
        var renewalComponents = await FeeComponentsByZoneAsync([contract.slot.zone.zone_id], ct);
        var totalFee = QuoteTerm(
            contract.slot, renewalComponents[contract.slot.zone.zone_id], renewal.requested_term_days, isRenewal: true).Total;

        var compliance = await BuildRenewalComplianceSnapshotAsync(renewal, reg, ct);
        var canApprove = (renewal.renewal_status is RenewalStatuses.Pending or RenewalStatuses.UnderReview)
            && compliance.Blockers.Count == 0;
        var isFastTrack = canApprove && compliance.Scorecard.IsCleanRecord;

        var slaDueAt = RenewalSlaDueAt(renewal.created_at);
        var isOverdue = RenewalStatuses.Open.Contains(renewal.renewal_status) && Now > slaDueAt;

        return new WardRenewalDetailDto(
            Id(renewal.renewal_id),
            contract.contract_id,
            renewal.renewal_status,
            renewal.requested_term_days,
            currentEndDate,
            proposedEndDate,
            remainingDays,
            contract.slot_id,
            contract.slot.slot_code,
            contract.slot.zone.zone_code ?? contract.slot.zone.zone_name,
            contract.slot.width_meters ?? 0,
            contract.slot.length_meters ?? 0,
            pricePerDay,
            totalFee,
            contract.vendor_id,
            vendorName,
            vendorPhone,
            vendorType,
            regId,
            regStatus,
            renewal.review_decision_reason,
            renewal.reviewed_by?.ToString(CultureInfo.InvariantCulture),
            renewal.reviewed_at,
            canApprove,
            isFastTrack,
            compliance.Blockers,
            compliance.Scorecard,
            renewal.created_at,
            slaDueAt,
            isOverdue);
    }

    public async Task<WardRenewalDetailDto> DecideRenewalAsync(
        WardActor actor,
        long renewalId,
        WardRenewalDecision decision,
        CancellationToken ct)
    {
        await Write(async () =>
        {
            var renewal = await db.RenewalRequests
                .Include(x => x.contract).ThenInclude(c => c.slot).ThenInclude(s => s.zone)
                .Include(x => x.contract).ThenInclude(c => c.vendor)
                .Include(x => x.contract).ThenInclude(c => c.application).ThenInclude(a => a.registration)
                .SingleOrDefaultAsync(x => x.renewal_id == renewalId, ct);

            if (renewal is null || renewal.contract.slot.zone.ward_unit_id != actor.WardId)
            {
                throw new NotFoundException("Không tìm thấy đơn xin gia hạn tại địa bàn của bạn.");
            }

            if (!string.Equals(renewal.renewal_status, decision.ExpectedStatus, StringComparison.OrdinalIgnoreCase))
            {
                throw new ConflictException("Đơn đã được xử lý hoặc thay đổi trạng thái trước đó. Vui lòng tải lại.");
            }

            if (renewal.renewal_status is not (RenewalStatuses.Pending or RenewalStatuses.UnderReview))
            {
                throw new ConflictException("Đơn gia hạn đã có quyết định cuối cùng. Vui lòng tải lại hồ sơ.");
            }

            var isApprove = string.Equals(decision.Decision, "APPROVE", StringComparison.OrdinalIgnoreCase);
            var reason = decision.Reason.Trim();

            if (isApprove)
            {
                var compliance = await BuildRenewalComplianceSnapshotAsync(
                    renewal,
                    renewal.contract.application.registration,
                    ct);
                if (compliance.Blockers.Count > 0)
                {
                    throw new DomainRuleException(string.Join(" ", compliance.Blockers));
                }

                var currentEndDate = renewal.contract.end_date;
                var newEndDate = currentEndDate.AddDays(renewal.requested_term_days);

                renewal.renewal_status = "APPROVED";
                renewal.new_end_date = newEndDate;
                renewal.reviewed_by = actor.UserId;
                renewal.reviewer_role = RoleCodes.WardAuthority;
                renewal.reviewed_at = Now;
                renewal.review_decision_reason = reason;

                renewal.contract.end_date = newEndDate;

                // The renewal term is billed as a renewal (no one-time fee, no second deposit) from
                // the day after the old end date. Its instalments are appended to the contract's
                // open schedule: superseding it would hide instalments already paid or still due
                // for the original term.
                var plan = await PlanTermAsync(
                    renewal.contract.slot, renewal.requested_term_days, currentEndDate.AddDays(1), isRenewal: true, ct);

                var activeFee = await db.FeeSchedules
                    .SingleOrDefaultAsync(fs => fs.contract_id == renewal.contract_id && fs.superseded_at == null, ct);
                if (activeFee is null)
                {
                    var highestRevision = await db.FeeSchedules
                        .Where(fs => fs.contract_id == renewal.contract_id)
                        .MaxAsync(fs => (int?)fs.revision, ct) ?? 0;
                    activeFee = new FeeSchedule
                    {
                        contract_id = renewal.contract_id,
                        revision = highestRevision + 1,
                        total_amount = 0m,
                        generated_at = Now
                    };
                    db.FeeSchedules.Add(activeFee);
                }

                activeFee.total_amount += plan.Total;
                AddInstalments(activeFee, plan);

                db.AuditLogs.Add(new AuditLog
                {
                    actor_user_id = actor.UserId,
                    action = "RENEWAL_APPROVED",
                    entity_type = "RenewalRequest",
                    entity_id = renewal.renewal_id,
                    details = $"Cán bộ {actor.Name} phê duyệt gia hạn hợp đồng #{renewal.contract_id} tại ô {renewal.contract.slot.slot_code} thêm {renewal.requested_term_days} ngày đến {newEndDate:yyyy-MM-dd}. Lý do: {reason}",
                    created_at = Now
                });

                db.Notifications.Add(new Notification
                {
                    user_id = renewal.contract.vendor.user_id,
                    notification_type = "RENEWAL_APPROVED",
                    title = "Đã được phê duyệt gia hạn hợp đồng hè phố",
                    body = $"UBND Phường đã phê duyệt gia hạn hợp đồng thuê hè phố ô {renewal.contract.slot.slot_code} thêm {renewal.requested_term_days} ngày đến hết ngày {newEndDate:dd/MM/yyyy}. Giấy phép số QR đã tự động cập nhật thời hạn mới.",
                    related_entity_type = "RenewalRequest",
                    related_entity_id = renewal.renewal_id,
                    is_read = false,
                    sent_at = Now
                });
            }
            else
            {
                renewal.renewal_status = "REJECTED";
                renewal.reviewed_by = actor.UserId;
                renewal.reviewer_role = RoleCodes.WardAuthority;
                renewal.reviewed_at = Now;
                renewal.review_decision_reason = reason;

                db.AuditLogs.Add(new AuditLog
                {
                    actor_user_id = actor.UserId,
                    action = "RENEWAL_REJECTED",
                    entity_type = "RenewalRequest",
                    entity_id = renewal.renewal_id,
                    details = $"Cán bộ {actor.Name} từ chối gia hạn hợp đồng #{renewal.contract_id} tại ô {renewal.contract.slot.slot_code}. Lý do: {reason}",
                    created_at = Now
                });

                db.Notifications.Add(new Notification
                {
                    user_id = renewal.contract.vendor.user_id,
                    notification_type = "RENEWAL_REJECTED",
                    title = "Yêu cầu gia hạn hợp đồng hè phố bị từ chối",
                    body = $"UBND Phường đã từ chối yêu cầu gia hạn hợp đồng ô {renewal.contract.slot.slot_code}. Lý do: {reason}",
                    related_entity_type = "RenewalRequest",
                    related_entity_id = renewal.renewal_id,
                    is_read = false,
                    sent_at = Now
                });
            }
        }, ct);

        return await GetRenewalDetailAsync(actor, renewalId, ct);
    }

    /// <summary>
    /// Idea 4 (WARD-09): batch fast-approval for the officer's Fast-track filtered queue.
    /// Each item runs through the same DecideRenewalAsync as a single-item decision -- its own
    /// Serializable transaction, its own BR-16/contract-status checks, its own AuditLog/
    /// Notification -- so a batch call is exactly "click Approve N times" with one shared
    /// reason, never a shortcut that skips any check a single approval would run. One item
    /// failing (stale status, newly-ineligible vendor, etc.) never aborts the rest.
    /// </summary>
    public async Task<WardRenewalBatchDecisionResult> BatchDecideRenewalsAsync(
        WardActor actor,
        WardRenewalBatchDecisionRequest request,
        CancellationToken ct)
    {
        var isApprove = string.Equals(request.Decision, "APPROVE", StringComparison.OrdinalIgnoreCase);
        var results = new List<WardRenewalBatchDecisionItemResult>();

        foreach (var item in request.Items)
        {
            try
            {
                var detail = await DecideRenewalAsync(
                    actor,
                    item.RenewalId,
                    new WardRenewalDecision(request.Decision, request.Reason, item.ExpectedStatus),
                    ct);

                results.Add(new WardRenewalBatchDecisionItemResult(
                    item.RenewalId,
                    Success: true,
                    NewEndDate: isApprove ? detail.CurrentEndDate : null));
            }
            catch (Exception ex) when (ex is NotFoundException or ConflictException or DomainRuleException)
            {
                results.Add(new WardRenewalBatchDecisionItemResult(
                    item.RenewalId, Success: false, ErrorMessage: ex.Message));
            }
        }

        return new WardRenewalBatchDecisionResult(
            TotalRequested: request.Items.Count,
            SuccessCount: results.Count(r => r.Success),
            FailureCount: results.Count(r => !r.Success),
            Results: results);
    }
    #endregion

    #region On-site Inspection & Permit Actions
    public async Task<InspectWardPermitResult> InspectPermitAsync(
        WardActor actor,
        InspectWardPermitRequest request,
        CancellationToken ct)
    {
        var scanned = request.PermitCodeOrPayload?.Trim() ?? "";
        // A printed board's QR is a /q/{token} link (PermitQrText); older permits carry the bare token.
        var raw = PermitQrText.ExtractToken(scanned);

        long? targetContractId = null;
        if (permitTokens.TryParse(raw, out var claims))
        {
            targetContractId = claims.ContractId;
        }

        var viewQuery = db.vw_PermitValidities.AsNoTracking();
        vw_PermitValidity? validity = null;

        if (targetContractId.HasValue)
        {
            validity = await viewQuery.FirstOrDefaultAsync(x => x.contract_id == targetContractId.Value, ct);
        }

        validity ??= await viewQuery.FirstOrDefaultAsync(x => x.qr_payload == raw, ct);

        // A typed permit or contract number is sequential, so it is only accepted for the officer's
        // own ward; another ward's permit needs the signed QR, as the public check does.
        var foundByNumber = false;
        if (validity is null && long.TryParse(raw, out var parsedId))
        {
            // One number can be a permit number here and a contract number there (permit 39 of
            // BD-04 and the permit of contract 39 in another ward). Taking whichever row came first
            // answered "not found" for a real permit of this ward. Prefer this ward's rows, and a
            // permit number over a contract number, since that is what the board prints.
            var matches = await viewQuery
                .Where(x => x.permit_id == parsedId || x.contract_id == parsedId)
                .ToListAsync(ct);
            if (matches.Count > 0)
            {
                var contractIds = matches.Select(x => x.contract_id).Distinct().ToList();
                var ownContracts = (await db.RentalContracts.AsNoTracking()
                        .Where(c => contractIds.Contains(c.contract_id) && c.slot.zone.ward_unit_id == actor.WardId)
                        .Select(c => c.contract_id)
                        .ToListAsync(ct))
                    .ToHashSet();
                validity = matches
                    .OrderByDescending(x => ownContracts.Contains(x.contract_id))
                    .ThenByDescending(x => x.permit_id == parsedId)
                    .First();
            }

            foundByNumber = validity is not null;
        }

        var contract = validity is null
            ? null
            : await db.RentalContracts.AsNoTracking()
                .Include(c => c.slot).ThenInclude(s => s.zone)
                .Include(c => c.vendor).ThenInclude(v => v.BusinessRegistrations)
                .SingleOrDefaultAsync(c => c.contract_id == validity.contract_id, ct);
        var isOwnWard = contract?.slot.zone.ward_unit_id == actor.WardId;

        if (validity is null || (foundByNumber && !isOwnWard))
        {
            return new InspectWardPermitResult(
                Found: false, IsValid: false, EffectiveStatus: "NOT_FOUND",
                PermitId: null, ContractId: null, VendorId: null, VendorName: null,
                SlotId: null, SlotCode: null, SlotStreet: null, Width: null, Length: null,
                StartDate: null, EndDate: null, SlotLatitude: null, SlotLongitude: null,
                DistanceMeters: null, IsLocationMatched: false,
                LocationWarning: "Không tìm thấy giấy phép hợp lệ trên hệ thống.",
                AiVisionResult: null);
        }

        var slot = contract?.slot;
        var vendorName = contract?.vendor.BusinessRegistrations.FirstOrDefault()?.display_name
            ?? $"Hộ kinh doanh #{validity.vendor_id}";

        // effective_status (vw_PermitValidity) can only ever be VALID/NOT_YET_VALID/SUSPENDED/
        // EXPIRED/REVOKED -- it is never "ACTIVE" (that's the raw DigitalPermits.permit_status
        // column instead). Comparing against "ACTIVE" here made every scanned permit, including
        // genuinely valid ones, always report as invalid.
        var isPermitValid = IsPermitEffectivelyValid(validity.effective_status);

        double? distanceMeters = null;
        var isLocationMatched = true;
        string? locationWarning = null;

        if (request.Latitude.HasValue && request.Longitude.HasValue && slot != null)
        {
            distanceMeters = CalculateDistanceMeters(
                request.Latitude.Value, request.Longitude.Value,
                (double)slot.latitude, (double)slot.longitude);

            // Urban GPS tolerance, shared with AIC-06's repeated-drift check below. This is a
            // deterministic distance calculation, not an AI judgement -- no [AI] label.
            if (distanceMeters > GeofenceDriftDefaults.ToleranceMeters)
            {
                isLocationMatched = false;
                locationWarning = $"Cảnh báo lệch vị trí: điểm quét thực tế cách ô cấp phép {Math.Round(distanceMeters.Value, 1)}m (vượt dung sai {GeofenceDriftDefaults.ToleranceMeters:0}m).";
            }
        }

        // Another ward's stall: this officer can confirm the permit but has no authority to act on
        // it, so neither the encroachment check (an action aid) nor the case ids are handed back.
        AiEncroachmentResult? aiVision = null;
        if (isOwnWard && !string.IsNullOrWhiteSpace(request.InspectionPhotoUrl))
        {
            aiVision = await aiService.AnalyzeInspectionPhotoAsync(
                request.InspectionPhotoUrl,
                slot?.width_meters.HasValue == true ? (double)slot.width_meters.Value : null,
                slot?.length_meters.HasValue == true ? (double)slot.length_meters.Value : null,
                ct);
        }

        var scanLog = new PermitScanLog
        {
            permit_id = validity.permit_id,
            qr_payload = scanned,
            scanned_by = actor.UserId,
            scan_context = "WARD_INSPECTION",
            scanner_role = RoleCodes.WardAuthority,
            scan_result = validity.effective_status ?? "UNKNOWN",
            photo_url = request.InspectionPhotoUrl,
            latitude = request.Latitude.HasValue ? (decimal)request.Latitude.Value : null,
            longitude = request.Longitude.HasValue ? (decimal)request.Longitude.Value : null,
            scanned_at = Now
        };
        db.PermitScanLogs.Add(scanLog);
        await db.SaveChangesAsync(ct);

        // BR-41: log AIC-02 against this specific scan, not the permit -- a later re-inspection
        // of the same permit gets its own log row and its own accept/reject.
        if (aiVision is { IsAiGenerated: true })
        {
            var aiLogId = await aiLogs.RecordAsync(
                AiFeatureCodes.InspectionPhoto, AiLogEntities.ScanLog, scanLog.scan_id, inputKey: null, aiVision, confidence: null, ct);
            aiVision = aiVision with { AiLogId = aiLogId };
        }

        return new InspectWardPermitResult(
            Found: true,
            IsValid: isPermitValid,
            EffectiveStatus: validity.effective_status ?? "UNKNOWN",
            PermitId: isOwnWard ? validity.permit_id : null,
            ContractId: isOwnWard ? validity.contract_id : null,
            VendorId: isOwnWard ? validity.vendor_id : null,
            VendorName: vendorName,
            SlotId: isOwnWard ? slot?.slot_id : null,
            SlotCode: slot?.slot_code,
            SlotStreet: slot?.zone.zone_code ?? slot?.zone.zone_name,
            Width: slot?.width_meters,
            Length: slot?.length_meters,
            StartDate: validity.start_date,
            EndDate: validity.end_date,
            SlotLatitude: slot != null ? (double)slot.latitude : null,
            SlotLongitude: slot != null ? (double)slot.longitude : null,
            DistanceMeters: distanceMeters.HasValue ? Math.Round(distanceMeters.Value, 1) : null,
            IsLocationMatched: isLocationMatched,
            LocationWarning: locationWarning,
            AiVisionResult: aiVision,
            IsOwnWard: isOwnWard,
            Survey: isOwnWard ? await SlotSurveys.ForContractAsync(db, validity.contract_id, ct) : null,
            ScanId: isOwnWard ? scanLog.scan_id : null);
    }

    public async Task<bool> ExecutePermitActionAsync(
        WardActor actor,
        long permitId,
        WardPermitActionRequest request,
        CancellationToken ct)
    {
        var permit = await db.DigitalPermits
            .Include(p => p.contract).ThenInclude(c => c.slot).ThenInclude(s => s.zone)
            .SingleOrDefaultAsync(p => p.permit_id == permitId, ct);

        if (permit is null || permit.contract.slot.zone.ward_unit_id != actor.WardId)
        {
            throw new NotFoundException("Không tìm thấy giấy phép tại địa bàn phường của bạn.");
        }

        var isSuspend = string.Equals(request.Action, "SUSPEND", StringComparison.OrdinalIgnoreCase);
        var isReinstate = string.Equals(request.Action, "REINSTATE", StringComparison.OrdinalIgnoreCase);

        // Revocation is a decision of its own: a notice, the vendor's explanation, then the
        // decision and the settlement (PermitRevocationService). One click never ends a contract.
        if (!isSuspend && !isReinstate)
        {
            throw new DomainRuleException(RevocationTerms.UseTwoStepRevocation);
        }

        if (permit.permit_status == PermitStatuses.Revoked
            || permit.contract.contract_status is not (ContractStatuses.Active or ContractStatuses.Suspended)
            || permit.contract.end_date < TodayVn)
        {
            throw new ConflictException("Giấy phép đã bị thu hồi hoặc hợp đồng đã kết thúc, không xử lý thêm được.");
        }

        if (isSuspend && permit.permit_status != PermitStatuses.Active)
        {
            throw new ConflictException("Giấy phép đang bị đình chỉ rồi.");
        }

        if (isReinstate && permit.permit_status != PermitStatuses.Suspended)
        {
            throw new ConflictException("Giấy phép không bị đình chỉ nên không cần gỡ.");
        }

        var newStatus = isSuspend ? PermitStatuses.Suspended : PermitStatuses.Active;
        var suspendedUntil = isSuspend && request.SuspensionMonths is { } months
            ? PermitSuspensionTerms.LastDay(TodayVn, months)
            : (DateOnly?)null;

        if (isReinstate)
        {
            // Who suspended it, when and why stay in AuditLogs.
            LiftSuspension(permit);
        }
        else
        {
            SuspendPermit(permit, request.Reason.Trim(), suspendedUntil);
        }

        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = isReinstate ? "PERMIT_REINSTATED" : $"PERMIT_{newStatus}",
            entity_type = "DigitalPermit",
            entity_id = permit.permit_id,
            details = $"Cán bộ {actor.Name} quyết định {(isReinstate ? "gỡ đình chỉ" : newStatus)} giấy phép. Lý do: {request.Reason.Trim()}" +
                      (suspendedUntil is { } auditUntil
                          ? $"{EndOfSentence(request.Reason)} Thời hạn đình chỉ {request.SuspensionMonths} tháng, đến hết ngày {auditUntil:dd/MM/yyyy}."
                          : ""),
            created_at = Now
        });

        // The contract names the vendor; the notification belongs to that vendor's account.
        var vendorUserId = await db.Vendors.AsNoTracking()
            .Where(v => v.vendor_id == permit.contract.vendor_id)
            .Select(v => v.user_id)
            .SingleAsync(ct);
        db.Notifications.Add(new Notification
        {
            user_id = vendorUserId,
            notification_type = isReinstate ? "PERMIT_REINSTATED" : "PERMIT_STATUS_SUSPENDED",
            title = isReinstate ? "Giấy phép sử dụng hè phố đã được gỡ đình chỉ"
                : "Giấy phép sử dụng hè phố bị tạm đình chỉ",
            body = $"UBND Phường đã {(isReinstate ? "gỡ đình chỉ" : "tạm đình chỉ")} giấy phép tại ô {permit.contract.slot.slot_code}. Lý do: {request.Reason.Trim()}" +
                   (suspendedUntil is { } noticeUntil
                       ? $"{EndOfSentence(request.Reason)} Giấy phép có hiệu lực trở lại từ ngày {noticeUntil.AddDays(1):dd/MM/yyyy}."
                       : ""),
            related_entity_type = "DigitalPermit",
            related_entity_id = permit.permit_id,
            is_read = false,
            sent_at = Now
        });

        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Suspends a permit and its contract, for a set time when <paramref name="until"/> is
    /// given (its last day; PermitSuspensionExpiry lifts it the day after). The contract stays
    /// legally in force under suspension -- the slot stays occupied, since this is no termination.</summary>
    private void SuspendPermit(DigitalPermit permit, string reason, DateOnly? until)
    {
        permit.contract.Apply(ContractAction.Suspend);
        permit.permit_status = PermitStatuses.Suspended;
        permit.suspended_at = Now;
        permit.suspension_reason = reason;
        permit.suspended_until = until;
    }

    /// <summary>The full stop a free-text reason needs before another sentence follows it.</summary>
    private static string EndOfSentence(string text) => text.TrimEnd().EndsWith('.') ? "" : ".";

    /// <summary>Lifts a permit's suspension and puts its contract back in force. A contract that ended
    /// meanwhile stays ended, without blocking the caller: annulling the penalty that suspended it must still work.</summary>
    internal static void LiftSuspension(DigitalPermit permit)
    {
        if (ContractLifecycle.CanApply(permit.contract.contract_status, ContractAction.Reinstate))
        {
            permit.contract.Apply(ContractAction.Reinstate);
        }

        permit.permit_status = PermitStatuses.Active;
        permit.suspended_at = null;
        permit.suspension_reason = null;
        permit.suspended_until = null;
    }
    #endregion

    #region Violations & Sanctions (2-Step Administrative Flow)
    public async Task<IReadOnlyList<PenaltyScheduleItemDto>> ListPenaltySchedulesAsync(
        WardActor actor,
        DateOnly? asOf,
        CancellationToken ct)
    {
        var day = asOf ?? TodayVn;
        var list = await db.PenaltyFeeSchedules.AsNoTracking()
            .Include(s => s.violation_typeNavigation)
            .Where(s => s.ward_unit_id == actor.WardId
                        && s.violation_typeNavigation.is_active
                        && s.effective_from <= day
                        && (s.effective_to == null || s.effective_to > day))
            .OrderBy(s => s.penalty_schedule_id)
            .Select(s => new PenaltyScheduleItemDto(
                s.penalty_schedule_id,
                s.violation_type,
                s.violation_typeNavigation.description,
                s.penalty_amount,
                s.legal_basis,
                s.allows_warning,
                s.permit_suspension_min_months,
                s.permit_suspension_max_months,
                s.allows_confiscation))
            .ToListAsync(ct);

        return list;
    }

    public async Task<IReadOnlyList<WardViolationListItemDto>> ListViolationsAsync(
        WardActor actor,
        string? status,
        int page,
        CancellationToken ct)
    {
        var query = db.Violations.AsNoTracking()
            .Include(v => v.Penalty)
            .Include(v => v.violation_typeNavigation)
            .Include(v => v.slot).ThenInclude(s => s!.zone)
            .Include(v => v.vendor).ThenInclude(vnd => vnd!.BusinessRegistrations)
            .Include(v => v.UserAccount)
            .Where(InWard(actor.WardId));

        // Filter on the stage the list itself shows (see WardViolationListStatuses), before paging.
        var stages = WardViolationListStatuses.Parse(status);
        if (stages.Count > 0)
        {
            var wantsPending = stages.Contains(WardViolationListStatuses.PendingSanction);
            var penaltyStatuses = stages.Where(s => s != WardViolationListStatuses.PendingSanction).ToList();
            query = query.Where(v =>
                (wantsPending && v.Penalty == null)
                || (v.Penalty != null && penaltyStatuses.Contains(v.Penalty.penalty_status)));
        }

        var offset = (page - 1) * 20;
        var items = await query
            .OrderByDescending(v => v.recorded_at)
            .Skip(offset)
            .Take(20)
            .Select(v => new WardViolationListItemDto(
                v.violation_id,
                v.contract_id,
                v.slot != null ? v.slot.slot_code : "N/A",
                v.vendor != null && v.vendor.BusinessRegistrations.Any()
                    ? v.vendor.BusinessRegistrations.First().display_name
                    : "Hộ kinh doanh",
                v.violation_type,
                v.violation_typeNavigation.description,
                v.Penalty != null ? v.Penalty.penalty_status : WardViolationListStatuses.PendingSanction,
                v.Penalty != null ? v.Penalty.amount : null,
                v.recorded_at,
                v.UserAccount != null ? v.UserAccount.full_name ?? "Cán bộ" : "Cán bộ tuần tra"))
            .ToListAsync(ct);

        return items;
    }

    public async Task<WardViolationDetailDto> GetViolationDetailAsync(
        WardActor actor,
        long violationId,
        CancellationToken ct)
    {
        var v = await db.Violations.AsNoTracking()
            .Include(x => x.Penalty)
            .Include(x => x.violation_typeNavigation)
            .Include(x => x.slot).ThenInclude(s => s!.zone)
            .Include(x => x.vendor).ThenInclude(vnd => vnd!.BusinessRegistrations)
            .Include(x => x.UserAccount)
            .Where(InWard(actor.WardId))
            .SingleOrDefaultAsync(x => x.violation_id == violationId, ct);

        if (v is null)
        {
            throw new NotFoundException("Không tìm thấy biên bản vi phạm.");
        }

        var vendorName = v.vendor?.BusinessRegistrations.FirstOrDefault()?.display_name ?? "Hộ kinh doanh";
        var recordedByName = v.UserAccount?.full_name ?? "Cán bộ tuần tra";

        // Rule-based repeat-offender count -- not an LLM call, just a count query.
        // Gives the officer context ("3rd violation in 90 days") for free.
        var since = Now.AddDays(-90);
        var recentCount = v.vendor_id.HasValue
            ? await db.Violations.AsNoTracking()
                .CountAsync(x => x.vendor_id == v.vendor_id.Value && x.recorded_at >= since, ct)
            : 0;

        // AI Legal Co-pilot: classify + draft FROM the ward's own configured
        // schedule -- never invents a legal citation or amount [BR-41/42].
        // This view used to call Groq on every open of the same violation; cache the answer
        // the same way RunDocumentCheckAsync does, keyed on everything the draft reads.
        var availableSchedules = await ListPenaltySchedulesAsync(actor, ToVnDate(v.recorded_at), ct);
        var legalDraftKey = LegalDraftKey(v.description, availableSchedules);
        var cachedSuggestion = await aiLogs.FindLatestAsync<AiLegalSuggestion>(
            AiFeatureCodes.LegalDraft, AiLogEntities.Violation, v.violation_id, legalDraftKey, ct);

        AiLegalSuggestion aiSuggestion;
        if (cachedSuggestion is not null)
        {
            aiSuggestion = cachedSuggestion.Output with { AiLogId = cachedSuggestion.AiLogId };
        }
        else
        {
            aiSuggestion = await aiService.ClassifyAndDraftAsync(v.description, availableSchedules, ct);
            if (aiSuggestion.IsAiGenerated)
            {
                var logId = await aiLogs.RecordAsync(
                    AiFeatureCodes.LegalDraft, AiLogEntities.Violation, v.violation_id, legalDraftKey, aiSuggestion, confidence: null, ct);
                aiSuggestion = aiSuggestion with { AiLogId = logId };
            }
        }

        var status = v.Penalty?.penalty_status ?? "PENDING_SANCTION";
        var complianceFlag = await BuildComplianceFlagAsync(actor, v.vendor_id, ct);
        var exhibits = await db.ViolationExhibits.AsNoTracking()
            .Where(e => e.violation_id == v.violation_id)
            .OrderBy(e => e.exhibit_id)
            .ToListAsync(ct);
        var exhibitDtos = exhibits.Select(ToExhibitDto).ToList();
        var suspendedUntil = v.contract_id is { } permitContractId
            ? await db.DigitalPermits.AsNoTracking()
                .Where(p => p.contract_id == permitContractId && p.permit_status == PermitStatuses.Suspended)
                .Select(p => p.suspended_until)
                .FirstOrDefaultAsync(ct)
            : null;

        return new WardViolationDetailDto(
            v.violation_id,
            v.contract_id,
            v.slot_id,
            v.slot?.slot_code,
            v.vendor_id,
            vendorName,
            v.violation_type,
            v.violation_typeNavigation?.description ?? v.violation_type,
            v.description,
            v.evidence_url,
            v.recorded_at,
            recordedByName,
            status,
            v.Penalty?.amount,
            v.Penalty?.decision_number,
            v.Penalty?.signer_name,
            v.Penalty?.signer_title,
            v.Penalty?.created_at,
            recentCount,
            aiSuggestion,
            v.bien_ban_so,
            v.prepared_location,
            v.witness_name,
            v.witness_role,
            v.witness_occupation,
            v.witness_address,
            v.violator_full_name,
            v.violator_date_of_birth,
            v.violator_gender,
            v.violator_nationality,
            v.violator_id_number,
            v.violator_id_issued_date,
            v.violator_id_issued_place,
            v.violator_address,
            v.containment_measures,
            v.explanation_required,
            v.explanation_method,
            v.explanation_deadline_at,
            v.explanation_received_at,
            v.explanation_content,
            v.delivered_at,
            v.delivered_to_name,
            v.delivery_refused,
            v.delivery_refusal_reason,
            complianceFlag,
            v.Penalty?.sanction_form,
            v.Penalty?.warning_reason,
            v.Penalty?.permit_suspension_months,
            suspendedUntil,
            exhibitDtos,
            v.Penalty?.permit_suspension_reason,
            MinorWarningAge.Applies(v.violator_date_of_birth, ToVnDate(v.recorded_at)),
            await ViolationEvidence.BuildAsync(db, v, decided: v.Penalty is not null, TodayVn, ct));
    }

    private ViolationExhibitDto ToExhibitDto(ViolationExhibit e) => new(
        e.exhibit_id, e.description, e.quantity, e.unit, e.photo_url, e.exhibit_status,
        e.held_at, e.resolved_at, e.resolution_note,
        e.condition_note, e.hold_ground, e.is_sealed, e.unsealed_reason,
        e.held_with_record, e.violator_signed, e.witness_name,
        e.hold_until, e.hold_decision_number, e.hold_decided_at,
        e.hold_extension_ground, e.hold_extension_decision_number, e.hold_extension_reason,
        HoldDecisionOverdue: e.exhibit_status == ExhibitStatuses.Held
            && e.hold_decision_number is null
            && Now > e.held_at.AddHours(ExhibitHoldTerms.DecisionHours),
        HoldExpired: e.exhibit_status == ExhibitStatuses.Held && TodayVn > e.hold_until);

    /// <summary>Phase A. Advisory only (BR-41) -- never blocks or auto-triggers REVOKE. A ward
    /// that has not configured WardCompliancePolicies gets an all-off flag.</summary>
    private async Task<WardComplianceFlagDto> BuildComplianceFlagAsync(WardActor actor, long? vendorId, CancellationToken ct)
    {
        var policy = await db.WardCompliancePolicies.AsNoTracking()
            .SingleOrDefaultAsync(p => p.ward_unit_id == actor.WardId, ct);
        if (vendorId is not { } vid)
        {
            return new WardComplianceFlagDto(null, 0, false, null, false, null);
        }

        var binding = await RevocationThresholdAsync(actor.WardId, vid, policy, ct);
        if (policy is null && binding is null)
        {
            return new WardComplianceFlagDto(null, 0, false, null, false, null);
        }

        var sanctionedCount = 0;
        if (binding is { Count: var threshold, Days: var windowDays })
        {
            var windowStart = Now.AddDays(-windowDays);
            // Only a violation that has actually been SANCTIONED counts as "1 lần" -- a bare
            // biên bản still open or awaiting giải trình (Điều 61) must not count toward a
            // threshold that leads to losing the permit before any finding is final.
            // Nor does a decision annulled, waived or still under complaint: one that may yet be
            // annulled must not be the reason a slot is taken back.
            sanctionedCount = await db.Penalties.AsNoTracking()
                .Where(SanctionRecords.CountsTowardThreshold(db))
                .CountAsync(p => p.violation.vendor_id == vid && p.created_at >= windowStart, ct);
        }

        int? overdueDays = null;
        if (policy?.unpaid_penalty_grace_days is { } graceDays)
        {
            // A fine whose execution is suspended while a complaint is resolved is not overdue.
            var oldestUnpaidCreatedAt = await db.Penalties.AsNoTracking()
                .Where(p => p.violation.vendor_id == vid && p.penalty_status == "UNPAID" && p.execution_suspended_on == null)
                .OrderBy(p => p.created_at)
                .Select(p => (DateTime?)p.created_at)
                .FirstOrDefaultAsync(ct);
            if (oldestUnpaidCreatedAt is { } createdAt)
            {
                var days = (int)(TodayVn.DayNumber - ToVnDate(createdAt).DayNumber);
                if (days >= graceDays)
                {
                    overdueDays = days;
                }
            }
        }

        return new WardComplianceFlagDto(
            binding?.Count,
            sanctionedCount,
            binding is { Count: var t } && sanctionedCount >= t,
            policy?.unpaid_penalty_grace_days,
            overdueDays is not null,
            overdueDays);
    }

    /// <summary>
    /// The revocation threshold that binds this household (Điều 6 khoản 2 điểm c): the one written into
    /// its current contract in this ward when it was signed, so a later change of the ward's policy does
    /// not reach back; else, for a contract signed before thresholds were written down, the ward's own.
    /// </summary>
    private async Task<(int Count, int Days)?> RevocationThresholdAsync(
        int wardId, long vendorId, WardCompliancePolicy? policy, CancellationToken ct)
    {
        var signed = await db.RentalContracts.AsNoTracking()
            .Where(c => c.vendor_id == vendorId && c.slot.zone.ward_unit_id == wardId
                && c.revocation_threshold_count != null && c.revocation_threshold_days != null
                && (c.contract_status == ContractStatuses.Active || c.contract_status == ContractStatuses.Suspended))
            .OrderByDescending(c => c.start_date)
            .Select(c => new { c.revocation_threshold_count, c.revocation_threshold_days })
            .FirstOrDefaultAsync(ct);
        if (signed is not null)
        {
            return (signed.revocation_threshold_count!.Value, signed.revocation_threshold_days!.Value);
        }

        return policy is { violation_threshold_count: { } count, violation_window_days: { } days } ? (count, days) : null;
    }

    public async Task<WardViolationDetailDto> RecordViolationAsync(
        WardActor actor,
        RecordWardViolationRequest request,
        CancellationToken ct)
    {
        var typeActive = await db.ViolationTypes.AsNoTracking()
            .Where(t => t.violation_type_code == request.ViolationType)
            .Select(t => (bool?)t.is_active)
            .SingleOrDefaultAsync(ct);
        if (typeActive is not true)
        {
            throw new WardException(400, "violation_type_inactive", "Loại vi phạm không tồn tại hoặc đã ngừng sử dụng.");
        }

        // A contract names its vendor and slot. Take them from it when the request leaves them out,
        // so the fine lands on that vendor's finance page (a record with no vendor_id is a fine no
        // one can see or pay); refuse a request whose vendor or slot contradicts the contract.
        var vendorId = request.VendorId;
        var slotIdForRecord = request.SlotId;
        if (request.ContractId is { } contractId)
        {
            var contract = await db.RentalContracts.AsNoTracking()
                .Where(c => c.contract_id == contractId && c.slot.zone.ward_unit_id == actor.WardId)
                .Select(c => new { c.vendor_id, c.slot_id })
                .SingleOrDefaultAsync(ct)
                ?? throw new NotFoundException("Không tìm thấy hợp đồng tại địa bàn phường của bạn.");
            if ((vendorId is { } v && v != contract.vendor_id) || (slotIdForRecord is { } s && s != contract.slot_id))
            {
                throw new WardException(400, "contract_mismatch", "Hộ kinh doanh hoặc ô sạp không khớp với hợp đồng đã chọn.");
            }

            vendorId = contract.vendor_id;
            slotIdForRecord = contract.slot_id;
        }

        string? slotLocation = null;
        if (slotIdForRecord is { } slotId)
        {
            slotLocation = await db.SidewalkSlots.AsNoTracking()
                .Where(s => s.slot_id == slotId && s.zone.ward_unit_id == actor.WardId)
                .Select(s => s.slot_code + " - " + s.zone.zone_name)
                .SingleOrDefaultAsync(ct)
                ?? throw new NotFoundException("Không tìm thấy ô sạp tại địa bàn phường của bạn.");
        }

        // Mẫu 01's violator identity block is frozen from the vendor's own registration at this
        // moment -- a contract points at the exact registration it was approved from; otherwise
        // fall back to the vendor's latest approved one. Neither existing is fine (e.g. an
        // unlicensed occupier with only a slot_id): the block just stays blank on the record.
        BusinessRegistration? registration = request.ContractId is { } cid
            ? await db.RentalContracts.AsNoTracking()
                .Where(c => c.contract_id == cid)
                .Select(c => c.application.registration)
                .SingleOrDefaultAsync(ct)
            : vendorId is { } vid
                ? await db.BusinessRegistrations.AsNoTracking()
                    .Where(r => r.vendor_id == vid && r.registration_status == "APPROVED")
                    .OrderByDescending(r => r.reviewed_at)
                    .FirstOrDefaultAsync(ct)
                : null;
        var violatorName = vendorId is { } vendorForName
            ? await db.Vendors.AsNoTracking().Where(v => v.vendor_id == vendorForName)
                .Select(v => v.user.full_name).SingleOrDefaultAsync(ct)
            : null;

        var explanationMethod = request.ExplanationRequired ? request.ExplanationMethod : null;
        var explanationDeadline = explanationMethod switch
        {
            "DIRECT" => BusinessCalendar.EndOfDayUtc(BusinessCalendar.AddWorkingDays(TodayVn, 2)),
            "WRITTEN" => BusinessCalendar.EndOfDayUtc(BusinessCalendar.AddWorkingDays(TodayVn, 5)),
            _ => (DateTime?)null,
        };

        // Điều 6: the limitation runs from when the violation happened. A time a little ahead is a
        // phone's clock; further ahead is a mistake.
        var occurredAt = request.OccurredAt is { } declared ? AsUtc(declared) : Now;
        if (occurredAt > Now + EvidenceRules.ClockSkew)
        {
            throw new WardException(400, "occurred_in_future", "Thời điểm vi phạm không được ở sau thời điểm lập biên bản.");
        }

        occurredAt = occurredAt > Now ? Now : occurredAt;
        if (TodayVn > EvidenceRules.LimitationEndsOn(BusinessCalendar.DateOf(occurredAt)))
        {
            throw new WardException(400, "limitation_passed", EvidenceRules.LimitationPassed);
        }

        var verificationNote = NullIfBlank(request.VerificationNote);

        // WARD-19: raised from a citizen report, the record and the report's closing are one
        // transaction, so a report is never left open beside its biên bản nor closed without one.
        long violationId = 0;
        await Write(async () =>
        {
            var source = request.SourceReportId is { } reportId
                ? await RequireReportForViolationAsync(actor, reportId, request, ct)
                : null;
            var inspectionScanId = request.InspectionScanId is { } scanId
                ? await RequireInspectionScanAsync(actor, scanId, slotIdForRecord, source, ct)
                : (long?)null;
            // A citizen's report is a lead: the ward proves the violation itself (Điều 3), so the
            // officer found it on the spot or verified it in writing.
            if (source is not null && inspectionScanId is null && verificationNote is null)
            {
                throw new WardException(400, "report_needs_inspection", EvidenceRules.ReportNeedsInspection);
            }
            // The photo is opened by the vendor and other officers: it must be a file the officer
            // uploaded, or the citizen report's own photo when the record is raised from it --
            // never a planted link (javascript:, another host, someone else's file).
            if (request.EvidenceUrl is { Length: > 0 } evidenceUrl
                && !EvidenceFiles.IsOwnUpload(evidenceUrl, actor.UserId)
                && !(source?.evidence_url is { } reportPhoto && reportPhoto == evidenceUrl && EvidenceFiles.TryParseUrl(evidenceUrl, out _, out _)))
            {
                throw new WardException(400, "evidence_invalid", "Ảnh hiện trường không hợp lệ; vui lòng tải ảnh lên lại.");
            }

            var violation = new Violation
            {
                contract_id = request.ContractId,
                slot_id = slotIdForRecord,
                vendor_id = vendorId,
                violation_type = request.ViolationType,
                description = request.Description.Trim(),
                evidence_url = request.EvidenceUrl,
                recorded_by = actor.UserId,
                recorder_role = RoleCodes.WardAuthority,
                source = source is null ? "ON_SITE" : "CUSTOMER_REPORT",
                source_report_id = source?.report_id,
                recorded_at = Now,
                occurred_at = occurredAt,
                inspection_scan_id = inspectionScanId,
                verification_note = verificationNote,
                prepared_location = NullIfBlank(request.PreparedLocation) ?? slotLocation,
                witness_name = NullIfBlank(request.WitnessName),
                witness_role = request.WitnessName is not null ? request.WitnessRole : null,
                witness_occupation = NullIfBlank(request.WitnessOccupation),
                witness_address = NullIfBlank(request.WitnessAddress),
                violator_full_name = violatorName,
                violator_date_of_birth = registration?.owner_date_of_birth,
                violator_gender = registration?.owner_gender,
                violator_nationality = registration?.owner_nationality,
                violator_id_number = registration?.id_number,
                violator_id_issued_date = registration?.id_issued_date,
                violator_id_issued_place = registration?.id_issued_place,
                violator_address = registration?.permanent_address ?? registration?.declared_address,
                containment_measures = NullIfBlank(request.ContainmentMeasures),
                explanation_required = request.ExplanationRequired,
                explanation_method = explanationMethod,
                explanation_deadline_at = explanationDeadline,
            };
            foreach (var exhibit in request.Exhibits ?? [])
            {
                violation.ViolationExhibits.Add(NewExhibit(actor, exhibit, withRecord: true));
            }

            db.Violations.Add(violation);
            await SaveViolationAsync(request.SourceReportId, ct);

            // Mẫu 01 "Số: .../BB-VPHC" -- only knowable once violation_id exists.
            violation.bien_ban_so = $"{violation.violation_id:0000}/BB-VPHC-{TodayVn.Year}";

            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = actor.UserId,
                action = "VIOLATION_RECORDED",
                entity_type = "Violation",
                entity_id = violation.violation_id,
                details = $"Cán bộ {actor.Name} lập biên bản {violation.bien_ban_so} vi phạm hành vi {request.ViolationType}: {request.Description.Trim()}" +
                          (violation.ViolationExhibits.Count > 0
                              ? $" Tạm giữ tang vật: {DescribeExhibits(violation.ViolationExhibits)}."
                              : ""),
                created_at = Now
            });
            await NotifyViolationRecordedAsync(actor, violation, violatorName, ct);
            await NotifyExhibitsHeldAsync(actor, violation, violation.ViolationExhibits.ToList(), ct);

            if (source is not null)
            {
                await VendorReportRecords.CloseAsync(
                    db, source, VendorReportResolutions.ViolationRecorded, $"Đã lập biên bản số {violation.bien_ban_so}.",
                    refundAmount: null, actor, Now, violation.violation_id, ct);
            }

            violationId = violation.violation_id;
        }, ct);

        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    /// <summary>The ward learns a decision is due; the household, that a record was made and until when it may explain.</summary>
    private async Task NotifyViolationRecordedAsync(WardActor actor, Violation violation, string? violatorName, CancellationToken ct)
    {
        var typeName = await db.ViolationTypes.AsNoTracking()
            .Where(t => t.violation_type_code == violation.violation_type)
            .Select(t => t.description).SingleAsync(ct);
        var place = violation.prepared_location is { } location ? $" tại {location}" : "";
        await WorkNotices.AddForWardAsync(
            db, actor.WardId,
            new(WorkNotificationTypes.ViolationRecorded, "Có biên bản vi phạm chờ ra quyết định",
                $"{actor.Name} lập biên bản số {violation.bien_ban_so}: {violatorName ?? "người vi phạm chưa đăng ký"}, {typeName}{place}.",
                "Violation", violation.violation_id),
            Now, ct, actingOfficerId: actor.UserId);

        if (violation.vendor_id is { } vendorId)
        {
            var explain = violation.explanation_deadline_at is { } deadline
                ? $" Bạn có quyền giải trình đến hết ngày {TimeZoneInfo.ConvertTimeFromUtc(deadline.AddSeconds(-1), VietnamTimeZone):dd/MM/yyyy}."
                : "";
            await WorkNotices.AddForVendorAsync(
                db, vendorId,
                new(WorkNotificationTypes.ViolationRecorded, "Phường đã lập biên bản vi phạm",
                    $"Biên bản số {violation.bien_ban_so}: {typeName}{place}. Chưa có quyết định xử phạt.{explain}",
                    "Violation", violation.violation_id),
                Now, ct);
        }
    }

    /// <summary>
    /// The report a violation is raised from: PENDING, in the officer's ward (another ward's is not
    /// found) and about the vendor or the slot the record names. The officer still chose to record it;
    /// nothing here is automatic (BR-41/43).
    /// </summary>
    private async Task<VendorReport> RequireReportForViolationAsync(
        WardActor actor, long reportId, RecordWardViolationRequest request, CancellationToken ct)
    {
        if (!await VendorReportRecords.InWard(db, actor.WardId).AnyAsync(r => r.report_id == reportId, ct))
        {
            throw new NotFoundException(CommunityMessages.ReportNotFound);
        }

        var report = await db.VendorReports.SingleAsync(r => r.report_id == reportId, ct);
        if (report.report_status != VendorReportStatuses.Pending)
        {
            throw new WardException(409, "report_closed",
                "Phản ánh đã được xử lý; mỗi phản ánh chỉ lập được một biên bản.");
        }

        var contract = request.ContractId is { } contractId
            ? await db.RentalContracts.AsNoTracking().Where(c => c.contract_id == contractId)
                .Select(c => new { c.vendor_id, c.slot_id }).SingleOrDefaultAsync(ct)
            : null;
        var vendorId = request.VendorId ?? contract?.vendor_id;
        var slotId = request.SlotId ?? contract?.slot_id;
        var permitSlotId = report.scanned_permit_id is { } permitId
            ? await db.DigitalPermits.AsNoTracking().Where(p => p.permit_id == permitId)
                .Select(p => (long?)p.contract.slot_id).SingleOrDefaultAsync(ct)
            : null;
        var sameVendor = vendorId is not null && vendorId == report.vendor_id;
        var sameSlot = slotId is not null && (slotId == report.slot_id || slotId == permitSlotId);
        if (!sameVendor && !sameSlot)
        {
            throw new WardException(400, "report_mismatch",
                "Biên bản lập từ phản ánh phải cùng người bán hoặc cùng ô với phản ánh đó.");
        }

        return report;
    }

    /// <summary>
    /// The QR scan a record rests on (Điều 58: made where the officer finds the violation): an
    /// inspection of this ward's slot by one of its officers, of the slot the record names, made with
    /// a GPS position within the drift tolerance of the slot, in the last 12 hours, and after the
    /// citizen's report when the record is raised from one.
    /// </summary>
    private async Task<long> RequireInspectionScanAsync(
        WardActor actor, long scanId, long? slotId, VendorReport? source, CancellationToken ct)
    {
        var scan = await db.PermitScanLogs.AsNoTracking()
            .Where(s => s.scan_id == scanId && s.scan_context == "WARD_INSPECTION"
                && s.permit != null && s.permit.contract.slot.zone.ward_unit_id == actor.WardId)
            .Select(s => new
            {
                s.scanned_at,
                s.latitude,
                s.longitude,
                ScannerWard = s.UserAccount != null ? s.UserAccount.ward_unit_id : null,
                SlotId = s.permit!.contract.slot_id,
                s.permit.contract.slot.slot_code,
                SlotLat = s.permit.contract.slot.latitude,
                SlotLng = s.permit.contract.slot.longitude,
            })
            .SingleOrDefaultAsync(ct)
            ?? throw new WardException(400, "inspection_not_found", "Không tìm thấy lượt quét QR kiểm tra tại địa bàn phường của bạn.");

        string? problem = null;
        if (scan.ScannerWard != actor.WardId)
        {
            problem = "Lượt quét phải do cán bộ của phường thực hiện.";
        }
        else if (slotId is null || scan.SlotId != slotId)
        {
            problem = $"Lượt quét là của ô {scan.slot_code}, không phải ô ghi trong biên bản.";
        }
        else if (scan.scanned_at < Now.AddHours(-EvidenceRules.InspectionWindowHours))
        {
            problem = $"Lượt quét đã quá {EvidenceRules.InspectionWindowHours} giờ. Biên bản lập ngay khi phát hiện vi phạm (Điều 58); hãy kiểm tra lại tại hiện trường.";
        }
        else if (source is not null && scan.scanned_at < source.created_at)
        {
            problem = "Lượt quét phải sau thời điểm người dân gửi phản ánh.";
        }
        else if (scan.latitude is null || scan.longitude is null)
        {
            problem = "Lượt quét không có vị trí GPS nên không chứng minh được cán bộ có mặt tại ô. Bật định vị rồi quét lại.";
        }
        else
        {
            var distance = CalculateDistanceMeters((double)scan.latitude, (double)scan.longitude, (double)scan.SlotLat, (double)scan.SlotLng);
            if (distance > GeofenceDriftDefaults.ToleranceMeters)
            {
                problem = $"Lượt quét cách ô {Math.Round(distance):0}m, vượt dung sai {GeofenceDriftDefaults.ToleranceMeters:0}m.";
            }
        }

        return problem is null ? scanId : throw new WardException(400, "inspection_invalid", problem);
    }

    /// <summary>A time from a request: UTC as given, local converted, unspecified taken as UTC.</summary>
    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        _ => value,
    };

    /// <summary>UQ_Violations_OnePerSourceReport is the last word when two officers record from one report at once.</summary>
    private async Task SaveViolationAsync(long? sourceReportId, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (sourceReportId is not null)
        {
            if (await db.Violations.AsNoTracking().AnyAsync(v => v.source_report_id == sourceReportId, ct))
            {
                throw new WardException(409, "report_closed",
                    "Phản ánh đã được xử lý; mỗi phản ánh chỉ lập được một biên bản.");
            }

            throw;
        }
    }

    public async Task<WardViolationDetailDto> RecordExplanationAsync(
        WardActor actor, long violationId, RecordExplanationRequest request, CancellationToken ct)
    {
        var violation = await db.Violations.Where(InWard(actor.WardId))
            .SingleOrDefaultAsync(v => v.violation_id == violationId, ct)
            ?? throw new NotFoundException("Không tìm thấy biên bản vi phạm.");
        if (!violation.explanation_required)
        {
            throw new WardException(400, "explanation_not_required", "Vụ việc này không thuộc diện phải giải trình.");
        }

        violation.explanation_content = request.Content.Trim();
        violation.explanation_received_at = Now;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "VIOLATION_EXPLANATION_RECEIVED",
            entity_type = "Violation",
            entity_id = violationId,
            details = $"Đã ghi nhận giải trình của người vi phạm cho biên bản {violation.bien_ban_so}.",
            created_at = Now
        });
        await db.SaveChangesAsync(ct);
        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    public async Task<WardViolationDetailDto> DeliverViolationAsync(
        WardActor actor, long violationId, DeliverViolationRequest request, CancellationToken ct)
    {
        var violation = await db.Violations.Where(InWard(actor.WardId))
            .SingleOrDefaultAsync(v => v.violation_id == violationId, ct)
            ?? throw new NotFoundException("Không tìm thấy biên bản vi phạm.");

        violation.delivered_at = Now;
        violation.delivery_refused = request.Refused;
        violation.delivered_to_name = request.Refused ? null : NullIfBlank(request.DeliveredToName);
        violation.delivery_refusal_reason = request.Refused ? NullIfBlank(request.RefusalReason) : null;

        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = request.Refused ? "VIOLATION_DELIVERY_REFUSED" : "VIOLATION_DELIVERED",
            entity_type = "Violation",
            entity_id = violationId,
            details = request.Refused
                ? $"{request.RefusalReason?.Trim()}"
                : $"Đã giao biên bản {violation.bien_ban_so} cho {request.DeliveredToName?.Trim()}.",
            created_at = Now
        });
        await db.SaveChangesAsync(ct);
        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    public async Task<WardViolationDetailDto> SanctionViolationAsync(
        WardActor actor,
        long violationId,
        SanctionWardViolationRequest request,
        CancellationToken ct)
    {
        // WARD-13 authority split: only an officer whose account carries a sanction authority title
        // (Chairman/Vice-Chairman of the Ward People's Committee, or a written delegate) may sign.
        // Checked first so an unauthorised officer learns nothing about the violation or the rates.
        if (actor.SanctionAuthorityTitle is null)
        {
            throw new ForbiddenException(
                "Tài khoản của bạn chưa được giao thẩm quyền ký quyết định xử phạt. Chỉ Chủ tịch, Phó Chủ tịch UBND phường hoặc người được uỷ quyền bằng văn bản mới được ký.");
        }

        var violation = await db.Violations
            .Include(v => v.Penalty)
            .Include(v => v.ViolationExhibits)
            .Where(InWard(actor.WardId))
            .SingleOrDefaultAsync(v => v.violation_id == violationId, ct);

        if (violation is null)
        {
            throw new NotFoundException("Không tìm thấy biên bản vi phạm.");
        }

        // One decision per record: a second one would rewrite a fine already owed or paid and
        // suspend or confiscate twice. A decision is changed by its own relief decision instead.
        if (violation.Penalty is not null)
        {
            throw new ConflictException("Biên bản này đã có quyết định xử phạt.");
        }

        // Điều 65 khoản 1 điểm c: no decision once the limitation has run.
        if (TodayVn > EvidenceRules.LimitationEndsOn(BusinessCalendar.DateOf(violation.occurred_at ?? violation.recorded_at)))
        {
            throw new WardException(400, "limitation_passed", EvidenceRules.LimitationPassed);
        }

        var isWarning = request.SanctionForm == SanctionForms.Warning;
        if (isWarning && request.AmountOverride is not null)
        {
            throw new WardException(400, "warning_has_no_amount", "Hình thức cảnh cáo không kèm số tiền phạt.");
        }

        // Điều 61 Luật XLVPHC: a violation flagged as requiring giải trình gets that window
        // before a decision issues, unless the violator already explained or the officer
        // explicitly acknowledges signing early anyway (e.g. the violator waived it in person).
        if (violation.explanation_required
            && violation.explanation_received_at is null
            && violation.explanation_deadline_at is { } deadline
            && Now < deadline
            && !request.AcknowledgeEarlySanction)
        {
            throw new WardException(400, "explanation_window_open",
                $"Người vi phạm còn quyền giải trình đến {TimeZoneInfo.ConvertTimeFromUtc(deadline, VietnamTimeZone):dd/MM/yyyy HH:mm}. Hãy chờ hết hạn hoặc xác nhận vẫn ra quyết định ngay.");
        }

        // BR-33: amount always comes from the ward's configured schedule row --
        // never from any AI-suggested figure, even if the two happen to differ.
        var schedule = await db.PenaltyFeeSchedules.AsNoTracking()
            .SingleOrDefaultAsync(s => s.penalty_schedule_id == request.PenaltyScheduleId, ct);

        if (schedule is null || schedule.ward_unit_id != actor.WardId)
        {
            throw new NotFoundException("Không tìm thấy khung xử phạt đã chọn tại địa bàn phường của bạn.");
        }

        if (schedule.violation_type != violation.violation_type)
        {
            throw new ConflictException("Mức phạt đã chọn không thuộc hành vi vi phạm của biên bản này.");
        }

        // The rate that applies is the one in force on the day of the violation, not today.
        var violationDate = ToVnDate(violation.recorded_at);
        if (!PenaltyRates.IsInForce(schedule.effective_from, schedule.effective_to, violationDate))
        {
            throw new ConflictException($"Mức phạt đã chọn không có hiệu lực vào ngày vi phạm {violationDate:dd/MM/yyyy}.");
        }

        // No legal basis, no fine: an administrative sanction must cite the provision it applies.
        if (string.IsNullOrWhiteSpace(schedule.legal_basis))
        {
            throw new ConflictException("Vi phạm này chưa có căn cứ pháp lý hoặc mức phạt hiệu lực. Vui lòng cấu hình Bảng phạt trước.");
        }

        // Điều 22: a warning only where the decree provides one for this behaviour, or for a
        // violator aged 14 to under 16 on the day of the violation.
        if (isWarning && !schedule.allows_warning
            && !MinorWarningAge.Applies(violation.violator_date_of_birth, violationDate))
        {
            throw new WardException(400, "warning_not_provided",
                "Điều khoản đã dẫn không quy định hình thức cảnh cáo cho hành vi này, nên chỉ được phạt tiền (cảnh cáo chỉ áp dụng khi nghị định quy định, hoặc người vi phạm từ đủ 14 đến dưới 16 tuổi).");
        }

        // Điều 25: tước quyền sử dụng giấy phép only where the decree provides it, for a term
        // inside its frame -- the middle of the frame unless circumstances move it, with the reason.
        string? suspensionReason = null;
        if (request.PermitSuspensionMonths is { } termMonths)
        {
            if (schedule.permit_suspension_min_months is not { } frameMin
                || schedule.permit_suspension_max_months is not { } frameMax)
            {
                throw new WardException(400, "suspension_not_provided",
                    "Điều khoản đã dẫn không quy định hình thức tước quyền sử dụng giấy phép cho hành vi này.");
            }

            if (termMonths < frameMin || termMonths > frameMax)
            {
                throw new WardException(400, "suspension_out_of_frame",
                    $"Thời hạn tước quyền sử dụng giấy phép phải trong khung {frameMin} - {frameMax} tháng của điều khoản đã dẫn.");
            }

            var midpoint = PermitSuspensionTerms.Midpoint(frameMin, frameMax);
            suspensionReason = NullIfBlank(request.PermitSuspensionReason)?.Trim();
            if (termMonths != midpoint && suspensionReason is null)
            {
                throw new WardException(400, "suspension_reason_required",
                    $"Thời hạn tước giấy phép mặc định là mức trung bình của khung ({midpoint} tháng). Ghi rõ tình tiết giảm nhẹ/tăng nặng khi áp dụng thời hạn khác.");
            }
        }

        // BR-33 still holds: the amount is the configured rate unless the officer moves it, and
        // then only inside the bracket the cited provision allows, with the reason on record.
        var fineAmount = schedule.penalty_amount;
        string? amountNote = null;
        if (request.AmountOverride is { } requested && requested != schedule.penalty_amount)
        {
            var bracket = LegalBasisText.TryParseBracket(schedule.legal_basis)
                ?? throw new WardException(400, "no_legal_bracket",
                    "Căn cứ pháp lý của mức phạt này không ghi khung phạt nên không thể điều chỉnh số tiền.");
            if (requested < bracket.Min || requested > bracket.Max)
            {
                throw new WardException(400, "amount_outside_bracket",
                    $"Số tiền phạt phải nằm trong khung {bracket.Min:N0} - {bracket.Max:N0} đ của điều khoản đã dẫn.");
            }

            if (string.IsNullOrWhiteSpace(request.AmountReason))
            {
                throw new WardException(400, "amount_reason_required",
                    "Nhập lý do khi quyết định mức phạt khác với mức đã cấu hình (tình tiết giảm nhẹ/tăng nặng).");
            }

            fineAmount = requested;
            amountNote = $" Mức phạt điều chỉnh từ {schedule.penalty_amount:N0} thành {requested:N0} VND, lý do: {request.AmountReason.Trim()}.";
        }

        // Signer comes from the authenticated account, never from the request (see the
        // UserAccounts/Penalties notes in db/StreetBiz_SQL_Server.sql).
        var signerName = actor.Name;
        var signerTitle = actor.SanctionAuthorityTitle;
        var decisionNumber = request.DecisionNumber.Trim();

        // Điều 26: the exhibits this decision confiscates must be ones still held on this record;
        // every other one still held is given back by the same decision.
        var held = violation.ViolationExhibits.Where(e => e.exhibit_status == ExhibitStatuses.Held).ToList();
        var confiscatedIds = (request.ConfiscatedExhibitIds ?? []).ToHashSet();
        if (confiscatedIds.Any(id => held.All(e => e.exhibit_id != id)))
        {
            throw new WardException(400, "exhibit_not_held",
                "Chỉ tịch thu được tang vật đang tạm giữ theo biên bản này.");
        }

        if (confiscatedIds.Count > 0)
        {
            if (!schedule.allows_confiscation)
            {
                throw new WardException(400, "confiscation_not_provided",
                    "Điều khoản đã dẫn không quy định hình thức tịch thu tang vật cho hành vi này.");
            }

            if (!request.ConfiscationIntentional)
            {
                throw new WardException(400, "confiscation_intent_required",
                    "Chỉ tịch thu tang vật khi vi phạm là nghiêm trọng và do lỗi cố ý (Điều 26 Luật XLVPHC).");
            }

            if (held.Any(e => confiscatedIds.Contains(e.exhibit_id) && e.hold_decision_number is null))
            {
                throw new WardException(400, "exhibit_hold_undecided",
                    "Chỉ tịch thu được tang vật đã có quyết định tạm giữ (Điều 125 khoản 2).");
            }
        }

        // Điều 25: suspending the permit for a set time, as an additional sanction of this decision.
        DigitalPermit? suspendedPermit = null;
        DateOnly? suspendedUntil = null;
        if (request.PermitSuspensionMonths is { } suspensionMonths)
        {
            suspendedPermit = violation.contract_id is { } suspendContractId
                ? await db.DigitalPermits
                    .Include(p => p.contract)
                    .Where(p => p.contract_id == suspendContractId && p.permit_status != PermitStatuses.Revoked)
                    .FirstOrDefaultAsync(ct)
                : null;
            if (suspendedPermit is null
                || suspendedPermit.permit_status != PermitStatuses.Active
                || suspendedPermit.contract.contract_status != ContractStatuses.Active
                || suspendedPermit.contract.end_date < TodayVn)
            {
                throw new ConflictException(
                    "Hộ vi phạm không có giấy phép đang hiệu lực theo biên bản này (hoặc giấy phép đang bị đình chỉ), nên không ghi đình chỉ giấy phép vào quyết định được.");
            }

            suspendedUntil = PermitSuspensionTerms.LastDay(TodayVn, suspensionMonths);
            SuspendPermit(suspendedPermit,
                $"Theo Quyết định xử phạt số {decisionNumber}: tước quyền sử dụng giấy phép {suspensionMonths} tháng.",
                suspendedUntil);
        }

        foreach (var exhibit in held)
        {
            exhibit.exhibit_status = confiscatedIds.Contains(exhibit.exhibit_id) ? ExhibitStatuses.Confiscated : ExhibitStatuses.Returned;
            exhibit.resolved_at = Now;
            exhibit.resolved_by = actor.UserId;
            exhibit.resolution_note = $"Theo Quyết định xử phạt số {decisionNumber}.";
        }

        var penalty = new Penalty
        {
            violation_id = violation.violation_id,
            created_at = Now,
            penalty_schedule_id = schedule.penalty_schedule_id,
            decision_number = decisionNumber,
            signer_name = signerName,
            signer_title = signerTitle,
            permit_suspension_months = request.PermitSuspensionMonths,
            permit_suspension_reason = suspensionReason,
        };
        db.Penalties.Add(penalty);

        DateOnly? dueDate = null;
        string? treasuryAccount = null;
        if (isWarning)
        {
            // Điều 22: a warning is a decision in writing, with nothing to pay.
            fineAmount = 0;
            penalty.sanction_form = SanctionForms.Warning;
            penalty.warning_reason = request.WarningReason!.Trim();
            penalty.amount = 0;
            penalty.penalty_status = PenaltyStatuses.Warned;
        }
        else
        {
            // Điều 73: the decision is carried out within 10 days (or the longer time it gives), into
            // the Treasury account it names (Điều 78) — the ward's, copied so a later change of the
            // ward's account does not rewrite a decision already issued.
            dueDate = PenaltyPaymentTerms.DueDate(TodayVn, request.PaymentDueDays);
            var treasury = await db.AdministrativeUnits.AsNoTracking()
                .Where(u => u.unit_id == actor.WardId)
                .Select(u => new { u.treasury_account_number, u.treasury_account_name, u.treasury_bank_name })
                .SingleOrDefaultAsync(ct);
            treasuryAccount = treasury?.treasury_account_number;
            penalty.sanction_form = SanctionForms.Fine;
            penalty.amount = fineAmount;
            penalty.penalty_status = PenaltyStatuses.Unpaid;
            penalty.payment_due_date = dueDate;
            penalty.treasury_account_number = treasury?.treasury_account_number;
            penalty.treasury_account_name = treasury?.treasury_account_name;
            penalty.treasury_bank_name = treasury?.treasury_bank_name;
        }

        // The additional sanctions, said once for the audit trail and the household's notice.
        var confiscated = held.Where(e => e.exhibit_status == ExhibitStatuses.Confiscated).ToList();
        var returned = held.Where(e => e.exhibit_status == ExhibitStatuses.Returned).ToList();
        var additional =
            (suspendedUntil is { } lastDay
                ? $" Tước quyền sử dụng giấy phép {request.PermitSuspensionMonths} tháng, đến hết ngày {lastDay:dd/MM/yyyy}" +
                  (suspensionReason is null ? "." : $" (lý do: {suspensionReason}).")
                : "") +
            (confiscated.Count > 0 ? $" Tịch thu tang vật: {DescribeExhibits(confiscated)}." : "") +
            (returned.Count > 0 ? $" Trả lại tang vật: {DescribeExhibits(returned)}." : "");

        // Phase A: tell the vendor where this sanction puts them against the ward's own
        // configured threshold, if any -- due-process transparency, not a warning of an
        // automatic consequence (BR-41: the system never auto-revokes).
        string? complianceCountNote = null;
        if (violation.vendor_id is { } sanctionedVendorId)
        {
            var policy = await db.WardCompliancePolicies.AsNoTracking()
                .SingleOrDefaultAsync(p => p.ward_unit_id == actor.WardId, ct);
            if (await RevocationThresholdAsync(actor.WardId, sanctionedVendorId, policy, ct) is { Count: var threshold, Days: var windowDays })
            {
                var windowStart = Now.AddDays(-windowDays);
                var priorSanctionedCount = await db.Penalties.AsNoTracking()
                    .Where(SanctionRecords.CountsTowardThreshold(db))
                    .CountAsync(p => p.violation.vendor_id == sanctionedVendorId
                        && p.violation_id != violation.violation_id && p.created_at >= windowStart, ct);
                var ordinal = priorSanctionedCount + 1;
                complianceCountNote = $" Đây là lần vi phạm thứ {ordinal}/{threshold} trong {windowDays} ngày gần nhất.";
            }
        }

        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "SANCTION_DECISION_ISSUED",
            entity_type = "Penalty",
            entity_id = violation.violation_id,
            details = $"{signerTitle} {signerName} ban hành Quyết định xử phạt số {decisionNumber} " +
                      $"({schedule.legal_basis ?? schedule.violation_type}). " +
                      (isWarning
                          ? $"Hình thức: cảnh cáo. Lý do: {penalty.warning_reason}."
                          : $"Mức phạt: {fineAmount:N0} VND.") +
                      amountNote +
                      additional +
                      (request.AcknowledgeEarlySanction && violation.explanation_received_at is null
                          ? " Ký trước khi hết hạn giải trình theo xác nhận của cán bộ."
                          : ""),
            created_at = Now
        });

        if (violation.vendor_id.HasValue)
        {
            var vendorUser = await db.Vendors.AsNoTracking()
                .Where(v => v.vendor_id == violation.vendor_id.Value)
                .Select(v => v.user_id)
                .FirstOrDefaultAsync(ct);

            if (vendorUser > 0)
            {
                db.Notifications.Add(new Notification
                {
                    user_id = vendorUser,
                    notification_type = "PENALTY_SANCTION_ISSUED",
                    title = "Thông báo Quyết định xử phạt vi phạm hành chính",
                    body = $"UBND Phường đã ban hành Quyết định xử phạt số {decisionNumber}. " +
                           (isWarning
                               ? "Hình thức xử phạt: cảnh cáo, không phải nộp tiền phạt."
                               : $"Số tiền phạt: {fineAmount:N0} VND, nộp vào Kho bạc Nhà nước" +
                                 (treasuryAccount is { Length: > 0 } account ? $" (tài khoản {account})" : "") +
                                 $" trước ngày {dueDate:dd/MM/yyyy}. StreetBiz không thu tiền phạt.") +
                           additional +
                           complianceCountNote,
                    // The id is the violation's (a new penalty has no id before save).
                    related_entity_type = "Violation",
                    related_entity_id = violation.violation_id,
                    is_read = false,
                    sent_at = Now
                });
            }
        }

        await db.SaveChangesAsync(ct);
        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    public async Task<WardViolationDetailDto> AddExhibitAsync(
        WardActor actor, long violationId, ViolationExhibitInput request, CancellationToken ct)
    {
        var violation = await RequireOpenViolationAsync(actor, violationId, ct);
        if (violation.ViolationExhibits.Count >= ViolationExhibitRules.MaxPerRecord)
        {
            throw new WardException(400, "too_many_exhibits",
                $"Mỗi biên bản ghi tối đa {ViolationExhibitRules.MaxPerRecord} tang vật.");
        }

        var exhibit = NewExhibit(actor, request, withRecord: false);
        violation.ViolationExhibits.Add(exhibit);
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "VIOLATION_EXHIBIT_HELD",
            entity_type = "Violation",
            entity_id = violation.violation_id,
            details = $"Cán bộ {actor.Name} tạm giữ thêm tang vật theo biên bản {violation.bien_ban_so}: {DescribeExhibits([exhibit])}.",
            created_at = Now
        });
        await NotifyExhibitsHeldAsync(actor, violation, [exhibit], ct);
        await db.SaveChangesAsync(ct);
        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    public async Task<WardViolationDetailDto> DecideExhibitHoldAsync(
        WardActor actor, long violationId, ExhibitHoldDecisionRequest request, CancellationToken ct)
    {
        RequireHoldAuthority(actor);
        var violation = await RequireOpenViolationAsync(actor, violationId, ct);
        var exhibits = RequireHeldExhibits(violation, request.ExhibitIds);
        if (exhibits.Any(e => e.hold_decision_number is not null))
        {
            throw new ConflictException("Tang vật đã có quyết định tạm giữ.");
        }

        // Điều 125 khoản 2: a hold not decided within 24 hours ends; the things go back at once.
        if (exhibits.Any(e => Now > e.held_at.AddHours(ExhibitHoldTerms.DecisionHours)))
        {
            throw new WardException(400, "hold_decision_late",
                "Đã quá 24 giờ kể từ khi tạm giữ mà chưa có quyết định tạm giữ: phải trả lại tang vật ngay (Điều 125 khoản 2 Luật XLVPHC).");
        }

        var number = request.DecisionNumber.Trim();
        foreach (var exhibit in exhibits)
        {
            exhibit.hold_decision_number = number;
            exhibit.hold_decided_at = Now;
            exhibit.hold_decided_by = actor.UserId;
        }

        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "VIOLATION_EXHIBIT_HOLD_DECIDED",
            entity_type = "Violation",
            entity_id = violation.violation_id,
            details = $"{actor.SanctionAuthorityTitle} {actor.Name} ban hành Quyết định tạm giữ số {number} theo biên bản {violation.bien_ban_so}: {DescribeExhibits(exhibits)}.",
            created_at = Now
        });
        await db.SaveChangesAsync(ct);
        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    public async Task<WardViolationDetailDto> ExtendExhibitHoldAsync(
        WardActor actor, long violationId, ExtendExhibitHoldRequest request, CancellationToken ct)
    {
        RequireHoldAuthority(actor);
        var violation = await RequireOpenViolationAsync(actor, violationId, ct);
        var exhibits = RequireHeldExhibits(violation, request.ExhibitIds);
        if (exhibits.Any(e => e.hold_decision_number is null))
        {
            throw new WardException(400, "exhibit_hold_undecided",
                "Chỉ kéo dài thời hạn tạm giữ cho tang vật đã có quyết định tạm giữ.");
        }

        if (exhibits.Any(e => TodayVn > e.hold_until))
        {
            throw new WardException(400, "hold_expired",
                "Thời hạn tạm giữ đã hết: phải trả lại tang vật, không kéo dài được nữa.");
        }

        foreach (var exhibit in exhibits)
        {
            var limit = ExhibitHoldTerms.ExtensionLimit(ToVnDate(exhibit.held_at), request.Ground);
            if (request.Until <= exhibit.hold_until || request.Until > limit)
            {
                throw new WardException(400, "extension_out_of_range",
                    $"Hạn tạm giữ mới của \"{exhibit.description}\" phải sau {exhibit.hold_until:dd/MM/yyyy} và không quá {limit:dd/MM/yyyy} " +
                    (request.Ground == ExhibitHoldTerms.Complex ? "(02 tháng kể từ ngày tạm giữ)." : "(01 tháng kể từ ngày tạm giữ)."));
            }
        }

        var number = request.DecisionNumber.Trim();
        var reason = request.Reason.Trim();
        foreach (var exhibit in exhibits)
        {
            exhibit.hold_until = request.Until;
            exhibit.hold_extension_ground = request.Ground;
            exhibit.hold_extension_decision_number = number;
            exhibit.hold_extension_reason = reason;
        }

        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "VIOLATION_EXHIBIT_HOLD_EXTENDED",
            entity_type = "Violation",
            entity_id = violation.violation_id,
            details = $"{actor.SanctionAuthorityTitle} {actor.Name} ban hành Quyết định kéo dài thời hạn tạm giữ số {number} đến hết ngày {request.Until:dd/MM/yyyy}: {DescribeExhibits(exhibits)}. Lý do: {reason}",
            created_at = Now
        });
        await db.SaveChangesAsync(ct);
        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    /// <summary>Điều 125 khoản 2 and 8: only a holder of the power to sanction decides or extends a hold.</summary>
    private static void RequireHoldAuthority(WardActor actor)
    {
        if (actor.SanctionAuthorityTitle is null)
        {
            throw new ForbiddenException(
                "Chỉ Chủ tịch, Phó Chủ tịch UBND phường hoặc người được uỷ quyền bằng văn bản mới được ra quyết định tạm giữ hoặc kéo dài thời hạn tạm giữ.");
        }
    }

    private static List<ViolationExhibit> RequireHeldExhibits(Violation violation, IReadOnlyList<long> ids)
    {
        var wanted = ids.ToHashSet();
        var exhibits = violation.ViolationExhibits.Where(e => wanted.Contains(e.exhibit_id)).ToList();
        if (exhibits.Count != wanted.Count)
        {
            throw new NotFoundException("Không tìm thấy tang vật trong biên bản này.");
        }

        if (exhibits.Any(e => e.exhibit_status != ExhibitStatuses.Held))
        {
            throw new ConflictException("Tang vật này đã được xử lý rồi.");
        }

        return exhibits;
    }

    /// <summary>
    /// Điều 125 khoản 2: exhibits held without a decision are reported to the ward's holders of
    /// the power to hold, who must decide within 24 hours or have the things given back.
    /// </summary>
    private async Task NotifyExhibitsHeldAsync(
        WardActor actor, Violation violation, IReadOnlyCollection<ViolationExhibit> exhibits, CancellationToken ct)
    {
        if (exhibits.Count == 0)
        {
            return;
        }

        var deadline = TimeZoneInfo.ConvertTimeFromUtc(Now.AddHours(ExhibitHoldTerms.DecisionHours), VietnamTimeZone);
        await WorkNotices.AddForWardAsync(
            db, actor.WardId,
            new(WorkNotificationTypes.ExhibitHeld, "Tang vật tạm giữ chờ quyết định tạm giữ",
                $"{actor.Name} tạm giữ theo biên bản {violation.bien_ban_so}: {DescribeExhibits(exhibits)}. " +
                $"Cần ra quyết định tạm giữ trước {deadline:HH:mm dd/MM/yyyy}, nếu không phải trả lại ngay (Điều 125 khoản 2 Luật XLVPHC).",
                "Violation", violation.violation_id),
            Now, ct, actingOfficerId: actor.UserId, authorityOnly: true);
    }

    public async Task<WardViolationDetailDto> ReturnExhibitAsync(
        WardActor actor, long violationId, long exhibitId, ReturnViolationExhibitRequest request, CancellationToken ct)
    {
        var violation = await RequireOpenViolationAsync(actor, violationId, ct);
        var exhibit = violation.ViolationExhibits.SingleOrDefault(e => e.exhibit_id == exhibitId)
            ?? throw new NotFoundException("Không tìm thấy tang vật trong biên bản này.");
        if (exhibit.exhibit_status != ExhibitStatuses.Held)
        {
            throw new ConflictException("Tang vật này đã được xử lý rồi.");
        }

        exhibit.exhibit_status = ExhibitStatuses.Returned;
        exhibit.resolved_at = Now;
        exhibit.resolved_by = actor.UserId;
        exhibit.resolution_note = request.Note.Trim();
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actor.UserId,
            action = "VIOLATION_EXHIBIT_RETURNED",
            entity_type = "Violation",
            entity_id = violation.violation_id,
            details = $"Cán bộ {actor.Name} trả lại tang vật {DescribeExhibits([exhibit])} trước khi ra quyết định. Lý do: {request.Note.Trim()}",
            created_at = Now
        });
        await db.SaveChangesAsync(ct);
        return await GetViolationDetailAsync(actor, violationId, ct);
    }

    /// <summary>A record of the officer's ward that still awaits its sanction decision, with its exhibits.</summary>
    private async Task<Violation> RequireOpenViolationAsync(WardActor actor, long violationId, CancellationToken ct)
    {
        var violation = await db.Violations
            .Include(v => v.Penalty)
            .Include(v => v.ViolationExhibits)
            .Where(InWard(actor.WardId))
            .SingleOrDefaultAsync(v => v.violation_id == violationId, ct)
            ?? throw new NotFoundException("Không tìm thấy biên bản vi phạm.");
        if (violation.Penalty is not null)
        {
            throw new ConflictException("Biên bản đã có quyết định xử phạt; tang vật được xử lý theo quyết định đó.");
        }

        return violation;
    }

    /// <summary>An exhibit held now by this officer. Its photo, opened by the household and other
    /// officers, must be a file this officer uploaded -- never a planted link.</summary>
    private ViolationExhibit NewExhibit(WardActor actor, ViolationExhibitInput input, bool withRecord)
    {
        if (input.PhotoUrl is { Length: > 0 } photo && !EvidenceFiles.IsOwnUpload(photo, actor.UserId))
        {
            throw new WardException(400, "evidence_invalid", "Ảnh tang vật không hợp lệ; vui lòng tải ảnh lên lại.");
        }

        return new ViolationExhibit
        {
            description = input.Description.Trim(),
            quantity = input.Quantity,
            unit = input.Unit.Trim(),
            condition_note = input.Condition!.Trim(),
            hold_ground = input.HoldGround!,
            is_sealed = input.Sealed,
            unsealed_reason = input.Sealed ? null : NullIfBlank(input.UnsealedReason)?.Trim(),
            photo_url = NullIfBlank(input.PhotoUrl),
            held_with_record = withRecord,
            // On the record the record's own signatures stand; a later hold names who signed.
            violator_signed = withRecord ? null : input.ViolatorSigned == true,
            witness_name = withRecord ? null : NullIfBlank(input.WitnessName)?.Trim(),
            exhibit_status = ExhibitStatuses.Held,
            held_at = Now,
            held_by = actor.UserId,
            // Điều 125 khoản 8: 7 working days from the day held, unless a decision extends it.
            hold_until = BusinessCalendar.AddWorkingDays(TodayVn, ExhibitHoldTerms.WorkingDays),
            // Computed in SQL Server (never written there); set so the model is complete anywhere else.
            holder_role = RoleCodes.WardAuthority,
            hold_decider_role = RoleCodes.WardAuthority,
            resolver_role = RoleCodes.WardAuthority,
        };
    }

    /// <summary>"2 cái Bàn nhựa; 1 chiếc Xe đẩy" -- exhibits as the record and the decision list them.</summary>
    internal static string DescribeExhibits(IEnumerable<ViolationExhibit> exhibits) =>
        string.Join("; ", exhibits.Select(e =>
            $"{e.quantity.ToString("0.##", CultureInfo.GetCultureInfo("vi-VN"))} {e.unit} {e.description}"));

    public async Task<WardViolationDocumentDto> GenerateViolationDocumentAsync(
        WardActor actor, long violationId, CancellationToken ct)
    {
        var v = await db.Violations.AsNoTracking()
            .Include(x => x.Penalty)
            .Include(x => x.ViolationExhibits)
            .Include(x => x.violation_typeNavigation)
            .Include(x => x.vendor).ThenInclude(vnd => vnd!.BusinessRegistrations)
            .Include(x => x.vendor).ThenInclude(vnd => vnd!.user)
            .Where(InWard(actor.WardId))
            .SingleOrDefaultAsync(x => x.violation_id == violationId, ct)
            ?? throw new NotFoundException("Không tìm thấy biên bản vi phạm.");

        var form = new RecordFormData(
            await WardNameAsync(actor.WardId, ct),
            ViolatorName(v),
            await OfficerAsync(v.recorded_by, ct),
            await LegalBasisAsync(actor.WardId, v, ct),
            await ViolationEvidence.PhotoShortHashAsync(db, v.evidence_url, ct),
            v.inspection_scan_id is { } scanId
                ? await db.PermitScanLogs.AsNoTracking().Where(s => s.scan_id == scanId).Select(s => (DateTime?)s.scanned_at).SingleOrDefaultAsync(ct)
                : null);
        var content = BuildBienBanDocx(form, v.violation_typeNavigation?.description ?? v.violation_type, v);
        return new WardViolationDocumentDto(content, $"BienBan_{(v.bien_ban_so ?? v.violation_id.ToString()).Replace('/', '-')}.docx");
    }

    /// <summary>The ward's Quyết định xử phạt VPHC (Mẫu quyết định số 02, NĐ 118/2021/NĐ-CP) for this record.</summary>
    public Task<WardViolationDocumentDto> GeneratePenaltyDecisionDocumentAsync(
        WardActor actor, long violationId, CancellationToken ct) =>
        PenaltyDecisionDocumentAsync(
            db.Violations.Where(InWard(actor.WardId)).Where(x => x.violation_id == violationId), ct);

    /// <summary>The household's own copy of a decision against it (Điều 70 Luật XLVPHC: the decision is delivered to the violator).</summary>
    public Task<WardViolationDocumentDto> GenerateVendorPenaltyDecisionDocumentAsync(
        long vendorId, long penaltyId, CancellationToken ct) =>
        PenaltyDecisionDocumentAsync(
            db.Violations.Where(x => x.vendor_id == vendorId && x.Penalty != null && x.Penalty.penalty_id == penaltyId), ct);

    private async Task<WardViolationDocumentDto> PenaltyDecisionDocumentAsync(IQueryable<Violation> query, CancellationToken ct)
    {
        var v = await query.AsNoTracking()
            .Include(x => x.Penalty)
            .Include(x => x.ViolationExhibits)
            .Include(x => x.vendor).ThenInclude(vnd => vnd!.BusinessRegistrations)
            .Include(x => x.vendor).ThenInclude(vnd => vnd!.user)
            .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Không tìm thấy quyết định xử phạt.");
        if (v.Penalty is not { decision_number: not null } penalty)
        {
            throw new NotFoundException("Biên bản này chưa có quyết định xử phạt.");
        }

        var wardId = await db.Violations.AsNoTracking().Where(x => x.violation_id == v.violation_id)
            .Select(x => x.slot_id != null ? (int?)x.slot!.zone.ward_unit_id
                : x.contract_id != null ? (int?)x.contract!.slot.zone.ward_unit_id
                : x.UserAccount!.ward_unit_id)
            .SingleOrDefaultAsync(ct);
        var form = new RecordFormData(
            await WardNameAsync(wardId ?? 0, ct),
            ViolatorName(v),
            (NullIfBlank(penalty.signer_name), NullIfBlank(penalty.signer_title)),
            await LegalBasisAsync(wardId ?? 0, v, ct));
        var content = BuildPenaltyDecisionDocx(form, v, penalty);
        return new WardViolationDocumentDto(content, $"QD_XuPhat_{penalty.decision_number.Replace('/', '-')}.docx");
    }

    /// <summary>
    /// Mẫu quyết định số 02 (Quyết định xử phạt vi phạm hành chính, Phụ lục NĐ 118/2021/NĐ-CP),
    /// filled from the decision the ward recorded. Items the record does not hold are left blank.
    /// </summary>
    private static byte[] BuildPenaltyDecisionDocx(RecordFormData f, Violation v, Penalty penalty)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());
            var office = Documents.RentalContractDocumentGenerator.WardAuthority(f.WardName);
            var signerTitle = f.Officer.Title ?? $"Chủ tịch {office}";
            var name = f.ViolatorName;
            var recordedVn = TimeZoneInfo.ConvertTimeFromUtc(v.recorded_at, VietnamTimeZone);
            var vi = CultureInfo.GetCultureInfo("vi-VN");

            body.AppendChild(FormNumber("Mẫu quyết định số 02"));
            body.AppendChild(NationalHeaderTable(office, $"Số: {penalty.decision_number}"));
            body.AppendChild(PlaceDateLine(penalty.created_at));
            body.AppendChild(P("QUYẾT ĐỊNH", bold: true, align: JustificationValues.Center, size: 28));
            body.AppendChild(P("Xử phạt vi phạm hành chính", bold: true, align: JustificationValues.Center));
            body.AppendChild(P("_____________", align: JustificationValues.Center));
            body.AppendChild(P(signerTitle.ToUpper(vi), bold: true, align: JustificationValues.Center));

            body.AppendChild(P("Căn cứ Điều 57, Điều 68, Điều 70, Điều 78 Luật Xử lý vi phạm hành chính (sửa đổi, bổ sung năm 2020);", italic: true));
            if (f.LegalBasis is { } basis)
            {
                body.AppendChild(P($"Căn cứ {basis.Trim().TrimEnd('.', ';')};", italic: true));
            }
            body.AppendChild(P($"Căn cứ Biên bản vi phạm hành chính số {v.bien_ban_so ?? "..../BB-VPHC"} lập ngày {recordedVn:dd/MM/yyyy};", italic: true));
            if (v.explanation_received_at is { } explained)
            {
                body.AppendChild(P($"Căn cứ văn bản giải trình ngày {TimeZoneInfo.ConvertTimeFromUtc(explained, VietnamTimeZone):dd/MM/yyyy} của người vi phạm;", italic: true));
            }

            body.AppendChild(P($"Tôi: {Or(f.Officer.Name)}\tChức vụ: {signerTitle}"));
            body.AppendChild(P($"Đơn vị: {office}"));
            body.AppendChild(P("QUYẾT ĐỊNH:", bold: true, align: JustificationValues.Center));
            body.AppendChild(P("Điều 1. Xử phạt vi phạm hành chính đối với ông (bà) có tên sau đây:", bold: true));
            foreach (var line in ViolatorParticulars(v, name)) body.AppendChild(line);
            body.AppendChild(P("2. Đã thực hiện hành vi vi phạm hành chính:"));
            body.AppendChild(P(Or(v.description)));
            body.AppendChild(P("3. Quy định tại:"));
            body.AppendChild(P(Or(f.LegalBasis)));
            body.AppendChild(P($"4. Các tình tiết tăng nặng (nếu có): {Dots}"));
            body.AppendChild(P($"5. Các tình tiết giảm nhẹ (nếu có): {Dots}"));
            body.AppendChild(P("6. Bị áp dụng hình thức xử phạt, biện pháp khắc phục hậu quả như sau:"));
            body.AppendChild(P(penalty.sanction_form == SanctionForms.Warning
                ? $"a) Hình thức xử phạt chính: Cảnh cáo.{(penalty.warning_reason is { } why ? $" Lý do: {why}" : "")}"
                : $"a) Hình thức xử phạt chính: Phạt tiền với mức phạt là {penalty.amount.ToString("N0", vi)} đồng "
                  + $"(Bằng chữ: {VietnameseMoneyWords.Of(penalty.amount)})."));
            var extra = new List<string>();
            if (penalty.permit_suspension_months is { } months)
            {
                extra.Add($"tước quyền sử dụng giấy phép sử dụng tạm thời vỉa hè trong thời hạn {months} tháng"
                          + (penalty.permit_suspension_reason is { } reason ? $" ({reason})" : ""));
            }
            var confiscated = v.ViolationExhibits.Where(e => e.exhibit_status == ExhibitStatuses.Confiscated).ToList();
            if (confiscated.Count > 0)
            {
                extra.Add($"tịch thu tang vật vi phạm hành chính gồm: {DescribeExhibits(confiscated)}");
            }
            body.AppendChild(P(extra.Count == 0
                ? "b) Hình thức xử phạt bổ sung (nếu có): không."
                : $"b) Hình thức xử phạt bổ sung (nếu có): {string.Join("; ", extra)}."));
            body.AppendChild(P($"c) Biện pháp khắc phục hậu quả (nếu có): {Dots}"));
            body.AppendChild(P("Điều 2. Quyết định này có hiệu lực kể từ ngày ký.", bold: true));
            body.AppendChild(P("Điều 3. Quyết định này được:", bold: true));
            body.AppendChild(P($"1. Giao cho ông (bà) {name} là cá nhân vi phạm để chấp hành Quyết định xử phạt."));
            body.AppendChild(P($"Ông (bà) {name} phải nghiêm chỉnh chấp hành quyết định xử phạt này. Nếu không chấp hành sẽ bị cưỡng chế thi hành theo quy định của pháp luật."));
            if (penalty.sanction_form == SanctionForms.Fine)
            {
                var account = penalty.treasury_account_number is { } number
                    ? $"hoặc nộp vào tài khoản số {number}" + (penalty.treasury_account_name is { } accName ? $" ({accName})" : "")
                      + (penalty.treasury_bank_name is { } bank ? $" mở tại {bank}" : "")
                    : "hoặc nộp vào tài khoản thu ngân sách của Kho bạc Nhà nước";
                body.AppendChild(P($"Ông (bà) {name} phải nộp tiền phạt tại Kho bạc Nhà nước {account} trong thời hạn 10 ngày, kể từ ngày nhận được Quyết định xử phạt"
                                   + (penalty.payment_due_date is { } due ? $" (hạn nộp: {due:dd/MM/yyyy})." : ".")));
                body.AppendChild(P("Quá thời hạn trên mà chưa nộp thì mỗi ngày chậm nộp phạt phải nộp thêm 0,05% trên tổng số tiền phạt chưa nộp (Điều 78 Luật Xử lý vi phạm hành chính)."));
            }
            body.AppendChild(P($"Ông (bà) {name} có quyền khiếu nại hoặc khởi kiện đối với Quyết định này theo quy định của pháp luật."));
            if (penalty.sanction_form == SanctionForms.Fine)
            {
                body.AppendChild(P("2. Gửi cho Kho bạc Nhà nước để thu tiền phạt."));
            }
            body.AppendChild(P($"{(penalty.sanction_form == SanctionForms.Fine ? "3" : "2")}. Gửi cho bộ phận quản lý vỉa hè của {office} để tổ chức thực hiện Quyết định này."));
            body.AppendChild(P(""));
            body.AppendChild(SignatureGrid((
                new Signer("Nơi nhận:", "- Như Điều 3; - Lưu: Hồ sơ."),
                new Signer("NGƯỜI RA QUYẾT ĐỊNH", "(Ký, ghi rõ chức vụ, họ tên, đóng dấu)", f.Officer.Name))));

            ApplyOfficialFormat(mainPart, body);
        }

        return stream.ToArray();
    }

    /// <summary>What both biên bản forms print besides the record itself.</summary>
    private sealed record RecordFormData(
        string WardName, string ViolatorName, (string? Name, string? Title) Officer, string? LegalBasis,
        string? PhotoHash = null, DateTime? InspectedAt = null);

    private async Task<string> WardNameAsync(int wardId, CancellationToken ct) =>
        await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == wardId).Select(u => u.unit_name).SingleOrDefaultAsync(ct)
        ?? "UBND Phường";

    private async Task<(string? Name, string? Title)> OfficerAsync(long userId, CancellationToken ct)
    {
        var officer = await db.UserAccounts.AsNoTracking()
            .Where(u => u.user_id == userId)
            .Select(u => new { u.full_name, u.sanction_authority_title })
            .SingleOrDefaultAsync(ct);
        return (NullIfBlank(officer?.full_name), NullIfBlank(officer?.sanction_authority_title));
    }

    private static string ViolatorName(Violation v) =>
        v.violator_full_name ?? OwnerRegistration(v)?.owner_name ?? v.vendor?.user?.full_name ?? Dots;

    /// <summary>
    /// The violator's approved hộ kinh doanh registration: the particulars an officer checks on the
    /// spot when the record itself did not capture them (records made before those fields existed).
    /// </summary>
    private static BusinessRegistration? OwnerRegistration(Violation v) =>
        v.vendor?.BusinessRegistrations
            .Where(r => r.registration_status == RegistrationStatuses.Approved)
            .OrderByDescending(r => r.registration_id)
            .FirstOrDefault();

    /// <summary>
    /// Item 3 of the record, "Quy định tại": the provision of the rate the decision applied or,
    /// before any decision, of the one rate in force for this violation on its day. Null (left
    /// blank for the officer) when no single provision is known.
    /// </summary>
    private async Task<string?> LegalBasisAsync(int wardId, Violation v, CancellationToken ct)
    {
        if (v.Penalty is { } penalty)
        {
            return await db.PenaltyFeeSchedules.AsNoTracking()
                .Where(s => s.penalty_schedule_id == penalty.penalty_schedule_id)
                .Select(s => s.legal_basis).SingleOrDefaultAsync(ct);
        }

        var day = ToVnDate(v.recorded_at);
        var rows = await db.PenaltyFeeSchedules.AsNoTracking()
            .Where(s => s.ward_unit_id == wardId && s.violation_type == v.violation_type && s.legal_basis != null)
            .Select(s => new { s.legal_basis, s.effective_from, s.effective_to })
            .ToListAsync(ct);
        var bases = rows.Where(s => PenaltyRates.IsInForce(s.effective_from, s.effective_to, day))
            .Select(s => s.legal_basis!.Trim()).Distinct().ToList();
        return bases.Count == 1 ? bases[0] : null;
    }

    /// <summary>"Nữ" for FEMALE; the blank when unknown.</summary>
    private static string GenderText(string? gender) => gender switch
    {
        "MALE" => "Nam",
        "FEMALE" => "Nữ",
        null or "" => Dots,
        _ => gender,
    };

    private static string Or(string? value, string blank = Dots) => string.IsNullOrWhiteSpace(value) ? blank : value;

    /// <summary>The violator's particulars, item 1 of both forms, in the forms' own order.</summary>
    private static IEnumerable<Paragraph> ViolatorParticulars(Violation v, string violatorName)
    {
        // A record that captured no particulars takes them from the approved registration, all
        // together, so one person's details are never mixed with another's.
        var r = v.violator_full_name is null && v.violator_id_number is null ? OwnerRegistration(v) : null;
        var gender = r is null ? v.violator_gender : r.owner_gender;
        var born = r is null ? v.violator_date_of_birth : r.owner_date_of_birth;
        var nationality = r is null ? v.violator_nationality : r.owner_nationality;
        var address = r is null ? v.violator_address : r.current_address ?? r.contact_address ?? r.permanent_address;
        var idNumber = r is null ? v.violator_id_number : r.id_number;
        var idIssued = r is null ? v.violator_id_issued_date : r.id_issued_date;
        var idPlace = r is null ? v.violator_id_issued_place : r.id_issued_place;
        yield return P($"1. Họ và tên: {violatorName}\tGiới tính: {GenderText(gender)}");
        yield return P($"Ngày, tháng, năm sinh: {born?.ToString("dd/MM/yyyy") ?? DateDots}\tQuốc tịch: {Or(nationality)}");
        yield return P($"Nghề nghiệp: {(r is null ? Dots : "Kinh doanh hộ gia đình")}");
        yield return P($"Nơi ở hiện tại: {Or(address)}");
        yield return P(
            $"Số định danh cá nhân/CMND/Hộ chiếu: {Or(idNumber)}; " +
            $"ngày cấp: {idIssued?.ToString("dd/MM/yyyy") ?? DateDots}; nơi cấp: {Or(idPlace)}");
    }

    /// <summary>Who gets the violator's copy: a parent or guardian when the violator is a minor.</summary>
    private static string ViolatorCopy(Violation v, string violatorName)
    {
        var minor = v.violator_date_of_birth is { } dob && dob.AddYears(18) > ToVnDate(v.recorded_at);
        return minor
            ? $"giao cho cha mẹ/người giám hộ của người chưa thành niên vi phạm là ông (bà) {violatorName} 01 bản, 01 bản lưu hồ sơ."
            : $"giao cho ông (bà) {violatorName} là cá nhân vi phạm 01 bản, 01 bản lưu hồ sơ.";
    }

    /// <summary>"<In ở mặt sau>": proof the record was handed over, signed by whoever took it.</summary>
    private static IEnumerable<OpenXmlElement> DeliveryBackPage(DateTime? deliveredAtUtc, string? receiverName, string? refusalReason)
    {
        if (refusalReason is not null)
        {
            yield return OnNewPage(P($"Người vi phạm từ chối nhận biên bản. Lý do: {refusalReason}"));
            yield break;
        }

        var at = deliveredAtUtc is { } d ? TimeZoneInfo.ConvertTimeFromUtc(d, VietnamTimeZone) : (DateTime?)null;
        yield return OnNewPage(P(at is { } t
            ? $"Biên bản đã giao trực tiếp cho {receiverName} là cá nhân vi phạm vào hồi {t:HH} giờ {t:mm} phút, ngày {t:dd/MM/yyyy}."
            : $"Biên bản đã giao trực tiếp cho cá nhân vi phạm vào hồi .... giờ .... phút, ngày {DateDots}"));
        yield return SignatureGrid((null, new Signer("NGƯỜI NHẬN BIÊN BẢN", "(Ký, ghi rõ họ và tên)", at is null ? null : receiverName)));
    }

    /// <summary>
    /// Footnote (2) of Mẫu biên bản số 01: the "Về ..." line names the lĩnh vực quản lý nhà nước
    /// (khoản 1 Điều 24 Luật XLVPHC), not the act. The act itself goes in item 2 of the form.
    /// </summary>
    internal static string StateManagementField(string violationType) => violationType switch
    {
        "HYGIENE_LITTERING" or "WASTE_DISPOSAL" => "bảo vệ môi trường",
        "HYGIENE_VIOLATION" => "an toàn thực phẩm",
        "BLOCK_EMERGENCY" => "phòng cháy, chữa cháy, cứu nạn, cứu hộ",
        "NOISE_VIOLATION" or "OBSTRUCT_PUBLIC_ORDER" or "STREET_VENDING_RESTRICTED" => "an ninh, trật tự, an toàn xã hội",
        "PRICE_ABOVE_POSTED" or "PRICE_NOT_POSTED" => "quản lý giá",
        _ => "trật tự, an toàn giao thông trong lĩnh vực giao thông đường bộ",
    };

    /// <summary>
    /// Mẫu biên bản số 01 (Điều 58 Luật XLVPHC; Phụ lục NĐ 118/2021/NĐ-CP), composed with this
    /// violation's data rather than by editing the government .docx (it has no merge fields).
    /// Every heading and numbered item of the form is kept in its order and wording; a field the
    /// system does not hold is printed blank, as on the paper form, for the officer to fill by
    /// hand. Footnotes (1)-(16) are instructions for filling the form and are left out.
    /// </summary>
    private static byte[] BuildBienBanDocx(RecordFormData f, string violationTypeName, Violation v)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());
            var recordedVn = TimeZoneInfo.ConvertTimeFromUtc(v.recorded_at, VietnamTimeZone);
            var name = f.ViolatorName;

            body.AppendChild(FormNumber("Mẫu biên bản số 01"));
            body.AppendChild(NationalHeaderTable(Documents.RentalContractDocumentGenerator.WardAuthority(f.WardName), $"Số: {v.bien_ban_so ?? "..../BB-VPHC"}"));
            body.AppendChild(P(""));
            body.AppendChild(P("BIÊN BẢN VI PHẠM HÀNH CHÍNH", bold: true, align: JustificationValues.Center, size: 28));
            body.AppendChild(P($"Về {StateManagementField(v.violation_type)}", bold: true, align: JustificationValues.Center));
            body.AppendChild(P("_____________", align: JustificationValues.Center));

            body.AppendChild(P(
                $"Hôm nay, hồi {recordedVn:HH} giờ {recordedVn:mm} phút, ngày {recordedVn:dd/MM/yyyy}, tại {Or(v.prepared_location)}"));
            body.AppendChild(P($"Căn cứ: {RecordGrounds(v, f.PhotoHash, f.InspectedAt)}"));
            body.AppendChild(P("Chúng tôi gồm:"));
            body.AppendChild(P("1. Người có thẩm quyền lập biên bản:"));
            body.AppendChild(P($"Họ và tên: {Or(f.Officer.Name)}\tChức vụ: {Or(f.Officer.Title)}"));
            body.AppendChild(P($"Cơ quan: {Documents.RentalContractDocumentGenerator.WardAuthority(f.WardName)}"));

            body.AppendChild(P("2. Với sự chứng kiến của:"));
            if (v.witness_role == "WARD_REPRESENTATIVE")
            {
                body.AppendChild(P($"Họ và tên: {Or(v.witness_name)}\tChức vụ: {Or(v.witness_occupation)}"));
                body.AppendChild(P($"Cơ quan: {Documents.RentalContractDocumentGenerator.WardAuthority(f.WardName)}"));
            }
            else
            {
                body.AppendChild(P($"Họ và tên: {Or(v.witness_name)}\tNghề nghiệp: {Or(v.witness_occupation)}"));
                body.AppendChild(P($"Địa chỉ: {Or(v.witness_address)}"));
            }

            body.AppendChild(P("3. Người phiên dịch:"));
            body.AppendChild(P($"Họ và tên: {Dots}\tNghề nghiệp: {Dots}"));
            body.AppendChild(P($"Địa chỉ: {Dots}"));

            body.AppendChild(P("Tiến hành lập biên bản vi phạm hành chính đối với ông (bà) có tên sau đây:"));
            foreach (var line in ViolatorParticulars(v, name)) body.AppendChild(line);

            body.AppendChild(P("2. Đã có các hành vi vi phạm hành chính:"));
            body.AppendChild(P(Or(v.description)));
            body.AppendChild(P("3. Quy định tại:"));
            body.AppendChild(P(Or(f.LegalBasis)));
            body.AppendChild(P("4. Cá nhân/tổ chức bị thiệt hại (nếu có):"));
            body.AppendChild(P(Dots));
            body.AppendChild(P("5. Ý kiến trình bày của cá nhân vi phạm:"));
            body.AppendChild(P(Dots));
            body.AppendChild(P("6. Ý kiến trình bày của đại diện chính quyền, người chứng kiến (nếu có):"));
            body.AppendChild(P(Dots));
            body.AppendChild(P("7. Ý kiến trình bày của cá nhân/tổ chức bị thiệt hại (nếu có):"));
            body.AppendChild(P(Dots));
            body.AppendChild(P("8. Chúng tôi đã yêu cầu cá nhân vi phạm chấm dứt ngay hành vi vi phạm."));

            body.AppendChild(P("9. Các biện pháp ngăn chặn và bảo đảm xử lý vi phạm hành chính được áp dụng, gồm:"));
            // Things held later have their own biên bản tạm giữ (Mẫu 15); this record lists only its own.
            var heldOnRecord = v.ViolationExhibits.Where(e => e.held_with_record).OrderBy(e => e.exhibit_id).ToList();
            if (!string.IsNullOrWhiteSpace(v.containment_measures))
            {
                body.AppendChild(P(v.containment_measures));
            }
            if (heldOnRecord.Count > 0)
            {
                body.AppendChild(P("Tạm giữ tang vật, phương tiện vi phạm hành chính:"));
                var n = 0;
                foreach (var exhibit in heldOnRecord)
                {
                    body.AppendChild(P($"{++n}. {DescribeExhibitForRecord(exhibit)}"));
                }
            }
            if (string.IsNullOrWhiteSpace(v.containment_measures) && heldOnRecord.Count == 0)
            {
                body.AppendChild(P(Dots));
            }

            if (v.explanation_required)
            {
                var days = v.explanation_method == "DIRECT" ? "02 ngày làm việc" : "05 ngày làm việc";
                var paper = v.explanation_method == "DIRECT" ? "văn bản yêu cầu được giải trình trực tiếp" : "văn bản giải trình";
                body.AppendChild(P(
                    $"10. Quyền và thời hạn giải trình: Trong thời hạn {days}, kể từ ngày lập biên bản này, ông (bà) {name} " +
                    $"là cá nhân vi phạm có quyền gửi {paper} đến Chủ tịch {Documents.RentalContractDocumentGenerator.WardAuthority(f.WardName)} để thực hiện quyền giải trình."));
            }
            else
            {
                body.AppendChild(P(
                    "10. Quyền và thời hạn giải trình: Vụ việc không thuộc trường hợp được giải trình " +
                    "theo khoản 1 Điều 61 Luật Xử lý vi phạm hành chính."));
            }

            body.AppendChild(P(
                $"11. Yêu cầu ông (bà) {name} là cá nhân vi phạm có mặt vào hồi .... giờ .... phút, ngày {DateDots}, " +
                $"tại {Dots} để giải quyết vụ việc."));

            body.AppendChild(P(
                $"Biên bản lập xong hồi {recordedVn:HH} giờ {recordedVn:mm} phút, ngày {recordedVn:dd/MM/yyyy}, gồm .... tờ, " +
                "được lập thành 02 bản có nội dung và giá trị như nhau; đã đọc lại cho những người có tên nêu trên cùng nghe, " +
                $"công nhận là đúng và cùng ký tên dưới đây; {ViolatorCopy(v, name)}"));
            body.AppendChild(P(""));

            body.AppendChild(SignatureGrid(
                (new Signer("CÁ NHÂN/NGƯỜI ĐẠI DIỆN CỦA TỔ CHỨC VI PHẠM", "(Ký, ghi rõ họ và tên)"),
                 new Signer("NGƯỜI LẬP BIÊN BẢN", "(Ký, ghi rõ chức vụ, họ và tên)", f.Officer.Name)),
                (new Signer("CÁ NHÂN/NGƯỜI ĐẠI DIỆN CỦA TỔ CHỨC BỊ THIỆT HẠI", "(Ký, ghi rõ họ và tên)"),
                 new Signer("ĐẠI DIỆN CHÍNH QUYỀN", "(Ký, ghi rõ chức vụ, họ và tên)")),
                (new Signer("NGƯỜI PHIÊN DỊCH", "(Ký, ghi rõ họ và tên)"),
                 new Signer("NGƯỜI CHỨNG KIẾN", "(Ký, ghi rõ họ và tên)"))));

            // A refusal is recorded with the time of the attempt in delivered_at too, so it is checked
            // first: otherwise the record would claim it was handed to nobody.
            foreach (var element in DeliveryBackPage(
                v.delivery_refused ? null : v.delivered_at,
                v.delivered_to_name,
                v.delivery_refused ? v.delivery_refusal_reason ?? "" : null))
            {
                body.AppendChild(element);
            }

            ApplyOfficialFormat(mainPart, body);
            mainPart.Document.Save();
        }
        return stream.ToArray();
    }

    /// <summary>"Căn cứ" of the record (footnote 4 of Mẫu 01): what the violation was found from. The photo's
    /// short hash lets the household check that the file it is shown is the one the record names.</summary>
    private static string RecordGrounds(Violation v, string? photoHash, DateTime? inspectedAt)
    {
        var scanned = inspectedAt is { } at ? $" (quét mã QR của ô lúc {ToVnTime(at):HH:mm dd/MM/yyyy})" : "";
        var found = v.source == ViolationSources.CustomerReport && v.source_report_id is { } reportId
            ? v.verification_note is not null && v.inspection_scan_id is null
                ? $"Phản ánh của người dân số {reportId} trên hệ thống StreetBiz và biên bản xác minh tình tiết của vụ việc (Điều 59 Luật Xử lý vi phạm hành chính)"
                : $"Phản ánh của người dân số {reportId} trên hệ thống StreetBiz và kết quả kiểm tra thực tế tại hiện trường{scanned}"
            : $"Kết quả tuần tra, kiểm tra thực tế tại hiện trường{scanned}";
        return string.IsNullOrWhiteSpace(v.evidence_url) ? $"{found}."
            : photoHash is null ? $"{found}; hình ảnh ghi nhận hành vi vi phạm."
            : $"{found}; hình ảnh ghi nhận hành vi vi phạm (mã đối chiếu {photoHash}).";
    }

    /// <summary>"2 cái Bàn nhựa; tình trạng: ...; căn cứ: ...; đã niêm phong" -- one line of a hold record.</summary>
    private static string DescribeExhibitForRecord(ViolationExhibit e) =>
        $"{DescribeExhibits([e])}; tình trạng: {e.condition_note}; căn cứ tạm giữ: {HoldGroundText(e.hold_ground)}; " +
        (e.is_sealed ? "đã niêm phong trước sự chứng kiến của người vi phạm" : $"không niêm phong, lý do: {e.unsealed_reason}") +
        $"; thời hạn tạm giữ đến hết ngày {e.hold_until:dd/MM/yyyy}.";

    private static string HoldGroundText(string ground) => ground switch
    {
        ExhibitHoldGrounds.Verify => "để xác minh tình tiết làm căn cứ ra quyết định xử lý (điểm a khoản 1 Điều 125)",
        ExhibitHoldGrounds.Prevent => "để ngăn chặn ngay vi phạm hành chính (điểm b khoản 1 Điều 125)",
        _ => "để bảo đảm thi hành quyết định xử phạt (điểm c khoản 1 Điều 125)",
    };

    public async Task<WardViolationDocumentDto> GenerateExhibitHoldDocumentAsync(
        WardActor actor, long violationId, long exhibitId, CancellationToken ct)
    {
        var v = await db.Violations.AsNoTracking()
            .Include(x => x.ViolationExhibits)
            .Include(x => x.vendor).ThenInclude(vnd => vnd!.BusinessRegistrations)
            .Include(x => x.vendor).ThenInclude(vnd => vnd!.user)
            .Where(InWard(actor.WardId))
            .SingleOrDefaultAsync(x => x.violation_id == violationId, ct)
            ?? throw new NotFoundException("Không tìm thấy biên bản vi phạm.");
        var exhibit = v.ViolationExhibits.SingleOrDefault(e => e.exhibit_id == exhibitId)
            ?? throw new NotFoundException("Không tìm thấy tang vật trong biên bản này.");
        if (exhibit.held_with_record)
        {
            throw new WardException(400, "exhibit_on_record",
                "Tang vật này được ghi tại mục 9 của biên bản vi phạm; tải biên bản vi phạm để xem.");
        }

        var form = new RecordFormData(
            await WardNameAsync(actor.WardId, ct), ViolatorName(v), await OfficerAsync(exhibit.held_by, ct), null);
        var content = BuildExhibitHoldDocx(form, v, exhibit);
        return new WardViolationDocumentDto(content, $"BienBanTamGiu_{exhibit.exhibit_id}.docx");
    }

    /// <summary>
    /// Mẫu biên bản số 15 (Điều 125 Luật XLVPHC; Phụ lục NĐ 118/2021/NĐ-CP), for a thing held
    /// after the violation record: its items, tables and closing in the form's own order and
    /// wording. What the law adds beyond the form's columns -- the ground for holding, the
    /// sealing, the term and the hold decision (Điều 125 khoản 1, 3, 8) -- goes in the table's
    /// "Ghi chú". Fields the system does not hold are printed blank for the officer.
    /// </summary>
    private static byte[] BuildExhibitHoldDocx(RecordFormData f, Violation v, ViolationExhibit e)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());
            var heldVn = TimeZoneInfo.ConvertTimeFromUtc(e.held_at, VietnamTimeZone);
            var name = f.ViolatorName;

            body.AppendChild(FormNumber("Mẫu biên bản số 15"));
            body.AppendChild(NationalHeaderTable(Documents.RentalContractDocumentGenerator.WardAuthority(f.WardName), $"Số: {e.exhibit_id}/BB-TG"));
            body.AppendChild(P(""));
            body.AppendChild(P("BIÊN BẢN", bold: true, align: JustificationValues.Center, size: 28));
            body.AppendChild(P("Tạm giữ tang vật, phương tiện vi phạm hành chính,", bold: true, align: JustificationValues.Center));
            body.AppendChild(P("giấy phép, chứng chỉ hành nghề", bold: true, align: JustificationValues.Center));
            body.AppendChild(P("____________", align: JustificationValues.Center));

            // Where the hold record is made is not stored: left for the officer to write.
            body.AppendChild(P($"Hôm nay, hồi {heldVn:HH} giờ {heldVn:mm} phút, ngày {heldVn:dd/MM/yyyy}, tại {Dots}"));
            body.AppendChild(P("Chúng tôi gồm:"));
            body.AppendChild(P("1. Người có thẩm quyền lập biên bản:"));
            body.AppendChild(P($"Họ và tên: {Or(f.Officer.Name)}\tChức vụ: {Or(f.Officer.Title)}"));
            body.AppendChild(P($"Cơ quan: {Documents.RentalContractDocumentGenerator.WardAuthority(f.WardName)}"));
            body.AppendChild(P("2. Với sự chứng kiến của:"));
            body.AppendChild(P($"Họ và tên: {Or(e.witness_name)}\tNghề nghiệp: {Dots}"));
            body.AppendChild(P($"Địa chỉ: {Dots}"));

            body.AppendChild(P(
                "Tiến hành tạm giữ và lập biên bản tạm giữ tang vật, phương tiện vi phạm hành chính " +
                "của ông (bà) có tên sau đây:"));
            foreach (var line in ViolatorParticulars(v, name)) body.AppendChild(line);

            body.AppendChild(P("2. Tang vật, phương tiện vi phạm hành chính bị tạm giữ, gồm:"));
            body.AppendChild(GridTable(
                ["STT", "Tên tang vật, phương tiện vi phạm hành chính", "Đơn vị tính", "Số lượng", "Chủng loại", "Tình trạng, đặc điểm", "Ghi chú"],
                [[
                    "1",
                    e.description,
                    e.unit,
                    e.quantity.ToString("0.##", CultureInfo.GetCultureInfo("vi-VN")),
                    "",
                    e.condition_note ?? "",
                    HoldNote(e),
                ]]));
            body.AppendChild(P("3. Giấy phép, chứng chỉ hành nghề bị tạm giữ, gồm:"));
            body.AppendChild(GridTable(
                ["STT", "Tên giấy phép, chứng chỉ hành nghề", "Số lượng", "Tình trạng, đặc điểm", "Ghi chú"],
                [["", "", "", "", ""]]));
            body.AppendChild(P(
                "Ngoài những tang vật, phương tiện vi phạm hành chính và các giấy tờ nêu trên, " +
                "chúng tôi không tạm giữ thêm thứ gì khác."));

            body.AppendChild(P("4. Ý kiến trình bày của cá nhân vi phạm:"));
            body.AppendChild(P(Dots));
            body.AppendChild(P("5. Ý kiến trình bày của người chứng kiến (nếu có):"));
            body.AppendChild(P(Dots));
            body.AppendChild(P("6. Ý kiến bổ sung (nếu có):"));
            body.AppendChild(P(Dots));

            body.AppendChild(P(
                $"Biên bản lập xong hồi {heldVn:HH} giờ {heldVn:mm} phút, ngày {heldVn:dd/MM/yyyy}, gồm .... tờ, " +
                "được lập thành 02 bản có nội dung và giá trị như nhau; đã đọc lại cho những người có tên nêu trên cùng nghe, " +
                $"công nhận là đúng và cùng ký tên dưới đây; {ViolatorCopy(v, name)}"));
            // Điều 125 khoản 9: without the violator's signature, a witness signs.
            if (e.violator_signed != true)
            {
                body.AppendChild(P($"Lý do ông (bà) {name} là cá nhân vi phạm không ký biên bản: {Dots}"));
            }
            body.AppendChild(P(""));

            body.AppendChild(SignatureGrid(
                (new Signer("CÁ NHÂN/NGƯỜI ĐẠI DIỆN CỦA TỔ CHỨC VI PHẠM", "(Ký, ghi rõ họ và tên)"),
                 new Signer("NGƯỜI LẬP BIÊN BẢN", "(Ký, ghi rõ chức vụ, họ và tên)", f.Officer.Name)),
                (new Signer("NGƯỜI CHỨNG KIẾN", "(Ký, ghi rõ họ và tên)"), null)));

            foreach (var element in DeliveryBackPage(null, null, null))
            {
                body.AppendChild(element);
            }

            ApplyOfficialFormat(mainPart, body);
            mainPart.Document.Save();
        }
        return stream.ToArray();
    }

    /// <summary>The "Ghi chú" of a held thing: why, how sealed, until when, and under which decisions.</summary>
    private static string HoldNote(ViolationExhibit e)
    {
        var parts = new List<string>
        {
            $"Tạm giữ {HoldGroundText(e.hold_ground)}",
            e.is_sealed ? "Đã niêm phong trước sự chứng kiến của người vi phạm" : $"Không niêm phong, lý do: {e.unsealed_reason}",
            $"Tạm giữ đến hết ngày {e.hold_until:dd/MM/yyyy}",
        };
        if (e.hold_decision_number is { } decision) parts.Add($"Quyết định tạm giữ số {decision}");
        if (e.hold_extension_decision_number is { } extension) parts.Add($"Kéo dài theo Quyết định số {extension}");
        return string.Join("; ", parts) + ".";
    }
    #endregion

    #region Insights (rule-based, explainable -- no LLM)
    public async Task<IReadOnlyList<WardRiskQueueItemDto>> GetRiskQueueAsync(
        WardActor actor,
        CancellationToken ct)
    {
        var since = Now.AddDays(-90);

        var pending = await db.BusinessRegistrations.AsNoTracking()
            .Include(x => x.RegistrationEvidences)
            .Where(x => x.ward_unit_id == actor.WardId
                && RegistrationStatuses.ActivePending.Contains(x.registration_status))
            .Select(x => new
            {
                x.registration_id,
                x.display_name,
                x.vendor_id,
                x.fast_track_flag,
                x.id_number,
                EvidenceCount = x.RegistrationEvidences.Count
            })
            .ToListAsync(ct);

        if (pending.Count == 0)
        {
            return Array.Empty<WardRiskQueueItemDto>();
        }

        var vendorIds = pending.Select(x => x.vendor_id).Distinct().ToList();
        var recentViolationCounts = await db.Violations.AsNoTracking()
            .Where(v => v.vendor_id.HasValue && vendorIds.Contains(v.vendor_id.Value) && v.recorded_at >= since)
            .GroupBy(v => v.vendor_id!.Value)
            .Select(g => new { VendorId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.VendorId, x => x.Count, ct);

        var result = new List<WardRiskQueueItemDto>();
        foreach (var reg in pending)
        {
            var breakdown = new List<RiskScoreBreakdownItem>();

            var violationCount = recentViolationCounts.GetValueOrDefault(reg.vendor_id);
            if (violationCount > 0)
            {
                var points = Math.Min(violationCount * 3, 9);
                breakdown.Add(new RiskScoreBreakdownItem(
                    $"{violationCount} vi phạm trong 90 ngày qua", points));
            }

            if (reg.fast_track_flag && string.IsNullOrWhiteSpace(reg.id_number))
            {
                breakdown.Add(new RiskScoreBreakdownItem(
                    "Đánh dấu xét nhanh nhưng chưa xác minh được CCCD qua AI-OCR", 5));
            }

            if (reg.EvidenceCount == 0)
            {
                breakdown.Add(new RiskScoreBreakdownItem(
                    "Chưa có tài liệu minh chứng nào đính kèm", 4));
            }

            if (breakdown.Count > 0)
            {
                result.Add(new WardRiskQueueItemDto(
                    Id(reg.registration_id), reg.display_name,
                    breakdown.Sum(b => b.Points), breakdown));
            }
        }

        return result.OrderByDescending(x => x.Score).ToList();
    }

    public async Task<IReadOnlyList<WardPatrolHeatmapPointDto>> GetPatrolHeatmapAsync(
        WardActor actor,
        CancellationToken ct)
    {
        // Pulled to memory deliberately: municipal pilot scale (hundreds, not
        // millions, of rows per ward) and DayOfWeek/Hour grouping is simpler
        // and more portable done client-side than relying on SQL Server date-part
        // translation.
        var rows = await db.Violations.AsNoTracking()
            .Where(v => v.slot != null && v.slot.zone.ward_unit_id == actor.WardId)
            .Select(v => new { v.recorded_at, ZoneId = v.slot!.zone_id, ZoneName = v.slot.zone.zone_code ?? v.slot.zone.zone_name })
            .ToListAsync(ct);

        return rows
            .GroupBy(x => new { x.ZoneId, x.ZoneName, DayOfWeek = (int)x.recorded_at.DayOfWeek, Hour = x.recorded_at.Hour })
            .Select(g => new WardPatrolHeatmapPointDto(g.Key.ZoneId, g.Key.ZoneName, g.Key.DayOfWeek, g.Key.Hour, g.Count()))
            .OrderByDescending(x => x.ViolationCount)
            .ToList();
    }
    #endregion

    #region Helpers
    /// <summary>
    /// effective_status (vw_PermitValidity) can only ever be VALID/NOT_YET_VALID/SUSPENDED/
    /// EXPIRED/REVOKED -- it is never "ACTIVE" (that's the raw DigitalPermits.permit_status
    /// column instead). Public/static so it's directly unit-testable without a database
    /// (vw_PermitValidity is a real SQL Server view with no SQLite equivalent in tests).
    /// </summary>
    public static bool IsPermitEffectivelyValid(string? effectiveStatus) =>
        string.Equals(effectiveStatus, PermitEffectiveStatuses.Valid, StringComparison.OrdinalIgnoreCase);

    private static double CalculateDistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371000.0;
        var dLat = ToRadians(lat2 - lat1);
        var dLon = ToRadians(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(ToRadians(lat1)) * Math.Cos(ToRadians(lat2)) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return R * c;
    }

    private static double ToRadians(double degrees) => degrees * Math.PI / 180.0;
    #endregion
}
