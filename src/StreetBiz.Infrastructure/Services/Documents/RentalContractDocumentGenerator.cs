using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentBuilder;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// The sidewalk-slot rental contract (hợp đồng thuê ô kinh doanh trên vỉa hè) as a .docx. Its
/// layout follows the short room-rental contract the project uses as a model (quốc hiệu, the two
/// parties, the terms, each party's duties, the common terms, the two signatures), with its
/// content rewritten for a slot: Bên A is the ward that owns the slot and collects the rent,
/// Bên B the household business. Every party detail, the slot, the prices and the fee schedule
/// come from the database; a detail not on record prints as a dotted blank to fill by hand.
/// </summary>
public sealed class RentalContractDocumentGenerator : IRentalContractDocumentGenerator
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly TimeZoneInfo VietnamTime =
        TimeZoneInfo.CreateCustomTimeZone("Asia/Ho_Chi_Minh", TimeSpan.FromHours(7), "Asia/Ho_Chi_Minh", "Asia/Ho_Chi_Minh");

    public byte[] BuildDocx(RentalContractDocumentData d, DateTime printedAtUtc)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());

            Header(body, d);
            Parties(body, d);

            body.AppendChild(P(
                "Sau khi bàn bạc trên tinh thần tự nguyện, bình đẳng, hai bên thống nhất ký kết hợp đồng thuê ô kinh doanh " +
                "trên vỉa hè với các điều khoản sau:"));

            SlotArticle(body, d);
            TermArticle(body, d);
            PaymentArticle(body, d);
            LessorArticle(body);
            LesseeArticle(body, d);
            EndingArticle(body);
            CommonArticle(body, d);

            body.AppendChild(P(""));
            body.AppendChild(SignatureGrid(
                (new Signer("ĐẠI DIỆN BÊN B", "(Ký, ghi rõ họ tên)", d.Lessee.OwnerFullName),
                 new Signer("ĐẠI DIỆN BÊN A", "(Ký, ghi rõ họ tên, đóng dấu)", d.Lessor.RepresentativeName))));

            var printed = ToVn(printedAtUtc);
            body.AppendChild(P(
                $"Bản in từ hệ thống StreetBiz lúc {printed:HH:mm} ngày {printed:dd/MM/yyyy}. " +
                $"Tình trạng hợp đồng: {StatusLabel(d.ContractStatus)}.",
                italic: true, size: 20));

            ApplyOfficialFormat(mainPart, body);
            mainPart.Document.Save();
        }
        return stream.ToArray();
    }

    private static void Header(Body body, RentalContractDocumentData d)
    {
        body.AppendChild(P("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", bold: true, align: JustificationValues.Center));
        body.AppendChild(P("Độc lập - Tự do - Hạnh phúc", bold: true, align: JustificationValues.Center));
        body.AppendChild(P("_______________________", align: JustificationValues.Center));
        body.AppendChild(P(""));
        body.AppendChild(P("HỢP ĐỒNG THUÊ Ô KINH DOANH TRÊN VỈA HÈ", bold: true, align: JustificationValues.Center, size: 30));
        body.AppendChild(P($"Số: {d.ContractId}/HĐ-TVH", italic: true, align: JustificationValues.Center));
        body.AppendChild(P(""));

        body.AppendChild(P("Căn cứ Bộ luật Dân sự ngày 24 tháng 11 năm 2015;", italic: true));
        body.AppendChild(P("Căn cứ Luật Đường bộ ngày 27 tháng 6 năm 2024;", italic: true));
        if (!string.IsNullOrWhiteSpace(d.Slot.RegulationRef))
        {
            body.AppendChild(P($"Căn cứ {d.Slot.RegulationRef.Trim().TrimEnd(';', '.')};", italic: true));
        }
        if (!string.IsNullOrWhiteSpace(d.Slot.FeeLegalBasis))
        {
            body.AppendChild(P($"Căn cứ {d.Slot.FeeLegalBasis.Trim().TrimEnd(';', '.')};", italic: true));
        }
        body.AppendChild(P("Căn cứ đơn đề nghị thuê ô của Bên B đã được Bên A phê duyệt.", italic: true));
        body.AppendChild(P(""));

        var signed = ToVn(d.SignedAt);
        body.AppendChild(P(
            $"Hôm nay, ngày {signed:dd} tháng {signed:MM} năm {signed:yyyy}, tại {WardAuthority(d.Lessor.WardName)}, chúng tôi gồm:"));
    }

    private static void Parties(Body body, RentalContractDocumentData d)
    {
        var a = d.Lessor;
        body.AppendChild(P($"1. Bên cho thuê (Bên A): {WardAuthority(a.WardName).ToUpper(Vi)}", bold: true));
        body.AppendChild(P($"Đại diện: Ông/bà {Or(a.RepresentativeName)}\tChức vụ: {Or(a.RepresentativeTitle)}"));
        body.AppendChild(P($"Số điện thoại: {Or(a.ContactPhone)}"));
        body.AppendChild(P($"Tài khoản thu phí số: {Or(a.AccountNumber)}\tTại: {Or(a.BankName)}"));
        body.AppendChild(P($"Tên tài khoản: {Or(a.AccountName)}"));

        var b = d.Lessee;
        body.AppendChild(P($"2. Bên thuê (Bên B): HỘ KINH DOANH {b.BusinessName.ToUpper(Vi)}", bold: true));
        body.AppendChild(P($"Đại diện (chủ hộ): Ông/bà {Or(b.OwnerFullName)}\tSinh ngày: {Date(b.OwnerDateOfBirth)}"));
        body.AppendChild(P($"Giới tính: {Gender(b.OwnerGender)}\tSố điện thoại: {Or(b.Phone)}"));
        body.AppendChild(P($"Số định danh cá nhân/CCCD: {Or(b.IdNumber)}\tCấp ngày: {Date(b.IdIssuedDate)}"));
        body.AppendChild(P($"Nơi cấp: {Or(b.IdIssuedPlace)}"));
        body.AppendChild(P($"Nơi đăng ký thường trú: {Or(b.PermanentAddress)}"));
        body.AppendChild(P($"Địa chỉ liên hệ: {Or(b.ContactAddress)}"));
        body.AppendChild(P($"Email: {Or(b.Email)}"));
        body.AppendChild(P($"Ngành, nghề kinh doanh: {Or(b.BusinessLine)}"));
    }

    private static void SlotArticle(Body body, RentalContractDocumentData d)
    {
        var s = d.Slot;
        Article(body, "Điều 1. Ô kinh doanh cho thuê");
        body.AppendChild(P("Bên A đồng ý cho Bên B thuê 01 ô kinh doanh trên vỉa hè, cụ thể như sau:"));
        var zone = string.IsNullOrWhiteSpace(s.ZoneCode) ? s.ZoneName : $"{s.ZoneName} ({s.ZoneCode})";
        body.AppendChild(P($"- Mã ô: {s.SlotCode}; thuộc khu/tuyến: {zone}."));
        if (!string.IsNullOrWhiteSpace(s.SegmentFrom) || !string.IsNullOrWhiteSpace(s.SegmentTo))
        {
            body.AppendChild(P($"- Đoạn tuyến: từ {Or(s.SegmentFrom, "....")} đến {Or(s.SegmentTo, "....")}."));
        }
        body.AppendChild(P(
            $"- Vị trí (tọa độ): {s.Latitude.ToString("0.000000", CultureInfo.InvariantCulture)}, " +
            $"{s.Longitude.ToString("0.000000", CultureInfo.InvariantCulture)}."));
        if (s.LengthMeters is { } length && s.WidthMeters is { } width)
        {
            body.AppendChild(P(
                $"- Kích thước: dài {Meters(length)} m x rộng {Meters(width)} m (diện tích {Meters(length * width)} m²)."));
        }
        else
        {
            body.AppendChild(P($"- Kích thước: {Dots}"));
        }
        body.AppendChild(P(s.OpenFrom is { } from && s.OpenTo is { } to
            ? $"- Khung giờ được kinh doanh: từ {from:HH\\:mm} đến {to:HH\\:mm} hằng ngày."
            : "- Khung giờ được kinh doanh: theo quy định của Bên A đối với khu/tuyến."));
        var utilities = new[] { s.HasPower ? "điện" : null, s.HasWater ? "nước" : null, s.HasTrashBin ? "thùng rác" : null }
            .Where(x => x is not null).ToList();
        body.AppendChild(P($"- Tiện ích kèm theo ô: {(utilities.Count == 0 ? "không có" : string.Join(", ", utilities))}."));
        var purpose = d.Lessee.BusinessLine ?? s.BusinessCategory;
        body.AppendChild(P(string.IsNullOrWhiteSpace(purpose)
            ? "- Mục đích sử dụng: kinh doanh theo ngành, nghề đã đăng ký của Bên B; không sử dụng vào mục đích khác."
            : $"- Mục đích sử dụng: kinh doanh {purpose}; không sử dụng vào mục đích khác."));
    }

    private static void TermArticle(Body body, RentalContractDocumentData d)
    {
        Article(body, "Điều 2. Thời hạn thuê");
        body.AppendChild(P(
            $"1. Thời hạn thuê: {d.TermDays} ngày, từ ngày {d.StartDate:dd/MM/yyyy} đến hết ngày {d.EndDate:dd/MM/yyyy}."));
        body.AppendChild(P(
            "2. Trước khi hết hạn, Bên B có thể đề nghị gia hạn; việc gia hạn do Bên A xem xét, quyết định. Hợp đồng hết hạn " +
            "mà không được gia hạn thì giấy phép kinh doanh tại ô (giấy phép QR) hết hiệu lực và Bên B không được tiếp tục " +
            "kinh doanh tại ô."));
    }

    private static void PaymentArticle(Body body, RentalContractDocumentData d)
    {
        Article(body, "Điều 3. Giá thuê, tiền đặt cọc và phương thức thanh toán");
        var p = d.Pricing;
        var own = d.PriceSetForSlot ? " (giá riêng của ô do Bên A quy định)" : "";
        body.AppendChild(P(p.BillsByMonth
            ? $"1. Giá thuê: {Money(p.MonthlyPrice)} đồng/tháng{own}."
            : $"1. Giá thuê: {Money(p.PricePerDay)} đồng/ngày{own}."));
        if (p.BillsByMonth && p.QuarterDiscountPercent is > 0 and var discount)
        {
            body.AppendChild(P(
                $"Thời hạn thuê tròn quý (3, 6 hoặc 12 tháng) được giảm {discount.ToString("0.##", Vi)}% tiền thuê."));
        }

        var fees = d.Components.Where(c => c.UnitAmount > 0).ToList();
        if (fees.Count > 0)
        {
            body.AppendChild(P("2. Các khoản thu khác theo quy định của khu/tuyến:"));
            body.AppendChild(GridTable(
                ["STT", "Khoản thu", "Cách tính", "Mức thu (đồng)", "Căn cứ"],
                fees.Select((c, i) => (IReadOnlyList<string>)
                [
                    (i + 1).ToString(Vi), c.ComponentName, BasisLabel(c.CalcBasis), Money(c.UnitAmount), c.LegalBasis ?? "",
                ])));
        }
        else
        {
            body.AppendChild(P("2. Các khoản thu khác: không có."));
        }

        var total = d.Instalments.Sum(i => i.Amount);
        var deposit = d.Instalments.Sum(i => i.DepositAmount);
        if (d.Instalments.Count > 0)
        {
            body.AppendChild(P(
                $"3. Tổng số tiền Bên B phải nộp theo hợp đồng: {Money(total)} đồng" +
                (deposit > 0 ? $", trong đó tiền đặt cọc: {Money(deposit)} đồng." : "; không thu tiền đặt cọc.")));
            body.AppendChild(P("Lịch nộp tiền:"));
            body.AppendChild(GridTable(
                ["Kỳ", "Hạn nộp", "Số tiền (đồng)", "Trong đó tiền đặt cọc (đồng)"],
                d.Instalments.Select((i, n) => (IReadOnlyList<string>)
                [
                    (n + 1).ToString(Vi), i.DueDate.ToString("dd/MM/yyyy", Vi), Money(i.Amount),
                    i.DepositAmount > 0 ? Money(i.DepositAmount) : "",
                ])));
        }
        else
        {
            body.AppendChild(P(
                "3. Tổng số tiền và lịch nộp tiền được Bên A lập khi hợp đồng có hiệu lực và thông báo cho Bên B trên " +
                "hệ thống StreetBiz."));
        }

        body.AppendChild(P(
            "4. Phương thức thanh toán: chuyển khoản vào tài khoản thu phí của Bên A nêu trên (quét mã VietQR trên hệ thống " +
            "StreetBiz), chậm nhất vào hạn nộp của từng kỳ. Khi tiền về tài khoản, hệ thống xác nhận và xuất biên nhận cho Bên B."));
        body.AppendChild(P(
            "5. Tiền đặt cọc không phải là phí thuê; được Bên A hoàn trả cho Bên B khi hợp đồng kết thúc, sau khi Bên B đã nộp " +
            "đủ các khoản tiền thuê đến hạn và tiền phạt (nếu có)."));
    }

    private static void LessorArticle(Body body)
    {
        Article(body, "Điều 4. Quyền và nghĩa vụ của Bên A");
        string[] duties =
        [
            "Bàn giao ô đúng vị trí, kích thước nêu tại Điều 1 và cấp giấy phép kinh doanh tại ô (giấy phép QR) cho Bên B trong thời hạn hợp đồng.",
            "Bảo đảm các tiện ích kèm theo ô (nếu có) như đã nêu tại Điều 1.",
            "Thu đủ, đúng các khoản tiền theo Điều 3 và xuất biên nhận cho Bên B.",
            "Kiểm tra việc sử dụng ô; lập biên bản và xử lý vi phạm theo quy định của pháp luật.",
            "Xem xét, trả lời đề nghị gia hạn, trả ô, chuyển nhượng quyền thuê, đổi địa chỉ kinh doanh của Bên B.",
            "Hoàn trả tiền đặt cọc cho Bên B theo khoản 5 Điều 3.",
            "Thông báo cho Bên B trước ít nhất 30 ngày khi cần thu hồi ô vì mục đích quốc phòng, an ninh, lợi ích công cộng hoặc " +
            "chỉnh trang đô thị, trừ trường hợp khẩn cấp; khi đó Bên B không phải nộp các kỳ tiền thuê chưa đến hạn.",
        ];
        Numbered(body, duties);
    }

    private static void LesseeArticle(Body body, RentalContractDocumentData d)
    {
        Article(body, "Điều 5. Quyền và nghĩa vụ của Bên B");
        if (d.CommitmentsAcceptedAt is { } accepted)
        {
            var at = ToVn(accepted);
            body.AppendChild(P(
                $"Bên B đã đồng ý các cam kết khi thuê ô trên hệ thống StreetBiz lúc {at:HH:mm} ngày {at:dd/MM/yyyy}; " +
                "các cam kết đó được ghi tại khoản 3 và khoản 4 dưới đây."));
        }
        string[] duties =
        [
            "Được sử dụng ô để kinh doanh đúng mục đích trong thời hạn hợp đồng; được đề nghị gia hạn, trả ô trước hạn, chuyển " +
            "nhượng quyền thuê, đổi địa chỉ kinh doanh theo quy định của Bên A.",
            "Nộp đủ, đúng hạn các khoản tiền theo Điều 3. Hợp đồng còn kỳ tiền thuê quá hạn hoặc tiền phạt chưa nộp thì không " +
            "được gia hạn, trả ô hoặc chuyển nhượng.",
            "Kinh doanh đúng vị trí, diện tích, khung giờ được cấp và không lấn chiếm lối đi chung, lòng đường.",
            "Giữ gìn vệ sinh, tuân thủ quy định về phòng cháy, chữa cháy, an toàn thực phẩm (nếu kinh doanh ăn uống) và quy " +
            "định của phường.",
            "Treo giấy phép QR còn hiệu lực tại quầy; với hàng ăn, thức uống thì niêm yết giá và bán đúng giá niêm yết.",
            "Không xây dựng, lắp đặt công trình cố định, không tự ý cải tạo vỉa hè; không cho thuê lại, cho mượn hoặc chuyển " +
            "nhượng ô khi chưa được Bên A chấp thuận.",
            "Bồi thường thiệt hại nếu làm hư hỏng vỉa hè, cây xanh, công trình công cộng do lỗi của mình.",
            "Khi hợp đồng chấm dứt, thu dọn và trả lại mặt bằng sạch sẽ, nguyên trạng cho Bên A.",
            "Chấp hành pháp luật và tự chịu trách nhiệm về hoạt động kinh doanh của mình.",
        ];
        Numbered(body, duties);
    }

    private static void EndingArticle(Body body)
    {
        Article(body, "Điều 6. Chấm dứt hợp đồng");
        body.AppendChild(P("Hợp đồng chấm dứt trong các trường hợp sau:"));
        Numbered(body,
        [
            "Hết thời hạn thuê mà không được gia hạn.",
            "Bên B trả ô trước thời hạn sau khi đã nộp đủ các khoản tiền đến hạn; các kỳ tiền thuê chưa đến hạn không phải nộp.",
            "Quyền thuê được chuyển nhượng cho hộ kinh doanh khác và được Bên A phê duyệt.",
            "Bên B vi phạm nghiêm trọng nghĩa vụ tại Điều 5, hoặc giấy phép kinh doanh tại ô bị thu hồi theo quyết định của " +
            "cơ quan có thẩm quyền.",
            "Bên A thu hồi ô theo khoản 7 Điều 4.",
        ]);
    }

    private static void CommonArticle(Body body, RentalContractDocumentData d)
    {
        Article(body, "Điều 7. Điều khoản chung");
        Numbered(body,
        [
            "Hai bên tạo điều kiện cho nhau thực hiện hợp đồng. Bên nào vi phạm các điều khoản đã thỏa thuận mà gây thiệt hại " +
            "cho bên kia thì phải bồi thường theo quy định của pháp luật.",
            "Hành vi vi phạm hành chính trong quá trình sử dụng ô được xử lý theo pháp luật về xử lý vi phạm hành chính; Bên B " +
            "có quyền giải trình, khiếu nại theo quy định.",
            "Tranh chấp phát sinh được giải quyết trước hết bằng thương lượng, hòa giải; không thương lượng được thì mỗi bên có " +
            "quyền yêu cầu Tòa án có thẩm quyền giải quyết.",
            "Việc gia hạn, chuyển nhượng quyền thuê, đổi địa chỉ kinh doanh được thực hiện và lưu trên hệ thống StreetBiz, là " +
            "bộ phận không tách rời của hợp đồng này.",
            $"Hợp đồng có hiệu lực từ ngày {d.StartDate:dd/MM/yyyy}, được lập thành 02 bản có giá trị pháp lý như nhau, mỗi " +
            "bên giữ 01 bản.",
        ]);
    }

    private static void Article(Body body, string title)
    {
        body.AppendChild(P(""));
        body.AppendChild(P(title, bold: true));
    }

    private static void Numbered(Body body, IReadOnlyList<string> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            body.AppendChild(P($"{i + 1}. {items[i]}"));
        }
    }

    /// <summary>"Phường Hải Châu" signs as "Ủy ban nhân dân phường Hải Châu"; a name already naming the UBND is kept.</summary>
    public static string WardAuthority(string wardName)
    {
        var name = wardName.Trim();
        if (name.StartsWith("UBND", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Ủy ban", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Uỷ ban", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }
        return name.StartsWith("Phường", StringComparison.OrdinalIgnoreCase)
            ? $"Ủy ban nhân dân phường{name["Phường".Length..]}"
            : $"Ủy ban nhân dân {name}";
    }

    private static DateTime ToVn(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), VietnamTime);

    private static string Or(string? value, string blank = Dots) => string.IsNullOrWhiteSpace(value) ? blank : value.Trim();

    private static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", Vi) ?? DateDots;

    private static string Money(decimal amount) => amount.ToString("N0", Vi);

    private static string Meters(decimal value) => value.ToString("0.##", Vi);

    private static string Gender(string? gender) => gender switch
    {
        "MALE" => "Nam",
        "FEMALE" => "Nữ",
        "OTHER" => "Khác",
        _ => Dots,
    };

    private static string BasisLabel(string basis) => basis switch
    {
        FeeBases.PerDay => "Theo ngày thuê",
        FeeBases.PerTerm => "Mỗi kỳ hợp đồng",
        FeeBases.OneTime => "Một lần, ở hợp đồng đầu tiên",
        FeeBases.Deposit => "Tiền đặt cọc, được hoàn lại",
        _ => basis,
    };

    private static string StatusLabel(string status) => status switch
    {
        ContractStatuses.Active => "đang hiệu lực",
        ContractStatuses.Expired => "đã hết hạn",
        ContractStatuses.Cancelled => "đã chấm dứt",
        ContractStatuses.Suspended => "đang tạm ngưng",
        ContractStatuses.Revoked => "đã thu hồi",
        _ => status,
    };
}
