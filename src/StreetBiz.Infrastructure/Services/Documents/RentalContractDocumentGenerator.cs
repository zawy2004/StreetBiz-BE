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
            BreachArticle(body, d);
            EndingArticle(body);
            ForceMajeureArticle(body);
            NoticesArticle(body);
            DisputesArticle(body);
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
        body.AppendChild(P("Căn cứ Điều 77 Luật Trật tự, an toàn giao thông đường bộ ngày 27 tháng 6 năm 2024;", italic: true));
        body.AppendChild(P(
            "Căn cứ Điều 21 Nghị định số 165/2024/NĐ-CP ngày 26 tháng 12 năm 2024 của Chính phủ về sử dụng tạm thời lòng " +
            "đường, vỉa hè vào mục đích khác;", italic: true));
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
        body.AppendChild(P($"Tài khoản chuyên thu phí số: {Or(a.AccountNumber)}\tTại: {Or(a.BankName)}"));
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
        body.AppendChild(P(
            "Ô kinh doanh là một phần hè phố thuộc kết cấu hạ tầng đường bộ do Nhà nước quản lý. Hợp đồng này chỉ trao cho " +
            "Bên B quyền sử dụng tạm thời ô để kinh doanh trong thời hạn thuê, kèm theo giấy phép kinh doanh tại ô (giấy " +
            "phép QR); không làm phát sinh quyền sở hữu, quyền sử dụng đất hoặc quyền nào khác của Bên B đối với vỉa hè."));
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
        body.AppendChild(P(
            "3. Giá thuê nêu tại Điều 3 áp dụng cho thời hạn thuê nêu tại khoản 1 Điều này; tiền thuê của thời gian gia hạn " +
            "được tính theo mức áp dụng tại thời điểm đề nghị gia hạn được duyệt và được bổ sung vào lịch nộp tiền."));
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
            "4. Phương thức thanh toán: chuyển khoản vào tài khoản chuyên thu phí đứng tên Bên A nêu trên (quét mã VietQR trên " +
            "hệ thống StreetBiz), không nộp vào tài khoản cá nhân, chậm nhất vào hạn nộp của từng kỳ. Khoản thu là phí sử dụng " +
            "tạm thời lòng đường, hè phố theo nghị quyết của Hội đồng nhân dân thành phố; Bên A nộp toàn bộ số đã thu vào ngân " +
            "sách nhà nước theo quy định. Khi tiền về tài khoản, hệ thống xác nhận và xuất biên nhận cho Bên B."));
        body.AppendChild(P(
            "5. Các kỳ được nộp theo thứ tự: kỳ đến hạn trước phải nộp trước. Hệ thống nhắc Bên B trước hạn nộp 03 ngày. " +
            "Ngoài các khoản nêu tại Điều này, Bên A không thu của Bên B khoản tiền nào khác theo hợp đồng."));
        body.AppendChild(P(
            "6. Tiền đặt cọc chỉ thu một lần ở hợp đồng đầu tiên, không thu lại khi gia hạn; không phải là tiền thuê. Bên A " +
            "giữ để bảo đảm việc thực hiện hợp đồng và hoàn trả cho Bên B theo khoản 6 Điều 6 khi hợp đồng chấm dứt."));
        body.AppendChild(P(
            "7. Khoản tiền Bên B nộp thừa hoặc nộp trùng được Bên A hoàn trả sau khi đối chiếu."));
    }

    private static void LessorArticle(Body body)
    {
        Article(body, "Điều 4. Quyền và nghĩa vụ của Bên A");
        body.AppendChild(P("1. Bên A có các quyền sau:"));
        Lettered(body,
        [
            "Thu đủ, đúng hạn các khoản tiền theo Điều 3.",
            "Kiểm tra việc sử dụng ô; lập biên bản, yêu cầu Bên B khắc phục và xử lý vi phạm theo hợp đồng này và theo quy " +
            "định của pháp luật.",
            "Tạm ngưng hoặc chấm dứt hợp đồng, thu hồi ô trong các trường hợp nêu tại Điều 6 và Điều 7.",
            "Yêu cầu Bên B bồi thường thiệt hại do Bên B gây ra cho vỉa hè, cây xanh, công trình công cộng.",
        ]);
        body.AppendChild(P("2. Bên A có các nghĩa vụ sau:"));
        Lettered(body,
        [
            "Bàn giao ô đúng vị trí, kích thước nêu tại Điều 1 vào ngày bắt đầu thời hạn thuê và cấp giấy phép kinh doanh tại ô " +
            "(giấy phép QR) cho Bên B trong thời hạn hợp đồng.",
            "Bảo đảm các tiện ích kèm theo ô (nếu có) như đã nêu tại Điều 1 và quyền sử dụng ô ổn định của Bên B trong thời " +
            "hạn thuê.",
            "Xuất biên nhận cho mọi khoản tiền đã thu; không thu khoản nào ngoài Điều 3.",
            "Xem xét, trả lời đề nghị gia hạn, trả ô, chuyển nhượng quyền thuê, đổi địa chỉ kinh doanh của Bên B trong thời " +
            "hạn quy định (đề nghị gia hạn: 03 ngày làm việc) và nêu rõ lý do nếu từ chối.",
            "Trước khi tạm ngưng hoặc chấm dứt hợp đồng do vi phạm, lập biên bản, thông báo cho Bên B và xem xét giải trình " +
            "của Bên B theo khoản 4 Điều 6.",
            "Thông báo cho Bên B trước ít nhất 30 ngày khi cần thu hồi ô vì mục đích quốc phòng, an ninh, lợi ích công cộng " +
            "hoặc chỉnh trang đô thị, trừ trường hợp khẩn cấp.",
            "Hoàn trả tiền đặt cọc và các khoản tiền phải hoàn cho Bên B đúng thời hạn nêu tại Điều 6 và Điều 7.",
            "Chỉ sử dụng thông tin cá nhân của Bên B để quản lý hợp đồng và thực hiện nhiệm vụ quản lý nhà nước; bảo vệ thông " +
            "tin đó theo quy định của pháp luật về bảo vệ dữ liệu cá nhân.",
        ]);
    }

    private static void LesseeArticle(Body body, RentalContractDocumentData d)
    {
        Article(body, "Điều 5. Quyền và nghĩa vụ của Bên B");
        body.AppendChild(P("1. Bên B có các quyền sau:"));
        Lettered(body,
        [
            "Sử dụng ô để kinh doanh đúng mục đích trong thời hạn hợp đồng.",
            "Đề nghị gia hạn, trả ô trước hạn, chuyển nhượng quyền thuê, đổi địa chỉ kinh doanh theo quy định của Bên A.",
            "Được nhận biên nhận cho mọi khoản tiền đã nộp; được hoàn trả tiền đặt cọc và các khoản tiền phải hoàn theo hợp " +
            "đồng này.",
            "Được thông báo trước, được giải trình trước khi bị tạm ngưng hoặc chấm dứt hợp đồng; được khiếu nại, khởi kiện " +
            "theo Điều 10.",
            "Yêu cầu Bên A bồi thường thiệt hại do Bên A vi phạm hợp đồng gây ra.",
        ]);
        body.AppendChild(P("2. Bên B có các nghĩa vụ sau:"));
        if (d.CommitmentsAcceptedAt is { } accepted)
        {
            var at = ToVn(accepted);
            body.AppendChild(P(
                $"Bên B đã đồng ý các cam kết khi thuê ô trên hệ thống StreetBiz lúc {at:HH:mm} ngày {at:dd/MM/yyyy}; " +
                "các cam kết đó được ghi tại các điểm b, c, d dưới đây."));
        }
        Lettered(body,
        [
            "Nộp đủ, đúng hạn các khoản tiền theo Điều 3.",
            "Kinh doanh đúng vị trí, diện tích, khung giờ, ngành hàng được cấp; không lấn chiếm lối đi chung, lòng đường, " +
            "không che chắn biển báo, trụ nước chữa cháy, lối ra vào nhà dân.",
            "Giữ gìn vệ sinh, thu gom rác hằng ngày; tuân thủ quy định về phòng cháy, chữa cháy, an toàn thực phẩm (nếu kinh " +
            "doanh ăn uống), trật tự đô thị và quy định của phường.",
            "Treo giấy phép QR còn hiệu lực tại quầy; với hàng ăn, thức uống thì niêm yết giá và bán đúng giá niêm yết.",
            "Trực tiếp kinh doanh tại ô (chủ hộ hoặc thành viên hộ kinh doanh); không cho thuê lại, cho mượn hoặc chuyển " +
            "nhượng ô khi chưa được Bên A chấp thuận.",
            "Không xây dựng, lắp đặt công trình cố định; không tự ý cải tạo, đào, khoan, làm thay đổi kết cấu vỉa hè.",
            "Tạo điều kiện cho Bên A và cơ quan có thẩm quyền kiểm tra; xuất trình giấy phép QR khi được yêu cầu; khắc phục " +
            "vi phạm trong thời hạn ghi trong biên bản.",
            "Bồi thường thiệt hại nếu làm hư hỏng vỉa hè, cây xanh, công trình công cộng do lỗi của mình.",
            "Cập nhật trên hệ thống StreetBiz trong thời hạn 05 ngày khi thay đổi số điện thoại, địa chỉ liên hệ hoặc thông tin " +
            "đăng ký hộ kinh doanh.",
            "Khi hợp đồng chấm dứt, thu dọn và trả lại mặt bằng sạch sẽ, nguyên trạng cho Bên A theo khoản 4 Điều 7.",
            "Chấp hành pháp luật, nộp thuế theo quy định và tự chịu trách nhiệm về hoạt động kinh doanh của mình.",
        ]);
    }

    private static void BreachArticle(Body body, RentalContractDocumentData d)
    {
        Article(body, "Điều 6. Vi phạm hợp đồng và xử lý vi phạm");
        body.AppendChild(P("1. Bên B chậm nộp tiền:"));
        Lettered(body,
        [
            "Kỳ tiền quá hạn nộp được ghi nhận là quá hạn trên hệ thống và Bên A có thể gửi thông báo nhắc nộp, mỗi ngày " +
            "không quá một lần. Bên A không tính lãi và không phạt tiền đối với việc chậm nộp.",
            "Trong thời gian còn kỳ tiền quá hạn hoặc tiền phạt vi phạm hành chính liên quan đến ô chưa nộp, Bên B không được " +
            "gia hạn, trả ô trước hạn hoặc chuyển nhượng quyền thuê.",
            "Quá 30 ngày kể từ hạn nộp mà Bên B chưa nộp, dù đã được nhắc ít nhất một lần, Bên A có quyền tạm ngưng hợp đồng " +
            "cho đến khi Bên B nộp đủ.",
            "Quá 60 ngày kể từ hạn nộp mà Bên B chưa nộp, Bên A có quyền đơn phương chấm dứt hợp đồng và thu hồi ô.",
        ]);
        body.AppendChild(P(
            "2. Bên B vi phạm nghĩa vụ về sử dụng ô (kinh doanh sai vị trí, vượt diện tích, ngoài khung giờ, sai ngành hàng, " +
            "lấn chiếm lối đi, không giữ vệ sinh, không treo giấy phép QR và các nghĩa vụ khác tại khoản 2 Điều 5):"));
        Lettered(body,
        [
            "Lần đầu: Bên A nhắc nhở hoặc lập biên bản, ghi rõ hành vi và thời hạn khắc phục.",
            "Không khắc phục trong thời hạn ghi trong biên bản hoặc tái phạm: Bên A có quyền tạm ngưng hợp đồng.",
            d.RevocationThresholdCount is { } count && d.RevocationThresholdDays is { } days
                ? $"Tiếp tục vi phạm sau khi đã bị tạm ngưng, hoặc có từ {count:00} quyết định xử phạt vi phạm hành chính đã có " +
                  $"hiệu lực về các hành vi tại khoản này trong {days} ngày (không tính quyết định đã bị hủy, được miễn hoặc đang " +
                  "bị tạm đình chỉ thi hành do khiếu nại): Bên A có quyền đơn phương chấm dứt hợp đồng và thu hồi ô theo khoản 4."
                : "Tiếp tục vi phạm sau khi đã bị tạm ngưng: Bên A có quyền đơn phương chấm dứt hợp đồng và thu hồi ô theo khoản 4.",
        ]);
        body.AppendChild(P(
            "3. Bên A có quyền đơn phương chấm dứt hợp đồng và thu hồi ô sau khi lập biên bản, không phải qua các bước tại " +
            "khoản 2 (nhưng vẫn theo thủ tục tại khoản 4), nếu Bên B có một trong các vi phạm nghiêm trọng sau:"));
        Lettered(body,
        [
            "Cho thuê lại, cho mượn hoặc chuyển nhượng ô khi chưa được Bên A chấp thuận.",
            "Xây dựng công trình cố định hoặc tự ý làm thay đổi kết cấu vỉa hè.",
            "Kinh doanh hàng hóa, dịch vụ bị pháp luật cấm tại ô.",
            "Dùng giấy tờ giả hoặc kê khai gian dối để được thuê ô.",
            "Gây mất an toàn giao thông, cháy, nổ hoặc mất an toàn thực phẩm gây hậu quả nghiêm trọng.",
            "Tiếp tục kinh doanh tại ô trong thời gian hợp đồng bị tạm ngưng.",
            "Giấy phép kinh doanh tại ô bị thu hồi theo quyết định của cơ quan có thẩm quyền.",
        ]);
        body.AppendChild(P(
            "4. Trước khi tạm ngưng hoặc chấm dứt hợp đồng do vi phạm, Bên A gửi thông báo dự kiến nêu rõ hành vi, căn cứ, biện " +
            "pháp dự kiến và, khi chấm dứt, bảng quyết toán tiền dự kiến (tiền thuê được hoàn, tiền đặt cọc, khoản còn nợ). Bên B " +
            "có quyền giải trình trong thời hạn 02 ngày làm việc nếu giải trình trực tiếp, 05 ngày làm việc nếu giải trình bằng " +
            "văn bản, kể từ ngày nhận. Bên A xem xét giải trình rồi mới ra quyết định bằng văn bản có số, nêu căn cứ, bảng quyết " +
            "toán tiền và quyền khiếu nại của Bên B theo Điều 10, trừ trường hợp phải ngăn chặn ngay hành vi gây nguy hiểm."));
        body.AppendChild(P(
            "5. Trong thời gian hợp đồng bị tạm ngưng, giấy phép QR không có hiệu lực và Bên B không được kinh doanh tại ô. " +
            "Thời gian tạm ngưng do lỗi của Bên B vẫn tính vào thời hạn thuê và Bên B vẫn phải nộp tiền thuê, trừ khi Bên A " +
            "quyết định khác. Hợp đồng được tiếp tục khi Bên B đã khắc phục xong vi phạm." +
            " Tạm ngưng theo hợp đồng là biện pháp quản lý của Bên A, không kèm tiền phạt; khác với hình thức tước quyền sử dụng " +
            "giấy phép có thời hạn, chỉ áp dụng bằng quyết định xử phạt vi phạm hành chính khi nghị định quy định cho hành vi đó."));
        body.AppendChild(P(
            "6. Tiền đặt cọc khi hợp đồng chấm dứt: Bên A chỉ được khấu trừ vào tiền đặt cọc (a) tiền thuê và các khoản thu " +
            "theo Điều 3 còn nợ; (b) chi phí khôi phục mặt bằng, bồi thường thiệt hại đã được lập biên bản. Phần còn lại " +
            "được hoàn trả cho Bên B trong thời hạn 15 ngày kể từ ngày Bên B bàn giao lại ô. Ngoài các khoản khấu trừ này, " +
            "Bên B không bị mất tiền đặt cọc. Tiền phạt vi phạm hành chính do Bên B nộp vào Kho bạc Nhà nước theo quyết định " +
            "xử phạt, không khấu trừ vào tiền đặt cọc."));
        body.AppendChild(P(
            "7. Khi hợp đồng chấm dứt do vi phạm của Bên B, tiền thuê đã nộp cho kỳ đang sử dụng không được hoàn lại; các kỳ " +
            "chưa đến không phải nộp."));
        body.AppendChild(P("8. Trách nhiệm của Bên A khi vi phạm hợp đồng:"));
        Lettered(body,
        [
            "Bàn giao ô chậm: Bên B không phải nộp tiền thuê cho những ngày chưa được bàn giao; quá 15 ngày, Bên B có quyền " +
            "chấm dứt hợp đồng và được hoàn lại toàn bộ tiền đã nộp.",
            "Ô không sử dụng được do lỗi của Bên A hoặc tiện ích kèm theo ô bị cắt mà không khắc phục: Bên B được giảm trừ " +
            "tiền thuê tương ứng với số ngày không sử dụng được.",
            "Thu hồi ô, tạm ngưng hoặc chấm dứt hợp đồng không thuộc các trường hợp của hợp đồng này: Bên A hoàn lại tiền " +
            "thuê đã nộp cho thời gian chưa sử dụng, hoàn tiền đặt cọc và bồi thường thiệt hại thực tế cho Bên B theo quy " +
            "định của pháp luật.",
            "Chậm hoàn trả tiền đặt cọc hoặc khoản tiền phải hoàn: Bên A trả lãi trên số tiền chậm trả theo quy định của Bộ " +
            "luật Dân sự.",
        ]);
        body.AppendChild(P(
            "9. Hành vi vi phạm đồng thời là vi phạm hành chính thì còn bị xử lý theo pháp luật về xử lý vi phạm hành chính: " +
            "cảnh cáo hoặc phạt tiền theo nghị định của Chính phủ quy định xử phạt vi phạm hành chính trong lĩnh vực tương ứng " +
            "(mức phạt cụ thể là mức trung bình của khung, giảm hoặc tăng khi có tình tiết giảm nhẹ, tăng nặng theo Điều 23 Luật " +
            "Xử lý vi phạm hành chính; Bên A chỉ công khai bảng tra cứu các mức này), tước quyền sử dụng giấy phép có thời hạn, " +
            "tạm giữ hoặc tịch thu tang vật khi nghị định quy định. Tiền phạt được nộp vào Kho bạc Nhà nước. Việc xử lý theo hợp " +
            "đồng này không thay thế việc xử phạt vi phạm hành chính và ngược lại; mỗi hành vi vi phạm hành chính chỉ bị xử phạt " +
            "một lần."));
    }

    private static void EndingArticle(Body body)
    {
        Article(body, "Điều 7. Chấm dứt hợp đồng và bàn giao lại ô");
        body.AppendChild(P("1. Hợp đồng chấm dứt trong các trường hợp sau:"));
        Lettered(body,
        [
            "Hết thời hạn thuê mà không được gia hạn.",
            "Bên B trả ô trước thời hạn sau khi đã nộp đủ các khoản tiền đến hạn; các kỳ tiền thuê chưa đến hạn không phải nộp.",
            "Quyền thuê được chuyển nhượng cho hộ kinh doanh khác và được Bên A phê duyệt.",
            "Bên A đơn phương chấm dứt hợp đồng theo Điều 6.",
            "Bên B đơn phương chấm dứt hợp đồng theo điểm a khoản 8 Điều 6.",
            "Bên A thu hồi ô vì mục đích quốc phòng, an ninh, lợi ích công cộng hoặc chỉnh trang đô thị.",
            "Một bên chấm dứt hợp đồng do sự kiện bất khả kháng theo Điều 8.",
            "Hộ kinh doanh chấm dứt hoạt động; chủ hộ chết mà không có thành viên hộ tiếp tục kinh doanh được Bên A chấp thuận.",
        ]);
        body.AppendChild(P(
            "2. Khi Bên A thu hồi ô theo điểm e khoản 1, Bên B không phải nộp các kỳ chưa đến hạn; được hoàn lại tiền thuê đã " +
            "nộp tương ứng với số ngày chưa sử dụng và toàn bộ tiền đặt cọc sau khi khấu trừ theo khoản 6 Điều 6; được Bên A " +
            "ưu tiên xem xét bố trí ô khác nếu còn ô phù hợp."));
        body.AppendChild(P(
            "3. Khi hợp đồng chấm dứt, giấy phép QR hết hiệu lực. Các nghĩa vụ thanh toán đã đến hạn và nghĩa vụ bồi thường " +
            "phát sinh trước ngày chấm dứt vẫn phải được thực hiện."));
        body.AppendChild(P(
            "4. Bàn giao lại ô: trong thời hạn 03 ngày kể từ ngày hợp đồng chấm dứt, Bên B tháo dỡ, di dời toàn bộ quầy hàng, " +
            "vật dụng và trả lại mặt bằng sạch sẽ, nguyên trạng. Quá thời hạn này, Bên A có quyền tổ chức tháo dỡ, di dời, " +
            "lập biên bản kiểm kê tài sản; chi phí do Bên B chịu. Tài sản Bên B không nhận lại trong 30 ngày kể từ ngày được " +
            "thông báo được xử lý theo quy định của pháp luật."));
        body.AppendChild(P(
            "5. Quyết định thu hồi ô bị hủy sau khi Bên B khiếu nại: nếu ô chưa giao cho người khác và hợp đồng còn thời hạn, " +
            "Bên B được tiếp tục sử dụng ô, giấy phép QR có hiệu lực trở lại và lịch nộp tiền các kỳ còn lại được lập lại; nếu " +
            "không, Bên A hoàn lại tiền thuê đã nộp cho thời gian chưa sử dụng và bồi thường thiệt hại thực tế theo điểm c khoản " +
            "8 Điều 6."));
    }

    private static void ForceMajeureArticle(Body body)
    {
        Article(body, "Điều 8. Sự kiện bất khả kháng");
        Numbered(body,
        [
            "Sự kiện bất khả kháng là sự kiện xảy ra khách quan, không thể lường trước và không thể khắc phục được dù đã áp " +
            "dụng mọi biện pháp cần thiết, như bão, lũ, dịch bệnh, cấm đường, thi công công trình công cộng hoặc yêu cầu " +
            "của cơ quan có thẩm quyền làm cho ô không sử dụng được.",
            "Bên gặp sự kiện bất khả kháng thông báo cho bên kia trong thời hạn 03 ngày và không phải chịu trách nhiệm về " +
            "việc không thực hiện được nghĩa vụ trong thời gian đó.",
            "Bên B không sử dụng được ô từ 07 ngày liên tục trở lên do sự kiện bất khả kháng thì được Bên A kéo dài thời hạn " +
            "thuê tương ứng hoặc giảm trừ tiền thuê của số ngày không sử dụng được.",
            "Sự kiện bất khả kháng kéo dài quá 30 ngày thì mỗi bên có quyền chấm dứt hợp đồng mà không phải bồi thường; Bên B " +
            "được hoàn lại tiền thuê đã nộp cho thời gian chưa sử dụng và tiền đặt cọc theo khoản 6 Điều 6.",
        ]);
    }

    private static void NoticesArticle(Body body)
    {
        Article(body, "Điều 9. Thông báo giữa hai bên");
        Numbered(body,
        [
            "Thông báo, nhắc nộp tiền, biên bản và quyết định liên quan đến hợp đồng được gửi qua tài khoản của Bên B trên hệ " +
            "thống StreetBiz, đồng thời có thể gửi qua số điện thoại, thư điện tử hoặc địa chỉ liên hệ ghi ở phần đầu hợp " +
            "đồng.",
            "Thông báo được coi là đã nhận khi hiển thị trong tài khoản của Bên B trên hệ thống StreetBiz hoặc khi được giao " +
            "tới địa chỉ liên hệ. Quyết định tạm ngưng, chấm dứt hợp đồng, thu hồi ô còn được giao bằng văn bản cho Bên B.",
            "Bên B gửi đề nghị, giải trình, phản ánh cho Bên A qua hệ thống StreetBiz hoặc bằng văn bản tại trụ sở Bên A.",
        ]);
    }

    private static void DisputesArticle(Body body)
    {
        Article(body, "Điều 10. Khiếu nại và giải quyết tranh chấp");
        Numbered(body,
        [
            "Bên B có quyền khiếu nại quyết định xử phạt vi phạm hành chính, quyết định thu hồi ô và quyết định hành chính khác " +
            "của Bên A trong thời hạn 90 ngày kể từ ngày nhận quyết định: lần đầu đến Chủ tịch Ủy ban nhân dân phường, lần hai " +
            "đến Chủ tịch Ủy ban nhân dân thành phố; hoặc khởi kiện vụ án hành chính tại Tòa án theo quy định của pháp luật. " +
            "Đơn khiếu nại gửi trên hệ thống StreetBiz (mục Khiếu nại) hoặc tại trụ sở Bên A. Việc khiếu nại không làm đình chỉ " +
            "thi hành quyết định, trừ khi người giải quyết khiếu nại quyết định tạm đình chỉ.",
            "Quyết định xử phạt bị hủy hoặc sửa sau khi Bên B đã nộp phạt: Bên A lập Lệnh hoàn trả gửi Kho bạc Nhà nước trong " +
            "05 ngày làm việc kể từ khi Bên B cung cấp tài khoản nhận tiền trên hệ thống; Kho bạc Nhà nước hoàn trả số tiền phạt " +
            "(và tiền chậm nộp tương ứng nếu có) vào tài khoản đó theo quy định.",
            "Tranh chấp về việc thực hiện hợp đồng được giải quyết trước hết bằng thương lượng, hòa giải; không thương lượng " +
            "được thì mỗi bên có quyền yêu cầu Tòa án có thẩm quyền giải quyết.",
            "Trong thời gian giải quyết tranh chấp, hai bên tiếp tục thực hiện các nghĩa vụ không có tranh chấp.",
        ]);
    }

    private static void CommonArticle(Body body, RentalContractDocumentData d)
    {
        Article(body, "Điều 11. Điều khoản chung");
        Numbered(body,
        [
            "Hai bên cam kết thực hiện đúng hợp đồng và tạo điều kiện cho nhau thực hiện hợp đồng.",
            "Việc gia hạn, chuyển nhượng quyền thuê, đổi địa chỉ kinh doanh, tạm ngưng và chấm dứt hợp đồng được thực hiện và " +
            "lưu trên hệ thống StreetBiz, là bộ phận không tách rời của hợp đồng này. Việc sửa đổi, bổ sung khác phải được " +
            "hai bên lập thành văn bản.",
            "Nội dung nào của hợp đồng trái với quy định của pháp luật thì thực hiện theo quy định của pháp luật; các nội dung " +
            "còn lại vẫn có hiệu lực. Những nội dung hợp đồng chưa quy định được thực hiện theo quy định của pháp luật.",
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

    private static void Lettered(Body body, IReadOnlyList<string> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            body.AppendChild(P($"{Letters[i]}) {items[i]}"));
        }
    }

    /// <summary>The Vietnamese point letters (a, b, c, d, đ, e, g, h, ...): no f, đ after d.</summary>
    private static readonly string[] Letters = ["a", "b", "c", "d", "đ", "e", "g", "h", "i", "k", "l", "m", "n"];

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
