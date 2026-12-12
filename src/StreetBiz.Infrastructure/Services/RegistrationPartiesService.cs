using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;
using StreetBiz.Application.Features.VendorRegistration;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services.Documents;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentModel;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Bước 7: filing for the household head (who confirms in their own account -- never by SMS),
/// the household authorisation template, and food safety (commitment or certificate).
/// </summary>
public sealed class RegistrationPartiesService(
    StreetBizDbContext db,
    IVendorContext vendors,
    ICurrentUser currentUser,
    TimeProvider clock,
    Application.Features.VendorLevels.IVendorLevelService? vendorLevels = null) : IRegistrationPartiesService
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private DateOnly Today => DateOnly.FromDateTime(Now.AddHours(7));

    public const string NotEditable = "Chỉ sửa được khi hồ sơ còn là bản nháp hoặc đang được yêu cầu bổ sung.";
    public const string NoConsentRequest = "Không có hồ sơ nào đang chờ bạn xác nhận với mã này.";

    #region Filing on someone else's behalf (HKD-11)
    public async Task<RegistrationFilerDto?> GetFilerAsync(long registrationId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        return await FilerAsync(registrationId, ct);
    }

    public async Task<RegistrationFilerDto?> SetFilerAsync(long registrationId, SetFilerRequest request, CancellationToken ct)
    {
        var owned = await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        if (owned.RegistrationStatus is not (RegistrationStatuses.Draft or RegistrationStatuses.MoreInformationRequired))
        {
            throw new DomainRuleException(NotEditable);
        }

        var reg = await db.BusinessRegistrations.SingleAsync(r => r.registration_id == registrationId, ct);
        var filer = await db.Vendors.AsNoTracking().Where(v => v.vendor_id == reg.vendor_id).Select(v => v.user_id).SingleAsync(ct);
        if (string.IsNullOrWhiteSpace(request.OwnerPhone))
        {
            reg.owner_account_id = null;
            reg.filer_account_id = null;
            reg.filer_relationship = null;
            reg.filer_authorization_evidence_id = null;
            reg.owner_confirmed_at = null;
        }
        else
        {
            var phones = PhoneForms(request.OwnerPhone);
            var owner = await db.UserAccounts.AsNoTracking()
                .Where(u => phones.Contains(u.phone_number) && u.role_code == RoleCodes.Vendor && u.account_status == AccountStatuses.Active)
                .Select(u => (long?)u.user_id).FirstOrDefaultAsync(ct)
                ?? throw new DomainRuleException(RegistrationMessages.OwnerAccountNotFound);
            if (owner == filer)
            {
                throw new DomainRuleException(RegistrationMessages.OwnerIsFiler);
            }

            if (reg.owner_account_id != owner)
            {
                // A new household head confirms afresh.
                reg.owner_confirmed_at = null;
                db.Notifications.Add(new Notification
                {
                    user_id = owner,
                    notification_type = "REGISTRATION_CONSENT",
                    title = "Xác nhận cho người khác nộp hồ sơ thay",
                    body = $"Có người đang nộp hồ sơ đăng ký hộ kinh doanh '{reg.display_name}' với bạn là chủ hộ. "
                        + "Mở mục \"Hồ sơ chờ tôi xác nhận\" để đồng ý hoặc bỏ qua.",
                    related_entity_type = "BusinessRegistration",
                    related_entity_id = registrationId,
                    is_read = false,
                    sent_at = Now,
                });
            }

            reg.owner_account_id = owner;
            reg.filer_account_id = filer;
            reg.filer_relationship = string.IsNullOrWhiteSpace(request.Relationship) ? null : request.Relationship.Trim();
        }

        reg.updated_at = Now;
        await db.SaveChangesAsync(ct);
        return await FilerAsync(registrationId, ct);
    }

    public async Task<IReadOnlyList<OwnerConsentRequestDto>> ListOwnerConsentsAsync(CancellationToken ct)
    {
        var me = RequireUser();
        return await ConsentsQuery(me).ToListAsync(ct);
    }

    public async Task<OwnerConsentRequestDto> ConfirmOwnerAsync(long registrationId, CancellationToken ct)
    {
        var me = RequireUser();
        var now = Now;
        var reg = await db.BusinessRegistrations
            .SingleOrDefaultAsync(r => r.registration_id == registrationId && r.owner_account_id == me, ct)
            ?? throw new NotFoundException(NoConsentRequest);
        if (reg.owner_confirmed_at is null)
        {
            reg.owner_confirmed_at = now;
            reg.filer_authorization_evidence_id ??= await db.RegistrationEvidences.AsNoTracking()
                .Where(e => e.registration_id == registrationId && e.evidence_type == EvidenceTypes.FilerAuthorization)
                .OrderByDescending(e => e.evidence_id).Select(e => (long?)e.evidence_id).FirstOrDefaultAsync(ct);
            if (reg.filer_account_id is { } filer)
            {
                db.Notifications.Add(new Notification
                {
                    user_id = filer,
                    notification_type = "REGISTRATION_CONSENT",
                    title = "Chủ hộ đã đồng ý cho bạn nộp hồ sơ thay",
                    body = $"Hồ sơ '{reg.display_name}' đã được chủ hộ xác nhận; bạn có thể nộp hồ sơ tới phường.",
                    related_entity_type = "BusinessRegistration",
                    related_entity_id = registrationId,
                    is_read = false,
                    sent_at = now,
                });
            }

            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = me,
                action = "REGISTRATION_OWNER_CONFIRMED",
                entity_type = "BusinessRegistration",
                entity_id = registrationId,
                details = "Chủ hộ xác nhận đồng ý cho người khác nộp hồ sơ thay (xác nhận trong ứng dụng, không qua SMS).",
                created_at = now,
            });
            await db.SaveChangesAsync(ct);
        }

        return await ConsentsQuery(me, registrationId).SingleAsync(ct);
    }

    // Filter before projecting: EF cannot translate a Where on a record built in the Select, and
    // the nullable filer id must be compared as long? on both sides of the join.
    private IQueryable<OwnerConsentRequestDto> ConsentsQuery(long owner, long? registrationId = null) =>
        from r in db.BusinessRegistrations.AsNoTracking()
        where r.owner_account_id == owner && (registrationId == null || r.registration_id == registrationId)
        join u in db.UserAccounts.AsNoTracking() on r.filer_account_id equals (long?)u.user_id
        orderby r.registration_id descending
        select new OwnerConsentRequestDto(
            r.registration_id, r.display_name, u.full_name ?? "Người nộp thay", r.filer_relationship, r.registration_status, r.owner_confirmed_at);

    private async Task<RegistrationFilerDto?> FilerAsync(long registrationId, CancellationToken ct)
    {
        var row = await (
            from r in db.BusinessRegistrations.AsNoTracking()
            where r.registration_id == registrationId && r.owner_account_id != null
            join u in db.UserAccounts.AsNoTracking() on r.owner_account_id equals u.user_id
            select new { r.owner_account_id, u.full_name, u.phone_number, r.filer_relationship, r.owner_confirmed_at })
            .SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var onFile = await db.RegistrationEvidences.AsNoTracking()
            .AnyAsync(e => e.registration_id == registrationId && e.evidence_type == EvidenceTypes.FilerAuthorization, ct);
        return new RegistrationFilerDto(
            row.owner_account_id!.Value, row.full_name ?? "Chủ hộ", MaskPhone(row.phone_number), row.filer_relationship,
            row.owner_confirmed_at, onFile);
    }

    private long RequireUser() => currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);

    private static string[] PhoneForms(string phone)
    {
        var digits = new string(phone.Where(c => char.IsDigit(c) || c == '+').ToArray());
        if (digits.StartsWith("+84", StringComparison.Ordinal))
        {
            digits = "0" + digits[3..];
        }
        else if (digits.StartsWith("84", StringComparison.Ordinal) && digits.Length == 11)
        {
            digits = "0" + digits[2..];
        }

        return [digits, digits.StartsWith('0') ? "+84" + digits[1..] : digits];
    }

    private static string MaskPhone(string phone) =>
        phone.Length <= 4 ? phone : new string('*', phone.Length - 3) + phone[^3..];
    #endregion

    #region Food safety (ATTP-01/02)
    public async Task<RegistrationFoodSafetyDto> GetFoodSafetyAsync(long registrationId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        return await FoodSafetyAsync(registrationId, ct);
    }

    public async Task<RegistrationFoodSafetyDto> SignFoodSafetyCommitmentAsync(long registrationId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        var reg = await db.BusinessRegistrations.SingleAsync(r => r.registration_id == registrationId, ct);
        if (reg.food_safety_mode != FoodSafetyModes.Commitment)
        {
            throw new DomainRuleException("Hộ kinh doanh này không thuộc diện ký cam kết an toàn thực phẩm (thức ăn đường phố).");
        }

        if (reg.food_safety_commitment_at is null)
        {
            reg.food_safety_commitment_at = Now;
            reg.updated_at = Now;
            await db.SaveChangesAsync(ct);
        }

        await RecalculateLevelAsync(reg.vendor_id, ct);
        return await FoodSafetyAsync(registrationId, ct);
    }

    public async Task<RegistrationFoodSafetyDto> SetFoodSafetyCertificateAsync(
        long registrationId, FoodSafetyCertificateRequest request, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        var reg = await db.BusinessRegistrations.SingleAsync(r => r.registration_id == registrationId, ct);
        if (reg.food_safety_mode != FoodSafetyModes.Certificate)
        {
            throw new DomainRuleException("Hộ kinh doanh này không cần Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm.");
        }

        reg.food_safety_certificate_number = request.CertificateNumber.Trim();
        reg.food_safety_certificate_issued_on = request.IssuedOn;
        reg.food_safety_certificate_expires_on = request.ExpiresOn;
        reg.food_safety_reminded_at = null;
        reg.updated_at = Now;
        await db.SaveChangesAsync(ct);
        await RecalculateLevelAsync(reg.vendor_id, ct);
        return await FoodSafetyAsync(registrationId, ct);
    }

    /// <summary>Bước 8: food safety is a level 2 condition.</summary>
    private async Task RecalculateLevelAsync(long vendorId, CancellationToken ct)
    {
        if (vendorLevels is not null)
        {
            await vendorLevels.RecalculateAsync(vendorId, "FOOD_SAFETY_UPDATED", currentUser.UserId, ct);
        }
    }

    private async Task<RegistrationFoodSafetyDto> FoodSafetyAsync(long registrationId, CancellationToken ct)
    {
        var r = await db.BusinessRegistrations.AsNoTracking().SingleAsync(x => x.registration_id == registrationId, ct);
        var party = new RegistrationFilingParty(
            r.owner_account_id, r.owner_confirmed_at, r.filer_authorization_evidence_id, r.food_safety_mode ?? FoodSafetyModes.NotApplicable,
            r.food_safety_commitment_at, r.food_safety_certificate_number, r.food_safety_certificate_expires_on);
        var notices = FoodSafetyNotices.Of(party, Today).Select(i => new RegistrationNoticeDto(i.Code, i.Field, i.Message)).ToList();
        var mode = r.food_safety_mode ?? FoodSafetyModes.NotApplicable;
        return new RegistrationFoodSafetyDto(
            mode, FoodSafetyModes.Label(mode), r.food_safety_commitment_at, r.food_safety_certificate_number,
            r.food_safety_certificate_issued_on, r.food_safety_certificate_expires_on, notices.Count == 0, notices);
    }

    public async Task<GeneratedFile> FoodSafetyCommitmentPdfAsync(long registrationId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        var r = await db.BusinessRegistrations.AsNoTracking()
            .Include(x => x.vendor).ThenInclude(v => v.user)
            .SingleAsync(x => x.registration_id == registrationId, ct);
        if (r.food_safety_mode != FoodSafetyModes.Commitment || r.food_safety_commitment_at is not { } signedAt)
        {
            throw new DomainRuleException(RegistrationMessages.FoodSafetyCommitmentNeeded);
        }

        var ward = await WardNameAsync(r.ward_unit_id, ct);
        var owner = r.vendor?.user?.full_name ?? r.display_name;
        var signed = signedAt.AddHours(7);
        var model = new OfficialDocumentModel
        {
            Issuer = (r.household_business_name ?? r.display_name).ToUpper(Vi),
            Number = $"{r.registration_id}/CK-ATTP",
            PlaceAndDate = $"Đà Nẵng, ngày {signed:dd} tháng {signed:MM} năm {signed:yyyy}",
        };
        model.Add(new Title("BẢN CAM KẾT BẢO ĐẢM AN TOÀN THỰC PHẨM", "(Đối với cơ sở kinh doanh thức ăn đường phố)"))
            .Add(new Para($"Kính gửi: Ủy ban nhân dân {ward}"))
            .Add(new Para($"Tôi là: {owner}, chủ hộ kinh doanh {r.household_business_name ?? r.display_name}."))
            .Add(new Para($"Địa điểm kinh doanh: {(r.no_fixed_location ? $"kinh doanh lưu động trên địa bàn {ward}" : r.declared_address)}."))
            .Add(new Para($"Ngành, nghề: {r.business_line ?? "kinh doanh thức ăn đường phố"}."))
            .Add(new Para("Tôi cam kết thực hiện đúng các quy định về bảo đảm an toàn thực phẩm đối với kinh doanh thức ăn đường phố:"))
            .Add(new Para("1. Có bàn, giá, kệ, phương tiện bảo đảm vệ sinh; thực phẩm bày bán cách mặt đất tối thiểu 60 cm."))
            .Add(new Para("2. Sử dụng nguyên liệu, phụ gia có nguồn gốc rõ ràng; nước dùng cho chế biến đạt quy chuẩn kỹ thuật."))
            .Add(new Para("3. Dụng cụ ăn uống, chứa đựng thực phẩm sạch sẽ; che đậy thực phẩm chống bụi bẩn, côn trùng."))
            .Add(new Para("4. Người trực tiếp chế biến, kinh doanh có kiến thức về an toàn thực phẩm và đủ sức khỏe theo quy định."))
            .Add(new Para("5. Thu gom chất thải, rác thải đúng nơi quy định; chịu sự kiểm tra của cơ quan có thẩm quyền."))
            .Add(new Para("Tôi xin chịu hoàn toàn trách nhiệm trước pháp luật nếu vi phạm các cam kết trên."))
            .Add(new Para("Ghi chú: chưa có mẫu bản cam kết thống nhất toàn quốc; nội dung do nhóm dự án soạn, tham chiếu Điều 17 Nghị định 46/2026/NĐ-CP.", Italic: true))
            .Add(new Signatures(null, new OfficialDocumentBuilder.Signer("NGƯỜI CAM KẾT",
                $"(Ký điện tử trên StreetBiz lúc {signed:HH:mm dd/MM/yyyy})", owner)))
            .Add(new Para(RegistrationOfficialDocuments.SimulationNote, Italic: true));
        return new GeneratedFile(model.ToPdf(), "application/pdf", $"CamKetATTP_{r.registration_id}.pdf");
    }
    #endregion

    #region Household authorisation template (HKD-10)
    public async Task<GeneratedFile> HouseholdAuthorizationTemplateAsync(long registrationId, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(registrationId, ct);
        var r = await db.BusinessRegistrations.AsNoTracking()
            .Include(x => x.HouseholdMembers)
            .Include(x => x.vendor).ThenInclude(v => v.user)
            .SingleAsync(x => x.registration_id == registrationId, ct);
        if (r.registration_form != RegistrationForms.Household || r.HouseholdMembers.Count == 0)
        {
            throw new DomainRuleException("Mẫu văn bản ủy quyền chỉ dùng khi các thành viên hộ gia đình cùng đăng ký và đã khai danh sách thành viên.");
        }

        var ward = await WardNameAsync(r.ward_unit_id, ct);
        var head = r.HouseholdMembers.FirstOrDefault(m => m.is_owner)?.full_name ?? r.vendor?.user?.full_name ?? "................";
        var name = r.household_business_name ?? r.display_name;
        var model = new OfficialDocumentModel
        {
            Issuer = "CÁC THÀNH VIÊN HỘ GIA ĐÌNH",
            Number = "........",
            PlaceAndDate = "Đà Nẵng, ngày ..... tháng ..... năm ........",
        };
        var rows = r.HouseholdMembers.OrderByDescending(m => m.is_owner).ThenBy(m => m.member_id)
            .Select((m, i) => (IReadOnlyList<string>)
            [
                (i + 1).ToString(Vi), m.full_name, m.date_of_birth?.ToString("dd/MM/yyyy", Vi) ?? "",
                m.id_number ?? "", m.is_owner ? "Chủ hộ" : m.relationship_to_owner ?? "", "",
            ]).ToList();
        model.Add(new Title("VĂN BẢN ỦY QUYỀN", "(V/v ủy quyền cho một thành viên làm chủ hộ kinh doanh)"))
            .Add(new Para($"Kính gửi: Ủy ban nhân dân {ward}"))
            .Add(new Para("Chúng tôi là các thành viên hộ gia đình có tên dưới đây, cùng đăng ký thành lập hộ kinh doanh:"))
            .Add(new Para($"Tên hộ kinh doanh: {name}", Bold: true))
            .Add(new Grid(["STT", "Họ và tên", "Ngày sinh", "Số định danh cá nhân", "Quan hệ với chủ hộ", "Chữ ký"], rows))
            .Add(new Para($"Thống nhất ủy quyền cho ông/bà {head} làm chủ hộ kinh doanh, đại diện hộ kinh doanh thực hiện "
                + "thủ tục đăng ký hộ kinh doanh và các quyền, nghĩa vụ của hộ kinh doanh theo quy định của pháp luật."))
            .Add(new Para("Văn bản này có công chứng hoặc chứng thực chữ ký theo quy định; mỗi thành viên ký vào ô của mình trong bảng."))
            .Add(new Para("XÁC NHẬN CỦA CƠ QUAN CÔNG CHỨNG / CHỨNG THỰC", Bold: true, Center: true))
            .Add(new Para("(Ký, ghi rõ họ tên, đóng dấu)", Italic: true, Center: true))
            .Add(new Para(""))
            .Add(new Para("Mẫu do StreetBiz điền sẵn tên các thành viên để in và ký; hệ thống không xác thực chữ ký, cán bộ phường kiểm tra khi tiếp nhận.", Italic: true));
        return new GeneratedFile(model.ToDocx(), Docx, $"VanBanUyQuyen_{r.registration_id}.docx");
    }
    #endregion

    private async Task<string> WardNameAsync(int wardId, CancellationToken ct) =>
        await db.AdministrativeUnits.AsNoTracking().Where(u => u.unit_id == wardId).Select(u => u.unit_name).SingleOrDefaultAsync(ct)
        ?? "phường";
}
