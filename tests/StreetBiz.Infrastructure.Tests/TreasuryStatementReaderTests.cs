using ClosedXML.Excel;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Infrastructure.Documents;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>The Treasury statement is read by its headings, whatever layout the Treasury printed.</summary>
public sealed class TreasuryStatementReaderTests
{
    private readonly TreasuryStatementReader reader = new();

    [Fact]
    public void The_filled_template_reads_back_line_by_line_and_skips_the_total()
    {
        using var workbook = new XLWorkbook(new MemoryStream(reader.Template()));
        var sheet = workbook.Worksheet(1);
        sheet.Cell(5, 1).Value = 1;
        sheet.Cell(5, 2).Value = new DateTime(2026, 11, 2);
        sheet.Cell(5, 3).Value = "KB-2026-1";
        sheet.Cell(5, 4).Value = "QĐXP-2026/0001";
        sheet.Cell(5, 5).Value = "Nguyễn Văn A";
        sheet.Cell(5, 6).Value = 500000;
        sheet.Cell(6, 1).Value = 2;
        sheet.Cell(6, 2).Value = "03/11/2026";
        sheet.Cell(6, 4).Value = "QĐXP-2026/0002";
        sheet.Cell(6, 6).Value = "1.000.000";
        sheet.Cell(7, 1).Value = "Tổng cộng";
        sheet.Cell(7, 6).Value = 1500000;

        var lines = reader.Read(Save(workbook));

        Assert.Equal(2, lines.Count);
        Assert.Equal(new DateOnly(2026, 11, 2), lines[0].PaidOn);
        Assert.Equal("KB-2026-1", lines[0].Reference);
        Assert.Equal("QĐXP-2026/0001", lines[0].DecisionNumber);
        Assert.Equal(500_000m, lines[0].Amount);
        Assert.Equal("Nguyễn Văn A", lines[0].PayerName);
        Assert.Equal(new DateOnly(2026, 11, 3), lines[1].PaidOn);
        Assert.Null(lines[1].Reference);
        Assert.Equal(1_000_000m, lines[1].Amount);
    }

    [Fact]
    public void Headings_without_accents_and_in_another_order_are_found()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Sheet1");
        sheet.Cell(1, 1).Value = "BANG KE THU PHAT";
        sheet.Cell(3, 1).Value = "SO TIEN";
        sheet.Cell(3, 2).Value = "MA GIAO DICH";
        sheet.Cell(4, 1).Value = 250000;
        sheet.Cell(4, 2).Value = "FT26300123";

        var line = Assert.Single(reader.Read(Save(workbook)));

        Assert.Equal("FT26300123", line.Reference);
        Assert.Equal(250_000m, line.Amount);
    }

    [Fact]
    public void A_sheet_without_an_amount_column_has_no_lines_and_a_broken_file_is_refused()
    {
        using var workbook = new XLWorkbook();
        workbook.AddWorksheet("Sheet1").Cell(1, 1).Value = "Không phải bảng kê";

        Assert.Empty(reader.Read(Save(workbook)));
        Assert.Throws<DomainRuleException>(() => reader.Read(new MemoryStream("not an xlsx"u8.ToArray())));
    }

    private static MemoryStream Save(XLWorkbook workbook)
    {
        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }
}
