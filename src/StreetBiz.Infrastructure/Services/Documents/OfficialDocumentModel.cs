using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MigraDocCore.DocumentObjectModel;
using SixLabors.ImageSharp.PixelFormats;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// Bước 6: one administrative document described once and rendered to both .docx and .pdf, so the
/// two never drift. The masthead carries the quốc hiệu and tiêu ngữ, the issuer and the số văn bản.
/// </summary>
public sealed class OfficialDocumentModel
{
    public required string Issuer { get; init; }
    public required string Number { get; init; }
    public required string PlaceAndDate { get; init; }
    public List<Block> Blocks { get; } = [];

    public abstract record Block;
    public sealed record Title(string Text, string? Subtitle = null) : Block;
    public sealed record Para(string Text, bool Bold = false, bool Italic = false, bool Center = false) : Block;
    public sealed record Grid(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows) : Block;
    public sealed record Picture(byte[] Png, double WidthCm, string Caption) : Block;
    public sealed record Signatures(OfficialDocumentBuilder.Signer? Left, OfficialDocumentBuilder.Signer? Right) : Block;

    public OfficialDocumentModel Add(Block block)
    {
        Blocks.Add(block);
        return this;
    }

    public OfficialDocumentModel AddIf(bool condition, Func<Block> block) => condition ? Add(block()) : this;

