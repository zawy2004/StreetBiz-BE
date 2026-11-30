using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.Account.Email;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Security;

namespace StreetBiz.Infrastructure.Email;

/// <summary>
/// An address is stored on the account only after its owner types back the 6-digit code mailed to
/// it, so registration results and receipts never go to an address nobody proved they read.
/// Codes are HMAC-hashed with Otp:HashKey, like phone OTPs, and limited per account.
/// </summary>
public sealed class AccountEmailService(
    StreetBizDbContext db,
    IEmailService email,
    IDateTimeProvider clock,
    IOptions<OtpSettings> otp,
    IOptions<EmailSettings> settings) : IAccountEmailService
{
    public const int CooldownSeconds = 60;
    public const int MaxCodesPerHour = 5;

    public async Task<AccountEmailDto> GetAsync(long userId, CancellationToken cancellationToken)
    {
        var user = await User(userId, cancellationToken);
        return await Dto(user, cancellationToken);
    }

    public async Task<AccountEmailDto> RequestCodeAsync(long userId, string address, CancellationToken cancellationToken)
    {
        var user = await User(userId, cancellationToken);
        if (user.email_verified_at is not null && string.Equals(user.email, address, StringComparison.Ordinal))
        {
            return await Dto(user, cancellationToken); // already proven: nothing to do
        }

        var now = clock.UtcNow;
        var recent = await db.EmailVerifications
            .Where(v => v.user_id == userId && v.created_at > now.AddHours(-1))
            .OrderByDescending(v => v.created_at)
            .ToListAsync(cancellationToken);
        if (recent.FirstOrDefault() is { } last && last.created_at > now.AddSeconds(-CooldownSeconds))
        {
            var wait = (int)Math.Ceiling((last.created_at.AddSeconds(CooldownSeconds) - now).TotalSeconds);
            throw new TooManyRequestsException(AccountEmailMessages.Cooldown, Math.Max(wait, 1));
        }

        if (recent.Count >= MaxCodesPerHour)
        {
            var wait = (int)Math.Ceiling((recent[^1].created_at.AddHours(1) - now).TotalSeconds);
            throw new TooManyRequestsException(AccountEmailMessages.Cooldown, Math.Max(wait, 1));
        }

        // A new code retires every earlier one: only the latest mail can prove the address.
        foreach (var open in recent.Where(v => v.consumed_at is null))
        {
            open.consumed_at = now;
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var lifetime = TimeSpan.FromMinutes(Math.Max(1, settings.Value.CodeLifetimeMinutes));
        var challenge = new EmailVerification
        {
            user_id = userId,
            email = address,
            code_hash = Hash(userId, address, code),
            expires_at = now + lifetime,
            created_at = now,
        };
        db.EmailVerifications.Add(challenge);
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await email.SendTemplateAsync(EmailTemplate.EmailVerification, address, new Dictionary<string, string>
            {
                ["userName"] = string.IsNullOrWhiteSpace(user.full_name) ? "bạn" : user.full_name,
                ["code"] = code,
                ["minutes"] = ((int)lifetime.TotalMinutes).ToString(),
            }, cancellationToken);
        }
        catch (EmailDeliveryException)
        {
            // Not delivered: the code can never be typed back, so do not show it as pending.
            challenge.consumed_at = clock.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            throw new EmailDeliveryException(AccountEmailMessages.DeliveryFailed);
        }

        return await Dto(user, cancellationToken);
    }

    public async Task<AccountEmailDto> VerifyAsync(long userId, string code, CancellationToken cancellationToken)
    {
        var user = await User(userId, cancellationToken);
        var now = clock.UtcNow;
        var challenge = await db.EmailVerifications
            .Where(v => v.user_id == userId && v.consumed_at == null)
            .OrderByDescending(v => v.created_at)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new DomainRuleException(AccountEmailMessages.NoPendingCode);

        if (challenge.expires_at <= now)
        {
            throw new DomainRuleException(AccountEmailMessages.CodeExpired);
        }

        if (challenge.attempt_count >= challenge.max_attempts)
        {
            throw new DomainRuleException(AccountEmailMessages.TooManyAttempts);
        }

        if (!CryptographicOperations.FixedTimeEquals(challenge.code_hash, Hash(userId, challenge.email, code)))
        {
            challenge.attempt_count++;
            await db.SaveChangesAsync(cancellationToken);
            throw new ValidationAppException(new Dictionary<string, string[]>
            {
                ["Code"] = [challenge.attempt_count >= challenge.max_attempts
                    ? AccountEmailMessages.TooManyAttempts
                    : AccountEmailMessages.CodeIncorrect],
            });
        }

        challenge.consumed_at = now;
        user.email = challenge.email;
        user.email_verified_at = now;
        user.updated_at = now;
        await db.SaveChangesAsync(cancellationToken);
        return await Dto(user, cancellationToken);
    }

    public async Task<AccountEmailDto> RemoveAsync(long userId, CancellationToken cancellationToken)
    {
        var user = await User(userId, cancellationToken);
        var now = clock.UtcNow;
        await foreach (var open in db.EmailVerifications
                           .Where(v => v.user_id == userId && v.consumed_at == null)
                           .AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            open.consumed_at = now;
        }

        user.email = null;
        user.email_verified_at = null;
        user.updated_at = now;
        await db.SaveChangesAsync(cancellationToken);
        return await Dto(user, cancellationToken);
    }

    public async Task<AccountEmailDto> SetNotificationsAsync(long userId, bool enabled, CancellationToken cancellationToken)
    {
        var user = await User(userId, cancellationToken);
        if (enabled && user.email_verified_at is null)
        {
            throw new DomainRuleException(AccountEmailMessages.NothingToNotify);
        }

        user.email_notifications_enabled = enabled;
        user.updated_at = clock.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return await Dto(user, cancellationToken);
    }

    private async Task<UserAccount> User(long userId, CancellationToken cancellationToken) =>
        await db.UserAccounts.SingleOrDefaultAsync(u => u.user_id == userId, cancellationToken)
        ?? throw new AuthenticationException(AppMessages.SessionExpired);

    private async Task<AccountEmailDto> Dto(UserAccount user, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var pending = await db.EmailVerifications.AsNoTracking()
            .Where(v => v.user_id == user.user_id && v.consumed_at == null && v.expires_at > now)
            .OrderByDescending(v => v.created_at)
            .Select(v => new { v.email, v.expires_at })
            .FirstOrDefaultAsync(cancellationToken);

        return new AccountEmailDto(
            user.email,
            user.email_verified_at is not null,
            pending?.email,
            pending is null ? null : DateTime.SpecifyKind(pending.expires_at, DateTimeKind.Utc),
            user.email_notifications_enabled && user.email_verified_at is not null);
    }

    private byte[] Hash(long userId, string address, string code)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(otp.Value.HashKey));
        return hmac.ComputeHash(Encoding.UTF8.GetBytes($"email|{userId}|{address}|{code}"));
    }
}
