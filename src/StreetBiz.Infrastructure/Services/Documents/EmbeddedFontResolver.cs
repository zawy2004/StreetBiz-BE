using PdfSharpCore.Fonts;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// The official PDFs (Mẫu số 01 registration form, violation record, ...) print with the Tinos
/// faces embedded in this assembly, never with whatever the host has installed. Tinos is metrically
/// compatible with Times New Roman, the typeface administrative documents use (Nghị định
/// 30/2020/NĐ-CP), and covers Vietnamese. The API's Linux container ships no fonts at all, and
/// PdfSharpCore's default resolver then fails every render with "No Fonts installed on this
/// device!". Every requested family maps to the embedded faces, so a PDF looks the same on every
/// machine.
/// </summary>
internal sealed class EmbeddedFontResolver : IFontResolver
{
    public const string RegularFace = "Tinos-Regular";
    public const string BoldFace = "Tinos-Bold";
    public const string ItalicFace = "Tinos-Italic";
    public const string BoldItalicFace = "Tinos-BoldItalic";

    private static readonly IReadOnlyDictionary<string, byte[]> Faces = LoadFaces();

    public string DefaultFontName => RegularFace;

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new((isBold, isItalic) switch
        {
            (true, true) => BoldItalicFace,
            (true, false) => BoldFace,
            (false, true) => ItalicFace,
            _ => RegularFace
        });

    public byte[] GetFont(string faceName) =>
        Faces.TryGetValue(faceName, out var bytes) ? bytes : Faces[RegularFace];

    private static Dictionary<string, byte[]> LoadFaces()
    {
        var assembly = typeof(EmbeddedFontResolver).Assembly;
        var faces = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var face in new[] { RegularFace, BoldFace, ItalicFace, BoldItalicFace })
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
