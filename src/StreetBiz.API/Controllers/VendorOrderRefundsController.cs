using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Features.OrderRefunds;

namespace StreetBiz.API.Controllers;

/// <summary>
/// Refunds a household owes its customers. An order paid by payOS landed in the household's own
/// account, so the household sends the money back itself and records the transfer here.
/// </summary>
[ApiController]
[Authorize]
[Route("api/vendor/order-refunds")]
public sealed class VendorOrderRefundsController(ISender sender) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<OrderRefundListDto>> List([FromQuery] string? status, CancellationToken cancellationToken) =>
        Ok(await sender.Send(new ListVendorOrderRefundsQuery(status), cancellationToken));

    /// <summary>Records the refund transfer (its bank reference and an optional proof file).</summary>
    [HttpPost("{refundId:long}/complete")]
    public async Task<ActionResult<OrderRefundDto>> Complete(
        long refundId, CompleteOrderRefundRequest request, CancellationToken cancellationToken) =>
        Ok(await sender.Send(new CompleteOrderRefundCommand(refundId, request), cancellationToken));
}
