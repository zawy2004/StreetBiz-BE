using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.FoodSafety;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentBuilder;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>What the vendor already declared, put on the application form for one stall.</summary>
public sealed record FoodSafetyApplicationFormData(
    long StorefrontId,
    string StorefrontName,
    string HouseholdName,
    string OwnerName,
    string? HeadOfficeAddress,
    string? BusinessAddress,
    string? Phone,
    long RegistrationId,
    DateTime? RegisteredAt,
    string WardName,
    string? BusinessLine,
    IReadOnlyList<string> Dishes,
    string VendorType,
    decimal? CapitalAmount,
    int? LaborCount,
    DateTime PrintedAtUtc);

/// <summary>
/// Đơn đề nghị cấp Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm (Mẫu số 01, Phụ lục I
/// NĐ 155/2018/NĐ-CP), the first document of the dossier, prefilled from the household's
/// registration and the stall. Items the system does not hold (fax, the paper certificate's number,
/// how many staff handle food) are left as dotted lines for the owner to complete by hand; the
/// owner then signs it and attaches it as <see cref="FoodSafetyEvidenceTypes.ApplicationForm"/>.
/// Composed from scratch, like <see cref="RegistrationDocumentGenerator"/>, in .docx or .pdf.
/// </summary>
public static class FoodSafetyApplicationForm
{
    /// <summary>The body that issues the certificate for food-service stalls in the pilot city.</summary>
    public const string Authority = "Ban Quản lý An toàn thực phẩm thành phố Đà Nẵng";

    private const string Blank = "……………………………………";

    public static (byte[] Content, string FileName) Generate(FoodSafetyApplicationFormData data, string format)
    {
        var lines = Lines(data);
        var fileBase = $"DonDeNghiATTP_{data.StorefrontId}";
        return format == "pdf"
            ? (BuildPdf(data, lines), $"{fileBase}.pdf")
            : (BuildDocx(data, lines), $"{fileBase}.docx");
    }

    /// <summary>One printed line of the body: its text and whether it is a heading.</summary>
    private sealed record Line(string Text, bool Bold = false);

