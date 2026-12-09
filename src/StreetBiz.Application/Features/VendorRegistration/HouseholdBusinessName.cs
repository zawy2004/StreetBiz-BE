using System.Globalization;
using System.Text.RegularExpressions;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.VendorRegistration;

/// <summary>
/// The name of a household business as Mẫu số 1 writes it: "HỘ KINH DOANH" followed by the
/// proper name, in capitals. The server applies it, so every client stores the same form.
/// </summary>
public static class HouseholdBusinessName
{
    public const string Prefix = "HỘ KINH DOANH";

    /// <summary>Words reserved for enterprises, refused in every ward.</summary>
    public static readonly string[] BuiltInForbiddenWords = ["CÔNG TY", "DOANH NGHIỆP"];

    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Trimmed and single-spaced, as typed: the name of a seller's file, which is not a household business.</summary>
    public static string Tidy(string? name) =>
        Spaces.Replace((name ?? string.Empty).Normalize(System.Text.NormalizationForm.FormC).Trim(), " ");

    /// <summary>Trimmed, single-spaced, in capitals and with the "HỘ KINH DOANH " prefix (an "HKD " shorthand is expanded).</summary>
    public static string Normalize(string? name)
    {
        var text = Spaces.Replace((name ?? string.Empty).Normalize(System.Text.NormalizationForm.FormC).Trim(), " ").ToUpper(Vi);
        if (text.Length == 0)
        {
            return text;
        }

        var folded = HkdProcedure.Fold(text);
        if (folded == "ho kinh doanh" || folded.StartsWith("ho kinh doanh ", StringComparison.Ordinal))
        {
            // Keep the proper name the applicant typed, but write the prefix with its diacritics.
            return Prefix + text[Math.Min(text.Length, Prefix.Length)..];
        }

        if (folded.StartsWith("hkd ", StringComparison.Ordinal))
        {
            text = text[4..];
        }

        return $"{Prefix} {text}";
    }

    /// <summary>
    /// The key two names are compared on for HKD-04: without the prefix, case, spacing or
    /// diacritics ("Bà Ba" and "BA BA" are the same name here).
    /// </summary>
    public static string LooseKey(string? name)
    {
        var folded = HkdProcedure.Fold(name ?? string.Empty);
        foreach (var prefix in new[] { "ho kinh doanh ", "hkd " })
        {
            if (folded.StartsWith(prefix, StringComparison.Ordinal))
            {
                return folded[prefix.Length..].Trim();
            }
        }

        return folded;
    }

    /// <summary>The first forbidden word (built in, then the ward's) the name contains as whole words, or null.</summary>
    public static string? ForbiddenWordIn(string? name, IEnumerable<string> wardWords)
    {
        var folded = $" {Words(name)} ";
        foreach (var word in BuiltInForbiddenWords.Concat(wardWords))
        {
            var key = Words(word);
            if (key.Length > 0 && folded.Contains($" {key} ", StringComparison.Ordinal))
            {
                return word.Trim();
            }
        }

        return null;
    }

    private static readonly Regex NotWord = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);

    private static string Words(string? text) =>
        NotWord.Replace(HkdProcedure.Fold(text ?? string.Empty), " ").Trim();
}
