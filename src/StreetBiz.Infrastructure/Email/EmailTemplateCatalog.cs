using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using StreetBiz.Application.Common.Interfaces;

namespace StreetBiz.Infrastructure.Email;

/// <summary>
/// The one place that maps a template to its HTML file (embedded from Email/Templates) and its
/// subject. A subject may hold {{variables}} too. Values are HTML-encoded into the body and left
/// as text in the subject, so a shop name or a reason typed by a person cannot add markup.
/// </summary>
public static partial class EmailTemplateCatalog
{
    public sealed record TemplateInfo(string FileName, string Subject);

    public static readonly IReadOnlyDictionary<EmailTemplate, TemplateInfo> Map =
        new Dictionary<EmailTemplate, TemplateInfo>
        {
            [EmailTemplate.EmailVerification] = new("01-email-verification.html", "Mã xác thực email StreetBiz: {{code}}"),
            [EmailTemplate.CaseDecision] = new("02-case-decision.html", "{{subject}}"),
            [EmailTemplate.PaymentReceipt] = new("03-payment-receipt.html", "Biên lai {{receiptKind}} – hoá đơn {{invoiceNumber}}"),
            [EmailTemplate.PermitExpiring] = new("04-permit-expiring.html", "Giấy phép ô {{slotCode}} còn {{daysLeft}} ngày"),
        };

    private static readonly ConcurrentDictionary<string, string> Bodies = new();

    /// <summary>The rendered subject and HTML body.</summary>
    public static (string Subject, string Html) Render(
        EmailTemplate template, IReadOnlyDictionary<string, string> variables)
    {
        if (!Map.TryGetValue(template, out var info))
        {
            throw new InvalidOperationException($"No email template is registered for {template}.");
        }

        var html = Bodies.GetOrAdd(info.FileName, Load);
        var subject = Placeholder().Replace(info.Subject, m => Value(variables, m.Groups[1].Value));
        var body = Placeholder().Replace(html, m => WebUtility.HtmlEncode(Value(variables, m.Groups[1].Value)));
        return (subject, body);
    }

    // A variable the caller did not pass renders empty rather than as "{{name}}" in a real mail.
    private static string Value(IReadOnlyDictionary<string, string> variables, string name) =>
        variables.TryGetValue(name, out var value) ? value ?? string.Empty : string.Empty;

    private static string Load(string fileName)
    {
        var assembly = typeof(EmailTemplateCatalog).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith("." + fileName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Email template {fileName} is not embedded in {assembly.GetName().Name}.");
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"\{\{\s*([A-Za-z][A-Za-z0-9]*)\s*\}\}")]
    private static partial Regex Placeholder();
}