    #region DOCX
    public byte[] ToDocx()
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = document.AddMainDocumentPart();
            mainPart.Document = new W.Document();
            var body = mainPart.Document.AppendChild(new Body());
            body.AppendChild(OfficialDocumentBuilder.NationalHeaderTable(Issuer, $"Số: {Number}"));
            body.AppendChild(OfficialDocumentBuilder.P(PlaceAndDate, italic: true, align: JustificationValues.Right));
            body.AppendChild(OfficialDocumentBuilder.P(""));
            var imageIndex = 0;
            foreach (var block in Blocks)
            {
                switch (block)
                {
                    case Title t:
                        body.AppendChild(OfficialDocumentBuilder.P(t.Text, bold: true, align: JustificationValues.Center, size: 28));
                        if (t.Subtitle is not null)
                            body.AppendChild(OfficialDocumentBuilder.P(t.Subtitle, bold: true, align: JustificationValues.Center));
                        body.AppendChild(OfficialDocumentBuilder.P(""));
                        break;
                    case Para p:
                        body.AppendChild(OfficialDocumentBuilder.P(p.Text, p.Bold, p.Italic,
                            p.Center ? JustificationValues.Center : null));
                        break;
                    case Grid g:
                        body.AppendChild(OfficialDocumentBuilder.GridTable(g.Headers, g.Rows));
                        break;
                    case Picture pic:
                        body.AppendChild(DocxImage(mainPart, pic, ++imageIndex));
                        body.AppendChild(OfficialDocumentBuilder.P(pic.Caption, italic: true, align: JustificationValues.Center, size: 20));
                        break;
                    case Signatures s:
                        body.AppendChild(OfficialDocumentBuilder.P(""));
                        body.AppendChild(OfficialDocumentBuilder.SignatureGrid((s.Left, s.Right)));
                        break;
                }
            }
            OfficialDocumentBuilder.ApplyOfficialFormat(mainPart, body);
            mainPart.Document.Save();
        }
        return stream.ToArray();
    }

    private static W.Paragraph DocxImage(MainDocumentPart mainPart, Picture picture, int index)
    {
        var part = mainPart.AddImagePart(ImagePartType.Png);
        using (var data = new MemoryStream(picture.Png))
        {
            part.FeedData(data);
        }
        var relId = mainPart.GetIdOfPart(part);
        var extent = (long)(picture.WidthCm * 360000);
        var name = $"Picture{index}";

        var inline = new DW.Inline(
            new DW.Extent { Cx = extent, Cy = extent },
            new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
            new DW.DocProperties { Id = (UInt32Value)(uint)index, Name = name },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            new A.Graphic(new A.GraphicData(
                new PIC.Picture(
                    new PIC.NonVisualPictureProperties(
                        new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"{name}.png" },
                        new PIC.NonVisualPictureDrawingProperties()),
                    new PIC.BlipFill(
                        new A.Blip { Embed = relId },
                        new A.Stretch(new A.FillRectangle())),
                    new PIC.ShapeProperties(
                        new A.Transform2D(new A.Offset { X = 0L, Y = 0L }, new A.Extents { Cx = extent, Cy = extent }),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        {
            DistanceFromTop = 0U,
            DistanceFromBottom = 0U,
            DistanceFromLeft = 0U,
            DistanceFromRight = 0U,
        };

        return new W.Paragraph(
            new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
            new W.Run(new W.Drawing(inline)));
    }
    #endregion

    #region PDF
    static OfficialDocumentModel()
    {
        // PdfSharpCore reads pictures through ImageSharp; the stock loader targets ImageSharp 1 (see ImageSharp3ImageSource).
        if (MigraDocCore.DocumentObjectModel.MigraDoc.DocumentObjectModel.Shapes.ImageSource.ImageSourceImpl is not ImageSharp3ImageSource)
        {
            MigraDocCore.DocumentObjectModel.MigraDoc.DocumentObjectModel.Shapes.ImageSource.ImageSourceImpl = new ImageSharp3ImageSource();
        }
    }

    public byte[] ToPdf()
    {
        var document = OfficialPdfBuilder.NewDocument();
        var section = OfficialPdfBuilder.Section(document);
        OfficialPdfBuilder.AddNationalHeader(section, Issuer, $"Số: {Number}");
        var place = OfficialPdfBuilder.AddRightAligned(section, PlaceAndDate);
        place.Format.Font.Italic = true;
        var imageIndex = 0;
        foreach (var block in Blocks)
        {
            switch (block)
            {
                case Title t:
                    OfficialPdfBuilder.AddTitle(section, t.Text);
                    if (t.Subtitle is not null)
                    {
                        var sub = section.AddParagraph(t.Subtitle);
                        sub.Format.Font.Bold = true;
                        sub.Format.Alignment = ParagraphAlignment.Center;
                    }
                    OfficialPdfBuilder.AddSpacer(section);
                    break;
                case Para p:
                    var paragraph = OfficialPdfBuilder.AddBody(section, p.Text.Replace("\t", "    ", StringComparison.Ordinal), p.Bold);
                    paragraph.Format.Font.Italic = p.Italic;
                    if (p.Center) paragraph.Format.Alignment = ParagraphAlignment.Center;
                    break;
                case Grid g:
                    PdfGrid(section, g);
                    break;
                case Picture pic:
                    var holder = section.AddParagraph();
                    holder.Format.Alignment = ParagraphAlignment.Center;
                    var png = pic.Png;
                    var image = holder.AddImage(MigraDocCore.DocumentObjectModel.MigraDoc.DocumentObjectModel.Shapes.ImageSource.FromBinary($"qr{++imageIndex}.png", () => png));
                    image.Width = Unit.FromCentimeter(pic.WidthCm);
                    image.LockAspectRatio = true;
                    var caption = section.AddParagraph(pic.Caption);
                    caption.Format.Alignment = ParagraphAlignment.Center;
                    caption.Format.Font.Italic = true;
                    caption.Format.Font.Size = 10;
                    break;
                case Signatures s:
                    OfficialPdfBuilder.AddSpacer(section);
                    PdfSignatures(section, s);
                    break;
            }
        }
        return OfficialPdfBuilder.Render(document);
    }

    private static void PdfGrid(Section section, Grid grid)
    {
        var table = section.AddTable();
        table.Borders.Visible = true;
        table.Borders.Width = 0.5;
        var width = 16.0 / grid.Headers.Count;
        foreach (var _ in grid.Headers) table.AddColumn(Unit.FromCentimeter(width));
        var header = table.AddRow();
        for (var i = 0; i < grid.Headers.Count; i++)
        {
            var p = header.Cells[i].AddParagraph(grid.Headers[i]);
            p.Format.Font.Bold = true;
            p.Format.Alignment = ParagraphAlignment.Center;
        }
        foreach (var row in grid.Rows)
        {
            var r = table.AddRow();
            for (var i = 0; i < grid.Headers.Count && i < row.Count; i++)
            {
                r.Cells[i].AddParagraph(row[i]);
            }
        }
        OfficialPdfBuilder.AddSpacer(section);
    }

    private static void PdfSignatures(Section section, Signatures s)
    {
        var table = section.AddTable();
        table.Borders.Visible = false;
        table.AddColumn("8cm");
        table.AddColumn("8cm");
        var row = table.AddRow();
        SignerCell(row.Cells[0], s.Left);
        SignerCell(row.Cells[1], s.Right);
    }

    private static void SignerCell(MigraDocCore.DocumentObjectModel.Tables.Cell cell, OfficialDocumentBuilder.Signer? signer)
    {
        if (signer is null)
        {
            return;
        }
        void Line(string text, bool bold = false, bool italic = false)
        {
            var p = cell.AddParagraph(text);
            p.Format.Alignment = ParagraphAlignment.Center;
            p.Format.Font.Bold = bold;
            p.Format.Font.Italic = italic;
        }
        Line(signer.Title, bold: true);
        Line(signer.Instruction, italic: true);
        Line("");
        Line("");
        Line(signer.Name ?? "", bold: true);
    }
    #endregion
}
