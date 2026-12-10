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
                request.SanctionAuthorityTitle,
                request.Functions),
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

    /// <summary>Bước 5: what the officer does in the registration procedure (RECEPTION, SPECIALIST, APPROVER).</summary>
    [HttpPut("officers/{userId:long}/functions")]
    public async Task<ActionResult<PlatformOfficerDto>> SetOfficerFunctions(
        long userId,
        [FromBody] OfficerFunctionsRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new SetOfficerFunctionsCommand(userId, request.Functions), cancellationToken));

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

    /// <summary>The audit trail: who did what, to which record, and when (sign-ins only on request).</summary>
    [HttpGet("audit-logs")]
    public async Task<ActionResult<PlatformPageDto<AuditLogDto>>> AuditLogs(
        [FromQuery] long? actorUserId,
        [FromQuery] string? actorRole,
        [FromQuery] string? actor,
        [FromQuery] string? action,
        [FromQuery] string? entityType,
        [FromQuery] long? entityId,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] bool includeSignIns = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default) =>
        Ok(await sender.Send(
            new ListAuditLogsQuery(
                actorUserId, actorRole, actor, action, entityType, entityId, from, to, includeSignIns, page, pageSize),
            cancellationToken));

    /// <summary>The action codes and record types present in the trail, with counts, for the filter pickers.</summary>
    [HttpGet("audit-logs/facets")]
    public async Task<ActionResult<AuditLogFacetsDto>> AuditLogFacets(
        [FromQuery] bool includeSignIns = false,
        CancellationToken cancellationToken = default) =>
        Ok(await sender.Send(new GetAuditLogFacetsQuery(includeSignIns), cancellationToken));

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
    string? SanctionAuthorityTitle,
    IReadOnlyList<string>? Functions = null);

public sealed record OfficerFunctionsRequest(IReadOnlyList<string> Functions);

public sealed record SanctionAuthorityRequest(string? Title);

public sealed record MarkOrderRefundRequest(string Reference, string ExpectedStatus);
