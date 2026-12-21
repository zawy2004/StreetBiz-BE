using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.TaxRegistration;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentBuilder;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// The three documents of the household business registration procedure (HkdProcedure), as .docx:
/// <list type="bullet">
/// <item>Giấy tiếp nhận hồ sơ và hẹn trả kết quả -- for every filing;</item>
/// <item>Giấy chứng nhận đăng ký hộ kinh doanh -- once approved;</item>
/// <item>Thông báo -- the written reason when the office asks for more or refuses.</item>
/// </list>
/// The registration office is the ward's People's Committee (cơ quan đăng ký kinh doanh cấp xã).
/// </summary>
public sealed class HkdProcedureDocuments(StreetBizDbContext db, TimeProvider clock) : IHkdProcedureDocuments
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private const string NotFound = "Không tìm thấy hồ sơ đăng ký.";

    public async Task<(byte[] Content, string FileName)> BuildAsync(
        long registrationId, string kind, long? ownerVendorId, int? wardId, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Include(r => r.vendor).ThenInclude(v => v.user)
            .Include(r => r.HouseholdMembers)
            .Include(r => r.RegistrationEvidences)
            .AsSplitQuery()
            .SingleOrDefaultAsync(r => r.registration_id == registrationId, ct);
        if (reg is null
            || (ownerVendorId is { } vendorId && reg.vendor_id != vendorId)
            || (wardId is { } ward && reg.ward_unit_id != ward)
            || reg.registration_status == RegistrationStatuses.Draft)
        {
            throw new NotFoundException(NotFound);
        }

        var wardName = await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == reg.ward_unit_id).Select(u => u.unit_name).SingleOrDefaultAsync(ct) ?? "Phường";
        var reviewer = reg.reviewed_by is { } reviewerId
            ? await db.UserAccounts.AsNoTracking().Where(u => u.user_id == reviewerId)
                .Select(u => new { u.full_name, u.sanction_authority_title }).SingleOrDefaultAsync(ct)
            : null;
        // The numbers the procedure already issued (stored copies under Hồ sơ): a printout carries
        // the same numbers, so the two copies of one paper never disagree.
        var issued = await db.RegistrationDocuments.AsNoTracking()
            .Where(d => d.registration_id == registrationId
                        && (d.kind == RegistrationDocumentKinds.Receipt || d.kind == RegistrationDocumentKinds.SupplementNotice))
            .OrderByDescending(d => d.created_at)
            .Select(d => new { d.kind, d.document_number })
            .ToListAsync(ct);
        var doc = new Doc(reg, wardName, reviewer?.full_name, reviewer?.sanction_authority_title,
            clock.GetUtcNow().UtcDateTime,
            issued.FirstOrDefault(d => d.kind == RegistrationDocumentKinds.Receipt)?.document_number,
            issued.FirstOrDefault(d => d.kind == RegistrationDocumentKinds.SupplementNotice)?.document_number);

        switch (kind)
        {
            case "receipt":
                if (reg.submitted_at is null)
                    throw new DomainRuleException("Hồ sơ chưa được tiếp nhận nên chưa có giấy tiếp nhận.");
                return (Build(body => Receipt(body, doc)), $"GiayTiepNhan_{reg.registration_id}.docx");
            case "certificate":
                if (reg.certificate_number is null || reg.registration_status != RegistrationStatuses.Approved)
                    throw new DomainRuleException("Hồ sơ chưa được cấp Giấy chứng nhận đăng ký hộ kinh doanh.");
                return (Build(body => Certificate(body, doc)), $"GiayChungNhanHKD_{reg.registration_id}.docx");
            case "notice":
                if (reg.registration_status is not (RegistrationStatuses.MoreInformationRequired or RegistrationStatuses.Rejected)
                    || string.IsNullOrWhiteSpace(reg.review_decision_reason))
                    throw new DomainRuleException("Hồ sơ không có thông báo yêu cầu bổ sung hoặc từ chối.");
                return (Build(body => Notice(body, doc)), $"ThongBao_{reg.registration_id}.docx");
            default:
                throw new DomainRuleException("Loại văn bản không hợp lệ.");
        }
    }

    private sealed record Doc(
        BusinessRegistration Reg, string WardName, string? ReviewerName, string? ReviewerTitle, DateTime PrintedAtUtc,
        string? IssuedReceiptNumber = null, string? IssuedSupplementNumber = null)
    {
        public string Office => Authority(WardName);
        public string Owner => Reg.owner_name ?? Reg.vendor?.user?.full_name ?? Reg.display_name;
        public string Receipt => Reg.receipt_number ?? IssuedReceiptNumber
            ?? HkdProcedure.ReceiptNumber(Reg.registration_id, Math.Max(Reg.filing_count, 1));
        /// <summary>"HỘ KINH DOANH …" as Mẫu số 1 writes it; derived again for a row saved before the column existed.</summary>
        public string Name => Reg.household_business_name
            ?? Application.Features.VendorRegistration.HouseholdBusinessName.Normalize(Reg.display_name);
    }

    private static byte[] Build(Action<Body> write)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var mainPart = document.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());
            write(body);
            ApplyOfficialFormat(mainPart, body);
            mainPart.Document.Save();
        }
        return stream.ToArray();
    }

    // ---- Giấy tiếp nhận hồ sơ và hẹn trả kết quả ----

    private static void Receipt(Body body, Doc d)
    {
        var r = d.Reg;
        var received = Vn(r.received_at ?? r.submitted_at!.Value);
        body.AppendChild(NationalHeaderTable(d.Office, $"Số: {d.Receipt}"));
        body.AppendChild(P($"Đà Nẵng, ngày {received:dd} tháng {received:MM} năm {received:yyyy}", italic: true, align: JustificationValues.Right));
        body.AppendChild(P(""));
        body.AppendChild(P("GIẤY TIẾP NHẬN HỒ SƠ VÀ HẸN TRẢ KẾT QUẢ", bold: true, align: JustificationValues.Center, size: 28));
        body.AppendChild(P(""));
        body.AppendChild(P($"{d.Office} (cơ quan đăng ký kinh doanh cấp xã) đã tiếp nhận hồ sơ của:"));
        body.AppendChild(P($"Ông/bà: {d.Owner}\tSố định danh cá nhân: {Or(r.id_number)}"));
        body.AppendChild(P($"Địa chỉ liên hệ: {Or(r.contact_address ?? r.permanent_address)}"));
        body.AppendChild(P("Nội dung yêu cầu giải quyết: Đăng ký thành lập hộ kinh doanh."));
        body.AppendChild(P($"Tên hộ kinh doanh: {d.Name}"));
        body.AppendChild(P($"Địa điểm kinh doanh: {Place(r, d.WardName)}"));
        body.AppendChild(P(
            $"Hình thức nộp: trực tuyến qua hệ thống StreetBiz; lần nộp thứ {Math.Max(r.filing_count, 1)}."));
        body.AppendChild(P("Thành phần hồ sơ gồm:"));
        var papers = new List<IReadOnlyList<string>>
        {
            new[] { "1", "Giấy đề nghị đăng ký hộ kinh doanh (Mẫu số 01)", "01" },
        };
        foreach (var group in r.RegistrationEvidences.GroupBy(e => e.evidence_type).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            papers.Add([(papers.Count + 1).ToString(Vi), EvidenceTypes.Label(group.Key), group.Count().ToString("00", Vi)]);
        }
        body.AppendChild(GridTable(["STT", "Tên giấy tờ", "Số lượng"], papers));
        body.AppendChild(P(""));
        body.AppendChild(P($"Thời gian tiếp nhận: {received:HH:mm} ngày {received:dd/MM/yyyy}."));
        body.AppendChild(P(
            $"Thời hạn giải quyết: {HkdProcedure.ReviewWorkingDays:00} ngày làm việc kể từ ngày nhận đủ hồ sơ hợp lệ."));
        body.AppendChild(P($"Ngày hẹn trả kết quả: {r.due_date ?? r.result_due_on:dd/MM/yyyy}.", bold: true));
        body.AppendChild(P(
            $"Nơi trả kết quả: trên hệ thống StreetBiz (mục Hồ sơ kinh doanh) hoặc tại bộ phận một cửa của {d.Office}."));
        body.AppendChild(P(
            "Trường hợp hồ sơ chưa hợp lệ, cơ quan đăng ký kinh doanh thông báo bằng văn bản nội dung cần sửa đổi, bổ sung; " +
            "thời hạn giải quyết được tính lại từ ngày nhận đủ hồ sơ hợp lệ.", italic: true));
        body.AppendChild(P(""));
        body.AppendChild(SignatureGrid((
            new Signer("NGƯỜI NỘP HỒ SƠ", "(Nộp trực tuyến)", d.Owner),
            new Signer("CƠ QUAN TIẾP NHẬN", "(Tiếp nhận điện tử qua hệ thống StreetBiz)"))));
        Footer(body, d);
    }

    // ---- Giấy chứng nhận đăng ký hộ kinh doanh ----

    private static void Certificate(Body body, Doc d)
    {
        var r = d.Reg;
        var issued = Vn(r.certificate_issued_at!.Value);
        body.AppendChild(NationalHeaderTable(d.Office, $"Số: {r.certificate_number}"));
        body.AppendChild(P($"Đà Nẵng, ngày {issued:dd} tháng {issued:MM} năm {issued:yyyy}", italic: true, align: JustificationValues.Right));
        body.AppendChild(P("GIẤY CHỨNG NHẬN ĐĂNG KÝ HỘ KINH DOANH", bold: true, align: JustificationValues.Center, size: 30));
        body.AppendChild(P($"Mã số hộ kinh doanh: {Or(r.household_business_code, "(chưa cấp)")}", bold: true, align: JustificationValues.Center));
        body.AppendChild(P($"Đăng ký lần đầu: ngày {issued:dd} tháng {issued:MM} năm {issued:yyyy}", italic: true, align: JustificationValues.Center));
        body.AppendChild(P(""));
        body.AppendChild(P($"1. Tên hộ kinh doanh: {d.Name}", bold: true));
        body.AppendChild(P($"2. Địa chỉ địa điểm kinh doanh: {Place(r, d.WardName)}"));
        body.AppendChild(P(
            $"3. Ngành, nghề kinh doanh: {Or(r.business_line)}{(string.IsNullOrWhiteSpace(r.business_line_code) ? "" : $" (mã ngành {r.business_line_code})")}"));
        body.AppendChild(P($"4. Vốn kinh doanh: {(r.capital_amount is { } capital ? $"{capital.ToString("N0", Vi)} đồng" : Dots)}"));
        if (r.labor_count is { } labor) body.AppendChild(P($"5. Số lượng lao động: {labor} người"));
        body.AppendChild(P($"{(r.labor_count is null ? 5 : 6)}. Chủ hộ kinh doanh:", bold: true));
        body.AppendChild(P($"Họ và tên: {d.Owner.ToUpper(Vi)}\tGiới tính: {Gender(r.owner_gender)}"));
        body.AppendChild(P($"Sinh ngày: {Date(r.owner_date_of_birth)}\tDân tộc: {Or(r.owner_ethnicity)}"));
        body.AppendChild(P($"Quốc tịch: {Or(r.owner_nationality)}"));
        body.AppendChild(P($"Số định danh cá nhân: {Or(r.id_number)}\tNgày cấp: {Date(r.id_issued_date)}"));
        body.AppendChild(P($"Nơi cấp: {Or(r.id_issued_place)}"));
        body.AppendChild(P($"Nơi đăng ký thường trú: {Or(r.permanent_address)}"));
        body.AppendChild(P($"Nơi ở hiện tại: {Or(r.contact_address ?? r.permanent_address)}"));
        if (r.HouseholdMembers.Count > 0)
        {
            body.AppendChild(P($"{(r.labor_count is null ? 6 : 7)}. Thành viên hộ gia đình đăng ký hộ kinh doanh:", bold: true));
            body.AppendChild(GridTable(
                ["STT", "Họ và tên", "Ngày sinh", "Số định danh cá nhân", "Vốn góp (đồng)"],
                r.HouseholdMembers.Select((m, i) => (IReadOnlyList<string>)
                [
                    (i + 1).ToString(Vi), m.full_name, Date(m.date_of_birth), m.id_number ?? "",
                    m.capital_contribution is { } c ? c.ToString("N0", Vi) : "",
                ])));
        }
        body.AppendChild(P(""));
        body.AppendChild(P(
            "Hộ kinh doanh có trách nhiệm: làm việc với cơ quan thuế quản lý trực tiếp để kê khai, nộp thuế, sử dụng hóa đơn " +
            "điện tử (nếu thuộc diện bắt buộc) và ghi sổ sách kế toán theo quy định; treo biển hiệu tại địa điểm kinh doanh; " +
            "có giấy phép con trước khi kinh doanh ngành, nghề đầu tư kinh doanh có điều kiện.", italic: true));
        body.AppendChild(P(""));
        body.AppendChild(SignatureGrid((null, r.certificate_signed_by is { } signedBy
            ? new Signer($"TM. {d.Office.ToUpper(Vi)}", "(ký, ghi rõ họ tên, đóng dấu)", signedBy)
            : Authorised(d))));
        Footer(body, d);
    }

    // ---- Thông báo yêu cầu sửa đổi, bổ sung / từ chối ----

    private static void Notice(Body body, Doc d)
    {
        var r = d.Reg;
        var refused = r.registration_status == RegistrationStatuses.Rejected;
        var decided = Vn(r.reviewed_at ?? d.PrintedAtUtc);
        // A supplement notice already issued keeps its number; a refusal has a number of its own.
        var number = refused ? $"{r.registration_id}/TB-TC" : d.IssuedSupplementNumber ?? $"{r.registration_id}-1/TB-BS";
        body.AppendChild(NationalHeaderTable(d.Office, $"Số: {number}"));
        body.AppendChild(P($"Đà Nẵng, ngày {decided:dd} tháng {decided:MM} năm {decided:yyyy}", italic: true, align: JustificationValues.Right));
        body.AppendChild(P(""));
        body.AppendChild(P("THÔNG BÁO", bold: true, align: JustificationValues.Center, size: 28));
        body.AppendChild(P(refused
            ? "Về việc từ chối đăng ký hộ kinh doanh"
            : "Về việc sửa đổi, bổ sung hồ sơ đăng ký hộ kinh doanh", bold: true, align: JustificationValues.Center));
        body.AppendChild(P(""));
        body.AppendChild(P($"Kính gửi: Ông/bà {d.Owner} - chủ {d.Name}.", align: JustificationValues.Center));
        body.AppendChild(P(""));
        var received = (r.received_at ?? r.submitted_at) is { } at ? $" ngày {Vn(at):dd/MM/yyyy}" : "";
        body.AppendChild(P(
            $"{d.Office} đã tiếp nhận hồ sơ đăng ký hộ kinh doanh của Ông/bà{received} (Giấy tiếp nhận số {d.Receipt})."));
        if (refused)
        {
            body.AppendChild(P(
                $"Sau khi xem xét, {d.Office} từ chối cấp Giấy chứng nhận đăng ký hộ kinh doanh với lý do sau:"));
            body.AppendChild(P(r.review_decision_reason!.Trim(), bold: true));
            body.AppendChild(P(
                "Ông/bà có thể lập hồ sơ mới khi đáp ứng đủ điều kiện. Trường hợp không đồng ý với nội dung thông báo này, " +
                "Ông/bà có quyền khiếu nại, khởi kiện theo quy định của pháp luật."));
        }
        else
        {
            body.AppendChild(P("Sau khi xem xét, hồ sơ chưa hợp lệ. Đề nghị Ông/bà sửa đổi, bổ sung hồ sơ như sau:"));
            body.AppendChild(P(r.review_decision_reason!.Trim(), bold: true));
            body.AppendChild(P(
                "Ông/bà cập nhật và nộp lại hồ sơ trên hệ thống StreetBiz. Thời hạn giải quyết " +
                $"{HkdProcedure.ReviewWorkingDays:00} ngày làm việc được tính lại từ ngày nhận đủ hồ sơ hợp lệ."));
        }
        body.AppendChild(P(""));
        body.AppendChild(SignatureGrid((
            new Signer("Nơi nhận:", "- Như trên; - Lưu: hồ sơ đăng ký."),
            Authorised(d))));
        Footer(body, d);
    }

    // ---- Shared ----

    /// <summary>The signer for the committee: "TM. ỦY BAN NHÂN DÂN ...", the officer's title, the officer.</summary>
    private static Signer Authorised(Doc d) => new(
        $"TM. {d.Office.ToUpper(Vi)}",
        string.IsNullOrWhiteSpace(d.ReviewerTitle)
            ? "(ký, ghi rõ họ tên, đóng dấu)"
            : $"{d.ReviewerTitle.Trim().ToUpper(Vi)} (ký, ghi rõ họ tên, đóng dấu)",
        d.ReviewerName);

    private static void Footer(Body body, Doc d)
    {
        var printed = Vn(d.PrintedAtUtc);
        body.AppendChild(P(""));
        body.AppendChild(P($"Bản in từ hệ thống StreetBiz lúc {printed:HH:mm} ngày {printed:dd/MM/yyyy}.", italic: true, size: 20));
    }

    /// <summary>"Phường Hải Châu" → "Ủy ban nhân dân phường Hải Châu"; a name already naming the committee is kept.</summary>
    internal static string Authority(string wardName) => RentalContractDocumentGenerator.WardAuthority(wardName);

    private static string Place(BusinessRegistration r, string wardName) =>
        r.vendor_type == VendorTypes.Itinerant && string.IsNullOrWhiteSpace(r.declared_address)
            ? $"Kinh doanh lưu động trên địa bàn {wardName}"
            : Or(r.declared_address);

    private static DateTime Vn(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(
        DateTime.SpecifyKind(utc, DateTimeKind.Utc), BusinessCalendar.TimeZone);

    private static string Or(string? value, string blank = Dots) => string.IsNullOrWhiteSpace(value) ? blank : value.Trim();

    private static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", Vi) ?? DateDots;

    private static string Gender(string? gender) => gender switch
    {
        "MALE" => "Nam",
        "FEMALE" => "Nữ",
        "OTHER" => "Khác",
        _ => Dots,
    };
}
