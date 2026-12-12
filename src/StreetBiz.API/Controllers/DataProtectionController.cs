using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.DataProtection;

namespace StreetBiz.API.Controllers;

/// <summary>Bước 10, ward side: the full identification number and ID photos, for the officer handling the file, logged.</summary>
[ApiController]
[Authorize]
[Route("api/ward/registrations/{registrationId:long}")]
public sealed class WardPersonalDataController(IPersonalDataService personalData) : ControllerBase
{
    [HttpPost("personal-data/id-number")]
    public async Task<ActionResult<RevealedIdNumberDto>> IdNumber(long registrationId, RevealRequest request, CancellationToken ct) =>
        Ok(await personalData.RevealIdNumberAsync(registrationId, request, ct));

    /// <summary>A link to the photo that works for 5 minutes.</summary>
    [HttpPost("evidence/{evidenceId:long}/link")]
    public async Task<ActionResult<SignedLinkDto>> EvidenceLink(long registrationId, long evidenceId, RevealRequest request, CancellationToken ct) =>
        Ok(await personalData.EvidenceLinkAsync(registrationId, evidenceId, request, ct));
}

/// <summary>Bước 10: an ID photo through its short-lived signed link (the token is the authorisation).</summary>
[ApiController]
[AllowAnonymous]
[Route("api/files/signed")]
public sealed class SignedFilesController(IFileLinkSigner signer, IFileStorage storage) : ControllerBase
{
    [HttpGet("{token}")]
    public async Task<IActionResult> Get(string token, CancellationToken ct)
    {
        var path = signer.Verify(token);
        var extension = path is null ? null : Path.GetExtension(path);
        if (path is null || extension is null || !EvidenceFiles.ContentTypes.TryGetValue(extension, out var contentType))
        {
            return NotFound();
        }
        var stream = await storage.OpenReadAsync(path, ct);
        if (stream is null)
        {
            return NotFound();
        }
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, contentType);
    }
}

/// <summary>Bước 10: the caller's consents to the processing of their personal data.</summary>
[ApiController]
[Authorize]
[Route("api/me/consents")]
public sealed class ConsentsController(IPersonalDataService personalData) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ConsentDto>>> List(CancellationToken ct) => Ok(await personalData.ConsentsAsync(ct));

    [HttpPost("{purpose}")]
    public async Task<ActionResult<IReadOnlyList<ConsentDto>>> Grant(string purpose, CancellationToken ct) =>
        Ok(await personalData.GrantAsync(purpose, ct));

    /// <summary>ETHNICITY clears the stored value; SELFIE deletes the portrait.</summary>
    [HttpDelete("{purpose}")]
    public async Task<ActionResult<IReadOnlyList<ConsentDto>>> Withdraw(string purpose, CancellationToken ct) =>
        Ok(await personalData.WithdrawAsync(purpose, ct));
}

/// <summary>Bước 10: the weekly random post-audit and the ward's KPI dashboard.</summary>
[ApiController]
[Authorize]
[Route("api/ward")]
public sealed class WardQualityController(IPostAuditService postAudits, IWardKpiService kpis) : ControllerBase
{
    [HttpGet("post-audits")]
    public async Task<ActionResult<IReadOnlyList<PostAuditDto>>> PostAudits([FromQuery] bool open = true, CancellationToken ct = default) =>
        Ok(await postAudits.ListAsync(open, ct));

    [HttpPost("post-audits/{registrationId:long}")]
    public async Task<ActionResult<PostAuditDto>> Record(long registrationId, RecordPostAuditRequest request, CancellationToken ct) =>
        Ok(await postAudits.RecordAsync(registrationId, request, ct));

    [HttpGet("kpi")]
    public async Task<ActionResult<WardKpiDto>> Kpi([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await kpis.GetAsync(from, to, ct));
}

/// <summary>Bước 10: the version of the data policy a consent is given under.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/public/data-policy")]
public sealed class DataPolicyController : ControllerBase
{
    [HttpGet]
    public ActionResult<object> Get() => Ok(new { version = DataPolicy.Version });
}
