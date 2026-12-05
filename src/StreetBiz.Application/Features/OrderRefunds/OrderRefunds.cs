using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.OrderRefunds;

/// <summary>
/// A payOS order is paid straight into the household's own account, so StreetBiz cannot send the
/// money back: the household refunds the customer by bank transfer and records it here with its
/// proof, and the customer confirms it arrived or says it did not (the refund reopens). A stall
/// that leaves a refund unmade past <see cref="DaysToRefund"/> takes no new online order.
/// </summary>
public static class OrderRefundPolicy
{
    /// <summary>Days the household has to refund, counted from the request (or the customer's "not received").</summary>
    public const int DaysToRefund = 3;

    /// <summary>Days the customer has to say a recorded refund never arrived.</summary>
    public const int DaysToDispute = 7;

    public static DateTime DueAt(DateTime requestedAt, DateTime? disputedAt) =>
        (disputedAt ?? requestedAt).AddDays(DaysToRefund);
}

public static class OrderRefundStatuses
{
    public const string Pending = "PENDING";
    public const string Success = "SUCCESS";
    public const string Failed = "FAILED";

    public static bool IsValid(string? value) => value is Pending or Success or Failed;
}

public static class OrderRefundMessages
{
    public const string NotFound = "Không tìm thấy khoản hoàn tiền này.";
    public const string NotPending = "Khoản hoàn tiền này không còn chờ xử lý.";
    public const string NotYours = "Tệp chứng từ không hợp lệ hoặc không phải của bạn.";
    public const string NotManual =
        "Khoản này được thanh toán qua ví của nền tảng (môi trường thử nghiệm) nên quán không tự hoàn được.";
    public const string NothingToAnswer = "Chưa có khoản hoàn tiền nào để xác nhận.";
    public const string NotRecorded = "Quán chưa ghi nhận đã hoàn tiền cho đơn này.";
    public const string AlreadyAnswered = "Bạn đã xác nhận khoản hoàn tiền này.";
    public const string DisputeWindowClosed = "Đã quá thời hạn báo chưa nhận được tiền hoàn. Hãy gửi khiếu nại đơn hàng.";
    public const string DisputeNeedsNote = "Cho biết bạn đã kiểm tra tài khoản nào và chưa thấy khoản nào.";
}

/// <summary>The account the customer paid from, as payOS reported the transfer (when it did).</summary>
public sealed record RefundPayerAccount(string? BankName, string? AccountNumber, string? AccountName);

public sealed record OrderRefundRow(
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
    long PaymentTransactionId,
    RefundPayerAccount? Payer);

public sealed record CompleteOrderRefund(string Reference, string? ProofUrl, string? Note);

public interface IOrderRefundRepository
{
    /// <summary>The refunds of this household's orders, waiting ones first.</summary>
    Task<IReadOnlyList<OrderRefundRow>> ListForVendorAsync(long vendorId, string? status, CancellationToken cancellationToken);

    /// <summary>Records that the household sent the money back; the customer is told.</summary>
    Task<OrderRefundRow> CompleteAsync(
        long vendorId, long userId, long refundId, CompleteOrderRefund refund, DateTime now, CancellationToken cancellationToken);

    /// <summary>The latest refund of one of the customer's own orders; null when there is none.</summary>
    Task<OrderRefundRow?> GetForCustomerAsync(long customerUserId, long orderId, CancellationToken cancellationToken);

    /// <summary>The customer received the money, or did not (the refund reopens and the household is told).</summary>
    Task<OrderRefundRow> AnswerAsync(
        long customerUserId, long orderId, bool received, string? note, DateTime now, CancellationToken cancellationToken);

    /// <summary>Whether this evidence file is the refund proof of one of the customer's orders.</summary>
    Task<bool> ProofBelongsToCustomerAsync(string proofUrl, long customerUserId, CancellationToken cancellationToken);

    /// <summary>Whether the stall owes a refund past its deadline (it then takes no online order).</summary>
    Task<bool> StorefrontHasOverdueRefundAsync(long storefrontId, DateTime now, CancellationToken cancellationToken);
}

#region DTOs