    private static IReadOnlyList<Line> Lines(FoodSafetyApplicationFormData d)
    {
        var dishes = d.Dishes.Count > 0 ? $"; mặt hàng: {string.Join(", ", d.Dishes)}" : "";
        var line = string.IsNullOrWhiteSpace(d.BusinessLine) ? "thức ăn đường phố" : d.BusinessLine.Trim();
        var scale = d.VendorType == VendorTypes.Itinerant ? "Bán hàng lưu động" : "Gian hàng cố định trên vỉa hè";
        if (d.CapitalAmount is { } capital)
            scale += $"; vốn kinh doanh {capital.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"))} đồng";
        var registered = d.RegisteredAt is { } at ? $"{at.AddHours(7):dd/MM/yyyy}" : "…………";

        return
        [
            new($"Kính gửi: {Authority}"),
            new(""),
            new($"1. Tên cơ sở: {d.StorefrontName} (hộ kinh doanh {d.HouseholdName})"),
            new($"2. Địa chỉ trụ sở: {Or(d.HeadOfficeAddress)}"),
            new($"3. Địa chỉ sản xuất, kinh doanh: {Or(d.BusinessAddress)}"),
            new($"4. Điện thoại: {Or(d.Phone)}    Fax: …………"),
            new($"5. Giấy chứng nhận đăng ký hộ kinh doanh số: ………… (hồ sơ StreetBiz #{d.RegistrationId})    " +
                $"Ngày cấp: {registered}    Nơi cấp: {d.WardName}"),
            new($"6. Loại hình sản xuất, kinh doanh: Kinh doanh dịch vụ ăn uống – {line}{dishes}"),
            new($"7. Quy mô kinh doanh: {scale}"),
            new($"8. Tổng số người lao động: {(d.LaborCount is { } labor ? labor.ToString() : "……")}, " +
                "trong đó số người trực tiếp kinh doanh thực phẩm: ……"),
            new(""),
            new($"Đề nghị {Authority} cấp Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm cho cơ sở."),
            new("Hồ sơ gửi kèm gồm:", Bold: true),
            .. FoodSafetyEvidenceTypes.Required
                .Where(type => type != FoodSafetyEvidenceTypes.ApplicationForm)
                .Select(type => new Line($"– {FoodSafetyEvidenceTypes.Label(type)}.")),
            new(""),
            new("Chúng tôi cam kết bảo đảm an toàn thực phẩm cho cơ sở và chịu hoàn toàn trách nhiệm về " +
                "những vi phạm theo quy định của pháp luật."),
        ];
    }

    private static string Or(string? value) => string.IsNullOrWhiteSpace(value) ? Blank : value.Trim();

    private static string PlaceAndDate(DateTime printedAtUtc)
    {
        var vn = printedAtUtc.AddHours(7);
        return $"Đà Nẵng, ngày {vn.Day} tháng {vn.Month} năm {vn.Year}";
    }

    private static byte[] BuildDocx(FoodSafetyApplicationFormData d, IReadOnlyList<Line> lines)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document();
            var body = main.Document.AppendChild(new Body());

            body.AppendChild(PetitionHeaderTable("Mẫu số 01"));
            body.AppendChild(P(PlaceAndDate(d.PrintedAtUtc), italic: true, align: JustificationValues.Right));
            body.AppendChild(P("ĐƠN ĐỀ NGHỊ", bold: true, align: JustificationValues.Center, size: 28));
            body.AppendChild(P("Cấp Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm",
                bold: true, align: JustificationValues.Center));
            body.AppendChild(P(""));
            foreach (var line in lines) body.AppendChild(P(line.Text, bold: line.Bold));
            body.AppendChild(P(""));
            // The signer's block: role, instruction, room to sign, then the printed name.
            var signature = BorderlessTable();
            signature.Append(new TableRow(
                new TableCell(P("")),
                new TableCell(
                    P("CHỦ CƠ SỞ", bold: true, align: JustificationValues.Center),
                    P("(Ký, ghi rõ họ tên)", italic: true, align: JustificationValues.Center),
                    P(""), P(""), P(""),
                    P(d.OwnerName, bold: true, align: JustificationValues.Center))));
            body.AppendChild(signature);
            main.Document.Save();
        }
        return stream.ToArray();
    }

    private static byte[] BuildPdf(FoodSafetyApplicationFormData d, IReadOnlyList<Line> lines)
    {
        var document = OfficialPdfBuilder.NewDocument();
        // One page: the form is short, and a signature alone on page 2 would be invalid-looking.
        document.Styles["Normal"]!.Font.Size = 12;
        var section = OfficialPdfBuilder.Section(document);
        OfficialPdfBuilder.AddPetitionHeader(section, "Mẫu số 01");
        OfficialPdfBuilder.AddRightAligned(section, PlaceAndDate(d.PrintedAtUtc));
        OfficialPdfBuilder.AddTitle(section, "ĐƠN ĐỀ NGHỊ");
        OfficialPdfBuilder.AddTitle(section, "Cấp Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm").Format.Font.Size = 13;
        OfficialPdfBuilder.AddSpacer(section);
        foreach (var line in lines) OfficialPdfBuilder.AddBody(section, line.Text, bold: line.Bold);
        OfficialPdfBuilder.AddSpacer(section);
        // A table row never splits across pages, so the name stays under its signature.
        var signature = section.AddTable();
        signature.Borders.Visible = false;
        signature.AddColumn("8cm");
        signature.AddColumn("8cm");
        var cell = signature.AddRow().Cells[1];
        foreach (var (text, bold, italic, before) in new[]
        {
            ("CHỦ CƠ SỞ", true, false, "0cm"),
            ("(Ký, ghi rõ họ tên)", false, true, "0cm"),
            (d.OwnerName, true, false, "2cm"),
        })
        {
            var paragraph = cell.AddParagraph(text);
            paragraph.Format.Alignment = MigraDocCore.DocumentObjectModel.ParagraphAlignment.Center;
            paragraph.Format.Font.Bold = bold;
            paragraph.Format.Font.Italic = italic;
            paragraph.Format.SpaceBefore = before;
        }
        return OfficialPdfBuilder.Render(document);
    }
}
