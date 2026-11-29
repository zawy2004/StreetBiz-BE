using System.Text.Json.Nodes;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// What may be written to the log about an identity provider's answer (FPT.AI ID Recognition,
/// Facematch). The body of such an answer can carry the citizen's ID number, name, address and
/// date of birth, so it is never logged as-is: only the provider's own status fields are kept.
/// </summary>
public static class ProviderLogText
{
    private const int MaxLength = 200;
    private static readonly string[] SafeFields = ["code", "errorCode", "message", "errorMessage"];

    /// <summary>The status fields of a JSON answer ("errorCode=3 errorMessage=..."); never its data.</summary>
    public static string ErrorSummary(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "(empty)";
        JsonObject? json;
        try
        {
            json = JsonNode.Parse(body) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return $"(non-JSON answer, {body.Length} chars)";
        }
        if (json is null) return $"(non-object answer, {body.Length} chars)";

        var parts = SafeFields
            .Where(json.ContainsKey)
            .Select(name => $"{name}={Scalar(json[name])}")
            .ToArray();
        var text = parts.Length == 0 ? $"(no status fields, {body.Length} chars)" : string.Join(' ', parts);
        return text.Length <= MaxLength ? text : text[..MaxLength];
    }

    /// <summary>A scalar as text; objects and arrays are left out so no nested data slips through.</summary>
    private static string Scalar(JsonNode? node) =>
        node is JsonValue value ? value.ToString().ReplaceLineEndings(" ") : "(omitted)";
}
