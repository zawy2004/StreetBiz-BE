using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentBuilder;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// Builds Mẫu số 1 (Phụ lục II, Thông tư 68/2025/TT-BTC -- "GIẤY ĐỀ NGHỊ ĐĂNG KÝ HỘ KINH DOANH")
/// as .docx or .pdf, composed from scratch in the form's layout: quốc hiệu, kính gửi, the owner,
/// the seven numbered sections (name, premises, the business-lines table, capital in figures and
/// words, tax registration 5.1–5.4, who registers, the 10-column members table), the four
/// commitments and the owner's signature. The content is laid out once (<see cref="Lines"/>) and
/// rendered twice, so the .docx and the .pdf never disagree. Wording: <see cref="Form68Text"/>.
/// Every copy carries <see cref="Form68Text.SimulationNotice"/>.
/// </summary>
public sealed class RegistrationDocumentGenerator : IRegistrationDocumentGenerator
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private const string Blank = "……………………………………";

    public Task<(byte[] Content, string FileName)> GenerateAsync(
        RegistrationDocumentData data, string format, CancellationToken ct)
    {
        var fileBase = $"DangKyHKD_{data.RegistrationId}";
        var blocks = Lines(data, DateTime.UtcNow);
        return format == "pdf"
            ? Task.FromResult<(byte[], string)>((BuildPdf(blocks, data), $"{fileBase}.pdf"))
            : Task.FromResult<(byte[], string)>((BuildDocx(blocks, data), $"{fileBase}.docx"));
    }

    private static bool IsApproved(RegistrationDocumentData d) => d.RegistrationStatus == "APPROVED";

    // ---- The form's content, once ----

    /// <summary>A paragraph, or a ruled table with a header row.</summary>
    internal abstract record Block;
    internal sealed record Para(string Text, bool Bold = false, bool Italic = false, bool Center = false, bool Right = false) : Block;
    internal sealed record Grid(string[] Headers, IReadOnlyList<string[]> Rows, double[] WidthsCm) : Block;
    internal sealed record Gap : Block;

    /// <summary>Mẫu số 1 from top to bottom, below the petition header and above the signature.</summary>
    internal static IReadOnlyList<Block> Lines(RegistrationDocumentData d, DateTime nowUtc)
    {
        var f = d.Form68;
        var household = f?.RegistrationForm == RegistrationForms.Household;
        var noFixedLocation = f?.NoFixedLocation ?? d.VendorType == VendorTypes.Itinerant;
        // Dated the day it was filed; a draft not yet filed is dated the day it is printed.
        var nowVn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(d.SubmittedAt ?? nowUtc, DateTimeKind.Utc), BusinessCalendar.TimeZone);
        // The owner's identity number: a household file also lists it in the members table.
        var idNumber = d.IdNumber ?? d.HouseholdMembers.FirstOrDefault(m => m.IsOwner)?.IdNumber;
        var currentAddress = f?.CurrentAddress ?? d.ContactAddress ?? d.PermanentAddress;
        // A household business always has a trụ sở; one that sells from no fixed place registers it at
        // the owner's residence (Mẫu số 1 mục 2 is never left blank).
        var headOffice = d.DeclaredAddress ?? currentAddress;
        var b = new List<Block>
        {
            new Para($"Đà Nẵng, ngày {nowVn.Day} tháng {nowVn.Month} năm {nowVn.Year}", Italic: true, Right: true),
            new Gap(),
            new Para(Form68Text.Title, Bold: true, Center: true),
            new Para($"Kính gửi: {Authority(d.WardName)}", Center: true),
            new Gap(),
            new Para($"Tôi là (ghi họ tên bằng chữ in hoa): {d.OwnerFullName.ToUpper(Vi)}"),
            new Para($"Sinh ngày: {Date(d.OwnerDateOfBirth)}    Giới tính: {Gender(d.OwnerGender)}"),
            // Mẫu số 1 asks for the personal identification number; a file filed before it with a
            // passport keeps what was declared.
            new Para(d.IdType == "PASSPORT" ? $"Số hộ chiếu: {Or(idNumber)}" : $"Số định danh cá nhân: {Or(idNumber)}"),
            new Para($"Điện thoại: {Or(f?.OwnerPhone)}    Thư điện tử: {Or(f?.OwnerEmail)}"),
            new Para($"Dân tộc: {Or(d.OwnerEthnicity)}    Quốc tịch: {Or(d.OwnerNationality)}"),
            new Para($"Nơi thường trú: {Or(d.PermanentAddress)}"),
            new Para($"Nơi ở hiện tại: {Or(currentAddress)}"),
            new Gap(),
            new Para(Form68Text.Intro, Bold: true),

            new Para($"{Form68Text.Section1}:", Bold: true),
            new Para($"Tên hộ kinh doanh viết bằng tiếng Việt (ghi bằng chữ in hoa): {d.DisplayName.ToUpper(Vi)}"),
            new Para($"Tên hộ kinh doanh viết bằng tiếng nước ngoài (nếu có): {Or(f?.BusinessNameForeign, "")}"),
            new Para($"Tên hộ kinh doanh viết tắt (nếu có): {Or(f?.BusinessNameShort, "")}"),

            new Para($"{Form68Text.Section2}:", Bold: true),
            new Para($"Địa chỉ: {Or(headOffice)}"),
            new Para($"Điện thoại: {Or(f?.HqPhone ?? f?.OwnerPhone)}"),
            new Para($"{(noFixedLocation ? "[X]" : "[ ]")} Không kinh doanh tại trụ sở"),

            new Para($"{Form68Text.Section3}:", Bold: true),
        };

        var lines = f?.BusinessLines is { Count: > 0 } declared
            ? declared
            : string.IsNullOrWhiteSpace(d.BusinessLine)
                ? []
                : new[] { new RegistrationBusinessLine(d.BusinessLineCode, d.BusinessLine!, true) };
        b.Add(new Grid(
            Form68Text.BusinessLineColumns,
            lines.Count == 0
                ? [["1", "", "", ""]]
                : lines.Select((l, i) => new[] { (i + 1).ToString(Vi), l.LineName, l.LineCode ?? "", l.IsMain ? "X" : "" }).ToList(),
            [1.2, 8.6, 2.2, 3.4]));

        b.Add(new Para($"{Form68Text.Section4}:", Bold: true));
        b.Add(new Para(d.CapitalAmount is { } capital
            ? $"Tổng số (bằng số, bằng chữ, VNĐ): {capital.ToString("N0", Vi)} đồng ({Or(f?.CapitalAmountInWords, "")})"
            : $"Tổng số (bằng số, bằng chữ, VNĐ): {Blank}"));

        b.Add(new Para($"{Form68Text.Section5}:", Bold: true));
        b.Add(new Para($"5.1. Địa chỉ nhận thông báo thuế (chỉ kê khai nếu khác địa chỉ trụ sở): {Or(f?.TaxNoticeAddress, "")}"));
        b.Add(new Para($"5.2. Ngày bắt đầu hoạt động: {Date(d.PlannedStartDate)}"));
        b.Add(new Para($"5.3. Tổng số lao động (dự kiến): {(d.LaborCount is { } labor ? labor.ToString(Vi) : Blank)}"));
        var presumptive = f?.VatMethod == VatMethods.Presumptive;
        b.Add(new Para($"5.4. Phương pháp tính thuế GTGT: {(presumptive ? "[ ]" : "[X]")} Phương pháp kê khai    {(presumptive ? "[X]" : "[ ]")} Phương pháp khoán"));

        b.Add(new Para($"{Form68Text.Section6}:", Bold: true));
        b.Add(new Para($"{(household ? "[ ]" : "[X]")} Cá nhân    {(household ? "[X]" : "[ ]")} Các thành viên hộ gia đình"));

        b.Add(new Para($"{Form68Text.Section7}:", Bold: true));
        if (household && d.HouseholdMembers.Count > 0)
        {
            var members = d.HouseholdMembers.OrderByDescending(m => m.IsOwner).ToList();
            b.Add(new Grid(
                Form68Text.MemberColumns,
                members.Select((m, i) => new[]
                {
                    (i + 1).ToString(Vi), m.FullName, Date(m.DateOfBirth), m.IdNumber ?? "", Gender(m.Gender, ""),
                    m.Nationality ?? "", m.Ethnicity ?? "", m.PermanentAddress ?? "", m.CurrentAddress ?? "", "",
                }).ToList(),
                [0.8, 2.4, 1.7, 2.1, 1.1, 1.3, 1.1, 2.3, 2.3, 1.3]));
        }
        else
        {
            b.Add(new Para("(Không kê khai: hộ kinh doanh do cá nhân thành lập.)", Italic: true));
        }

        b.Add(new Gap());
        b.Add(new Para(Form68Text.CommitmentsIntro, Bold: true));
        b.Add(new Para($"- {Form68Text.CommitDataSharing(household)}"));
        b.Add(new Para($"- {Form68Text.CommitEligibility(household)}"));
        if (!noFixedLocation) b.Add(new Para($"- {Form68Text.CommitPremises}"));
        b.Add(new Para($"- {Form68Text.CommitTruthful}"));

        if (IsApproved(d) && d.ReviewedAt is { } reviewedAt)
        {
            var byWhom = string.IsNullOrWhiteSpace(d.ReviewedByName) ? "" : $", cán bộ duyệt: {d.ReviewedByName}";
            b.Add(new Gap());
            b.Add(new Para($"Đã được {Authority(d.WardName)} phê duyệt ngày {reviewedAt:dd/MM/yyyy HH:mm}{byWhom}.", Bold: true));
        }
        return b;
    }

    // ---- .docx ----

    private static byte[] BuildDocx(IReadOnlyList<Block> blocks, RegistrationDocumentData d)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());

            body.AppendChild(PetitionHeaderTable("Mẫu số 1"));
            if (!IsApproved(d))
            {
                body.AppendChild(P("BẢN NHÁP — CHƯA ĐƯỢC PHÊ DUYỆT", bold: true, align: JustificationValues.Center, colorHex: "C00000"));
            }
            foreach (var block in blocks)
            {
                switch (block)
                {
                    case Para p:
                        body.AppendChild(P(p.Text, bold: p.Bold, italic: p.Italic,
                            align: p.Center ? JustificationValues.Center : p.Right ? JustificationValues.Right : null,
                            size: p.Text == Form68Text.Title ? 28 : null));
                        break;
                    case Grid g:
                        body.AppendChild(GridTable(g.Headers, g.Rows));
                        break;
                    case Gap:
                        body.AppendChild(P(""));
                        break;
                }
            }
            body.AppendChild(P(""));
            body.AppendChild(SignatureGrid((null,
                new Signer(Form68Text.SignatureTitle, Form68Text.SignatureInstruction, d.OwnerFullName))));
            body.AppendChild(P(Form68Text.SimulationNotice, italic: true, align: JustificationValues.Center, size: 20));
            ApplyOfficialFormat(mainPart, body);
            mainPart.Document.Save();
        }
        return stream.ToArray();
    }

    // ---- .pdf ----

    private static byte[] BuildPdf(IReadOnlyList<Block> blocks, RegistrationDocumentData d)
    {
        var document = OfficialPdfBuilder.NewDocument();
        var section = OfficialPdfBuilder.Section(document);
        OfficialPdfBuilder.AddPetitionHeader(section, "Mẫu số 1");
        if (!IsApproved(d))
        {
            OfficialPdfBuilder.AddDraftWatermark(section);
        }
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Para p when p.Text == Form68Text.Title:
                    OfficialPdfBuilder.AddTitle(section, p.Text);
                    break;
                case Para p when p.Right:
                    OfficialPdfBuilder.AddRightAligned(section, p.Text);
                    break;
                case Para p:
                    var paragraph = OfficialPdfBuilder.AddBody(section, p.Text, p.Bold);
                    paragraph.Format.Font.Italic = p.Italic;
                    if (p.Center) paragraph.Format.Alignment = MigraDocCore.DocumentObjectModel.ParagraphAlignment.Center;
                    break;
                case Grid g:
                    var table = section.AddTable();
                    table.Borders.Width = 0.5;
                    table.Format.Font.Size = g.Headers.Length > 5 ? 8 : 11;
                    foreach (var w in g.WidthsCm) table.AddColumn(MigraDocCore.DocumentObjectModel.Unit.FromCentimeter(w));
                    var header = table.AddRow();
                    header.Format.Font.Bold = true;
                    for (var i = 0; i < g.Headers.Length; i++) header.Cells[i].AddParagraph(g.Headers[i]);
                    foreach (var r in g.Rows)
                    {
                        var row = table.AddRow();
                        for (var i = 0; i < r.Length; i++) row.Cells[i].AddParagraph(r[i]);
                    }
                    break;
                case Gap:
                    OfficialPdfBuilder.AddSpacer(section);
                    break;
            }
        }
        OfficialPdfBuilder.AddSpacer(section);
        OfficialPdfBuilder.AddSignatureBlock(section, ("", ""), (Form68Text.SignatureTitle, Form68Text.SignatureInstruction));
        var owner = section.AddParagraph(d.OwnerFullName);
        owner.Format.Alignment = MigraDocCore.DocumentObjectModel.ParagraphAlignment.Right;
        owner.Format.Font.Bold = true;
        var notice = OfficialPdfBuilder.AddBody(section, Form68Text.SimulationNotice);
        notice.Format.Font.Italic = true;
        notice.Format.Alignment = MigraDocCore.DocumentObjectModel.ParagraphAlignment.Center;
        return OfficialPdfBuilder.Render(document);
    }

    // ---- Helpers ----

    /// <summary>"Phường Hải Châu" → "Ủy ban nhân dân phường Hải Châu" (the commune-level registration office).</summary>
    private static string Authority(string wardName) => RentalContractDocumentGenerator.WardAuthority(wardName);

    private static string Or(string? value, string blank = Blank) => string.IsNullOrWhiteSpace(value) ? blank : value.Trim();

    private static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", Vi) ?? "…/…/……";

    private static string Gender(string? gender, string blank = "……") => gender switch
    {
        "MALE" => "Nam",
        "FEMALE" => "Nữ",
        "OTHER" => "Khác", // older files only: Mẫu số 1 offers Nam/Nữ
        _ => blank,
    };
}
