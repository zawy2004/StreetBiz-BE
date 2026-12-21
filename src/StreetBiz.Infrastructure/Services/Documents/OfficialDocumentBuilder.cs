using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// Shared .docx building blocks for every government-style document the system generates
/// (biên bản vi phạm hành chính, hồ sơ đăng ký hộ kinh doanh, ...). Centralising the quốc
/// hiệu/tiêu ngữ block here means every such document gets the identical, correctly worded
/// "CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM / Độc lập - Tự do - Hạnh phúc" header by construction,
/// instead of each feature re-typing (and risking drift in) the same three lines.
/// </summary>
public static class OfficialDocumentBuilder
{
    /// <summary>
    /// Two-column masthead: issuing body + optional document-number line on the left,
    /// quốc hiệu/tiêu ngữ on the right. `docNumberLabel` is null when the document has no
    /// number of its own (e.g. a registration filing, which is identified by its own record id
    /// elsewhere in the body rather than a "Số: .../..." line).
    /// </summary>
    public static Table NationalHeaderTable(string issuerName, string? docNumberLabel)
    {
        var table = BorderlessTable();
        var row = new TableRow();
        var leftCell = new TableCell(
            new TableCellProperties(new TableCellWidth { Type = TableWidthUnitValues.Pct, Width = "1900" }),
            P(issuerName.ToUpperInvariant(), bold: true, align: JustificationValues.Center));
        if (docNumberLabel is not null)
        {
            leftCell.Append(P("________", align: JustificationValues.Center));
            leftCell.Append(P(docNumberLabel, align: JustificationValues.Center));
        }
        row.Append(
            leftCell,
            new TableCell(
                new TableCellProperties(new TableCellWidth { Type = TableWidthUnitValues.Pct, Width = "3100" }),
                P("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", bold: true, align: JustificationValues.Center),
                P("Độc lập - Tự do - Hạnh phúc", bold: true, align: JustificationValues.Center),
                P("_______________________", align: JustificationValues.Center)));
        table.Append(row);
        return table;
    }

    /// <summary>
    /// Header for a document a citizen submits TO an agency (e.g. Mẫu số 01 Phụ lục II,
    /// TT 68/2025/TT-BTC -- "GIẤY ĐỀ NGHỊ ĐĂNG KÝ HỘ KINH DOANH") -- unlike
    /// <see cref="NationalHeaderTable"/>, there is no issuing-agency box on the left (the citizen
    /// is not an agency); that slot instead carries the form number the original template prints
    /// there ("Mẫu số 1"), matching the real template's layout exactly.
    /// </summary>
    public static Table PetitionHeaderTable(string formNumberLabel)
    {
        var table = BorderlessTable();
        var row = new TableRow();
        row.Append(
            new TableCell(P(formNumberLabel)),
            new TableCell(
                P("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", bold: true, align: JustificationValues.Center),
                P("Độc lập - Tự do - Hạnh phúc", bold: true, align: JustificationValues.Center),
                P("_______________________", align: JustificationValues.Center)));
        table.Append(row);
        return table;
    }

    /// <summary>Two-column signature block; each tuple is (role label, instruction line).</summary>
    public static Table SignatureTable((string Title, string Instruction) left, (string Title, string Instruction) right)
    {
        var table = BorderlessTable();
        var row = new TableRow();
        row.Append(
            new TableCell(
                P(left.Title, bold: true, align: JustificationValues.Center),
                P(left.Instruction, align: JustificationValues.Center)),
            new TableCell(
                P(right.Title, bold: true, align: JustificationValues.Center),
                P(right.Instruction, align: JustificationValues.Center)));
        table.Append(row);
        return table;
    }

    public static Table BorderlessTable() => new(new TableProperties(
        new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" },
        new TableBorders(
        new TopBorder { Val = BorderValues.None }, new BottomBorder { Val = BorderValues.None },
        new LeftBorder { Val = BorderValues.None }, new RightBorder { Val = BorderValues.None },
        new InsideHorizontalBorder { Val = BorderValues.None }, new InsideVerticalBorder { Val = BorderValues.None })));

    public static Paragraph P(string text, bool bold = false, bool italic = false,
        JustificationValues? align = null, int? size = null, string? colorHex = null)
    {
        var runProps = new RunProperties();
        if (bold) runProps.Append(new Bold());
        if (italic) runProps.Append(new Italic());
        if (size.HasValue) runProps.Append(new FontSize { Val = size.Value.ToString() }); // half-points (OpenXml convention)
        if (colorHex is not null) runProps.Append(new Color { Val = colorHex });

        // A tab puts a second field halfway across the line, as the paper forms do
        // ("Họ và tên: ...      Chức vụ: ..."). A field left blank (Dots) at the end of a column
        // is a dotted line to the next column or the margin; elsewhere, a short run of dots.
        var columns = text.Split('\t');
        var blank = columns.Select(c => c.EndsWith(Dots, StringComparison.Ordinal)).ToArray();
        var stops = new Tabs();
        if (columns.Length > 1)
        {
            stops.Append(new TabStop
            {
                Val = TabStopValues.Left,
                Position = ColumnTwoAt,
                Leader = blank[0] ? TabStopLeaderCharValues.Dot : TabStopLeaderCharValues.None,
            });
        }
        if (blank[^1])
        {
            stops.Append(new TabStop { Val = TabStopValues.Right, Position = TextWidth, Leader = TabStopLeaderCharValues.Dot });
        }

        var paraProps = new ParagraphProperties();
        if (stops.HasChildren) paraProps.Append(stops);
        if (align.HasValue) paraProps.Append(new Justification { Val = align.Value });

        var run = new Run(runProps);
        for (var i = 0; i < columns.Length; i++)
        {
            if (i > 0) run.Append(new TabChar());
            var column = blank[i] ? columns[i][..^Dots.Length] : columns[i];
            run.Append(new Text(column.Replace(Dots, "................")) { Space = SpaceProcessingModeValues.Preserve });
        }
        if (blank[^1]) run.Append(new TabChar());
        return new Paragraph(paraProps, run);
    }

