using System.Globalization;
using ClosedXML.Excel;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Features.PenaltyReceipts;

namespace StreetBiz.Infrastructure.Documents;

/// <summary>
/// Reads a Treasury statement of collected fines from Excel. Treasuries do not all print the same
/// layout, so the columns are found by their headings (with or without accents) in the first rows:
/// the amount, and the document number and/or the decision number. Total rows are skipped.
/// </summary>
public sealed class TreasuryStatementReader : ITreasuryStatementReader
{
    public const int MaxLines = 2000;
    private const int HeaderSearchRows = 20;

    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    private static readonly string[] AmountHeadings = ["SO TIEN", "THANH TIEN", "TIEN NOP", "AMOUNT"];
    private static readonly string[] ReferenceHeadings =
        ["SO CHUNG TU", "SO CT", "MA GIAO DICH", "SO GIAO DICH", "SO THAM CHIEU", "SO BUT TOAN", "SO BIEN LAI", "MA CHUNG TU", "REFERENCE"];
    private static readonly string[] DecisionHeadings = ["QUYET DINH", "SO QD", "DECISION"];
    private static readonly string[] DateHeadings = ["NGAY NOP", "NGAY CHUNG TU", "NGAY HACH TOAN", "NGAY GIAO DICH", "NGAY"];
    private static readonly string[] PayerHeadings = ["NGUOI NOP", "DON VI NOP", "TEN NGUOI", "HO TEN", "PAYER"];

    public IReadOnlyList<TreasuryStatementLineInput> Read(Stream xlsx)
    {
        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(xlsx);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DomainRuleException("Không mở được tệp Excel. Hãy lưu lại bảng kê dưới dạng .xlsx rồi thử lại.");
        }

        using (workbook)
        {
            foreach (var sheet in workbook.Worksheets)
            {
                var lines = ReadSheet(sheet);
                if (lines.Count > 0)
                {
                    return lines;
                }
            }
        }

