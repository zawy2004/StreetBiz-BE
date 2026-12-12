namespace StreetBiz.Application.Common.Interfaces;

/// <summary>A REGISTRATION_FEE payment opened (or reopened) for a filing.</summary>
public sealed record RegistrationFeeCheckoutRow(long TransactionId, string IdempotencyKey, string Provider, decimal Amount);

/// <summary>The latest REGISTRATION_FEE payment of a filing.</summary>
public sealed record RegistrationFeePaymentRow(long TransactionId, string Status, decimal Amount, DateTime CreatedAt);

/// <summary>Bước 4: the registration fee's payments (PaymentTransactions, purpose REGISTRATION_FEE).</summary>
public interface IRegistrationFeeRepository
{
    /// <summary>
    /// The filing's open PAYOS payment for <paramref name="amount"/>, or a new one. A repeated
    /// idempotency key returns the payment it opened; a payment for another amount is never reused.
    /// </summary>
    Task<RegistrationFeeCheckoutRow> OpenCheckoutAsync(
        long registrationId, decimal amount, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>Closes a payment no provider link was opened for (the link could not be created).</summary>
    Task AbandonAsync(long transactionId, CancellationToken cancellationToken);

    Task<RegistrationFeePaymentRow?> LatestPaymentAsync(long registrationId, CancellationToken cancellationToken);
}
