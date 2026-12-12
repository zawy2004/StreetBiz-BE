using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;

namespace StreetBiz.Application.Features.VendorRegistration;

/// <summary>
/// Bước 4: whether a filing owes the ward's registration fee before it goes to the ward. Only a
/// NEW_REGISTRATION draft does, only when the ward charges one (WardRegistrationPolicies) and has
/// connected a payOS account to receive it; otherwise the filing goes straight to the ward (a fee,
/// if any, is then taken at the desk and recorded by the officer as before).
/// </summary>
public sealed class RegistrationFees(
    IRegistrationRulesData rules,
    IPayeeAccountRepository? payees = null,
    IRegistrationFeeRepository? payments = null)
{
    public async Task<RegistrationFeeDueDto?> DueAsync(BizRegistration registration, CancellationToken cancellationToken)
    {
        if (registration.RegistrationStatus != RegistrationStatuses.Draft
            || registration.FormOrDefault.EntryRoute != EntryRoutes.NewRegistration
            || registration.Procedure?.FeeStatus is not null)
        {
            return null;
        }

        var policy = await rules.GetPolicyAsync(registration.WardUnitId, cancellationToken);
        if (policy.RegistrationFeeAmount <= 0 || payees is null)
        {
            return null;
        }

        var payee = await payees.GetForWardRegistrationAsync(registration.WardUnitId, cancellationToken);
        if (payee is not { Active: true })
        {
            return null;
        }

        var last = payments is null ? null : await payments.LatestPaymentAsync(registration.RegistrationId, cancellationToken);
        return new RegistrationFeeDueDto(
            policy.RegistrationFeeAmount,
            payee.DisplayName,
            payee.BankName,
            payee.AccountName,
            last?.TransactionId,
            last?.Status);
    }
}
