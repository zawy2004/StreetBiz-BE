using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.DTOs.BusinessLocations;
using StreetBiz.Application.Features.BusinessLocations;

namespace StreetBiz.API.Controllers;

/// <summary>A decision on a business location, with the reason the vendor reads.</summary>
public sealed record WardLocationDecisionRequest(string? Reason);

/// <summary>
/// BR-06 (Bước 2): the ward of a business location approves or rejects it, whichever ward
/// confirmed the household. Role and ward are checked in the handlers (IWardActorContext).
/// </summary>
[ApiController]
[Authorize]
[Route("api/ward/locations")]
public sealed class WardLocationsController(ISender sender) : ControllerBase
{
    /// <summary>Locations in the officer's ward: PENDING by default, a status, or ALL.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BusinessLocationDto>>> List([FromQuery] string? status, CancellationToken ct) =>
        Ok(await sender.Send(new ListWardLocationsQuery(status), ct));

    [HttpPost("{locationId:long}/approve")]
    public async Task<ActionResult<BusinessLocationDto>> Approve(
        long locationId, [FromBody] WardLocationDecisionRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new DecideWardLocationCommand(locationId, true, request.Reason ?? string.Empty), ct));

    [HttpPost("{locationId:long}/reject")]
    public async Task<ActionResult<BusinessLocationDto>> Reject(
        long locationId, [FromBody] WardLocationDecisionRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new DecideWardLocationCommand(locationId, false, request.Reason ?? string.Empty), ct));
}
