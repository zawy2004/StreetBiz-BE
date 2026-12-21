using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.TaxRegistration;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentModel;
using Signer = StreetBiz.Infrastructure.Services.Documents.OfficialDocumentBuilder.Signer;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// Bước 6: the four documents of the procedure, issued as PDF and DOCX, stored and recorded in
/// RegistrationDocuments: Giấy tiếp nhận hồ sơ và hẹn trả kết quả, Thông báo sửa đổi bổ sung (the
/// SupplementRequests), Giấy chứng nhận đăng ký hộ kinh doanh (with the lookup QR) and Thông báo cơ quan
/// thuế quản lý. Each carries the quốc hiệu, tiêu ngữ, số văn bản, place and date, and says it is simulated.
/// </summary>
public sealed class RegistrationOfficialDocuments(
    StreetBizDbContext db,
    IFileStorage storage,
    IOptions<TaxRegistrationOptions> options,
    TimeProvider clock) : IRegistrationOfficialDocuments, IRegistrationDocumentStore
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private const string Folder = "registration-documents";

    public const string SimulationNote =
        "Văn bản điện tử do hệ thống StreetBiz tạo trong môi trường mô phỏng phục vụ đồ án; "
        + "không có giá trị pháp lý và không thay thế văn bản của cơ quan nhà nước.";

    #region Issue
    public async Task IssueAsync(long registrationId, string kind, CancellationToken ct)
    {
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Include(r => r.vendor).ThenInclude(v => v.user)
            .Include(r => r.HouseholdMembers)
            .Include(r => r.RegistrationEvidences)
            .Include(r => r.BusinessLines)
            .AsSplitQuery()
            .SingleOrDefaultAsync(r => r.registration_id == registrationId, ct)
            ?? throw new NotFoundException("Không tìm thấy hồ sơ đăng ký.");
        var wardName = await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == reg.ward_unit_id).Select(u => u.unit_name).SingleOrDefaultAsync(ct) ?? "Phường";
        var office = HkdProcedureDocuments.Authority(wardName);
        var now = clock.GetUtcNow().UtcDateTime;
        var sequence = await db.RegistrationDocuments.CountAsync(d => d.registration_id == registrationId && d.kind == kind, ct) / 2 + 1;

        var model = kind switch
        {
            RegistrationDocumentKinds.Receipt => Receipt(reg, office, wardName),
            RegistrationDocumentKinds.SupplementNotice => await SupplementNoticeAsync(reg, office, sequence, now, ct),
            RegistrationDocumentKinds.Certificate => Certificate(reg, office, wardName),
            RegistrationDocumentKinds.TaxNotice => await TaxNoticeAsync(reg, office, wardName, ct),
            _ => throw new DomainRuleException("Loại văn bản không hợp lệ."),
        };
        model.Add(new Para(""));
        model.Add(new Para(SimulationNote, Italic: true));

        var stamp = now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var baseName = $"{FileStem(kind)}_{registrationId}_{sequence}";
        foreach (var (format, bytes) in new[] { ("PDF", model.ToPdf()), ("DOCX", model.ToDocx()) })
        {
            var extension = format.ToLowerInvariant();
            var path = $"{Folder}/{registrationId}/{kind.ToLowerInvariant()}-{stamp}.{extension}";
            using (var stream = new MemoryStream(bytes))
            {
                await storage.SaveAsync(path, stream, ct);
            }
            db.RegistrationDocuments.Add(new RegistrationDocument
            {
                registration_id = registrationId,
                kind = kind,
                file_format = format,
                document_number = model.Number,
                storage_path = path,
                file_name = $"{baseName}.{extension}",
                size_bytes = bytes.Length,
                created_at = now,
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private static string FileStem(string kind) => kind switch
    {
        RegistrationDocumentKinds.Receipt => "GiayTiepNhan",
        RegistrationDocumentKinds.SupplementNotice => "ThongBaoBoSung",
        RegistrationDocumentKinds.Certificate => "GiayChungNhanHKD",
        _ => "ThongBaoCoQuanThue",
    };

    private static DateTime Vn(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(
        DateTime.SpecifyKind(utc, DateTimeKind.Utc), BusinessCalendar.TimeZone);

    private static string PlaceDate(DateTime utc)
    {
        var vn = Vn(utc);
        return $"Đà Nẵng, ngày {vn:dd} tháng {vn:MM} năm {vn:yyyy}";
    }

    private static string Or(string? value) => string.IsNullOrWhiteSpace(value) ? "(chưa kê khai)" : value.Trim();

    private static string GenderLabel(string? gender) => gender switch
    {
        "MALE" => "Nam",
        "FEMALE" => "Nữ",
        "OTHER" => "Khác",
        _ => "(chưa kê khai)",
    };

    private static string DateLabel(DateOnly? date) => date?.ToString("dd/MM/yyyy", Vi) ?? "(chưa kê khai)";

    private static string Owner(BusinessRegistration r) => r.owner_name ?? r.vendor?.user?.full_name ?? r.display_name;

    private static string Name(BusinessRegistration r) => r.household_business_name
        ?? Application.Features.VendorRegistration.HouseholdBusinessName.Normalize(r.display_name);

    private static string Place(BusinessRegistration r, string wardName) =>
        r.vendor_type == VendorTypes.Itinerant && string.IsNullOrWhiteSpace(r.declared_address)
            ? $"Kinh doanh lưu động trên địa bàn {wardName}"
            : Or(r.declared_address);

    private static string Lines(BusinessRegistration r) =>
        r.BusinessLines.Count > 0
            ? string.Join("; ", r.BusinessLines.OrderByDescending(l => l.is_main)
                .Select(l => string.IsNullOrWhiteSpace(l.line_code) ? l.line_name : $"{l.line_name} (mã {l.line_code})"))
            : Or(r.business_line);

    private OfficialDocumentModel Receipt(BusinessRegistration r, string office, string wardName)
    {
        var received = r.received_at ?? r.submitted_at ?? clock.GetUtcNow().UtcDateTime;
        var model = new OfficialDocumentModel
        {
            Issuer = office,
            Number = r.receipt_number ?? HkdProcedure.ReceiptNumber(r.registration_id, Math.Max(r.filing_count, 1)),
            PlaceAndDate = PlaceDate(received),
        };
        model.Add(new Title("GIẤY TIẾP NHẬN HỒ SƠ VÀ HẸN TRẢ KẾT QUẢ"))
            .Add(new Para($"{office} (cơ quan đăng ký kinh doanh cấp xã) đã tiếp nhận hồ sơ của:"))
            .Add(new Para($"Ông/bà: {Owner(r)}"))
            .Add(new Para("Nội dung yêu cầu giải quyết: Đăng ký thành lập hộ kinh doanh."))
            .Add(new Para($"Tên hộ kinh doanh: {Name(r)}"))
            .Add(new Para($"Địa điểm kinh doanh: {Place(r, wardName)}"))
            .Add(new Para($"Hình thức nộp: trực tuyến qua hệ thống StreetBiz; lần nộp thứ {Math.Max(r.filing_count, 1)}."));
        var papers = new List<IReadOnlyList<string>> { new[] { "1", "Giấy đề nghị đăng ký hộ kinh doanh (Mẫu số 1)", "01" } };
        foreach (var group in r.RegistrationEvidences.GroupBy(e => e.evidence_type).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            papers.Add([(papers.Count + 1).ToString(Vi), EvidenceTypes.Label(group.Key), group.Count().ToString("00", Vi)]);
        }
        var vn = Vn(received);
        model.Add(new Grid(["STT", "Tên giấy tờ", "Số lượng"], papers))
            .Add(new Para($"Thời gian tiếp nhận: {vn:HH:mm} ngày {vn:dd/MM/yyyy}."))
            .Add(new Para($"Ngày hẹn trả kết quả: {(r.due_date ?? r.result_due_on)?.ToString("dd/MM/yyyy", Vi) ?? "(chưa xác định)"}.", Bold: true))
            .Add(new Para($"Nơi trả kết quả: trên hệ thống StreetBiz (mục Hồ sơ kinh doanh) hoặc tại bộ phận một cửa của {office}."))
            .Add(new Signatures(
                new Signer("NGƯỜI NỘP HỒ SƠ", "(Nộp trực tuyến)", Owner(r)),
                new Signer("NGƯỜI TIẾP NHẬN", "(Tiếp nhận điện tử qua hệ thống StreetBiz)")));
        return model;
    }

    private async Task<OfficialDocumentModel> SupplementNoticeAsync(
        BusinessRegistration r, string office, int sequence, DateTime now, CancellationToken ct)
    {
        var open = await db.SupplementRequests.AsNoTracking()
            .Where(s => s.registration_id == r.registration_id && s.resolved_at == null)
            .OrderBy(s => s.supplement_request_id)
            .ToListAsync(ct);
        var model = new OfficialDocumentModel
        {
            Issuer = office,
            Number = $"{r.registration_id}-{sequence}/TB-BS",
            PlaceAndDate = PlaceDate(r.reviewed_at ?? now),
        };
        model.Add(new Title("THÔNG BÁO", "Về việc sửa đổi, bổ sung hồ sơ đăng ký hộ kinh doanh"))
            .Add(new Para($"Kính gửi: Ông/bà {Owner(r)} - {Name(r)}.", Center: true))
            .Add(new Para(
                $"{office} đã nhận hồ sơ đăng ký hộ kinh doanh của Ông/bà"
                + (r.receipt_number is null ? "." : $" (Giấy tiếp nhận số {r.receipt_number}).")))
            .Add(new Para("Sau khi xem xét, hồ sơ chưa hợp lệ. Đề nghị Ông/bà sửa đổi, bổ sung các nội dung sau:"));
        if (open.Count > 0)
        {
            // An item without its own reason carries the office's overall opinion, so no row reads blank.
            var overall = string.IsNullOrWhiteSpace(r.review_decision_reason) ? "Theo ý kiến của cơ quan đăng ký" : r.review_decision_reason.Trim();
            model.Add(new Grid(["STT", "Nội dung cần sửa đổi, bổ sung", "Lý do"],
                open.Select((s, i) => (IReadOnlyList<string>)
                    [(i + 1).ToString(Vi), s.item_label, string.IsNullOrWhiteSpace(s.reason) ? overall : s.reason.Trim()]).ToList()));
        }
        if (!string.IsNullOrWhiteSpace(r.review_decision_reason))
        {
            model.Add(new Para($"Ý kiến của cơ quan đăng ký: {r.review_decision_reason.Trim()}", Bold: true));
        }
        model.Add(new Para(
                "Ông/bà cập nhật đúng các nội dung trên và nộp lại hồ sơ trên hệ thống StreetBiz; các nội dung khác của hồ sơ "
                + "được giữ nguyên. Thời hạn giải quyết được tính lại từ ngày nhận đủ hồ sơ hợp lệ."))
            .Add(new Signatures(
                new Signer("Nơi nhận:", "- Như trên; - Lưu: hồ sơ đăng ký."),
                new Signer($"TM. {office.ToUpper(Vi)}", "(Ký điện tử trên hệ thống)", await ReviewerAsync(r, ct))));
        return model;
    }

    /// <summary>"Chủ tịch UBND Phường Hải Châu - Nguyễn Thị Hồng Vân": the officer who decided, as the certificate signs.</summary>
    private async Task<string?> ReviewerAsync(BusinessRegistration r, CancellationToken ct)
    {
        if (r.reviewed_by is not { } reviewerId)
        {
            return null;
        }
        var reviewer = await db.UserAccounts.AsNoTracking().Where(u => u.user_id == reviewerId)
            .Select(u => new { u.full_name, u.sanction_authority_title }).SingleOrDefaultAsync(ct);
        return reviewer is null ? null
            : string.IsNullOrWhiteSpace(reviewer.sanction_authority_title) ? reviewer.full_name
            : $"{reviewer.sanction_authority_title} - {reviewer.full_name}";
    }

    private OfficialDocumentModel Certificate(BusinessRegistration r, string office, string wardName)
    {
        if (r.certificate_number is null || r.household_business_code is null || r.certificate_issued_at is null)
        {
            throw new DomainRuleException("Hồ sơ chưa được cấp Giấy chứng nhận đăng ký hộ kinh doanh.");
        }
        var issued = Vn(r.certificate_issued_at.Value);
        var model = new OfficialDocumentModel
        {
            Issuer = office,
            Number = r.certificate_number,
            PlaceAndDate = PlaceDate(r.certificate_issued_at.Value),
        };
        model.Add(new Title("GIẤY CHỨNG NHẬN ĐĂNG KÝ HỘ KINH DOANH"))
            .Add(new Para($"Mã số hộ kinh doanh: {r.household_business_code}", Bold: true, Center: true))
            .Add(new Para($"Đăng ký lần đầu: ngày {issued:dd} tháng {issued:MM} năm {issued:yyyy}", Italic: true, Center: true))
            .AddIf(r.certificate_change_count > 0 && r.certificate_changed_at is not null, () => new Para(
                $"Đăng ký thay đổi lần thứ {r.certificate_change_count}: ngày {Vn(r.certificate_changed_at!.Value):dd} tháng {Vn(r.certificate_changed_at!.Value):MM} năm {Vn(r.certificate_changed_at!.Value):yyyy}",
                Italic: true, Center: true))
            .AddIf(r.certificate_reissue_count > 0, () => new Para($"Cấp lại lần thứ {r.certificate_reissue_count}", Italic: true, Center: true))
            .Add(new Para($"1. Tên hộ kinh doanh: {Name(r)}", Bold: true))
            .Add(new Para($"2. Địa chỉ địa điểm kinh doanh: {Place(r, wardName)}"))
            .Add(new Para($"3. Ngành, nghề kinh doanh: {Lines(r)}"))
            .Add(new Para($"4. Vốn kinh doanh: {(r.capital_amount is { } capital ? $"{capital.ToString("N0", Vi)} đồng" : "(chưa kê khai)")}"))
            .Add(new Para("5. Chủ hộ kinh doanh:", Bold: true))
            .Add(new Para($"Họ và tên: {Owner(r).ToUpper(Vi)}\tGiới tính: {GenderLabel(r.owner_gender)}"))
            .Add(new Para($"Sinh ngày: {DateLabel(r.owner_date_of_birth)}\tDân tộc: {Or(r.owner_ethnicity)}"))
            .Add(new Para($"Quốc tịch: {Or(r.owner_nationality)}"))
            .Add(new Para($"Số định danh cá nhân: {Or(r.id_number)}\tNgày cấp: {DateLabel(r.id_issued_date)}"))
            .Add(new Para($"Nơi cấp: {Or(r.id_issued_place)}"))
            .Add(new Para($"Nơi đăng ký thường trú: {Or(r.permanent_address)}"))
            .Add(new Para($"Nơi ở hiện tại: {Or(r.current_address ?? r.contact_address ?? r.permanent_address)}"));
        var members = r.HouseholdMembers.Where(m => !m.is_owner).ToList();
        if (members.Count > 0)
        {
            model.Add(new Para("6. Thành viên hộ gia đình đăng ký hộ kinh doanh:", Bold: true))
                .Add(new Grid(["STT", "Họ và tên", "Ngày sinh", "Số định danh cá nhân"],
                    members.Select((m, i) => (IReadOnlyList<string>)
                    [
                        (i + 1).ToString(Vi), m.full_name, m.date_of_birth?.ToString("dd/MM/yyyy", Vi) ?? "", m.id_number ?? "",
                    ]).ToList()));
        }
        var url = $"{options.Value.LookupBaseUrl.TrimEnd('/')}/tra-cuu-ho-kinh-doanh/{Uri.EscapeDataString(r.household_business_code)}";
        model.Add(new Picture(QrCode.Encode(url).ToPng(6), 3.2, $"Quét mã để tra cứu công khai: {url}"))
            .Add(new Signatures(null, new Signer(
                $"TM. {office.ToUpper(Vi)}",
                "(Ký điện tử trên hệ thống)",
                r.certificate_signed_by)));
        return model;
    }

    private async Task<OfficialDocumentModel> TaxNoticeAsync(
        BusinessRegistration r, string office, string wardName, CancellationToken ct)
    {
        if (r.household_business_code is null || r.managing_tax_office is null)
        {
            throw new DomainRuleException("Hồ sơ chưa có mã số hộ kinh doanh hoặc cơ quan thuế quản lý.");
        }
        var address = await db.WardTaxOffices.AsNoTracking()
            .Where(o => o.ward_unit_id == r.ward_unit_id)
            .Select(o => o.tax_office_address)
            .SingleOrDefaultAsync(ct);
        var model = new OfficialDocumentModel
        {
            Issuer = office,
            Number = $"{r.registration_id}/TB-CQT",
            PlaceAndDate = PlaceDate(r.certificate_issued_at ?? clock.GetUtcNow().UtcDateTime),
        };
        model.Add(new Title("THÔNG BÁO", "Về cơ quan thuế quản lý hộ kinh doanh"))
            .Add(new Para($"Kính gửi: {Name(r)}.", Center: true))
            .Add(new Para($"Căn cứ Giấy chứng nhận đăng ký hộ kinh doanh số {r.certificate_number}, {office} thông báo:"))
            .Add(new Para($"1. Mã số hộ kinh doanh (đồng thời là mã số thuế của hộ): {r.household_business_code}", Bold: true))
            .Add(new Para($"2. Cơ quan thuế quản lý trực tiếp: {r.managing_tax_office}", Bold: true));
        if (!string.IsNullOrWhiteSpace(address))
        {
            model.Add(new Para($"Địa chỉ: {address}"));
        }
        model.Add(new Para($"3. Địa điểm kinh doanh: {Place(r, wardName)}"))
            .Add(new Para(
                "Hộ kinh doanh liên hệ cơ quan thuế quản lý để được hướng dẫn kê khai, nộp thuế, sử dụng hóa đơn "
                + "theo quy định của pháp luật về quản lý thuế."))
            .Add(new Signatures(
                new Signer("Nơi nhận:", $"- Như trên; - {r.managing_tax_office}; - Lưu."),
                new Signer($"TM. {office.ToUpper(Vi)}", "(Ký điện tử trên hệ thống)", r.certificate_signed_by)));
        return model;
    }
    #endregion

    #region Read
    public async Task<IReadOnlyList<RegistrationDocumentDto>> ListAsync(long registrationId, CancellationToken ct)
    {
        var rows = await db.RegistrationDocuments.AsNoTracking()
            .Where(d => d.registration_id == registrationId)
            .OrderByDescending(d => d.created_at).ThenByDescending(d => d.document_id)
            .ToListAsync(ct);
        return rows.Select(d => new RegistrationDocumentDto(
            d.document_id, d.kind, RegistrationDocumentKinds.Label(d.kind), d.file_format,
            d.document_number, d.file_name, d.size_bytes, d.created_at)).ToList();
    }

    public async Task<RegistrationDocumentFile?> OpenAsync(long registrationId, long documentId, CancellationToken ct)
    {
        var row = await db.RegistrationDocuments.AsNoTracking()
            .SingleOrDefaultAsync(d => d.document_id == documentId && d.registration_id == registrationId, ct);
        if (row is null)
        {
            return null;
        }
        await using var stream = await storage.OpenReadAsync(row.storage_path, ct);
        if (stream is null)
        {
            return null;
        }
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var type = row.file_format == "PDF"
            ? "application/pdf"
            : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        return new RegistrationDocumentFile(buffer.ToArray(), type, row.file_name);
    }
    #endregion
}
