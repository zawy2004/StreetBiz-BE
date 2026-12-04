using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StreetBiz.Application.Common.Interfaces;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Shared VNPT eKYC caller (api.idg.vnpt.vn), used by VnptEkycService (REG-02) and
/// AiComplianceService (the ward's CCCD check), so authentication and the answer shapes live in
/// one place.
///
/// Authentication is VNPT's "Bảo mật mức 1": every call carries Token-id, Token-key and the
/// project's access token (AiCompliance:Vnpt:TokenId / TokenKey / AccessToken, from user-secrets
/// or env vars). The "mức 3" server key (client_credentials) was tried on 2026-12-04: VNPT
/// accepts it but answers the AI endpoints with only {dataSign, logID} and no result, so it is
/// not used. The access token expires (8 hours for the one the dashboard shows); an expired one
/// is detected from its own `exp` claim and the call is skipped instead of spending a request.
///
/// Every image is first uploaded to VNPT's file service, which answers with a hash; the AI
/// endpoints take that hash, not the bytes.
/// </summary>
public sealed class VnptEkycClient(
    HttpClient httpClient,
    IConfiguration configuration,
    IDateTimeProvider clock,
    ILogger<VnptEkycClient> logger)
{
    public const string ProviderName = "VNPT eKYC";

    private const string DefaultBaseUrl = "https://api.idg.vnpt.vn";
    private const string SuccessCode = "IDG-00000000";
    // VNPT's documentation sends this literal value; the gateway requires the header to be present.
    private const string MacAddress = "TEST1";

    public enum Outcome
    {
        /// <summary>VNPT read the image; Data is the answer's "object".</summary>
        Answered,
        /// <summary>VNPT looked at the image and refused it (not a card, no face, unreadable).</summary>
        Rejected,
        /// <summary>No answer about the image: not configured, token expired, quota, VNPT down.</summary>
        Unavailable,
    }

    public sealed record Answer(Outcome Outcome, JsonNode? Data)
    {
        public static readonly Answer Unavailable = new(Outcome.Unavailable, null);
        public static readonly Answer Rejected = new(Outcome.Rejected, null);
    }

    public bool IsConfigured => Credentials() is not null;

    /// <summary>Uploads one image; Data is the file hash the AI endpoints take.</summary>
    public async Task<Answer> UploadAsync((byte[] Bytes, string MimeType) file, string title, CancellationToken ct)
    {
        var credentials = UsableCredentials();
        if (credentials is null)
        {
            return Answer.Unavailable;
        }

        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file.Bytes);
        part.Headers.ContentType = new MediaTypeHeaderValue(file.MimeType);
        content.Add(part, "file", $"{title}{Extension(file.MimeType)}");
        content.Add(new StringContent(title), "title");
        content.Add(new StringContent("StreetBiz eKYC"), "description");

        var answer = await SendAsync("/file-service/v1/addFile", content, credentials.Value, "addFile", ct);
        if (answer.Outcome != Outcome.Answered)
        {
            return answer;
        }

        var hash = answer.Data?["hash"]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(hash) ? Answer.Unavailable : new Answer(Outcome.Answered, JsonValue.Create(hash));
    }

    /// <summary>Calls one AI endpoint. `client_session` and `token` (a per-request id) are added here.</summary>
    public async Task<Answer> PostAsync(string path, JsonObject body, CancellationToken ct)
    {
        var credentials = UsableCredentials();
        if (credentials is null)
        {
            return Answer.Unavailable;
        }

        body["client_session"] = $"SERVER_STREETBIZ_{Guid.NewGuid():N}";
        body["token"] = Guid.NewGuid().ToString("N");
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return await SendAsync(path, content, credentials.Value, path, ct);
    }

    private async Task<Answer> SendAsync(
        string path, HttpContent content, (string TokenId, string TokenKey, string AccessToken) credentials,
        string label, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl() + path) { Content = content };
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {credentials.AccessToken}");
            request.Headers.TryAddWithoutValidation("Token-id", credentials.TokenId);
            request.Headers.TryAddWithoutValidation("Token-key", credentials.TokenKey);
            request.Headers.TryAddWithoutValidation("mac-address", MacAddress);

            using var response = await httpClient.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            return Classify(label, response.StatusCode, body, credentials);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "VNPT eKYC {Endpoint} could not be reached.", label);
            return Answer.Unavailable;
        }
    }

    /// <summary>
    /// A 400 is VNPT's answer about the image. Any other non-2xx (401/403/429/5xx, and the
    /// gateway's 404 for a missing or wrong header) is about the credentials or the service. A
    /// 200 without an "object" is what VNPT sends when the credentials are not entitled to read
    /// results (seen with the mức 3 server key): treated as unavailable, not as an empty card.
    /// </summary>
    private Answer Classify(
        string label, HttpStatusCode status, string body, (string TokenId, string TokenKey, string AccessToken) credentials)
    {
        // Only VNPT's status fields are logged (ProviderLogText), and even those are scrubbed of
        // the credentials in case a gateway message echoes a header back.
        // (Scrubbed before ErrorSummary cuts the text, so a cut cannot leave half a token.)
        string Summary() => ProviderLogText.ErrorSummary(Scrub(body, credentials));

        JsonNode? json = null;
        try
        {
            json = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
        }
        catch (JsonException)
        {
        }

        var code = (int)status;
        if (status == HttpStatusCode.BadRequest)
        {
            logger.LogInformation(
                "VNPT eKYC {Endpoint} refused the image: {Body}", label, Summary());
            return Answer.Rejected;
        }

        if (code is < 200 or >= 300)
        {
            logger.LogWarning(
                "VNPT eKYC {Endpoint} gave no usable answer ({StatusCode}): {Body}",
                label, code, Summary());
            return Answer.Unavailable;
        }

        var message = json?["message"] is JsonValue value ? value.ToString() : null;
        var data = json?["object"];
        if (message == SuccessCode && data is JsonObject)
        {
            return new Answer(Outcome.Answered, data);
        }

        if (json?["statusCode"] is JsonValue inner && inner.ToString().StartsWith("400", StringComparison.Ordinal))
        {
            logger.LogInformation(
                "VNPT eKYC {Endpoint} refused the image: {Body}", label, Summary());
            return Answer.Rejected;
        }

        logger.LogWarning(
            "VNPT eKYC {Endpoint} answered without a result ({Body}). Check that AiCompliance:Vnpt:TokenId, "
            + "TokenKey and AccessToken are the project's 'Bảo mật mức 1' values.",
            label, Summary());
        return Answer.Unavailable;
    }

    private static string Scrub(string text, (string TokenId, string TokenKey, string AccessToken) credentials)
    {
        foreach (var secret in new[] { credentials.AccessToken, credentials.TokenKey, credentials.TokenId })
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        }
        return text;
    }

    private (string TokenId, string TokenKey, string AccessToken)? Credentials()
    {
        var tokenId = configuration["AiCompliance:Vnpt:TokenId"]?.Trim();
        var tokenKey = configuration["AiCompliance:Vnpt:TokenKey"]?.Trim();
        var accessToken = configuration["AiCompliance:Vnpt:AccessToken"]?.Trim();
        if (string.IsNullOrWhiteSpace(tokenId) || string.IsNullOrWhiteSpace(tokenKey) || string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        // The dashboard's copy button includes the "bearer " prefix.
        if (accessToken.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase))
        {
            accessToken = accessToken["bearer ".Length..].Trim();
        }

        return (tokenId, tokenKey, accessToken);
    }

    /// <summary>The credentials, or null (logged) when they are missing or the access token has expired.</summary>
    private (string TokenId, string TokenKey, string AccessToken)? UsableCredentials()
    {
        var credentials = Credentials();
        if (credentials is null)
        {
            logger.LogInformation("AiCompliance:Vnpt:TokenId / TokenKey / AccessToken is not configured -- VNPT eKYC skipped.");
            return null;
        }

        var expiresAt = ExpiresAt(credentials.Value.AccessToken);
        if (expiresAt is not null && expiresAt <= clock.UtcNow.AddSeconds(30))
        {
            logger.LogWarning(
                "The VNPT eKYC access token expired at {ExpiresAt:u} -- VNPT eKYC skipped. Put a new one in AiCompliance:Vnpt:AccessToken.",
                expiresAt);
            return null;
        }

        return credentials;
    }

    /// <summary>The `exp` claim of a JWT, read without checking the signature (VNPT checks that);
    /// null when the token is not a JWT or carries no expiry.</summary>
    public static DateTime? ExpiresAt(string accessToken)
    {
        var parts = accessToken.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            var exp = JsonNode.Parse(Convert.FromBase64String(payload))?["exp"];
            return exp is JsonValue value && value.TryGetValue<long>(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private string BaseUrl()
    {
        var url = configuration["AiCompliance:Vnpt:BaseUrl"]?.Trim().TrimEnd('/');
        return string.IsNullOrWhiteSpace(url) ? DefaultBaseUrl : url;
    }

    private static string Extension(string mimeType) => mimeType switch
    {
        "image/png" => ".png",
        "image/webp" => ".webp",
        _ => ".jpg",
    };
}