        return [];
    }

    private static IReadOnlyList<TreasuryStatementLineInput> ReadSheet(IXLWorksheet sheet)
    {
        var used = sheet.RangeUsed();
        if (used is null)
        {
            return [];
        }

        var lastRow = used.LastRow().RowNumber();
        var lastColumn = used.LastColumn().ColumnNumber();
        for (var headerRow = 1; headerRow <= Math.Min(lastRow, HeaderSearchRows); headerRow++)
        {
            var columns = FindColumns(sheet, headerRow, lastColumn);
            if (columns.Amount is null || (columns.Reference is null && columns.Decision is null))
            {
                continue;
            }

            var lines = new List<TreasuryStatementLineInput>();
            for (var row = headerRow + 1; row <= lastRow && lines.Count < MaxLines; row++)
            {
                var amount = Amount(sheet.Cell(row, columns.Amount.Value));
                if (amount is not { } value || value <= 0 || IsTotalRow(sheet, row, lastColumn))
                {
                    continue;
                }

                var reference = Text(sheet, row, columns.Reference);
                var decision = Text(sheet, row, columns.Decision);
                if (reference is null && decision is null)
                {
                    continue;
                }

                lines.Add(new TreasuryStatementLineInput(
                    lines.Count + 1,
                    columns.Date is { } dateColumn ? Date(sheet.Cell(row, dateColumn)) : null,
                    reference,
                    decision,
                    decimal.Round(value, 0, MidpointRounding.AwayFromZero),
                    Text(sheet, row, columns.Payer)));
            }

            return lines;
        }

        return [];
    }

    private sealed record Columns(int? Amount, int? Reference, int? Decision, int? Date, int? Payer);

    private static Columns FindColumns(IXLWorksheet sheet, int row, int lastColumn)
    {
        int? amount = null, reference = null, decision = null, date = null, payer = null;
        for (var column = 1; column <= lastColumn; column++)
        {
            var heading = Fold(sheet.Cell(row, column).GetString());
            if (heading.Length == 0)
            {
                continue;
            }

            // The decision column is looked for first: "Số QĐ" must not be read as a document number.
            if (decision is null && DecisionHeadings.Any(heading.Contains))
            {
                decision = column;
            }
            else if (reference is null && ReferenceHeadings.Any(heading.Contains))
            {
                reference = column;
            }
            else if (amount is null && AmountHeadings.Any(heading.Contains))
            {
                amount = column;
            }
            else if (payer is null && PayerHeadings.Any(heading.Contains))
            {
                payer = column;
            }
            else if (date is null && DateHeadings.Any(heading.StartsWith))
            {
                date = column;
            }
        }

        return new Columns(amount, reference, decision, date, payer);
    }

    private static bool IsTotalRow(IXLWorksheet sheet, int row, int lastColumn)
    {
        for (var column = 1; column <= Math.Min(lastColumn, 4); column++)
        {
            var text = Fold(sheet.Cell(row, column).GetString());
            if (text.StartsWith("TONG", StringComparison.Ordinal) || text.StartsWith("CONG", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static decimal? Amount(IXLCell cell)
    {
        if (cell.DataType == XLDataType.Number)
        {
            return (decimal)cell.GetDouble();
        }

        var text = cell.GetString().Trim();
        if (text.Length == 0)
        {
            return null;
        }

        // "500.000", "500,000", "500 000 đ": the digits are the amount in dong.
        var digits = new string(text.Where(char.IsDigit).ToArray());
        return digits.Length is > 0 and <= 15 ? decimal.Parse(digits, CultureInfo.InvariantCulture) : null;
    }

    private static DateOnly? Date(IXLCell cell)
    {
        if (cell.DataType == XLDataType.DateTime)
        {
            return DateOnly.FromDateTime(cell.GetDateTime());
        }

        var text = cell.GetString().Trim();
        string[] formats = ["dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd", "dd/MM/yy"];
        return DateTime.TryParseExact(text, formats, Vi, DateTimeStyles.None, out var parsed)
            ? DateOnly.FromDateTime(parsed)
            : null;
    }

    private static string? Text(IXLWorksheet sheet, int row, int? column)
    {
        if (column is not { } c)
        {
            return null;
        }

        var cell = sheet.Cell(row, c);
        var text = cell.DataType == XLDataType.Number
            ? cell.GetDouble().ToString("0", CultureInfo.InvariantCulture)
            : cell.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>Upper case, without accents, single spaces: headings compare however they were typed.</summary>
    private static string Fold(string text) =>
        string.Join(' ', PenaltyPaymentTerms.Ascii(text).ToUpperInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public byte[] Template()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Bảng kê thu phạt");
        sheet.Cell(1, 1).Value = "BẢNG KÊ CÁC KHOẢN THU TIỀN PHẠT VI PHẠM HÀNH CHÍNH (theo số liệu Kho bạc Nhà nước gửi phường)";
        sheet.Range(1, 1, 1, 6).Merge().Style.Font.SetBold().Font.SetFontSize(13);
        sheet.Cell(2, 1).Value =
            "Điền mỗi khoản Kho bạc đã thu một dòng. Bắt buộc: Số tiền và (Số chứng từ hoặc Số quyết định). StreetBiz khớp theo số chứng từ trước, rồi theo số quyết định.";
        sheet.Range(2, 1, 2, 6).Merge().Style.Font.SetItalic().Alignment.SetWrapText();
        sheet.Row(2).Height = 32;

        string[] headings = ["STT", "Ngày nộp", "Số chứng từ", "Số quyết định xử phạt", "Người nộp", "Số tiền (đồng)"];
        for (var i = 0; i < headings.Length; i++)
        {
            var cell = sheet.Cell(4, i + 1);
            cell.Value = headings[i];
            cell.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E8F0E8"))
                .Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        }

        sheet.Column(2).Style.DateFormat.Format = "dd/MM/yyyy";
        sheet.Column(6).Style.NumberFormat.Format = "#,##0";
        sheet.Columns(1, 6).AdjustToContents();
        sheet.Column(1).Width = 6;
        sheet.Column(3).Width = 20;
        sheet.Column(4).Width = 26;
        sheet.Column(5).Width = 26;
        sheet.Column(6).Width = 16;

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
