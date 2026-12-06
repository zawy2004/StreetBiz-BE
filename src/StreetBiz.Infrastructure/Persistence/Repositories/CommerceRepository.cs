using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.FoodSafety;
using StreetBiz.Infrastructure.Payments;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

public sealed partial class CommerceRepository(
    StreetBizDbContext db,
    TimeProvider clock) : ICommerceRepository
{
    private static readonly TimeZoneInfo BusinessTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private const string StorefrontOpen = "OPEN";
    private const string MenuAvailable = "AVAILABLE";
    private const string MenuSoldOut = "SOLD_OUT";
    private const string PaymentPurposeOrder = "ORDER";
    private const string PaymentPending = "PENDING";
    private const string PaymentSuccess = "SUCCESS";
    private const string PaymentFailed = "FAILED";
    private const string RefundPending = "PENDING";
    private const string RefundSuccess = "SUCCESS";
    private const string RefundOrderCancelled = "ORDER_CANCELLED";
    private const string RefundOrderRejected = "ORDER_REJECTED";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Now, BusinessTimeZone));

    /// <summary>
    /// A short, readable order number (<see cref="OrderCodes"/>) not used yet. Six random characters
    /// give about 730 million codes per day, so a repeat is rare; it is still checked, and the
    /// unique index on order_code stays the final guard.
    /// </summary>
    private async Task<string> NewOrderCodeAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        var code = OrderCodes.New(nowUtc);
        for (var attempt = 1; attempt < 5 && await db.Orders.AnyAsync(o => o.order_code == code, cancellationToken); attempt++)
        {
            code = OrderCodes.New(nowUtc);
        }

        return code;
    }

    private IQueryable<Storefront> EligibleStores() => db.Storefronts.Where(store =>
        store.availability_status == StorefrontOpen && store.registration.registration_status == "APPROVED"
        && store.contract.contract_status == "ACTIVE" && store.contract.start_date <= Today && store.contract.end_date >= Today
        && store.contract.vendor_id == store.registration.vendor_id
        && store.contract.application.registration_id == store.registration_id);

    public async Task<IReadOnlyList<MarketplaceMenuItemRow>> SearchMenuItemsAsync(
        MarketplaceMenuFilter filter,
        int take,
        CancellationToken cancellationToken)
    {
        filter ??= new(null, null, null, null, null, null, MarketplaceMenuSorts.Name);
        var items = MarketplaceMenuQuery();
        if (filter.Query is { } query)
        {
            var collation = TextCollation;
            items = items.Where(item => EF.Functions.Collate(item.item_name, collation).Contains(query)
                || EF.Functions.Collate(item.storefront.storefront_name, collation).Contains(query)
                || EF.Functions.Collate(item.category.category_name, collation).Contains(query));
        }

        if (filter.CategoryId is { } categoryId)
        {
            items = items.Where(item => item.category_id == categoryId);
        }

        if (filter.MinPrice is { } minPrice)
        {
            items = items.Where(item => item.unit_price >= minPrice);
        }

        if (filter.MaxPrice is { } maxPrice)
        {
            items = items.Where(item => item.unit_price <= maxPrice);
        }

        if (filter.WardId.HasValue || filter.OpenAt is not null)
        {
            var storefronts = StorefrontsWhere(filter.WardId, filter.OpenAt).Select(s => s.storefront_id);
            items = items.Where(item => storefronts.Contains(item.storefront_id));
        }

        if (filter.MinRating is { } minRating)
        {
            items = items.Where(item => RatedAtLeast(minRating).Contains(item.storefront.registration.vendor_id));
        }

        var ordered = filter.Sort switch
        {
            MarketplaceMenuSorts.PriceAsc => items.OrderBy(item => item.unit_price),
            MarketplaceMenuSorts.PriceDesc => items.OrderByDescending(item => item.unit_price),
            _ => items.OrderBy(item => item.storefront.storefront_name),
        };
        return await ProjectMarketplaceMenuItems(ordered
            .ThenBy(item => item.item_name)
            .ThenBy(item => item.menu_item_id)
            .Take(take)
        ).ToListAsync(cancellationToken);
    }

    public Task<MarketplaceMenuItemRow?> GetMenuItemAsync(
        long menuItemId,
        CancellationToken cancellationToken) =>
        ProjectMarketplaceMenuItems(
            MarketplaceMenuQuery().Where(item => item.menu_item_id == menuItemId))
        .SingleOrDefaultAsync(cancellationToken);

    public async Task<CommerceCartRow?> GetActiveCartAsync(
        long customerUserId,
        CancellationToken cancellationToken)
    {
        var cartId = await db.ShoppingCarts.AsNoTracking()
            .Where(cart => cart.customer_user_id == customerUserId
                && cart.cart_status == CartStatuses.Active)
            .OrderByDescending(cart => cart.created_at)
            .ThenByDescending(cart => cart.cart_id)
            .Select(cart => (long?)cart.cart_id)
            .FirstOrDefaultAsync(cancellationToken);
        return cartId.HasValue ? await BuildCartAsync(cartId.Value, cancellationToken) : null;
    }

    public async Task<IReadOnlyList<CommerceCartRow>> GetActiveCartsAsync(
        long customerUserId,
        CancellationToken cancellationToken)
    {
        var cartIds = await db.ShoppingCarts.AsNoTracking()
            .Where(cart => cart.customer_user_id == customerUserId
                && cart.cart_status == CartStatuses.Active
                && cart.ShoppingCartItems.Any())
            .OrderByDescending(cart => cart.created_at)
            .ThenByDescending(cart => cart.cart_id)
            .Select(cart => cart.cart_id)
            .ToListAsync(cancellationToken);
        var carts = new List<CommerceCartRow>(cartIds.Count);
        foreach (var cartId in cartIds)
        {
            if (await BuildCartAsync(cartId, cancellationToken) is { } row)
            {
                carts.Add(row);
            }
        }

        return carts;
    }

    public async Task<CartMutationResult> AddCartItemAsync(
        long customerUserId,
        long menuItemId,
        int quantity,
        string? note,
        CancellationToken cancellationToken)
    {
        var result = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var menuItem = await db.MenuItems.AsNoTracking()
                .Where(item => item.menu_item_id == menuItemId)
                .Select(item => new
                {
                    item.menu_item_id,
                    item.storefront_id,
                    item.availability_status,
                    StorefrontStatus = item.storefront.availability_status,
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (menuItem is null)
            {
                return (CartMutationOutcome.NotFound, (long?)null);
            }

            if (menuItem.availability_status != MenuAvailable
                || !await db.MenuItems.Where(item => item.menu_item_id == menuItemId)
                    .Where(FoodSafetyCoverage.Sellable(Today)).AnyAsync(cancellationToken))
            {
                return (CartMutationOutcome.MenuItemUnavailable, (long?)null);
            }

            if (menuItem.StorefrontStatus != StorefrontOpen || !await EligibleStores().AnyAsync(x => x.storefront_id == menuItem.storefront_id, cancellationToken))
            {
                return (CartMutationOutcome.StorefrontUnavailable, (long?)null);
            }

            // Each stall keeps its own draft cart; only an unpaid order at this stall freezes it.
            if (await HasPendingCheckoutAsync(customerUserId, menuItem.storefront_id, cancellationToken))
            {
                return (CartMutationOutcome.CheckoutPending, (long?)null);
            }

            var cart = await db.ShoppingCarts.SingleOrDefaultAsync(
                item => item.customer_user_id == customerUserId
                    && item.storefront_id == menuItem.storefront_id
                    && item.cart_status == CartStatuses.Active,
                cancellationToken);
            if (cart is null)
            {
                cart = new ShoppingCart
                {
                    customer_user_id = customerUserId,
                    storefront_id = menuItem.storefront_id,
                    cart_status = CartStatuses.Active,
                    created_at = Now,
                };
                db.ShoppingCarts.Add(cart);
                await db.SaveChangesAsync(cancellationToken);
            }

            var item = await db.ShoppingCartItems.SingleOrDefaultAsync(
                row => row.cart_id == cart.cart_id && row.menu_item_id == menuItemId,
                cancellationToken);
            if (item is null)
            {
                db.ShoppingCartItems.Add(new ShoppingCartItem
                {
                    cart_id = cart.cart_id,
                    menu_item_id = menuItemId,
                    quantity = quantity,
                    note = note,
                });
            }
            else
            {
                if (item.quantity + quantity > 99)
                {
                    return (CartMutationOutcome.QuantityLimit, (long?)null);
                }

                item.quantity += quantity;
                item.note = note ?? item.note;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (CartMutationOutcome.Updated, (long?)cart.cart_id);
        }, IsolationLevel.Serializable, cancellationToken);

        var cartRow = result.Item1 == CartMutationOutcome.Updated && result.Item2.HasValue
            ? await BuildCartAsync(result.Item2.Value, cancellationToken)
            : null;
        return new CartMutationResult(result.Item1, cartRow);
    }

    public async Task<CartMutationResult> UpdateCartItemAsync(
        long customerUserId,
        long menuItemId,
        int quantity,
        string? note,
        CancellationToken cancellationToken)
    {
        var item = await db.ShoppingCartItems
            .Include(row => row.cart)
            .SingleOrDefaultAsync(row => row.menu_item_id == menuItemId
                && row.cart.customer_user_id == customerUserId
                && row.cart.cart_status == CartStatuses.Active,
                cancellationToken);
        if (item is null)
        {
            return new CartMutationResult(CartMutationOutcome.NotFound, null);
        }

        if (await HasPendingCheckoutAsync(customerUserId, item.cart.storefront_id, cancellationToken))
        {
            return new CartMutationResult(CartMutationOutcome.CheckoutPending, null);
        }

        item.quantity = quantity;
        item.note = note;
        await db.SaveChangesAsync(cancellationToken);
        return new CartMutationResult(
            CartMutationOutcome.Updated,
            await BuildCartAsync(item.cart_id, cancellationToken));
    }

    public async Task<CartMutationResult> RemoveCartItemAsync(
        long customerUserId,
        long menuItemId,
        CancellationToken cancellationToken)
    {
        var result = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var item = await db.ShoppingCartItems
                .Include(row => row.cart)
                .SingleOrDefaultAsync(row => row.menu_item_id == menuItemId
                    && row.cart.customer_user_id == customerUserId
                    && row.cart.cart_status == CartStatuses.Active,
                    cancellationToken);
            if (item is null)
            {
                return (CartMutationOutcome.NotFound, (long?)null);
            }

            if (await HasPendingCheckoutAsync(customerUserId, item.cart.storefront_id, cancellationToken))
            {
                return (CartMutationOutcome.CheckoutPending, (long?)null);
            }

            var cartId = item.cart_id;
            db.ShoppingCartItems.Remove(item);
            await db.SaveChangesAsync(cancellationToken);
            if (!await db.ShoppingCartItems.AnyAsync(
                    row => row.cart_id == cartId, cancellationToken))
            {
                item.cart.cart_status = CartStatuses.Abandoned;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (CartMutationOutcome.Updated, (long?)null);
            }

            await transaction.CommitAsync(cancellationToken);
            return (CartMutationOutcome.Updated, (long?)cartId);
        }, IsolationLevel.Serializable, cancellationToken);

        return new CartMutationResult(
            result.Item1,
            result.Item2.HasValue
                ? await BuildCartAsync(result.Item2.Value, cancellationToken)
                : null);
    }

    public async Task ClearCartAsync(
        long customerUserId,
        long? storefrontId,
        CancellationToken cancellationToken)
    {
        // One stall named: only that stall's cart goes, and only its own unpaid order blocks it.
        if (await HasPendingCheckoutAsync(customerUserId, storefrontId, cancellationToken))
        {
            throw new ConflictException(CommerceMessages.CheckoutAlreadyPending);
        }

        var carts = await db.ShoppingCarts
            .Where(cart => cart.customer_user_id == customerUserId
                && cart.cart_status == CartStatuses.Active
                && (!storefrontId.HasValue || cart.storefront_id == storefrontId.Value))
            .ToListAsync(cancellationToken);
        foreach (var cart in carts)
        {
            cart.cart_status = CartStatuses.Abandoned;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<OrderMutationResult> PlacePrepaidOrderAsync(
        long customerUserId,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        await CreatePrepaidOrderAsync(
            customerUserId, null, provider, idempotencyKey, cancellationToken);

    public async Task<OrderMutationResult> CheckoutAsync(
        long customerUserId,
        long cartId,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        await CreatePrepaidOrderAsync(
            customerUserId, cartId, provider, idempotencyKey, cancellationToken);

    private async Task<OrderMutationResult> CreatePrepaidOrderAsync(
        long customerUserId,
        long? requestedCartId,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var existing = await db.PaymentTransactions.AsNoTracking()
                .Where(payment => payment.idempotency_key == idempotencyKey)
                .Select(payment => new
                {
                    payment.order_id,
                    payment.provider,
                    CustomerUserId = payment.order != null
                        ? payment.order.customer_user_id
                        : (long?)null,
                    StorefrontId = payment.order != null
                        ? payment.order.storefront_id
                        : (long?)null,
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (existing is not null)
            {
                var sameCart = !requestedCartId.HasValue
                    || await db.ShoppingCarts.AnyAsync(cart =>
                        cart.cart_id == requestedCartId.Value
                        && cart.customer_user_id == customerUserId
                        && cart.storefront_id == existing.StorefrontId,
                        cancellationToken);
                if (existing.order_id.HasValue
                    && existing.CustomerUserId == customerUserId
                    && existing.provider == provider
                    && sameCart)
                {
                    return (OrderMutationOutcome.Updated, existing.order_id);
                }

                return (OrderMutationOutcome.Conflict, (long?)null);
            }

            var cart = await db.ShoppingCarts
                .Include(row => row.storefront)
                    .ThenInclude(storefront => storefront.registration)
                .Include(row => row.ShoppingCartItems)
                    .ThenInclude(row => row.menu_item)
                .Where(row => row.customer_user_id == customerUserId
                    && row.cart_status == CartStatuses.Active
                    && (!requestedCartId.HasValue || row.cart_id == requestedCartId.Value))
                .OrderByDescending(row => row.created_at)
                .ThenByDescending(row => row.cart_id)
                .FirstOrDefaultAsync(cancellationToken);
            if (cart is null || cart.ShoppingCartItems.Count == 0)
            {
                return (OrderMutationOutcome.EmptyCart, (long?)null);
            }

            // Checked after the idempotency branch above, so retrying the same request
            // still returns its order. A different key while this stall's checkout is unpaid
            // would otherwise bill the same still-active cart twice. Another stall's unpaid
            // order does not matter: every stall has its own cart.
            if (await HasPendingCheckoutAsync(customerUserId, cart.storefront_id, cancellationToken))
            {
                return (OrderMutationOutcome.PendingCheckout, (long?)null);
            }

            if (!await EligibleStores().AnyAsync(x => x.storefront_id == cart.storefront_id, cancellationToken))
            {
                return (OrderMutationOutcome.StorefrontUnavailable, (long?)null);
            }

            // A stall that owes a customer a refund past its deadline takes no new online order.
            if (await OrderRefundRepository.OverdueRefunds(db, Now)
                    .AnyAsync(refund => refund.order.storefront_id == cart.storefront_id, cancellationToken))
            {
                return (OrderMutationOutcome.RefundOverdue, (long?)null);
            }

            if (cart.ShoppingCartItems.Any(item =>
                    item.menu_item.storefront_id != cart.storefront_id
                    || item.menu_item.availability_status != MenuAvailable))
            {
                return (OrderMutationOutcome.MenuItemUnavailable, (long?)null);
            }

            // A dish whose ATTP certificate lapsed after it went into the cart is off sale.
            var cartItemIds = cart.ShoppingCartItems.Select(item => item.menu_item_id).Distinct().ToArray();
            var sellableCount = await db.MenuItems
                .Where(item => cartItemIds.Contains(item.menu_item_id))
                .Where(FoodSafetyCoverage.Sellable(Today))
                .CountAsync(cancellationToken);
            if (sellableCount != cartItemIds.Length)
            {
                return (OrderMutationOutcome.MenuItemUnavailable, (long?)null);
            }

            var subtotal = cart.ShoppingCartItems.Sum(item =>
                item.menu_item.unit_price * item.quantity);
            var now = Now;
            var order = new Order
            {
                order_code = await NewOrderCodeAsync(now, cancellationToken),
                customer_user_id = customerUserId,
                storefront_id = cart.storefront_id,
                storefront_address_snapshot = cart.storefront.registration.declared_address,
                order_status = OrderStatuses.PendingPayment,
                subtotal_amount = subtotal,
                total_amount = subtotal,
                created_at = now,
            };
            foreach (var item in cart.ShoppingCartItems)
            {
                order.OrderItems.Add(new OrderItem
                {
                    menu_item_id = item.menu_item_id,
                    item_name_snapshot = item.menu_item.item_name,
                    unit_price_snapshot = item.menu_item.unit_price,
                    quantity = item.quantity,
                    note = item.note,
                });
            }

            order.OrderStatusHistories.Add(new OrderStatusHistory
            {
                from_status = null,
                to_status = OrderStatuses.PendingPayment,
                changed_by = customerUserId,
                changed_at = now,
            });
            order.PaymentTransactions.Add(new PaymentTransaction
            {
                idempotency_key = idempotencyKey,
                payment_purpose = PaymentPurposeOrder,
                provider = provider,
                amount = subtotal,
                transaction_status = PaymentPending,
                created_at = now,
            });
            db.Orders.Add(order);
            await db.SaveChangesAsync(cancellationToken);
            Audit(customerUserId, "ORD_PREPAID_CREATE", "Order", order.order_id,
                new { provider, idempotencyKey, subtotal });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (OrderMutationOutcome.Updated, (long?)order.order_id);
        }, IsolationLevel.Serializable, cancellationToken);

        return await BuildOrderResultAsync(result, cancellationToken);
    }

    public async Task SetPaymentProviderReferenceAsync(
        long transactionId,
        string providerReference,
        CancellationToken cancellationToken)
    {
        // The latest attempt's reference wins. MoMo gives every create call a fresh orderId (it refuses
        // one it has seen), so a replay of the same Idempotency-Key -- a retried request, or two tabs
        // sending it at once -- comes back with a new reference. Refusing it answered the customer with
        // a 500 for an order that exists. The callback of an earlier attempt still finds this payment
        // by the Idempotency-Key it carries (ApplyPaymentCallbackAsync), as fee payments already do.
        var payment = await db.PaymentTransactions.SingleAsync(
            row => row.transaction_id == transactionId, cancellationToken);
        if (!string.Equals(payment.provider_reference, providerReference, StringComparison.Ordinal))
        {
            payment.provider_reference = providerReference;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<PaymentCallbackMutationResult> ApplyPaymentCallbackAsync(
        PaymentCallbackData callback,
        CancellationToken cancellationToken)
    {
        return await db.ExecuteInTransactionAsync(async transaction =>
        {
            PaymentTransaction? payment = null;
            if (!string.IsNullOrWhiteSpace(callback.ProviderReference))
            {
                payment = await db.PaymentTransactions
                    .Include(row => row.order)
                    .SingleOrDefaultAsync(row =>
                        row.provider_reference == callback.ProviderReference,
                        cancellationToken);
            }

            if (payment is null && !string.IsNullOrWhiteSpace(callback.IdempotencyKey))
            {
                payment = await db.PaymentTransactions
                    .Include(row => row.order)
                    .SingleOrDefaultAsync(row =>
                        row.idempotency_key == callback.IdempotencyKey,
                        cancellationToken);
            }

            var callbackEvent = new PaymentCallbackEvent
            {
                provider = callback.Provider,
                provider_reference = callback.ProviderReference,
                transaction_id = payment?.transaction_id,
                raw_payload = callback.RawPayload,
                signature_valid = callback.SignatureValid,
                processing_result = "REJECTED",
                received_at = Now,
            };
            db.PaymentCallbackEvents.Add(callbackEvent);

            async Task<PaymentCallbackMutationResult> Finish(
                PaymentCallbackOutcome outcome,
                string databaseResult)
            {
                callbackEvent.processing_result = databaseResult;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new PaymentCallbackMutationResult(
                    outcome,
                    callbackEvent.callback_event_id,
                    payment?.transaction_id,
                    payment?.order_id,
                    payment?.order?.order_status);
            }

            if (!callback.SignatureValid)
            {
                return await Finish(PaymentCallbackOutcome.Rejected, "REJECTED");
            }

            if (payment is null)
            {
                return await Finish(PaymentCallbackOutcome.Unmatched, "UNMATCHED");
            }

            var normalizedStatus = callback.Status?.Trim().ToUpperInvariant();
            if (!string.Equals(payment.provider, callback.Provider, StringComparison.Ordinal)
                || callback.Amount != payment.amount
                || normalizedStatus is not (PaymentSuccess or PaymentFailed)
                || payment.order is null)
            {
                return await Finish(PaymentCallbackOutcome.Rejected, "REJECTED");
            }

            // PAYOS: only the receiving account the transaction pays into may settle it, so a webhook
            // (or a status answer) from any other channel is refused, whatever it reports.
            if (!ProviderTransfers.FromItsPayee(payment.payee_account_id, callback))
            {
                return await Finish(PaymentCallbackOutcome.Rejected, "REJECTED");
            }

            // A bank transfer that arrives for a settled or cancelled order is real money that
            // cannot be applied: recorded as REJECTED and raised as surplus for a manual refund.
            if (payment.transaction_status is PaymentSuccess or PaymentFailed)
            {
                return await db.IsNewTransferAsync(payment.transaction_id, callback, cancellationToken)
                    ? await Finish(PaymentCallbackOutcome.Surplus, "REJECTED")
                    : await Finish(PaymentCallbackOutcome.Duplicate, "DUPLICATE");
            }

            var order = payment.order;
            if (order.order_status != OrderStatuses.PendingPayment)
            {
                return await db.IsNewTransferAsync(payment.transaction_id, callback, cancellationToken)
                    ? await Finish(PaymentCallbackOutcome.Surplus, "REJECTED")
                    : await Finish(PaymentCallbackOutcome.Rejected, "REJECTED");
            }

            var now = Now;
            payment.provider_reference ??= callback.ProviderReference;
            payment.callback_received_at = now;
            payment.transaction_status = normalizedStatus;
            if (normalizedStatus == PaymentSuccess)
            {
                Transition(order, OrderStatuses.Placed, null, "Payment callback confirmed.", now);
                order.placed_at = now;
                var carts = await db.ShoppingCarts.Where(cart =>
                    cart.customer_user_id == order.customer_user_id
                    && cart.storefront_id == order.storefront_id
                    && cart.cart_status == CartStatuses.Active).ToListAsync(cancellationToken);
                foreach (var cart in carts)
                {
                    cart.cart_status = CartStatuses.CheckedOut;
                }

                var vendorUserId = await StorefrontVendorUserIdAsync(
                    order.storefront_id, cancellationToken);
                Notify(order.customer_user_id, "ORDER", "Thanh toán thành công",
                    $"Đơn {order.order_code} đã được ghi nhận.", "ORDER", order.order_id);
                Notify(vendorUserId, "ORDER", "Có đơn hàng mới",
                    $"Đơn {order.order_code} đã thanh toán và đang chờ xác nhận.",
                    "ORDER", order.order_id);
            }
            else
            {
                Transition(order, OrderStatuses.Cancelled, null, "Payment failed.", now);
                order.completed_at = now;
                Notify(order.customer_user_id, "ORDER", "Thanh toán thất bại",
                    $"Đơn {order.order_code} đã bị huỷ; giỏ hàng vẫn còn hiệu lực.",
                    "ORDER", order.order_id);
            }

            return await Finish(PaymentCallbackOutcome.Applied, "APPLIED");
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<bool> ExpireUnpaidOrderAsync(long paymentTransactionId, CancellationToken cancellationToken)
    {
        return await db.ExecuteInTransactionAsync(async transaction =>
        {
            var payment = await db.PaymentTransactions
                .Include(row => row.order)
                .SingleOrDefaultAsync(row => row.transaction_id == paymentTransactionId, cancellationToken);
            var order = payment?.order;
            if (payment is null
                || order is null
                || payment.payment_purpose != PaymentPurposeOrder
                || payment.transaction_status != PaymentPending
                || order.order_status != OrderStatuses.PendingPayment)
            {
                return false;
            }

            var now = Now;
            payment.transaction_status = PaymentFailed;
            Transition(order, OrderStatuses.Cancelled, null, "Payment window expired.", now);
            order.completed_at = now;
            Notify(order.customer_user_id, "ORDER", "Đơn hàng đã hết hạn thanh toán",
                $"Đơn {order.order_code} đã bị huỷ vì chưa nhận được thanh toán; giỏ hàng vẫn còn hiệu lực.",
                "ORDER", order.order_id);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<OrderMutationResult> ConfirmSandboxPaymentAsync(
        long customerUserId,
        long orderId,
        CancellationToken cancellationToken)
    {
        var result = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var order = await db.Orders.SingleOrDefaultAsync(
                row => row.order_id == orderId && row.customer_user_id == customerUserId,
                cancellationToken);
            if (order is null)
            {
                return OrderMutationOutcome.NotFound;
            }

            var payment = await db.PaymentTransactions
                .Where(row => row.order_id == orderId && row.payment_purpose == PaymentPurposeOrder)
                .OrderByDescending(row => row.created_at)
                .ThenByDescending(row => row.transaction_id)
                .FirstOrDefaultAsync(cancellationToken);
            if (payment is null)
            {
                return OrderMutationOutcome.PaymentNotFound;
            }

            if (payment.transaction_status == PaymentSuccess
                && payment.provider_reference != null && payment.provider_reference.StartsWith("SANDBOX-"))
            {
                await transaction.CommitAsync(cancellationToken);
                return OrderMutationOutcome.Updated;
            }

            if ((payment.transaction_status != PaymentPending && payment.transaction_status != PaymentFailed)
                || (payment.provider_reference != null && !payment.provider_reference.StartsWith("SANDBOX-"))
                || order.order_status != OrderStatuses.PendingPayment)
            {
                return OrderMutationOutcome.Conflict;
            }

            if (!await EligibleStores().AnyAsync(x => x.storefront_id == order.storefront_id, cancellationToken))
                return OrderMutationOutcome.StorefrontUnavailable;

            var now = Now;
            payment.transaction_status = PaymentSuccess;
            payment.provider_reference = $"SANDBOX-{payment.provider}-{payment.transaction_id}";
            payment.callback_received_at = now;
            Transition(order, OrderStatuses.Placed, null, "Sandbox payment callback confirmed.", now);
            order.placed_at = now;
            var carts = await db.ShoppingCarts.Where(cart =>
                cart.customer_user_id == order.customer_user_id
                && cart.storefront_id == order.storefront_id
                && cart.cart_status == CartStatuses.Active).ToListAsync(cancellationToken);
            foreach (var cart in carts)
            {
                cart.cart_status = CartStatuses.CheckedOut;
            }
            var vendorUserId = await StorefrontVendorUserIdAsync(
                order.storefront_id, cancellationToken);
            Notify(order.customer_user_id, "ORDER", "Thanh toán thành công",
                $"Đơn {order.order_code} đã được ghi nhận.", "ORDER", orderId);
            Notify(vendorUserId, "ORDER", "Có đơn hàng mới",
                $"Đơn {order.order_code} đã thanh toán và đang chờ xác nhận.", "ORDER", orderId);
            Audit(customerUserId, "ORD_PAYMENT_SANDBOX_SUCCESS", "Order", orderId,
                new { payment.transaction_id, payment.provider });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OrderMutationOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return result == OrderMutationOutcome.Updated
            ? new OrderMutationResult(result, await GetCustomerOrderAsync(
                customerUserId, orderId, cancellationToken))
            : new OrderMutationResult(result, null);
    }

    public async Task<IReadOnlyList<CommerceOrderRow>> ListCustomerOrdersAsync(
        long customerUserId,
        CancellationToken cancellationToken) =>
        await BuildOrdersAsync(
            db.Orders.AsNoTracking().Where(order => order.customer_user_id == customerUserId),
            cancellationToken);

    public async Task<CommerceOrderRow?> GetCustomerOrderAsync(
        long customerUserId,
        long orderId,
        CancellationToken cancellationToken) =>
        (await BuildOrdersAsync(
            db.Orders.AsNoTracking().Where(order => order.order_id == orderId
                && order.customer_user_id == customerUserId),
            cancellationToken)).SingleOrDefault();

    public async Task<OrderMutationResult> CancelCustomerOrderAsync(
        long customerUserId,
        long orderId,
        string expectedStatus,
        CancellationToken cancellationToken)
    {
        var result = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var order = await db.Orders.SingleOrDefaultAsync(
                row => row.order_id == orderId && row.customer_user_id == customerUserId,
                cancellationToken);
            if (order is null)
            {
                return OrderMutationOutcome.NotFound;
            }

            if (order.order_status != expectedStatus
                || order.order_status is not (OrderStatuses.PendingPayment or OrderStatuses.Placed))
            {
                return OrderMutationOutcome.Conflict;
            }

            if (order.order_status == OrderStatuses.Placed
                && !await AddFullRefundAsync(order, RefundOrderCancelled, cancellationToken))
            {
                return OrderMutationOutcome.PaymentNotFound;
            }

            if (order.order_status == OrderStatuses.PendingPayment)
            {
                var payments = await db.PaymentTransactions
                    .Where(payment => payment.order_id == orderId
                        && payment.transaction_status == PaymentPending)
                    .ToListAsync(cancellationToken);
                foreach (var payment in payments)
                {
                    payment.transaction_status = PaymentFailed;
                }
            }

            var previousStatus = order.order_status;
            var now = Now;
            Transition(order, OrderStatuses.Cancelled, customerUserId, "Cancelled by customer.", now);
            order.completed_at = now;
            Notify(order.customer_user_id, "ORDER", "Đơn hàng đã huỷ",
                previousStatus == OrderStatuses.Placed
                    ? $"Đơn {order.order_code} đã được huỷ; yêu cầu hoàn tiền đang được xử lý."
                    : $"Đơn {order.order_code} đã được huỷ.",
                "ORDER", orderId);
            if (previousStatus == OrderStatuses.Placed)
            {
                var vendorUserId = await StorefrontVendorUserIdAsync(
                    order.storefront_id, cancellationToken);
                Notify(vendorUserId, "ORDER", "Đơn hàng đã bị huỷ",
                    $"Khách hàng đã huỷ đơn {order.order_code}.", "ORDER", orderId);
            }
            Audit(customerUserId, "ORD_CANCEL", "Order", orderId, new { expectedStatus });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OrderMutationOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return result == OrderMutationOutcome.Updated
            ? new OrderMutationResult(result, await GetCustomerOrderAsync(
                customerUserId, orderId, cancellationToken))
            : new OrderMutationResult(result, null);
    }

    public async Task<IReadOnlyList<CommerceOrderRow>> ListSellerOrdersAsync(
        long vendorId,
        string? status,
        CancellationToken cancellationToken)
    {
        var query = db.Orders.AsNoTracking()
            .Where(order => order.storefront.registration.vendor_id == vendorId
                && order.order_status != OrderStatuses.PendingPayment
                && order.OrderStatusHistories.Any(history =>
                    history.to_status == OrderStatuses.Placed));
        if (status is not null)
        {
            query = query.Where(order => order.order_status == status);
        }

        return await BuildOrdersAsync(query, cancellationToken);
    }

    public Task<long?> GetOrderVendorIdAsync(long orderId, CancellationToken cancellationToken) =>
        db.Orders.AsNoTracking()
            .Where(order => order.order_id == orderId)
            .Select(order => (long?)order.storefront.registration.vendor_id)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<CommerceOrderRow?> GetSellerOrderAsync(
        long vendorId,
        long orderId,
        CancellationToken cancellationToken) =>
        (await BuildOrdersAsync(
            db.Orders.AsNoTracking().Where(order => order.order_id == orderId
                && order.storefront.registration.vendor_id == vendorId
                && order.order_status != OrderStatuses.PendingPayment
                && order.OrderStatusHistories.Any(history =>
                    history.to_status == OrderStatuses.Placed)),
            cancellationToken)).SingleOrDefault();

    public async Task<OrderMutationResult> DecideSellerOrderAsync(
        long vendorId,
        long actorUserId,
        long orderId,
        string decision,
        string? reason,
        string expectedStatus,
        CancellationToken cancellationToken)
    {
        var result = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var order = await OwnedSellerOrderAsync(vendorId, orderId, cancellationToken);
            if (order is null)
            {
                return OrderMutationOutcome.NotFound;
            }

            if (order.order_status != expectedStatus || order.order_status != OrderStatuses.Placed)
            {
                return OrderMutationOutcome.Conflict;
            }

            var now = Now;
            if (decision == SellerOrderDecisions.Reject)
            {
                if (!await AddFullRefundAsync(order, RefundOrderRejected, cancellationToken))
                {
                    return OrderMutationOutcome.PaymentNotFound;
                }

                order.rejection_reason = reason;
                order.completed_at = now;
                Transition(order, OrderStatuses.Rejected, actorUserId, reason, now);
            }
            else
            {
                Transition(order, OrderStatuses.Accepted, actorUserId, null, now);
            }

            Notify(order.customer_user_id, "ORDER", "Trạng thái đơn hàng",
                decision == SellerOrderDecisions.Reject
                    ? $"Đơn {order.order_code} bị từ chối; yêu cầu hoàn tiền đang được xử lý."
                    : $"Đơn {order.order_code} đã được người bán nhận.",
                "ORDER", orderId);
            Audit(actorUserId, $"SORD_{decision}", "Order", orderId,
                new { expectedStatus, reason });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OrderMutationOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return result == OrderMutationOutcome.Updated
            ? new OrderMutationResult(result, await GetSellerOrderAsync(
                vendorId, orderId, cancellationToken))
            : new OrderMutationResult(result, null);
    }

    public async Task<OrderMutationResult> UpdateSellerOrderStatusAsync(
        long vendorId,
        long actorUserId,
        long orderId,
        string targetStatus,
        string expectedStatus,
        CancellationToken cancellationToken)
    {
        var validTransition = expectedStatus == OrderStatuses.Accepted
            && targetStatus == OrderStatuses.Preparing
            || expectedStatus == OrderStatuses.Preparing
            && targetStatus == OrderStatuses.ReadyForPickup;
        if (!validTransition)
        {
            return new OrderMutationResult(OrderMutationOutcome.Conflict, null);
        }

        var outcome = await TransitionSellerOrderAsync(
            vendorId,
            actorUserId,
            orderId,
            expectedStatus,
            targetStatus,
            targetStatus == OrderStatuses.ReadyForPickup
                ? "Đơn hàng đã sẵn sàng để nhận."
                : "Người bán đang chuẩn bị đơn hàng.",
            cancellationToken);
        return outcome == OrderMutationOutcome.Updated
            ? new OrderMutationResult(outcome, await GetSellerOrderAsync(
                vendorId, orderId, cancellationToken))
            : new OrderMutationResult(outcome, null);
    }

    public Task<OrderMutationResult> ConfirmSellerHandoverAsync(
        long vendorId,
        long actorUserId,
        long orderId,
        string expectedStatus,
        string note,
        CancellationToken cancellationToken) =>
        CompleteOrderAsync(actorUserId, vendorId, orderId, expectedStatus, note, cancellationToken);

    public async Task<CommerceSalesSummaryRow> GetSalesSummaryAsync(
        long vendorId,
        string period,
        CancellationToken cancellationToken)
    {
        var window = SalesPeriodWindowCalculator.Calculate(
            period,
            clock.GetUtcNow(),
            BusinessTimeZone);
        var orders = await BuildOrdersAsync(
            db.Orders.AsNoTracking().Where(order =>
                order.storefront.registration.vendor_id == vendorId
                && order.order_status == OrderStatuses.Completed
                && order.completed_at >= window.FromUtc
                && order.completed_at <= window.ToUtc),
            cancellationToken);
        var grossSales = orders.Sum(order => order.TotalAmount);
        var completedOrderIds = orders.Select(order => order.OrderId).ToArray();
        var refundedAmount = completedOrderIds.Length == 0
            ? 0
            : await db.RefundTransactions.AsNoTracking()
                .Where(refund => completedOrderIds.Contains(refund.order_id)
                    && refund.refund_status == RefundSuccess)
                .SumAsync(refund => (decimal?)refund.amount, cancellationToken) ?? 0;
        return new CommerceSalesSummaryRow(
            period,
            window.FromUtc,
            window.ToUtc,
            orders.Count,
            grossSales,
            refundedAmount,
            grossSales - refundedAmount,
            orders);
    }

    // Discovery reads start from PublicStorefronts() (see CommerceRepository.Discovery.cs) so the
    // storefront list, its counts and this search can never disagree about what is visible. The
    // in-term and vendor/registration consistency checks that EligibleStores() adds belong to the
    // write paths (cart, checkout, menu edits), which call it directly.
    public IQueryable<MenuItem> SellableMenuItems() => MarketplaceMenuQuery();

    private IQueryable<MenuItem> MarketplaceMenuQuery() =>
        PublicStorefronts()
            .SelectMany(storefront => storefront.MenuItems)
            .Where(item => item.availability_status == MenuAvailable
                || item.availability_status == MenuSoldOut)
            .Where(FoodSafetyCoverage.Sellable(Today));

    private IQueryable<MarketplaceMenuItemRow> ProjectMarketplaceMenuItems(
        IQueryable<MenuItem> items)
    {
        var today = Today;
        return items.Select(item => new MarketplaceMenuItemRow(
                item.menu_item_id,
                item.storefront_id,
                item.storefront.storefront_name,
                item.item_name,
                item.description,
                item.image_url,
                item.unit_price,
                item.availability_status,
                item.category_id,
                item.category.category_name,
                item.FoodSafetyApplicationItems.Any(covered =>
                    covered.application.application_status == FoodSafetyStatuses.Approved
                    && covered.application.expires_on >= today),
                item.price_unit,
                item.item_name_en));
    }

    private async Task<CommerceCartRow?> BuildCartAsync(
        long cartId,
        CancellationToken cancellationToken)
    {
        var header = await db.ShoppingCarts.AsNoTracking()
            .Where(cart => cart.cart_id == cartId && cart.cart_status == CartStatuses.Active)
            .Select(cart => new
            {
                cart.cart_id,
                cart.customer_user_id,
                cart.storefront_id,
                cart.storefront.storefront_name,
                StorefrontAddress = cart.storefront.registration.declared_address,
                StorefrontStatus = cart.storefront.availability_status,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (header is null)
        {
            return null;
        }

        var items = await db.ShoppingCartItems.AsNoTracking()
            .Where(item => item.cart_id == cartId)
            .OrderBy(item => item.cart_item_id)
            .Select(item => new CommerceCartItemRow(
                item.cart_item_id,
                item.menu_item_id,
                item.menu_item.item_name,
                item.menu_item.image_url,
                item.menu_item.unit_price,
                item.menu_item.availability_status,
                item.quantity,
                item.note))
            .ToListAsync(cancellationToken);
        return new CommerceCartRow(
            header.cart_id,
            header.storefront_id,
            header.storefront_name,
            await EligibleStores().AnyAsync(x => x.storefront_id == header.storefront_id, cancellationToken) ? header.StorefrontStatus : "CLOSED",
            items,
            items.Sum(item => item.UnitPrice * item.Quantity),
            header.StorefrontAddress,
            await PendingCheckoutOrderIdAsync(header.customer_user_id, header.storefront_id, cancellationToken));
    }

    private async Task<IReadOnlyList<CommerceOrderRow>> BuildOrdersAsync(
        IQueryable<Order> query,
        CancellationToken cancellationToken)
    {
        var headers = await query
            .OrderByDescending(order => order.created_at)
            .ThenByDescending(order => order.order_id)
            .Select(order => new OrderHeader(
                order.order_id,
                order.order_code,
                order.customer_user_id,
                order.customer_user.full_name ?? $"User #{order.customer_user_id}",
                order.storefront_id,
                order.storefront.storefront_name,
                order.storefront.image_url,
                order.storefront_address_snapshot ?? order.storefront.registration.declared_address,
                order.order_status,
                order.subtotal_amount,
                order.total_amount,
                order.rejection_reason,
                order.placed_at,
                order.completed_at,
                order.created_at))
            .ToListAsync(cancellationToken);
        if (headers.Count == 0)
        {
            return [];
        }

        var ids = headers.Select(header => header.OrderId).ToArray();
        var items = await db.OrderItems.AsNoTracking()
            .Where(item => ids.Contains(item.order_id))
            .OrderBy(item => item.order_item_id)
            .Select(item => new
            {
                item.order_id,
                Row = new CommerceOrderItemRow(
                    item.order_item_id,
                    item.menu_item_id,
                    item.item_name_snapshot,
                    item.unit_price_snapshot,
                    item.quantity,
                    item.note),
            })
            .ToListAsync(cancellationToken);
        var histories = await db.OrderStatusHistories.AsNoTracking()
            .Where(item => ids.Contains(item.order_id))
            .OrderBy(item => item.changed_at)
            .ThenBy(item => item.history_id)
            .Select(item => new
            {
                item.order_id,
                Row = new CommerceOrderHistoryRow(
                    item.history_id,
                    item.from_status,
                    item.to_status,
                    item.note,
                    item.changed_at),
            })
            .ToListAsync(cancellationToken);
        var payments = await db.PaymentTransactions.AsNoTracking()
            .Where(payment => payment.order_id.HasValue
                && ids.Contains(payment.order_id.Value)
                && payment.payment_purpose == PaymentPurposeOrder)
            .OrderByDescending(payment => payment.created_at)
            .ThenByDescending(payment => payment.transaction_id)
            .Select(payment => new PaymentData(
                payment.order_id!.Value,
                payment.transaction_id,
                payment.idempotency_key,
                payment.provider,
                payment.amount,
                payment.provider_reference,
                payment.transaction_status))
            .ToListAsync(cancellationToken);
        var refunds = await db.RefundTransactions.AsNoTracking()
            .Where(refund => ids.Contains(refund.order_id))
            .OrderByDescending(refund => refund.requested_at)
            .ThenByDescending(refund => refund.refund_id)
            .Select(refund => new RefundData(
                refund.order_id,
                refund.amount,
                refund.refund_reason,
                refund.refund_status,
                refund.requested_at,
                refund.completed_at))
            .ToListAsync(cancellationToken);
        var itemsByOrder = items.GroupBy(item => item.order_id)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<CommerceOrderItemRow>)group
                .Select(item => item.Row).ToArray());
        var historyByOrder = histories.GroupBy(item => item.order_id)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<CommerceOrderHistoryRow>)group
                .Select(item => item.Row).ToArray());
        var paymentsByOrder = payments.GroupBy(payment => payment.OrderId)
            .ToDictionary(group => group.Key, group => group.First());
        var refundsByOrder = refunds.GroupBy(refund => refund.OrderId)
            .ToDictionary(group => group.Key, group => group.First());

        return headers.Select(header =>
        {
            paymentsByOrder.TryGetValue(header.OrderId, out var payment);
            refundsByOrder.TryGetValue(header.OrderId, out var refund);
            return new CommerceOrderRow(
                header.OrderId,
                header.OrderCode,
                header.CustomerUserId,
                header.CustomerName,
                header.StorefrontId,
                header.StorefrontName,
                header.OrderStatus,
                header.SubtotalAmount,
                header.TotalAmount,
                header.RejectionReason,
                payment?.Provider,
                payment?.Status,
                refund?.Amount,
                refund?.Reason,
                refund?.Status,
                refund?.RequestedAt,
                refund?.CompletedAt,
                header.PlacedAt,
                header.CompletedAt,
                header.CreatedAt,
                itemsByOrder.GetValueOrDefault(header.OrderId) ?? [],
                historyByOrder.GetValueOrDefault(header.OrderId) ?? [],
                payment?.TransactionId,
                payment?.IdempotencyKey,
                payment?.Amount,
                payment?.ProviderReference,
                header.StorefrontImageUrl,
                header.StorefrontAddress);
        }).ToArray();
    }

    private async Task<OrderMutationResult> BuildOrderResultAsync(
        (OrderMutationOutcome Outcome, long? OrderId) result,
        CancellationToken cancellationToken)
    {
        var row = result.Outcome == OrderMutationOutcome.Updated && result.OrderId.HasValue
            ? (await BuildOrdersAsync(
                db.Orders.AsNoTracking().Where(order => order.order_id == result.OrderId.Value),
                cancellationToken)).SingleOrDefault()
            : null;
        return new OrderMutationResult(result.Outcome, row);
    }

    private async Task<OrderMutationOutcome> TransitionSellerOrderAsync(
        long vendorId,
        long actorUserId,
        long orderId,
        string expectedStatus,
        string targetStatus,
        string notificationBody,
        CancellationToken cancellationToken)
    {
        return await db.ExecuteInTransactionAsync(async transaction =>
        {
            var order = await OwnedSellerOrderAsync(vendorId, orderId, cancellationToken);
            if (order is null)
            {
                return OrderMutationOutcome.NotFound;
            }

            if (order.order_status != expectedStatus)
            {
                return OrderMutationOutcome.Conflict;
            }

            Transition(order, targetStatus, actorUserId, null, Now);
            Notify(order.customer_user_id, "ORDER", "Trạng thái đơn hàng",
                notificationBody, "ORDER", orderId);
            Audit(actorUserId, "SORD_STATUS_UPDATE", "Order", orderId,
                new { expectedStatus, targetStatus });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OrderMutationOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);
    }

    // Only the seller completes an order: the buyer's own "picked up" button
    // went with ORD-06, since it let an order close without any proof.
    private async Task<OrderMutationResult> CompleteOrderAsync(
        long actorUserId,
        long vendorId,
        long orderId,
        string expectedStatus,
        string note,
        CancellationToken cancellationToken)
    {
        var outcome = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var order = await OwnedSellerOrderAsync(vendorId, orderId, cancellationToken);
            if (order is null)
            {
                return OrderMutationOutcome.NotFound;
            }

            if (order.order_status != expectedStatus
                || order.order_status != OrderStatuses.ReadyForPickup)
            {
                return OrderMutationOutcome.Conflict;
            }

            var now = Now;
            // The caller decides what the history says: how the handover was
            // proved is the one fact this row exists to keep.
            Transition(order, OrderStatuses.Completed, actorUserId, note, now);
            order.completed_at = now;
            Notify(order.customer_user_id, "ORDER", "Đơn hàng hoàn tất",
                $"Người bán đã xác nhận bàn giao đơn {order.order_code}.", "ORDER", orderId);

            Audit(actorUserId, "SORD_HANDOVER", "Order", orderId, new { expectedStatus });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OrderMutationOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        var orderRow = outcome == OrderMutationOutcome.Updated
            ? await GetSellerOrderAsync(vendorId, orderId, cancellationToken)
            : null;
        return new OrderMutationResult(outcome, orderRow);
    }

    private Task<Order?> OwnedSellerOrderAsync(
        long vendorId,
        long orderId,
        CancellationToken cancellationToken) =>
        db.Orders.SingleOrDefaultAsync(order => order.order_id == orderId
            && order.storefront.registration.vendor_id == vendorId
            && order.OrderStatusHistories.Any(history =>
                history.to_status == OrderStatuses.Placed), cancellationToken);

    private async Task<bool> HasPendingCheckoutAsync(
        long customerUserId,
        long? storefrontId,
        CancellationToken cancellationToken) =>
        await PendingCheckoutOrderIdAsync(customerUserId, storefrontId, cancellationToken) is not null;

    /// <summary>
    /// The order that currently freezes this customer's cart at <paramref name="storefrontId"/>
    /// (at any stall when null), if any.
    /// </summary>
    private Task<long?> PendingCheckoutOrderIdAsync(
        long customerUserId,
        long? storefrontId,
        CancellationToken cancellationToken) =>
        db.Orders.AsNoTracking()
            .Where(order => order.customer_user_id == customerUserId
                && (!storefrontId.HasValue || order.storefront_id == storefrontId.Value)
                && order.order_status == OrderStatuses.PendingPayment
                && order.PaymentTransactions.Any(payment =>
                    payment.payment_purpose == PaymentPurposeOrder
                    && payment.transaction_status == PaymentPending))
            .OrderByDescending(order => order.order_id)
            .Select(order => (long?)order.order_id)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<bool> AddFullRefundAsync(
        Order order,
        string reason,
        CancellationToken cancellationToken)
    {
        var payment = await db.PaymentTransactions
            .Where(row => row.order_id == order.order_id
                && row.payment_purpose == PaymentPurposeOrder
                && row.transaction_status == PaymentSuccess)
            .OrderByDescending(row => row.created_at)
            .ThenByDescending(row => row.transaction_id)
            .FirstOrDefaultAsync(cancellationToken);
        if (payment is null)
        {
            return false;
        }

        var idempotencyKey = $"{reason}-{order.order_id}";
        if (!await db.RefundTransactions.AnyAsync(
                refund => refund.idempotency_key == idempotencyKey, cancellationToken))
        {
            db.RefundTransactions.Add(new RefundTransaction
            {
                order_id = order.order_id,
                payment_transaction_id = payment.transaction_id,
                idempotency_key = idempotencyKey,
                amount = payment.amount,
                refund_reason = reason,
                provider = payment.provider,
                refund_status = RefundPending,
                requested_at = Now,
            });
        }

        return true;
    }

    private static void Transition(
        Order order,
        string targetStatus,
        long? actorUserId,
        string? note,
        DateTime changedAt)
    {
        var previous = order.order_status;
        order.order_status = targetStatus;
        order.OrderStatusHistories.Add(new OrderStatusHistory
        {
            from_status = previous,
            to_status = targetStatus,
            changed_by = actorUserId,
            note = note,
            changed_at = changedAt,
        });
    }

    private Task<long> StorefrontVendorUserIdAsync(
        long storefrontId,
        CancellationToken cancellationToken) =>
        db.Storefronts.Where(row => row.storefront_id == storefrontId)
            .Select(row => row.registration.vendor.user_id)
            .SingleAsync(cancellationToken);

    private void Notify(
        long userId,
        string type,
        string title,
        string body,
        string entityType,
        long entityId) =>
        db.Notifications.Add(new Notification
        {
            user_id = userId,
            notification_type = type,
            title = title,
            body = body,
            related_entity_type = entityType,
            related_entity_id = entityId,
            is_read = false,
            sent_at = Now,
        });

    private void Audit(long actorUserId, string action, string entityType, long entityId, object details) =>
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actorUserId,
            action = action,
            entity_type = entityType,
            entity_id = entityId,
            details = JsonSerializer.Serialize(details),
            created_at = Now,
        });

    private sealed record OrderHeader(
        long OrderId,
        string OrderCode,
        long CustomerUserId,
        string CustomerName,
        long StorefrontId,
        string StorefrontName,
        string? StorefrontImageUrl,
        string? StorefrontAddress,
        string OrderStatus,
        decimal SubtotalAmount,
        decimal TotalAmount,
        string? RejectionReason,
        DateTime? PlacedAt,
        DateTime? CompletedAt,
        DateTime CreatedAt);

    private sealed record PaymentData(
        long OrderId,
        long TransactionId,
        string IdempotencyKey,
        string Provider,
        decimal Amount,
        string? ProviderReference,
        string Status);

    private sealed record RefundData(
        long OrderId,
        decimal Amount,
        string Reason,
        string Status,
        DateTime RequestedAt,
        DateTime? CompletedAt);
}
