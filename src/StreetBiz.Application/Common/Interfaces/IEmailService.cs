namespace StreetBiz.Application.Common.Interfaces;

/// <summary>
/// One value per HTML template in Infrastructure/Email/Templates (the catalog maps each to its
/// file and subject). Adding one: a value here, a catalog row, an .html file.
/// </summary>
public enum EmailTemplate
{
    /// <summary>The 6-digit code that proves an address before it receives anything else.</summary>
    EmailVerification,

    /// <summary>The ward's decision on a business registration or a sidewalk-permit application.</summary>
    CaseDecision,

    /// <summary>A rental fee or a fine paid; the invoice has been issued.</summary>
    PaymentReceipt,

    /// <summary>A sidewalk permit (rental contract) ends soon.</summary>
    PermitExpiring,
}

/// <summary>
/// Transactional email. Values are plain text: the implementation HTML-encodes them before they
/// reach the body, so a shop name or a reason typed by someone cannot inject markup.
/// </summary>
public interface IEmailService
{
    /// <summary>Renders the template and sends it. Throws <c>EmailDeliveryException</c> when the server refuses it.</summary>
    Task SendTemplateAsync(
        EmailTemplate template,
        string toEmail,
        IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken = default);
}
