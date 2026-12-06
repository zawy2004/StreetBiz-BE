namespace StreetBiz.Application.Common.Models;

public sealed record MarketplaceMenuItemRow(
    long MenuItemId,
    long StorefrontId,
    string StorefrontName,
    string ItemName,
    string? Description,
    string? ImageUrl,
    decimal UnitPrice,
    string AvailabilityStatus,
    int CategoryId,
    string CategoryName,
    bool FoodSafetyCertified = false,
    string? PriceUnit = null,
    string? ItemNameEn = null);

public sealed record CommerceCartItemRow(
    long CartItemId,
    long MenuItemId,
    string ItemName,
    string? ImageUrl,
    decimal UnitPrice,
    string AvailabilityStatus,
    int Quantity,
    string? Note);

public sealed record CommerceCartRow(
    long CartId,
    long StorefrontId,
    string StorefrontName,
    string StorefrontStatus,
    IReadOnlyList<CommerceCartItemRow> Items,
    decimal Subtotal,
    string? StorefrontAddress = null,
    long? PendingOrderId = null);

public sealed record CommerceOrderItemRow(
    long OrderItemId,
    long MenuItemId,
    string ItemName,
    decimal UnitPrice,
    int Quantity,
    string? Note);

public sealed record CommerceOrderHistoryRow(
    long HistoryId,
    string? FromStatus,
    string ToStatus,
    string? Note,
    DateTime ChangedAt);

public sealed record CommerceOrderRow(
    long OrderId,
    string OrderCode,
    long CustomerUserId,
    string CustomerName,
    long StorefrontId,
    string StorefrontName,
    string OrderStatus,
    decimal SubtotalAmount,
    decimal TotalAmount,
    string? RejectionReason,
    string? PaymentProvider,
    string? PaymentStatus,
    decimal? RefundAmount,
    string? RefundReason,
    string? RefundStatus,
    DateTime? RefundRequestedAt,
    DateTime? RefundCompletedAt,
    DateTime? PlacedAt,
    DateTime? CompletedAt,
    DateTime CreatedAt,
    IReadOnlyList<CommerceOrderItemRow> Items,
    IReadOnlyList<CommerceOrderHistoryRow> History,
    long? PaymentTransactionId = null,
    string? PaymentIdempotencyKey = null,
    decimal? PaymentAmount = null,
    string? PaymentProviderReference = null,
    string? StorefrontImageUrl = null,
    string? StorefrontAddress = null);

public sealed record PaymentCallbackData(
    string Provider,
    string? ProviderReference,
    string? IdempotencyKey,
    decimal? Amount,
    string? Status,
    string RawPayload,
    bool SignatureValid,
    /// <summary>The provider's id for this money movement (payOS's bank reference); see <see cref="PaymentCallbackOutcome.Surplus"/>.</summary>
    string? ProviderEventId = null)
{
    /// <summary>
    /// PAYOS: the receiving account whose channel sent (or answered) this report. A payment to a
    /// payee is settled only by that payee's own channel; anything else is REJECTED.
    /// </summary>
    public long? PayeeAccountId { get; init; }
}

public enum PaymentCallbackOutcome
{
    Applied,
    Duplicate,
    Unmatched,
    Rejected,

    /// <summary>
    /// Real money for a payment that is already settled or closed (a second bank transfer with
    /// the same payment code, or one that arrived after the order was cancelled). Recorded as
    /// REJECTED; nothing is applied, and someone has to refund it by hand.
    /// </summary>
    Surplus,
}

public sealed record PaymentCallbackMutationResult(
    PaymentCallbackOutcome Outcome,
    long CallbackEventId,
    long? TransactionId,
    long? OrderId,
    string? OrderStatus);

public sealed record CommerceSalesSummaryRow(
    string Period,
    DateTime FromUtc,
    DateTime ToUtc,
    int CompletedOrderCount,
    decimal GrossSales,
    decimal RefundedAmount,
    decimal NetSales,
    IReadOnlyList<CommerceOrderRow> Orders);

public enum CartMutationOutcome
{
    Updated,
    NotFound,
    MenuItemUnavailable,
    StorefrontUnavailable,
    Conflict,
    /// <summary>An order awaits payment; the cart is frozen until it is paid or cancelled.</summary>
    CheckoutPending,
    /// <summary>The line would exceed the per-item limit of 99.</summary>
    QuantityLimit,
}

public sealed record CartMutationResult(CartMutationOutcome Outcome, CommerceCartRow? Cart);

public enum OrderMutationOutcome
{
    Updated,
    NotFound,
    Conflict,
    EmptyCart,
    MenuItemUnavailable,
    StorefrontUnavailable,
    PaymentNotFound,
    PendingCheckout,
    /// <summary>The stall has a refund it has not made in time: it takes no new online order.</summary>
    RefundOverdue,
}

public sealed record OrderMutationResult(OrderMutationOutcome Outcome, CommerceOrderRow? Order);