public sealed record OrderRefundDto(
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
    DateTime DueAt,
    bool Overdue,
    DateTime? CompletedAt,
    string? Reference,
    string? ProofUrl,
    DateTime? CustomerConfirmedAt,
    DateTime? DisputedAt,
    string? DisputeNote,
    string PaymentCode,
    RefundPayerAccount? Payer,
    bool CanComplete,
    bool CanAnswer,
    DateTime? AnswerDeadline)
{
    public static OrderRefundDto From(OrderRefundRow row, DateTime now)
    {
        var dueAt = OrderRefundPolicy.DueAt(row.RequestedAt, row.DisputedAt);
        var pending = row.Status == OrderRefundStatuses.Pending;
        var manual = row.Provider == PaymentProviders.PayOs;
        DateTime? answerDeadline = row.Status == OrderRefundStatuses.Success && row.CompletedAt is { } completed
            ? completed.AddDays(OrderRefundPolicy.DaysToDispute)
            : null;
        return new OrderRefundDto(
            row.RefundId, row.OrderId, row.OrderCode, row.StorefrontId, row.StorefrontName, row.CustomerName,
            row.Amount, row.Reason, row.Provider, row.Status, row.RequestedAt, dueAt,
            pending && manual && now > dueAt,
            row.CompletedAt, row.Reference, row.ProofUrl, row.CustomerConfirmedAt, row.DisputedAt, row.DisputeNote,
            $"SB{row.PaymentTransactionId}",
            row.Payer,
            pending && manual,
            row.Status == OrderRefundStatuses.Success && row.CustomerConfirmedAt is null
                && answerDeadline is { } deadline && now <= deadline,
            answerDeadline);
    }
}

public sealed record OrderRefundListDto(int PendingCount, int OverdueCount, IReadOnlyList<OrderRefundDto> Items);

public sealed record CompleteOrderRefundRequest(string Reference, string? ProofUrl, string? Note);

public sealed record AnswerOrderRefundRequest(bool Received, string? Note);

#endregion

#region Household

public sealed record ListVendorOrderRefundsQuery(string? Status) : IRequest<OrderRefundListDto>;

public sealed class ListVendorOrderRefundsQueryValidator : AbstractValidator<ListVendorOrderRefundsQuery>
{
    public ListVendorOrderRefundsQueryValidator() =>
        RuleFor(x => x.Status)
            .Must(status => status is null || OrderRefundStatuses.IsValid(status))
            .WithMessage("Trạng thái hoàn tiền không hợp lệ.");
}

public sealed class ListVendorOrderRefundsQueryHandler(
    IVendorContext vendorContext,
    IOrderRefundRepository refunds,
    TimeProvider clock) : IRequestHandler<ListVendorOrderRefundsQuery, OrderRefundListDto>
{
    public async Task<OrderRefundListDto> Handle(ListVendorOrderRefundsQuery request, CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var all = (await refunds.ListForVendorAsync(vendorId, null, cancellationToken))
            .Select(row => OrderRefundDto.From(row, now))
            .ToArray();
        var items = request.Status is null ? all : all.Where(r => r.Status == request.Status).ToArray();
        return new OrderRefundListDto(
            all.Count(r => r.CanComplete),
            all.Count(r => r.Overdue),
            items);
    }
}

public sealed record CompleteOrderRefundCommand(long RefundId, CompleteOrderRefundRequest Request) : IRequest<OrderRefundDto>;

public sealed class CompleteOrderRefundCommandValidator : AbstractValidator<CompleteOrderRefundCommand>
{
    public CompleteOrderRefundCommandValidator()
    {
        RuleFor(x => x.RefundId).GreaterThan(0);
        RuleFor(x => x.Request.Reference)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Nhập mã giao dịch chuyển khoản hoàn tiền (in trên biên lai ngân hàng).")
            .MaximumLength(100);
        RuleFor(x => x.Request.ProofUrl).MaximumLength(500);
        RuleFor(x => x.Request.Note).MaximumLength(500);
    }
}

