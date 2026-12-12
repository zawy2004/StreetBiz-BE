using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Features.RegistrationChanges;

namespace StreetBiz.API.Controllers;

/// <summary>Bước 9, vendor side: change, suspend, resume, terminate, re-issue, stop a procedure (Mẫu số 2–6).</summary>
[ApiController]
[Authorize]
[Route("api/vendor/registrations/{registrationId:long}")]
public sealed class RegistrationChangeRequestsController(IRegistrationChangeService changes) : ControllerBase
{
    [HttpGet("change-requests")]
    public async Task<ActionResult<IReadOnlyList<ChangeRequestDto>>> List(long registrationId, CancellationToken ct) =>
        Ok(await changes.ListMineAsync(registrationId, ct));

    [HttpPost("change-requests")]
    public async Task<ActionResult<ChangeRequestDto>> FileRequest(long registrationId, FileChangeRequest request, CancellationToken ct) =>
        Ok(await changes.FileAsync(registrationId, request, ct));

    [HttpGet("change-requests/{requestId:long}/form")]
    public async Task<IActionResult> Form(long registrationId, long requestId, CancellationToken ct)
    {
        var form = await changes.VendorFormAsync(registrationId, requestId, ct);
        return File(form.Content, form.ContentType, form.FileName);
    }

    [HttpGet("history")]
    public async Task<ActionResult<IReadOnlyList<RegistrationHistoryDto>>> History(long registrationId, CancellationToken ct) =>
        Ok(await changes.VendorHistoryAsync(registrationId, ct));
}

/// <summary>Bước 9, ward side: the same reception → opinion → decision steps as a registration.</summary>
[ApiController]
[Authorize]
[Route("api/ward")]
public sealed class WardChangeRequestsController(IRegistrationChangeService changes) : ControllerBase
{
    [HttpGet("change-requests")]
    public async Task<ActionResult<IReadOnlyList<ChangeRequestDto>>> List([FromQuery] bool open = true, CancellationToken ct = default) =>
        Ok(await changes.WardListAsync(open, ct));

    [HttpGet("change-requests/{requestId:long}")]
    public async Task<ActionResult<ChangeRequestDto>> Get(long requestId, CancellationToken ct) =>
        Ok(await changes.WardGetAsync(requestId, ct));

    [HttpPost("change-requests/{requestId:long}/receive")]
    public async Task<ActionResult<ChangeRequestDto>> Receive(long requestId, ReceiveChangeRequest request, CancellationToken ct) =>
        Ok(await changes.ReceiveAsync(requestId, request, ct));

    [HttpPost("change-requests/{requestId:long}/opinion")]
    public async Task<ActionResult<ChangeRequestDto>> Opinion(long requestId, ChangeOpinionRequest request, CancellationToken ct) =>
        Ok(await changes.OpinionAsync(requestId, request, ct));

    [HttpPost("change-requests/{requestId:long}/decide")]
    public async Task<ActionResult<ChangeRequestDto>> Decide(long requestId, ChangeDecisionRequest request, CancellationToken ct) =>
        Ok(await changes.DecideAsync(requestId, request, ct));

    [HttpGet("change-requests/{requestId:long}/form")]
    public async Task<IActionResult> Form(long requestId, CancellationToken ct)
    {
        var form = await changes.WardFormAsync(requestId, ct);
        return File(form.Content, form.ContentType, form.FileName);
    }

    /// <summary>Every earlier version of the registration (one per approved change).</summary>
    [HttpGet("registrations/{registrationId:long}/history")]
    public async Task<ActionResult<IReadOnlyList<RegistrationHistoryDto>>> History(long registrationId, CancellationToken ct) =>
        Ok(await changes.WardHistoryAsync(registrationId, ct));
}
