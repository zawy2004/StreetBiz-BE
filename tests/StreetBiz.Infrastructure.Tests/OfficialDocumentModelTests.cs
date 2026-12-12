using System.Text;
using StreetBiz.Infrastructure.Services.Documents;
using Xunit;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// The certificate carries a lookup QR. PdfSharpCore's ImageSharp bridge throws MissingMethodException
/// against the ImageSharp 3.x this project pins, which silently left every approved household without
/// its certificate PDF (ImageSharp3ImageSource now bridges it). These tests keep the QR rendering.
/// </summary>
public sealed class OfficialDocumentModelTests
{
    private static OfficialDocumentModel WithQr() =>
        new OfficialDocumentModel
        {
            Issuer = "UBND PHƯỜNG MỘT",
            Number = "GCN-0001",
            PlaceAndDate = "Đà Nẵng, ngày 12 tháng 12 năm 2026",
        }
        .Add(new OfficialDocumentModel.Title("GIẤY CHỨNG NHẬN ĐĂNG KÝ HỘ KINH DOANH"))
        .Add(new OfficialDocumentModel.Picture(
            QrCode.Encode("https://www.streetbiz.id.vn/tra-cuu-ho-kinh-doanh/SIM0000000001").ToPng(6), 3.2, "Quét mã để tra cứu"));

    [Fact]
    public void A_document_with_a_QR_renders_to_pdf()
    {
        var pdf = WithQr().ToPdf();

        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        Assert.True(pdf.Length > 1000);
    }

    [Fact]
    public void The_docx_still_embeds_the_QR_as_a_png()
    {
        var docx = WithQr().ToDocx();

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(docx));
        Assert.Contains(zip.Entries, e => e.FullName.EndsWith(".png", StringComparison.Ordinal));
    }
}
