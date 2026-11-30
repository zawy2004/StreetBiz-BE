using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.Account.Email;

/// <summary>
/// The address that receives transactional mail. <see cref="Email"/> is set only once proven;
/// <see cref="PendingEmail"/> is the address a code was last sent to, while that code is live.
/// </summary>
public sealed record AccountEmailDto(
    string? Email,
    bool Verified,
    string? PendingEmail,
    DateTime? CodeExpiresAtUtc,
    bool NotificationsEnabled);

/// <summary>Reads and changes the signed-in user's email (Infrastructure/Email/AccountEmailService).</summary>
public interface IAccountEmailService
{
    Task<AccountEmailDto> GetAsync(long userId, CancellationToken cancellationToken);

    /// <summary>Mails a 6-digit code to <paramref name="email"/>; the address is kept only once the code comes back.</summary>
    Task<AccountEmailDto> RequestCodeAsync(long userId, string email, CancellationToken cancellationToken);

    Task<AccountEmailDto> VerifyAsync(long userId, string code, CancellationToken cancellationToken);

    Task<AccountEmailDto> RemoveAsync(long userId, CancellationToken cancellationToken);

    Task<AccountEmailDto> SetNotificationsAsync(long userId, bool enabled, CancellationToken cancellationToken);
}

public static partial class AccountEmailRules
{
    public const int MaxLength = 254;

    /// <summary>Lower-cased and trimmed: the form an address is stored and compared in.</summary>
    public static string Normalize(string email) => email.Trim().ToLowerInvariant();

    /// <summary>Something@domain.tld with no spaces -- deliberately simple; the mailed code is the real check.</summary>
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]{2,}$")]
    public static partial Regex Shape();

    [GeneratedRegex(@"^\d{6}$")]
    public static partial Regex Code();
}

public static class AccountEmailMessages
{
    public const string Invalid = "Email không hợp lệ.";
    public const string CodeSent = "Đã gửi mã xác thực tới email của bạn.";
    public const string CodeFormat = "Mã xác thực gồm 6 chữ số.";
    public const string NoPendingCode = "Không có mã xác thực nào đang chờ. Hãy yêu cầu gửi mã mới.";
    public const string CodeIncorrect = "Mã xác thực không đúng.";
    public const string CodeExpired = "Mã xác thực đã hết hạn. Hãy yêu cầu gửi mã mới.";
    public const string TooManyAttempts = "Nhập sai quá nhiều lần. Hãy yêu cầu gửi mã mới.";
    public const string Cooldown = "Vui lòng chờ trước khi yêu cầu gửi mã mới.";
    public const string DeliveryFailed = "Chưa gửi được email. Vui lòng kiểm tra địa chỉ hoặc thử lại sau.";
    public const string NothingToNotify = "Hãy xác thực email trước khi bật nhận thông báo qua email.";
}

public sealed record GetAccountEmailQuery : IRequest<AccountEmailDto>;

public sealed record RequestEmailCodeCommand(string Email) : IRequest<AccountEmailDto>;

public sealed record VerifyEmailCommand(string Code) : IRequest<AccountEmailDto>;

public sealed record RemoveEmailCommand : IRequest<AccountEmailDto>;

public sealed record SetEmailNotificationsCommand(bool Enabled) : IRequest<AccountEmailDto>;

public sealed class RequestEmailCodeCommandValidator : AbstractValidator<RequestEmailCodeCommand>
{
    public RequestEmailCodeCommandValidator()
    {
        RuleFor(x => x.Email)
            .Must(e => !string.IsNullOrWhiteSpace(e)
                && e.Trim().Length <= AccountEmailRules.MaxLength
                && AccountEmailRules.Shape().IsMatch(e.Trim()))
            .WithMessage(AccountEmailMessages.Invalid);
    }
}

public sealed class VerifyEmailCommandValidator : AbstractValidator<VerifyEmailCommand>
{
    public VerifyEmailCommandValidator()
    {
        RuleFor(x => x.Code)
            .Must(c => c is not null && AccountEmailRules.Code().IsMatch(c.Trim()))
            .WithMessage(AccountEmailMessages.CodeFormat);
    }
}

internal static class SignedIn
{
    public static long UserId(ICurrentUser user) =>
        user.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);
}

public sealed class GetAccountEmailQueryHandler(ICurrentUser user, IAccountEmailService emails)
    : IRequestHandler<GetAccountEmailQuery, AccountEmailDto>
{
    public Task<AccountEmailDto> Handle(GetAccountEmailQuery request, CancellationToken cancellationToken) =>
        emails.GetAsync(SignedIn.UserId(user), cancellationToken);
}

public sealed class RequestEmailCodeCommandHandler(ICurrentUser user, IAccountEmailService emails)
    : IRequestHandler<RequestEmailCodeCommand, AccountEmailDto>
{
    public Task<AccountEmailDto> Handle(RequestEmailCodeCommand request, CancellationToken cancellationToken) =>
        emails.RequestCodeAsync(SignedIn.UserId(user), AccountEmailRules.Normalize(request.Email), cancellationToken);
}

public sealed class VerifyEmailCommandHandler(ICurrentUser user, IAccountEmailService emails)
    : IRequestHandler<VerifyEmailCommand, AccountEmailDto>
{
    public Task<AccountEmailDto> Handle(VerifyEmailCommand request, CancellationToken cancellationToken) =>
        emails.VerifyAsync(SignedIn.UserId(user), request.Code.Trim(), cancellationToken);
}

public sealed class RemoveEmailCommandHandler(ICurrentUser user, IAccountEmailService emails)
    : IRequestHandler<RemoveEmailCommand, AccountEmailDto>
{
    public Task<AccountEmailDto> Handle(RemoveEmailCommand request, CancellationToken cancellationToken) =>
        emails.RemoveAsync(SignedIn.UserId(user), cancellationToken);
}

public sealed class SetEmailNotificationsCommandHandler(ICurrentUser user, IAccountEmailService emails)
    : IRequestHandler<SetEmailNotificationsCommand, AccountEmailDto>
{
    public Task<AccountEmailDto> Handle(SetEmailNotificationsCommand request, CancellationToken cancellationToken) =>
        emails.SetNotificationsAsync(SignedIn.UserId(user), request.Enabled, cancellationToken);
}
