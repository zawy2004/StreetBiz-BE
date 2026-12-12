using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Features.VendorLevels;

namespace StreetBiz.API.Controllers;

/// <summary>Bước 8: the caller's level (0-5), what each level needs and what is still missing.</summary>
[ApiController]
[Authorize]
[Route("api/vendor/level")]
public sealed class VendorLevelsController(IVendorLevelService levels) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<VendorLevelDto>> Mine(CancellationToken ct) => Ok(await levels.GetMineAsync(ct));
}

/// <summary>Bước 8, ward side: site inspections and the public notices that follow a pass.</summary>
[ApiController]
[Authorize]
[Route("api/ward/vendor-levels")]
public sealed class WardVendorLevelsController(IWardVendorLevelService ward) : ControllerBase
{
    [HttpGet("vendors/{vendorId:long}")]
    public async Task<ActionResult<VendorLevelDto>> Vendor(long vendorId, CancellationToken ct) =>
        Ok(await ward.GetVendorLevelAsync(vendorId, ct));

    /// <summary>Approved vendors at level 3 with no inspection scheduled yet.</summary>
    [HttpGet("inspection-candidates")]
    public async Task<ActionResult<IReadOnlyList<InspectionCandidateDto>>> Candidates(CancellationToken ct) =>
        Ok(await ward.CandidatesAsync(ct));

    /// <summary>open=true: the schedule; open=false: the results.</summary>
    [HttpGet("inspections")]
    public async Task<ActionResult<IReadOnlyList<SiteInspectionDto>>> Inspections([FromQuery] bool open = true, CancellationToken ct = default) =>
        Ok(await ward.InspectionsAsync(open, ct));

    [HttpPost("inspections")]
    public async Task<ActionResult<SiteInspectionDto>> Schedule(ScheduleInspectionRequest request, CancellationToken ct) =>
        Ok(await ward.ScheduleAsync(request, ct));

    [HttpPost("inspections/{inspectionId:long}/result")]
    public async Task<ActionResult<SiteInspectionDto>> Result(long inspectionId, InspectionResultRequest request, CancellationToken ct) =>
        Ok(await ward.RecordResultAsync(inspectionId, request, ct));

    [HttpGet("notices")]
    public async Task<ActionResult<IReadOnlyList<PublicNoticeDto>>> Notices([FromQuery] bool running = true, CancellationToken ct = default) =>
        Ok(await ward.NoticesAsync(running, ct));

    /// <summary>An objection the ward received about a running notice (keeps the vendor below level 4).</summary>
    [HttpPost("notices/{noticeId:long}/objections")]
    public async Task<ActionResult<PublicNoticeDto>> Objection(long noticeId, RecordObjectionRequest request, CancellationToken ct) =>
        Ok(await ward.RecordObjectionAsync(noticeId, request, ct));
}

/// <summary>Bước 8: the public notices running in a ward (business name and content only).</summary>
[ApiController]
[AllowAnonymous]
[Route("api/public/notices")]
public sealed class PublicNoticesController(IWardVendorLevelService ward) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PublicNoticeDto>>> Running([FromQuery] int wardUnitId, CancellationToken ct) =>
        Ok(await ward.PublicRunningAsync(wardUnitId, ct));
}
