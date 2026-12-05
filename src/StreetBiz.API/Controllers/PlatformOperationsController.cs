using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.DTOs.PlatformAdministration;
using StreetBiz.Application.Features.PlatformAdministration;

namespace StreetBiz.API.Controllers;

/// <summary>
/// Platform administrator operations that touch nothing on public pages: ward officer accounts
/// and the order refunds waiting to be paid back.
/// </summary>
[ApiController]
[Authorize]
[Route("api/platform")]
public sealed class PlatformOperationsController(ISender sender) : ControllerBase
{
    [HttpGet("officers")]
    public async Task<ActionResult<PlatformPageDto<PlatformOfficerDto>>> Officers(
        [FromQuery] int? wardUnitId,
        [FromQuery] string? status,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        Ok(await sender.Send(
            new ListPlatformOfficersQuery(wardUnitId, status, search, page, pageSize),
            cancellationToken));

    /// <summary>Creates a WARD_AUTHORITY account; the temporary password is in this response only.</summary>
    [HttpPost("officers")]
    public async Task<ActionResult<PlatformOfficerCredentialDto>> CreateOfficer(
        [FromBody] CreateOfficerRequest request,
        CancellationToken cancellationToken)
    {
        var created = await sender.Send(
            new CreatePlatformOfficerCommand(
                request.PhoneNumber,
                request.FullName,
                request.WardUnitId,
                request.SanctionAuthorityTitle),
            cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return Ok(created);
    }

    [HttpPost("officers/{userId:long}/suspend")]
    public async Task<ActionResult<PlatformOfficerDto>> SuspendOfficer(
        long userId,
        [FromBody] SuspendAccountRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(
            new SuspendPlatformOfficerCommand(userId, request.Reason, request.ExpectedStatus),
            cancellationToken));

    [HttpPost("officers/{userId:long}/reactivate")]
    public async Task<ActionResult<PlatformOfficerDto>> ReactivateOfficer(
        long userId,
        [FromBody] ReactivateAccountRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(
            new ReactivatePlatformOfficerCommand(userId, request.Note, request.ExpectedStatus),
            cancellationToken));

    /// <summary>WARD-13: sets (or, with a null title, withdraws) who may sign sanction decisions.</summary>
    [HttpPut("officers/{userId:long}/sanction-authority")]
    public async Task<ActionResult<PlatformOfficerDto>> SetSanctionAuthority(
        long userId,
        [FromBody] SanctionAuthorityRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new SetOfficerSanctionAuthorityCommand(userId, request.Title), cancellationToken));

    /// <summary>Issues a new temporary password (in this response only) and signs the officer out everywhere.</summary>
    [HttpPost("officers/{userId:long}/reset-password")]
    public async Task<ActionResult<PlatformOfficerCredentialDto>> ResetOfficerPassword(
        long userId,
        CancellationToken cancellationToken)
    {
        var reset = await sender.Send(new ResetOfficerPasswordCommand(userId), cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return Ok(reset);
    }

    [HttpGet("refunds")]
    public async Task<ActionResult<PlatformPageDto<PlatformRefundDto>>> Refunds(
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        Ok(await sender.Send(new ListPlatformRefundsQuery(status, page, pageSize), cancellationToken));

    [HttpPost("refunds/{refundId:long}/mark-refunded")]
    public async Task<ActionResult<PlatformRefundDto>> MarkRefunded(
        long refundId,
        [FromBody] MarkOrderRefundRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(
            new MarkRefundCompletedCommand(refundId, request.Reference, request.ExpectedStatus),
            cancellationToken));
}

public sealed record CreateOfficerRequest(
    string PhoneNumber,
    string FullName,
    int WardUnitId,
    string? SanctionAuthorityTitle);

public sealed record SanctionAuthorityRequest(string? Title);

public sealed record MarkOrderRefundRequest(string Reference, string ExpectedStatus);