    /// <summary>Width of the text on an A4 page with the margins of <see cref="ApplyOfficialFormat"/>.</summary>
    private const int TextWidth = 11906 - 1701 - 1134;

    private const int ColumnTwoAt = 4900;

    /// <summary>
    /// A field the paper form leaves blank for the officer to fill by hand. An invisible marker:
    /// <see cref="P"/> prints it as a dotted line, as on the form.
    /// </summary>
    public const string Dots = "⁣";

    /// <summary>A date blank as the forms print it.</summary>
    public const string DateDots = "..../..../........";

    /// <summary>
    /// The địa danh and ngày tháng năm line every administrative document carries under the
    /// masthead (NĐ 30/2020/NĐ-CP, Phụ lục I, mục 4); null prints the blank for the signer.
    /// </summary>
    public static Paragraph PlaceDateLine(DateTime? utc)
    {
        if (utc is not { } at)
        {
            return P("Đà Nẵng, ngày ..... tháng ..... năm ........", italic: true, align: JustificationValues.Right);
        }

        var vn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at, DateTimeKind.Utc), BusinessCalendar.TimeZone);
        return P($"Đà Nẵng, ngày {vn:dd} tháng {vn:MM} năm {vn:yyyy}", italic: true, align: JustificationValues.Right);
    }

    /// <summary>The form's own number, printed top right ("Mẫu biên bản số 01").</summary>
    public static Paragraph FormNumber(string label) => P(label, bold: true, align: JustificationValues.Right);

    /// <summary>Starts the paragraph on a new page (no empty page when the one before is full).</summary>
    public static Paragraph OnNewPage(Paragraph paragraph)
    {
        var props = paragraph.ParagraphProperties ?? paragraph.PrependChild(new ParagraphProperties());
        props.PrependChild(new PageBreakBefore());
        return paragraph;
    }

    /// <summary>A signer's box: title, how to sign, room for the signature, then the name if known.</summary>
    public sealed record Signer(string Title, string Instruction, string? Name = null);

    /// <summary>
    /// The signature block of the NĐ 118/2021/NĐ-CP biên bản forms: rows of two boxes, left and
    /// right; a null box stays empty.
    /// </summary>
    public static Table SignatureGrid(params (Signer? Left, Signer? Right)[] rows)
    {
        var table = BorderlessTable();
        foreach (var (left, right) in rows)
        {
            // A signer's box is never split across pages.
            table.Append(new TableRow(new TableRowProperties(new CantSplit()), SignerCell(left), SignerCell(right)));
        }
        return table;
    }

    private static TableCell SignerCell(Signer? s)
    {
        var cell = new TableCell(new TableCellProperties(
            new TableCellWidth { Type = TableWidthUnitValues.Pct, Width = "2500" }));
        if (s is null)
        {
            cell.Append(P(""));
            return cell;
        }

        cell.Append(P(s.Title, bold: true, align: JustificationValues.Center));
        cell.Append(P(s.Instruction, italic: true, align: JustificationValues.Center));
        for (var i = 0; i < 3; i++) cell.Append(P(""));
        cell.Append(P(s.Name ?? "", bold: true, align: JustificationValues.Center));
        return cell;
    }

    /// <summary>A ruled table with a bold header row, as the forms list things held.</summary>
    public static Table GridTable(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        var table = new Table(new TableProperties(
            new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" },
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4 }, new BottomBorder { Val = BorderValues.Single, Size = 4 },
                new LeftBorder { Val = BorderValues.Single, Size = 4 }, new RightBorder { Val = BorderValues.Single, Size = 4 },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 })));
        table.Append(new TableRow(headers.Select(h => new TableCell(P(h, bold: true, align: JustificationValues.Center)))));
        foreach (var row in rows)
        {
            table.Append(new TableRow(row.Select(c => new TableCell(P(c)))));
        }
        return table;
    }

    /// <summary>
    /// Thể thức of an administrative document (NĐ 30/2020/NĐ-CP): A4, Times New Roman 13,
    /// margins 20 mm top and bottom, 30 mm left, 20 mm right. Call last: the section properties
    /// must close the body.
    /// </summary>
    public static void ApplyOfficialFormat(MainDocumentPart mainPart, Body body)
    {
        const string font = "Times New Roman";
        var styles = mainPart.AddNewPart<StyleDefinitionsPart>();
        styles.Styles = new Styles(new DocDefaults(
            new RunPropertiesDefault(new RunPropertiesBaseStyle(
                new RunFonts { Ascii = font, HighAnsi = font, ComplexScript = font, EastAsia = font },
                new FontSize { Val = "26" },
                new FontSizeComplexScript { Val = "26" },
                new Languages { Val = "vi-VN" })),
            new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(
                new SpacingBetweenLines { Before = "0", After = "60", Line = "276", LineRule = LineSpacingRuleValues.Auto }))));
        body.Append(new SectionProperties(
            new PageSize { Width = 11906U, Height = 16838U },
            new PageMargin { Top = 1134, Bottom = 1134, Left = 1701U, Right = 1134U, Header = 720U, Footer = 720U, Gutter = 0U }));
    }
}
