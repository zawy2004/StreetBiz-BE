using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.OrderRefunds;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// Refunds of orders paid straight to a household (payOS). StreetBiz holds no money, so the household
/// transfers it back by hand and records the transfer here; the customer confirms or disputes it.
/// </summary>
public sealed class OrderRefundRepository(StreetBizDbContext db) : IOrderRefundRepository
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    private sealed record RefundHeader(
        long RefundId,
        long OrderId,
        string OrderCode,
        long StorefrontId,
        string StorefrontName,
        string CustomerName,
        decimal Amount,
        string Reason,
        string Provider,
        string Status,
        DateTime RequestedAt,
        DateTime? CompletedAt,
        string? Reference,
        string? ProofUrl,
        DateTime? CustomerConfirmedAt,
        DateTime? DisputedAt,
        string? DisputeNote,
        long PaymentTransactionId);

    private static IQueryable<RefundHeader> Project(IQueryable<RefundTransaction> query) =>
        query.Select(r => new RefundHeader(
            r.refund_id,
            r.order_id,
            r.order.order_code,
            r.order.storefront_id,
            r.order.storefront.storefront_name,
            r.order.customer_user.full_name ?? "Khách hàng",
            r.amount,
            r.refund_reason,
            r.provider,
            r.refund_status,
            r.requested_at,
            r.completed_at,
            r.provider_refund_reference,
            r.proof_url,
            r.customer_confirmed_at,
            r.disputed_at,
            r.dispute_note,
            r.payment_transaction_id));

    private async Task<IReadOnlyList<OrderRefundRow>> WithPayersAsync(
        IReadOnlyList<RefundHeader> headers, CancellationToken cancellationToken)
    {
        if (headers.Count == 0)
        {
            return [];
        }

        // The account the customer paid from, as payOS reported the transfer that settled the order.
        var paymentIds = headers.Where(h => h.Provider == PaymentProviders.PayOs)
            .Select(h => h.PaymentTransactionId).Distinct().ToArray();
        var payloads = paymentIds.Length == 0
            ? []
            : await db.PaymentCallbackEvents.AsNoTracking()
                .Where(e => e.transaction_id != null && paymentIds.Contains(e.transaction_id.Value)
                    && e.processing_result == CallbackResults.Applied)
                .Select(e => new { TransactionId = e.transaction_id!.Value, e.raw_payload })
                .ToListAsync(cancellationToken);
        var payers = payloads
            .GroupBy(p => p.TransactionId)
            .ToDictionary(g => g.Key, g => g.Select(p => PayerOf(p.raw_payload)).FirstOrDefault(p => p is not null));

        return headers.Select(h => new OrderRefundRow(
            h.RefundId, h.OrderId, h.OrderCode, h.StorefrontId, h.StorefrontName, h.CustomerName, h.Amount,
            h.Reason, h.Provider, h.Status, h.RequestedAt, h.CompletedAt, h.Reference, h.ProofUrl,
            h.CustomerConfirmedAt, h.DisputedAt, h.DisputeNote, h.PaymentTransactionId,
            payers.GetValueOrDefault(h.PaymentTransactionId))).ToArray();
    }

    // ---------------------------------------------------------------------------- household

    public async Task<IReadOnlyList<OrderRefundRow>> ListForVendorAsync(
        long vendorId, string? status, CancellationToken cancellationToken)
    {
        var query = db.RefundTransactions.AsNoTracking()
            .Where(r => r.order.storefront.registration.vendor_id == vendorId);
        if (status is not null)
        {
            query = query.Where(r => r.refund_status == status);
        }

        var headers = await Project(query
                .OrderBy(r => r.refund_status == OrderRefundStatuses.Pending ? 0 : 1)
                .ThenBy(r => r.disputed_at ?? r.requested_at)
                .ThenByDescending(r => r.refund_id))
            .ToListAsync(cancellationToken);
        return await WithPayersAsync(headers, cancellationToken);
    }

    public async Task<OrderRefundRow> CompleteAsync(
        long vendorId, long userId, long refundId, CompleteOrderRefund refund, DateTime now, CancellationToken cancellationToken)
    {
        await db.ExecuteInTransactionAsync(async transaction =>
        {
            var row = await db.RefundTransactions
                .Include(r => r.order)
                .SingleOrDefaultAsync(r => r.refund_id == refundId
                    && r.order.storefront.registration.vendor_id == vendorId, cancellationToken)
                ?? throw new NotFoundException(OrderRefundMessages.NotFound);
            if (row.refund_status != OrderRefundStatuses.Pending)
            {
                throw new ConflictException(OrderRefundMessages.NotPending);
            }

            if (row.provider != PaymentProviders.PayOs)
            {
                throw new DomainRuleException(OrderRefundMessages.NotManual);
            }

            row.refund_status = OrderRefundStatuses.Success;
            row.completed_at = now;
            row.provider_refund_reference = refund.Reference;
            row.proof_url = refund.ProofUrl;
            row.refunded_by = userId;
            // A fresh report answers the customer's "not received": the earlier note stays as history.
            row.disputed_at = null;
            row.customer_confirmed_at = null;

            Notify(row.order.customer_user_id, "Quán đã hoàn tiền",
                $"Quán đã chuyển trả {Vnd(row.amount)} cho đơn {row.order.order_code} (mã giao dịch {refund.Reference}). " +
                $"Kiểm tra tài khoản rồi bấm \"Đã nhận lại tiền\", hoặc \"Chưa nhận được\" trong {OrderRefundPolicy.DaysToDispute} ngày.",
                row.order_id, now);
            Audit(userId, "ORD_REFUND_RECORDED", row.refund_id,
                new { row.order_id, row.amount, refund.Reference, refund.ProofUrl, refund.Note }, now);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return 0;
        }, IsolationLevel.Serializable, cancellationToken);

        return (await ListByIdAsync(refundId, cancellationToken))!;
    }

    // ----------------------------------------------------------------------------- customer

    public async Task<OrderRefundRow?> GetForCustomerAsync(long customerUserId, long orderId, CancellationToken cancellationToken)
    {
        var header = await Project(db.RefundTransactions.AsNoTracking()
                .Where(r => r.order_id == orderId && r.order.customer_user_id == customerUserId)
                .OrderByDescending(r => r.requested_at)
                .ThenByDescending(r => r.refund_id))
            .FirstOrDefaultAsync(cancellationToken);
        return header is null ? null : (await WithPayersAsync([header], cancellationToken))[0];
    }

    public async Task<OrderRefundRow> AnswerAsync(
        long customerUserId, long orderId, bool received, string? note, DateTime now, CancellationToken cancellationToken)
    {
        var refundId = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var row = await db.RefundTransactions
                .Include(r => r.order)
                .Where(r => r.order_id == orderId && r.order.customer_user_id == customerUserId)
                .OrderByDescending(r => r.requested_at)
                .ThenByDescending(r => r.refund_id)
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException(OrderRefundMessages.NothingToAnswer);
            if (row.refund_status != OrderRefundStatuses.Success || row.completed_at is null)
            {
                throw new ConflictException(OrderRefundMessages.NotRecorded);
            }

            if (row.customer_confirmed_at is not null)
            {
                throw new ConflictException(OrderRefundMessages.AlreadyAnswered);
            }

            if (now > row.completed_at.Value.AddDays(OrderRefundPolicy.DaysToDispute))
            {
                throw new DomainRuleException(OrderRefundMessages.DisputeWindowClosed);
            }

            var vendorUserId = await db.Storefronts.AsNoTracking()
                .Where(s => s.storefront_id == row.order.storefront_id)
                .Select(s => s.registration.vendor.user_id)
                .SingleAsync(cancellationToken);
            if (received)
            {
                row.customer_confirmed_at = now;
                Notify(vendorUserId, "Khách đã nhận lại tiền",
                    $"Khách xác nhận đã nhận {Vnd(row.amount)} hoàn cho đơn {row.order.order_code}.",
                    row.order_id, now);
                Audit(customerUserId, "ORD_REFUND_CONFIRMED", row.refund_id, new { row.order_id }, now);
            }
            else
            {
                // Not received: the refund is owed again, and the household's deadline restarts now.
                row.refund_status = OrderRefundStatuses.Pending;
                row.completed_at = null;
                row.disputed_at = now;
                row.dispute_note = note;
                Notify(vendorUserId, "Khách chưa nhận được tiền hoàn",
                    $"Khách báo chưa nhận được {Vnd(row.amount)} hoàn cho đơn {row.order.order_code}: \"{note}\". " +
                    $"Kiểm tra lại giao dịch và ghi nhận lại trong {OrderRefundPolicy.DaysToRefund} ngày, " +
                    "nếu không quán sẽ tạm ngừng nhận đơn online.",
                    row.order_id, now);
                Audit(customerUserId, "ORD_REFUND_DISPUTED", row.refund_id, new { row.order_id, note }, now);
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return row.refund_id;
        }, IsolationLevel.Serializable, cancellationToken);

        return (await ListByIdAsync(refundId, cancellationToken))!;
    }

    public Task<bool> ProofBelongsToCustomerAsync(string proofUrl, long customerUserId, CancellationToken cancellationToken) =>
        db.RefundTransactions.AsNoTracking()
            .AnyAsync(r => r.proof_url == proofUrl && r.order.customer_user_id == customerUserId, cancellationToken);

    public Task<bool> StorefrontHasOverdueRefundAsync(long storefrontId, DateTime now, CancellationToken cancellationToken) =>
        OverdueRefunds(db, now).AnyAsync(r => r.order.storefront_id == storefrontId, cancellationToken);

    /// <summary>payOS refunds still owed past their deadline. Shared with the checkout gate.</summary>
    internal static IQueryable<RefundTransaction> OverdueRefunds(StreetBizDbContext db, DateTime now)
    {
        var since = now.AddDays(-OrderRefundPolicy.DaysToRefund);
        return db.RefundTransactions.Where(r => r.refund_status == OrderRefundStatuses.Pending
            && r.provider == PaymentProviders.PayOs
            && (r.disputed_at ?? r.requested_at) < since);
    }

    // ------------------------------------------------------------------------------ helpers

    private async Task<OrderRefundRow?> ListByIdAsync(long refundId, CancellationToken cancellationToken)
    {
        var header = await Project(db.RefundTransactions.AsNoTracking().Where(r => r.refund_id == refundId))
            .SingleOrDefaultAsync(cancellationToken);
        return header is null ? null : (await WithPayersAsync([header], cancellationToken))[0];
    }

    /// <summary>
    /// The paying account in a stored payOS payload: a webhook carries it in <c>data</c>, a status
    /// answer in <c>transactions[]</c>. Null when payOS did not report it.
    /// </summary>
    public static RefundPayerAccount? PayerOf(string? rawPayload)
    {
        if (string.IsNullOrWhiteSpace(rawPayload))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(rawPayload);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("data", out var data) && FromTransfer(data) is { } fromWebhook)
            {
                return fromWebhook;
            }

            if (root.TryGetProperty("transactions", out var transfers) && transfers.ValueKind == JsonValueKind.Array)
            {
                foreach (var transfer in transfers.EnumerateArray())
                {
                    if (FromTransfer(transfer) is { } fromStatus)
                    {
                        return fromStatus;
                    }
                }
            }

            return FromTransfer(root);
        }
        catch (JsonException)
        {
            return null;
        }

        static RefundPayerAccount? FromTransfer(JsonElement transfer)
        {
            if (transfer.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var number = Text(transfer, "counterAccountNumber");
            var name = Text(transfer, "counterAccountName");
            var bank = Text(transfer, "counterAccountBankName") ?? Text(transfer, "counterAccountBankId");
            return number is null && name is null ? null : new RefundPayerAccount(bank, number, name);
        }

        static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()!.Trim()
                : null;
    }

    private void Notify(long userId, string title, string body, long orderId, DateTime now) =>
        db.Notifications.Add(new Notification
        {
            user_id = userId,
            notification_type = "ORDER",
            title = title,
            body = body,
            related_entity_type = "ORDER",
            related_entity_id = orderId,
            is_read = false,
            sent_at = now,
        });

    private void Audit(long actorUserId, string action, long refundId, object details, DateTime now) =>
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = actorUserId,
            action = action,
            entity_type = "RefundTransaction",
            entity_id = refundId,
            details = JsonSerializer.Serialize(details),
            created_at = now,
        });

    private static string Vnd(decimal amount) => $"{amount.ToString("N0", Vi)}đ";
}
