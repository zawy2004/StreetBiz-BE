using PdfSharpCore.Fonts;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// The official PDFs (Mẫu số 01 registration form, violation record, ...) print with the Be Vietnam
/// Pro faces embedded in this assembly, never with whatever the host has installed. The API's Linux
/// container ships no fonts at all, and PdfSharpCore's default resolver then fails every render
/// with "No Fonts installed on this device!". Every requested family (the builders ask for "Times
/// New Roman") maps to the embedded faces, so a PDF looks the same on every machine. Italic has no
/// face of its own and is slanted from the upright one.
/// </summary>
internal sealed class EmbeddedFontResolver : IFontResolver
{
    public const string RegularFace = "BeVietnamPro-Regular";
    public const string BoldFace = "BeVietnamPro-Bold";

    private static readonly IReadOnlyDictionary<string, byte[]> Faces = LoadFaces();

    public string DefaultFontName => RegularFace;

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new(isBold ? BoldFace : RegularFace, mustSimulateBold: false, mustSimulateItalic: isItalic);

    public byte[] GetFont(string faceName) =>
        Faces.TryGetValue(faceName, out var bytes) ? bytes : Faces[RegularFace];

    private static Dictionary<string, byte[]> LoadFaces()
    {
        var assembly = typeof(EmbeddedFontResolver).Assembly;
        var faces = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var face in new[] { RegularFace, BoldFace })
        {
            var resource = assembly.GetManifestResourceNames()
                .Single(name => name.EndsWith($".{face}.ttf", StringComparison.OrdinalIgnoreCase));
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            faces[face] = copy.ToArray();
        }

        return faces;
    }
}
