using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;

namespace StreetBiz.Infrastructure.Email;

/// <summary>
/// Sends <see cref="EmailTemplate"/> mails over SMTP with MailKit. With Email:Enabled=false nothing
/// leaves the server: Development logs the values (a verification code included, like the dev SMS
/// sender), every other environment logs only that a mail was skipped.
/// </summary>
public sealed class SmtpEmailService(
    IOptions<EmailSettings> options,
    IHostEnvironment environment,
    ILogger<SmtpEmailService> logger) : IEmailService
{
    public async Task SendTemplateAsync(
        EmailTemplate template,
        string toEmail,
        IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        // Shared by every template (header logo, footer); a caller's own value wins.
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["userEmail"] = toEmail,
            ["logoUrl"] = settings.LogoUrl,
            ["siteUrl"] = settings.FrontendBaseUrl.TrimEnd('/'),
            ["year"] = DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        foreach (var (key, value) in variables)
        {
            values[key] = value;
        }

        var (subject, html) = EmailTemplateCatalog.Render(template, values);

        if (!settings.Enabled)
        {
            if (environment.IsDevelopment())
            {
                logger.LogInformation("[DEV-EMAIL] To {To}: {Subject} {@Values}", toEmail, subject, variables);
            }
            else
            {
                logger.LogInformation("Email is off (Email:Enabled=false): {Template} not sent.", template);
            }

            return;
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(
            settings.FromName,
            string.IsNullOrWhiteSpace(settings.FromEmail) ? settings.Username : settings.FromEmail));
        message.To.Add(MailboxAddress.Parse(toEmail));
        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = html }.ToMessageBody();

        using var client = new SmtpClient
        {
            // Containers often cannot reach the CA's OCSP/CRL endpoints; the chain is still validated.
            CheckCertificateRevocation = false,
            Timeout = 20_000,
        };
        try
        {
            await client.ConnectAsync(
                settings.Host,
                settings.Port,
                settings.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
                cancellationToken);
            await client.AuthenticateAsync(settings.Username, settings.Password.Replace(" ", string.Empty), cancellationToken);
            await client.SendAsync(message, cancellationToken);
            await client.DisconnectAsync(true, cancellationToken);
            // The template, never the address or the values: the log must not become a mailing list.
            logger.LogInformation("Email {Template} sent.", template);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Type and SMTP status only: a server's message can quote the recipient's address.
            logger.LogWarning("Email {Template} was not sent: {Error} {SmtpStatus}",
                template, ex.GetType().Name, (ex as SmtpCommandException)?.StatusCode.ToString() ?? "-");
            throw new EmailDeliveryException("The mail server did not accept the message.");
        }
    }
}
