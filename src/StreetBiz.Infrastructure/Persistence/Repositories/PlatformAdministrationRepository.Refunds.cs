using System.Data;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// Order refunds waiting to be paid back. A refund is raised PENDING when a paid order is
/// rejected or cancelled, or when a complaint decision approves money back; the platform
/// administrator records it as done once the transfer went out, with the transfer reference.
/// </summary>
public sealed partial class PlatformAdministrationRepository
{
    public async Task<PlatformPage<PlatformRefundRow>> ListRefundsAsync(
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = db.RefundTransactions.AsNoTracking();
        if (status is not null)
        {
            query = query.Where(refund => refund.refund_status == status);
        }

        var total = await query.CountAsync(cancellationToken);

        // Oldest pending first: those are the customers who have waited longest.
        var ordered = status == PlatformRefundStatuses.Pending
            ? query.OrderBy(refund => refund.requested_at).ThenBy(refund => refund.refund_id)
            : query.OrderByDescending(refund => refund.requested_at).ThenByDescending(refund => refund.refund_id);
        var items = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(RefundProjection)
            .ToListAsync(cancellationToken);
        return new PlatformPage<PlatformRefundRow>(items, page, pageSize, total);
    }

    public Task<PlatformRefundRow?> GetRefundAsync(long refundId, CancellationToken cancellationToken) =>
        db.RefundTransactions.AsNoTracking()
            .Where(refund => refund.refund_id == refundId)
            .Select(RefundProjection)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<RefundMarkResult> MarkRefundCompletedAsync(
        long refundId,
        string expectedStatus,
        string reference,
        long actorUserId,
        CancellationToken cancellationToken)
    {
        var outcome = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var refund = await db.RefundTransactions
                .Include(row => row.order)
                .SingleOrDefaultAsync(row => row.refund_id == refundId, cancellationToken);
            if (refund is null)
            {
                return RefundMarkOutcome.NotFound;
            }

            // Only a refund still waiting can be recorded; SUCCESS is final and FAILED needs a new request.
            if (refund.refund_status != expectedStatus || refund.refund_status != PlatformRefundStatuses.Pending)
            {
                return RefundMarkOutcome.Conflict;
            }

            // payOS money sits in the household's own account: only the household can send it back
            // (with proof the customer then confirms). The administrator records gateway refunds only.
            if (refund.provider == PaymentProviders.PayOs)
            {
                return RefundMarkOutcome.HouseholdRefunds;
            }

            refund.refund_status = PlatformRefundStatuses.Success;
            refund.provider_refund_reference = reference;
            refund.completed_at = Now;
            refund.refunded_by = actorUserId;

            var order = refund.order;
            var vendorUserId = await db.Storefronts
                .Where(storefront => storefront.storefront_id == order.storefront_id)
                .Select(storefront => (long?)storefront.registration.vendor.user_id)
                .SingleOrDefaultAsync(cancellationToken);
            AddNotification(
                order.customer_user_id,
                "ORDER",
                "Đã hoàn tiền",
                $"Đã hoàn {refund.amount:N0}₫ cho đơn {order.order_code}. Mã giao dịch: {reference}.",
                "ORDER",
                order.order_id);
            if (vendorUserId is not null)
            {
                AddNotification(
                    vendorUserId.Value,
                    "ORDER",
                    "Đơn hàng đã được hoàn tiền",
                    $"Khách đã được hoàn {refund.amount:N0}₫ cho đơn {order.order_code}.",
                    "ORDER",
                    order.order_id);
            }

            Audit(
                actorUserId,
                PlatformRefundAuditActions.Marked,
                PlatformRefundAuditActions.EntityType,
                refundId,
                new { orderId = order.order_id, refund.amount, reference, refund.provider });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return RefundMarkOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        var row = outcome == RefundMarkOutcome.Updated
            ? await GetRefundAsync(refundId, cancellationToken)
            : null;
        return new RefundMarkResult(outcome, row);
    }

    private static readonly System.Linq.Expressions.Expression<Func<ScaffoldedModels.RefundTransaction, PlatformRefundRow>>
        RefundProjection = refund => new PlatformRefundRow(
            refund.refund_id,
            refund.order_id,
            refund.order.order_code,
            refund.order.customer_user.full_name,
            refund.order.storefront.storefront_name,
            refund.amount,
            refund.refund_reason,
            refund.complaint_id,
            refund.provider,
            refund.refund_status,
            refund.provider_refund_reference,
            refund.requested_at,
            refund.completed_at,
            refund.customer_confirmed_at,
            refund.disputed_at,
            refund.dispute_note);
}