public sealed class CompleteOrderRefundCommandHandler(
    IVendorContext vendorContext,
    ICurrentUser currentUser,
    IOrderRefundRepository refunds,
    TimeProvider clock) : IRequestHandler<CompleteOrderRefundCommand, OrderRefundDto>
{
    public async Task<OrderRefundDto> Handle(CompleteOrderRefundCommand request, CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        var userId = currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);
        var data = request.Request;
        var proof = string.IsNullOrWhiteSpace(data.ProofUrl) ? null : data.ProofUrl.Trim();

        // The proof is a file this household uploaded itself, never someone else's.
        if (proof is not null && (!EvidenceFiles.TryParseUrl(proof, out var ownerUserId, out _) || ownerUserId != userId))
        {
            throw new DomainRuleException(OrderRefundMessages.NotYours);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var row = await refunds.CompleteAsync(
            vendorId,
            userId,
            request.RefundId,
            new CompleteOrderRefund(data.Reference.Trim(), proof, string.IsNullOrWhiteSpace(data.Note) ? null : data.Note.Trim()),
            now,
            cancellationToken);
        return OrderRefundDto.From(row, now);
    }
}

#endregion

#region Customer

public sealed record GetOrderRefundQuery(long OrderId) : IRequest<OrderRefundDto>;

public sealed class GetOrderRefundQueryValidator : AbstractValidator<GetOrderRefundQuery>
{
    public GetOrderRefundQueryValidator() => RuleFor(x => x.OrderId).GreaterThan(0);
}

public sealed class GetOrderRefundQueryHandler(
    ICustomerContext customerContext,
    IOrderRefundRepository refunds,
    TimeProvider clock) : IRequestHandler<GetOrderRefundQuery, OrderRefundDto>
{
    public async Task<OrderRefundDto> Handle(GetOrderRefundQuery request, CancellationToken cancellationToken)
    {
        var customerUserId = await customerContext.RequireCustomerUserIdAsync(cancellationToken);
        var row = await refunds.GetForCustomerAsync(customerUserId, request.OrderId, cancellationToken)
            ?? throw new NotFoundException(OrderRefundMessages.NotFound);
        return OrderRefundDto.From(row, clock.GetUtcNow().UtcDateTime);
    }
}

public sealed record AnswerOrderRefundCommand(long OrderId, AnswerOrderRefundRequest Request) : IRequest<OrderRefundDto>;

public sealed class AnswerOrderRefundCommandValidator : AbstractValidator<AnswerOrderRefundCommand>
{
    public AnswerOrderRefundCommandValidator()
    {
        RuleFor(x => x.OrderId).GreaterThan(0);
        RuleFor(x => x.Request.Note)
            .NotEmpty().When(x => !x.Request.Received).WithMessage(OrderRefundMessages.DisputeNeedsNote)
            .MaximumLength(500);
    }
}

public sealed class AnswerOrderRefundCommandHandler(
    ICustomerContext customerContext,
    IOrderRefundRepository refunds,
    TimeProvider clock) : IRequestHandler<AnswerOrderRefundCommand, OrderRefundDto>
{
    public async Task<OrderRefundDto> Handle(AnswerOrderRefundCommand request, CancellationToken cancellationToken)
    {
        var customerUserId = await customerContext.RequireCustomerUserIdAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var row = await refunds.AnswerAsync(
            customerUserId,
            request.OrderId,
            request.Request.Received,
            string.IsNullOrWhiteSpace(request.Request.Note) ? null : request.Request.Note.Trim(),
            now,
            cancellationToken);
        return OrderRefundDto.From(row, now);
    }
}

#endregion

#region Checkout gate

/// <summary>Whether the stall is paused for online orders because it owes a refund past its deadline.</summary>
public sealed record GetStorefrontRefundBlockQuery(long StorefrontId) : IRequest<bool>;

public sealed class GetStorefrontRefundBlockQueryValidator : AbstractValidator<GetStorefrontRefundBlockQuery>
{
    public GetStorefrontRefundBlockQueryValidator() => RuleFor(x => x.StorefrontId).GreaterThan(0);
}

public sealed class GetStorefrontRefundBlockQueryHandler(
    IOrderRefundRepository refunds,
    TimeProvider clock) : IRequestHandler<GetStorefrontRefundBlockQuery, bool>
{
    public Task<bool> Handle(GetStorefrontRefundBlockQuery request, CancellationToken cancellationToken) =>
        refunds.StorefrontHasOverdueRefundAsync(request.StorefrontId, clock.GetUtcNow().UtcDateTime, cancellationToken);
}

#endregion
