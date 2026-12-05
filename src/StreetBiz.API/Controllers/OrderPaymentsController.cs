using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.DTOs.Payments;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.Commerce;
using StreetBiz.Application.Features.OrderRefunds;
using StreetBiz.Application.Features.PayoutAccounts;
using StreetBiz.API.Hubs;

namespace StreetBiz.API.Controllers;

[ApiController]
[Authorize]
[Route("api/orders")]
public sealed class OrderPaymentsController(IHostEnvironment environment, IConfiguration configuration,
    ISender sender, IOrderPaymentTesting testing, IOrderRealtimePublisher realtime) : ControllerBase
{
    private bool SandboxEnabled => environment.IsDevelopment() && configuration.GetValue<bool>("Payments:SandboxEnabled");

    /// <summary>The payment methods the platform offers, whoever is being paid.</summary>
    [HttpGet("payment-options")]
    public IActionResult Options() => Ok(PaymentOptions.Build(SandboxEnabled, configuration));

    /// <summary>
    /// The payment methods for an order from this storefront. PAYOS is offered, naming the household
    /// that would be paid, only when the household has connected its own receiving account; without
    /// it the storefront takes no online order by bank transfer.
    /// </summary>
    [HttpGet("storefronts/{storefrontId:long}/payment-options")]
    public async Task<IActionResult> StorefrontOptions(long storefrontId, CancellationToken ct)
    {
        var payee = await sender.Send(new GetStorefrontPayeeQuery(storefrontId), ct);
        // A stall that owes a customer a refund past its deadline takes no online order until it pays it.
        var blocked = await sender.Send(new GetStorefrontRefundBlockQuery(storefrontId), ct);
        return Ok(PaymentOptions.Build(
            SandboxEnabled, configuration, payee,
            blockedReason: blocked ? CommerceMessages.StoreRefundOverdue : null));
    }

    /// <summary>The latest refund of one of the customer's orders, with the household's proof.</summary>
    [HttpGet("{orderId:long}/refund")]
    public async Task<ActionResult<OrderRefundDto>> GetRefund(long orderId, CancellationToken ct) =>
        Ok(await sender.Send(new GetOrderRefundQuery(orderId), ct));

    /// <summary>The customer received the refund, or did not (it reopens and the household is told).</summary>
    [HttpPost("{orderId:long}/refund/answer")]
    public async Task<ActionResult<OrderRefundDto>> AnswerRefund(
        long orderId, AnswerOrderRefundRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new AnswerOrderRefundCommand(orderId, request), ct));

    /// <summary>The VietQR and transfer details of an order still waiting for its payOS bank transfer.</summary>
    [HttpGet("{orderId:long}/payment/bank-transfer")]
    public async Task<ActionResult<BankTransferDto>> BankTransfer(long orderId, CancellationToken ct) =>
        Ok(await sender.Send(new GetOrderBankTransferQuery(orderId), ct));

    [HttpPost("{orderId:long}/payment/sandbox-fail")]
    public async Task<IActionResult> Fail(long orderId, CancellationToken ct)
    {
        if (!SandboxEnabled) return NotFound();
        await testing.Fail(orderId, ct);
        var result = await sender.Send(new GetCustomerOrderQuery(orderId), ct);
        await realtime.PublishAsync(result, ct);
        return Ok(result);
    }

    [HttpPost("{orderId:long}/refund/sandbox-confirm")]
    public async Task<IActionResult> Refund(long orderId, CancellationToken ct)
    {
        if (!SandboxEnabled) return NotFound();
        await testing.Refund(orderId, ct);
        var result = await sender.Send(new GetCustomerOrderQuery(orderId), ct);
        await realtime.PublishAsync(result, ct);
        return Ok(result);
    }
}
