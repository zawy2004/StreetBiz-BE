using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Interfaces;

public interface ICommerceRepository
{
    Task<IReadOnlyList<MarketplaceMenuItemRow>> SearchMenuItemsAsync(
        MarketplaceMenuFilter filter,
        int take,
        CancellationToken cancellationToken);

    Task<MarketplaceMenuItemRow?> GetMenuItemAsync(
        long menuItemId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MarketplaceStorefrontRow>> ListStorefrontsAsync(
        MarketplaceStorefrontFilter filter,
        int take,
        CancellationToken cancellationToken);

    Task<MarketplaceStorefrontDetailRow?> GetStorefrontAsync(
        long storefrontId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<StorefrontLocationRow>> ListStorefrontLocationsAsync(
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MarketplaceCategoryRow>> ListMarketplaceCategoriesAsync(
        CancellationToken cancellationToken);

    Task<CommerceCartRow?> GetActiveCartAsync(
        long customerUserId,
        CancellationToken cancellationToken);

    /// <summary>Every draft cart that still holds dishes, newest first (one per stall).</summary>
    Task<IReadOnlyList<CommerceCartRow>> GetActiveCartsAsync(
        long customerUserId,
        CancellationToken cancellationToken);

    Task<CartMutationResult> AddCartItemAsync(
        long customerUserId,
        long menuItemId,
        int quantity,
        string? note,
        CancellationToken cancellationToken);

    Task<CartMutationResult> UpdateCartItemAsync(
        long customerUserId,
        long menuItemId,
        int quantity,
        string? note,
        CancellationToken cancellationToken);

    Task<CartMutationResult> RemoveCartItemAsync(
        long customerUserId,
        long menuItemId,
        CancellationToken cancellationToken);

    /// <summary>Drops one stall's cart, or every cart when <paramref name="storefrontId"/> is null.</summary>
    Task ClearCartAsync(long customerUserId, long? storefrontId, CancellationToken cancellationToken);

    Task<OrderMutationResult> PlacePrepaidOrderAsync(
        long customerUserId,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<OrderMutationResult> CheckoutAsync(
        long customerUserId,
        long cartId,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task SetPaymentProviderReferenceAsync(
        long transactionId,
        string providerReference,
        CancellationToken cancellationToken);

    Task<PaymentCallbackMutationResult> ApplyPaymentCallbackAsync(
        PaymentCallbackData callback,
        CancellationToken cancellationToken);

    /// <summary>
    /// The payment window of an unpaid online order is over and its provider reported no final
    /// result: the payment is closed FAILED and the order CANCELLED (the cart is unfrozen), and the
    /// customer is told. False when the order was no longer waiting (paid, cancelled or closed in
    /// the meantime). A transfer that still arrives later is recorded and raised as surplus.
    /// </summary>
    Task<bool> ExpireUnpaidOrderAsync(long paymentTransactionId, CancellationToken cancellationToken);

    Task<OrderMutationResult> ConfirmSandboxPaymentAsync(
        long customerUserId,
        long orderId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<CommerceOrderRow>> ListCustomerOrdersAsync(
        long customerUserId,
        CancellationToken cancellationToken);

    Task<CommerceOrderRow?> GetCustomerOrderAsync(
        long customerUserId,
        long orderId,
        CancellationToken cancellationToken);

    Task<OrderMutationResult> CancelCustomerOrderAsync(
        long customerUserId,
        long orderId,
        string expectedStatus,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<CommerceOrderRow>> ListSellerOrdersAsync(
        long vendorId,
        string? status,
        CancellationToken cancellationToken);

    Task<CommerceOrderRow?> GetSellerOrderAsync(
        long vendorId,
        long orderId,
        CancellationToken cancellationToken);

    /// <summary>The vendor who sells this order, so realtime news reaches their board.</summary>
    Task<long?> GetOrderVendorIdAsync(long orderId, CancellationToken cancellationToken);

    Task<OrderMutationResult> DecideSellerOrderAsync(
        long vendorId,
        long actorUserId,
        long orderId,
        string decision,
        string? reason,
        string expectedStatus,
        CancellationToken cancellationToken);

    Task<OrderMutationResult> UpdateSellerOrderStatusAsync(
        long vendorId,
        long actorUserId,
        long orderId,
        string targetStatus,
        string expectedStatus,
        CancellationToken cancellationToken);

    /// <summary>
    /// Completes an order. <paramref name="note"/> lands in the order's status
    /// history and is shown to both sides, so every handover says how it was
    /// proved - a scan, a typed code, or a seller's written reason for neither.
    /// </summary>
    Task<OrderMutationResult> ConfirmSellerHandoverAsync(
        long vendorId,
        long actorUserId,
        long orderId,
        string expectedStatus,
        string note,
        CancellationToken cancellationToken);

    Task<CommerceSalesSummaryRow> GetSalesSummaryAsync(
        long vendorId,
        string period,
        CancellationToken cancellationToken);
}
