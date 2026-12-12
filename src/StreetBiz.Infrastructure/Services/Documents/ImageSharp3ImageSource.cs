using MigraDocCore.DocumentObjectModel.MigraDoc.DocumentObjectModel.Shapes;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// Image loader for MigraDocCore/PdfSharpCore written against ImageSharp 3. The stock
/// <c>PdfSharpCore.Utils.ImageSharpImageSource</c> is compiled against ImageSharp 1.0.4 and calls
/// <c>Image.Load(byte[], out IImageFormat)</c>, which ImageSharp 3 (the version this project pins)
/// no longer has, so every PDF with a picture (the QR on the Giấy chứng nhận) threw
/// <see cref="MissingMethodException"/>.
/// </summary>
public sealed class ImageSharp3ImageSource : ImageSource
{
    protected override IImageSource FromBinaryImpl(string name, Func<byte[]> imageSource, int? quality = 75) =>
        new Source(name, Image.Load<Rgba32>(imageSource()), quality ?? 75);

    protected override IImageSource FromFileImpl(string path, int? quality = 75) =>
        new Source(path, Image.Load<Rgba32>(path), quality ?? 75);

    protected override IImageSource FromStreamImpl(string name, Func<Stream> imageStream, int? quality = 75)
    {
        using var stream = imageStream();
        return new Source(name, Image.Load<Rgba32>(stream), quality ?? 75);
    }

    private sealed class Source(string name, Image<Rgba32> image, int quality) : IImageSource
    {
        public int Width => image.Width;
        public int Height => image.Height;
        public string Name => name;
        public bool Transparent => true;

        public void SaveAsJpeg(MemoryStream ms) => image.SaveAsJpeg(ms, new JpegEncoder { Quality = quality });

        public void SaveAsPdfBitmap(MemoryStream ms) =>
            image.Save(ms, new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Pixel32, SupportTransparency = true });
    }
}
