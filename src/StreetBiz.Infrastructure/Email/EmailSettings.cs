namespace StreetBiz.Infrastructure.Email;

/// <summary>
/// SMTP for transactional mail, section "Email" (env: Email__Host, Email__Password, ...).
/// Off by default: until a server is configured nothing is sent, and in Development the mail
/// (with its values) is written to the log instead, the way the dev SMS sender does.
/// Gmail: Host smtp.gmail.com, Port 587, an App Password (myaccount.google.com/apppasswords).
/// </summary>
public sealed class EmailSettings
{
    public const string SectionName = "Email";

    public bool Enabled { get; set; }

    public string Host { get; set; } = "smtp.gmail.com";

    /// <summary>587 = STARTTLS (recommended), 465 = TLS from the start (set <see cref="UseSsl"/>).</summary>
    public int Port { get; set; } = 587;

    public bool UseSsl { get; set; }

    public string Username { get; set; } = string.Empty;

    /// <summary>Server secret (user-secrets / api.env); for Gmail the 16-character App Password.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Empty = <see cref="Username"/>. Gmail rewrites any other sender to the signed-in account.</summary>
    public string FromEmail { get; set; } = string.Empty;

    public string FromName { get; set; } = "StreetBiz";

    /// <summary>The web app the buttons in a mail open, without a trailing slash.</summary>
    public string FrontendBaseUrl { get; set; } = "https://www.streetbiz.id.vn";

    /// <summary>An absolute https image: mail clients cannot load anything relative.</summary>
    public string LogoUrl { get; set; } = "https://www.streetbiz.id.vn/email/streetbiz-mark.png";

    /// <summary>How long a verification code lives.</summary>
    public int CodeLifetimeMinutes { get; set; } = 10;
}
