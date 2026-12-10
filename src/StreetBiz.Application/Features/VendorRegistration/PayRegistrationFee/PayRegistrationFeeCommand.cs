using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Finance;
using StreetBiz.Application.DTOs.Payments;
using StreetBiz.Application.Features.PayoutAccounts;

namespace StreetBiz.Application.Features.VendorRegistration.PayRegistrationFee;

/// <summary>
/// Bước 4: open (or show again) the VietQR that pays a filing's registration fee into the ward's own
/// payOS account. The payOS webhook settles it: the filing then goes to the ward (SUBMITTED).
/// </summary>
public sealed record PayRegistrationFeeCommand(long RegistrationId, string IdempotencyKey) : IRequest<FinanceCheckoutDto>;

public sealed class PayRegistrationFeeCommandValidator : AbstractValidator<PayRegistrationFeeCommand>
{
    public PayRegistrationFeeCommandValidator()
    {
        RuleFor(x => x.RegistrationId).GreaterThan(0);
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(100);
    }
}

public sealed class PayRegistrationFeeCommandHandler(
    IVendorContext vendorContext,
    RegistrationFees fees,
    IRegistrationFeeRepository payments,
    IPayeeAccountRepository payees,
    PayeeCheckouts payeeCheckouts) : IRequestHandler<PayRegistrationFeeCommand, FinanceCheckoutDto>
{
    public const string NothingDue = "Hồ sơ này không có lệ phí phải nộp trực tuyến.";

    public async Task<FinanceCheckoutDto> Handle(PayRegistrationFeeCommand request, CancellationToken cancellationToken)
    {
        var registration = await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);
        var due = await fees.DueAsync(registration, cancellationToken)
            ?? throw new DomainRuleException(NothingDue);
        var payee = await payees.GetForWardRegistrationAsync(registration.WardUnitId, cancellationToken)
            ?? throw new DomainRuleException(FinanceMessages.WardNotAcceptingTransfers);

        var checkout = await payments.OpenCheckoutAsync(
            registration.RegistrationId, due.Amount, request.IdempotencyKey.Trim(), cancellationToken);
        var gatewayRequest = new PaymentGatewayCheckoutRequest(
            registration.RegistrationId,
            $"LPHKD{registration.RegistrationId}",
            checkout.TransactionId,
            checkout.IdempotencyKey,
            checkout.Provider,
            checkout.Amount,
            PaymentPurposes.RegistrationFee);

        PaymentGatewayCheckoutResult result;
        try
        {
            result = await payeeCheckouts.OpenAsync(payee, gatewayRequest, cancellationToken);
        }
        catch
        {
            await payments.AbandonAsync(checkout.TransactionId, CancellationToken.None);
            throw;
        }

        return new FinanceCheckoutDto(
            checkout.TransactionId,
            PaymentPurposes.RegistrationFee,
            registration.RegistrationId,
            checkout.Provider,
            checkout.Amount,
            result.PaymentUrl,
            BankTransferDto.From(result.BankTransfer));
    }
}
