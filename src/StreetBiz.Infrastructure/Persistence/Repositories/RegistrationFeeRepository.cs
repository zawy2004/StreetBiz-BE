using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>Bước 4: REGISTRATION_FEE payments (settled by the finance callback, FinanceRepository).</summary>
public sealed class RegistrationFeeRepository(StreetBizDbContext db, TimeProvider clock) : IRegistrationFeeRepository
{
    public async Task<RegistrationFeeCheckoutRow> OpenCheckoutAsync(
        long registrationId, decimal amount, string idempotencyKey, CancellationToken cancellationToken)
    {
        var same = await db.PaymentTransactions.AsNoTracking()
            .SingleOrDefaultAsync(t => t.idempotency_key == idempotencyKey, cancellationToken);
        if (same is not null)
        {
            if (same.registration_id != registrationId || same.payment_purpose != PaymentPurposes.RegistrationFee)
            {
                throw new Application.Common.Exceptions.ConflictException("Mã thanh toán này đã dùng cho một khoản khác.");
            }

            return Row(same);
        }

        // The open payment for the same amount is shown again (its QR is still valid), so a reload
        // never opens a second link; one for another amount (the ward changed its fee) is closed.
        var open = await db.PaymentTransactions
            .Where(t => t.registration_id == registrationId
                && t.payment_purpose == PaymentPurposes.RegistrationFee
                && t.transaction_status == PaymentStatuses.Pending)
            .ToListAsync(cancellationToken);
        if (open.FirstOrDefault(t => t.amount == amount) is { } current)
        {
            return Row(current);
        }

        foreach (var stale in open)
        {
            stale.transaction_status = PaymentStatuses.Failed;
        }

        var payment = new PaymentTransaction
        {
            idempotency_key = idempotencyKey,
            payment_purpose = PaymentPurposes.RegistrationFee,
            registration_id = registrationId,
            provider = PaymentProviders.PayOs,
            amount = amount,
            transaction_status = PaymentStatuses.Pending,
            created_at = clock.GetUtcNow().UtcDateTime,
        };
        db.PaymentTransactions.Add(payment);
        await db.SaveChangesAsync(cancellationToken);
        return Row(payment);
    }

    public async Task AbandonAsync(long transactionId, CancellationToken cancellationToken) =>
        await db.PaymentTransactions
            .Where(t => t.transaction_id == transactionId
                && t.payment_purpose == PaymentPurposes.RegistrationFee
                && t.transaction_status == PaymentStatuses.Pending
                && t.provider_reference == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.transaction_status, PaymentStatuses.Failed), cancellationToken);

    public async Task<RegistrationFeePaymentRow?> LatestPaymentAsync(long registrationId, CancellationToken cancellationToken) =>
        await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.registration_id == registrationId && t.payment_purpose == PaymentPurposes.RegistrationFee)
            .OrderByDescending(t => t.transaction_id)
            .Select(t => new RegistrationFeePaymentRow(t.transaction_id, t.transaction_status, t.amount, t.created_at))
            .FirstOrDefaultAsync(cancellationToken);

    private static RegistrationFeeCheckoutRow Row(PaymentTransaction t) =>
        new(t.transaction_id, t.idempotency_key, t.provider, t.amount);
}
