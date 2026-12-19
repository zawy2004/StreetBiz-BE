using System.Data;
using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.Authentication.ResetPassword;

/// <summary>AUTH-06: set a new password after verified recovery; revoke all sessions.</summary>
public sealed record ResetPasswordCommand(string PhoneNumber, string Otp, string NewPassword) : IRequest<Unit>;

public sealed class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.PhoneNumber)
            .Must(p => AuthValidationRules.PhoneRegex().IsMatch(p))
            .WithMessage(AppMessages.InvalidPhone);
        RuleFor(x => x.Otp)
            .Must(o => AuthValidationRules.OtpRegex().IsMatch(o))
            .WithMessage(AppMessages.OtpFormat);
        RuleFor(x => x.NewPassword)
            .Must(p => AuthValidationRules.PasswordRegex().IsMatch(p))
            .WithMessage(AppMessages.NewPasswordPolicy);
    }
}

public sealed class ResetPasswordCommandHandler(
    IOtpService otpService,
    IUserAccountRepository userRepository,
    IPasswordHasher passwordHasher,
    ISessionRepository sessionRepository,
    ISecurityEvents securityEvents,
    IUnitOfWork unitOfWork) : IRequestHandler<ResetPasswordCommand, Unit>
{
    public async Task<Unit> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        await otpService.ConsumeAsync(request.PhoneNumber, OtpPurposes.PasswordReset, request.Otp, cancellationToken);

        // The OTP attempt is recorded above and must survive a failure below, so it stays outside
        // this transaction. The new password, the sign-outs and the notice are all-or-nothing.
        await unitOfWork.ExecuteInTransactionAsync(async transaction =>
        {
            var user = await userRepository.GetByPhoneAsync(request.PhoneNumber, cancellationToken)
                ?? throw new NotFoundException("Account not found.");

            await userRepository.UpdatePasswordHashAsync(
                user.Id, passwordHasher.Hash(request.NewPassword), cancellationToken);
            // The SMS code proved who holds the phone, so a lockout from wrong passwords ends
            // with the reset: the holder signs in with the new password at once.
            await userRepository.ClearFailedLoginsAsync(user.Id, cancellationToken);

            await sessionRepository.RevokeAllForUserAsync(user.Id, cancellationToken);
            await securityEvents.RecordAsync(
                user.Id,
                SecurityActions.PasswordReset,
                null,
                ("Mật khẩu đã được đặt lại", "Mật khẩu tài khoản của bạn vừa được đặt lại bằng mã OTP và mọi thiết bị đã bị đăng xuất. Nếu không phải bạn, hãy liên hệ hỗ trợ ngay."),
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }, IsolationLevel.ReadCommitted, cancellationToken);
        return Unit.Value;
    }
}
