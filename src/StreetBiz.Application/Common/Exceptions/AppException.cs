namespace StreetBiz.Application.Common.Exceptions;

/// <summary>Base type for expected application errors mapped to HTTP responses.</summary>
public abstract class AppException(string message) : Exception(message)
{
    public abstract int StatusCode { get; }
    public abstract string ErrorCode { get; }
}

/// <summary>404 - a required record was not found.</summary>
public sealed class NotFoundException(string message) : AppException(message)
{
    public override int StatusCode => 404;
    public override string ErrorCode => "not_found";
}

/// <summary>409 - a uniqueness or state conflict (e.g. duplicate phone).</summary>
public sealed class ConflictException(string message) : AppException(message)
{
    public override int StatusCode => 409;
    public override string ErrorCode => "conflict";
}

/// <summary>401 - authentication failed or session invalid.</summary>
public sealed class AuthenticationException(string message) : AppException(message)
{
    public override int StatusCode => 401;
    public override string ErrorCode => "unauthorized";
}

/// <summary>403 - authenticated but not allowed (ownership/role).</summary>
public sealed class ForbiddenException(string message) : AppException(message)
{
    public override int StatusCode => 403;
    public override string ErrorCode => "forbidden";
}

/// <summary>422 - a business rule was violated (BRxx).</summary>
public sealed class DomainRuleException(string message) : AppException(message)
{
    public override int StatusCode => 422;
    public override string ErrorCode => "domain_rule";
}

/// <summary>429 - the caller must wait before retrying (e.g. OTP resend cooldown, BR-61).</summary>
public sealed class TooManyRequestsException(string message, int retryAfterSeconds) : AppException(message)
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
    public override int StatusCode => 429;
    public override string ErrorCode => "otp_cooldown";
}

/// <summary>
/// 503 - every configured AI provider failed or is out of quota. The client falls back to manual
/// entry (X01 T7) instead of showing a dead end.
/// </summary>
public sealed class AiUnavailableException(string message) : AppException(message)
{
    public override int StatusCode => 503;
    public override string ErrorCode => "ai_unavailable";
}

/// <summary>503 - the mail server did not take the message (unreachable, wrong credentials, quota).</summary>
public sealed class EmailDeliveryException(string message) : AppException(message)
{
    public override int StatusCode => 503;
    public override string ErrorCode => "email_unavailable";
}

/// <summary>503 - the SMS gateway did not take the message (down, out of credit, sender not registered).</summary>
public sealed class SmsDeliveryException(string message) : AppException(message)
{
    public override int StatusCode => 503;
    public override string ErrorCode => "sms_unavailable";
}
