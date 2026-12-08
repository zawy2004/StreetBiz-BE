using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StreetBiz.Application.DTOs.Finance;
using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.Features.Finance.WardReports;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.API.Controllers;

[ApiController]
[Authorize]
[Route("api/ward")]
public sealed class WardReviewsController(ISender sender) : ControllerBase
{
    [HttpGet("me")]
    public async Task<ActionResult<WardProfile>> Profile(CancellationToken cancellationToken) =>
        Ok(await sender.Send(new GetWardProfileQuery(), cancellationToken));

    [HttpGet("cases/{kind}")]
    public async Task<ActionResult<CasePage>> List(
        string kind,
        [FromQuery] int page = 1,
        CancellationToken cancellationToken = default) =>
        Ok(await sender.Send(new ListWardCasesQuery(kind, page), cancellationToken));

    [HttpGet("cases/{kind}/{id:long}")]
    public async Task<ActionResult<WardCase>> Get(
        string kind,
        long id,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new GetWardCaseQuery(kind, id), cancellationToken));

    [HttpPost("cases/{kind}/{id:long}/decision")]
    public async Task<ActionResult<WardCase>> Decide(
        string kind,
        long id,
        WardDecisionRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new DecideWardCaseCommand(
            kind,
            id,
            request.Decision,
            request.Reason,
            request.ExpectedStatus), cancellationToken));

    /// <summary>WARD-12: the rental contract a transfer request hands over, as a .docx.</summary>
    [HttpGet("cases/transfers/{id:long}/contract-document")]
    public async Task<IActionResult> TransferContractDocument(long id, CancellationToken cancellationToken)
    {
        var file = await sender.Send(new GetWardTransferContractDocumentQuery(id), cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpPut("cases/proposals/{id:long}/location")]
    public async Task<ActionResult<WardCase>> Pin(
        long id,
        WardLocationRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(
            new PinWardProposalCommand(id, request.Latitude, request.Longitude),
            cancellationToken));

    /// <summary>AIC-04: the latest logged assessment for this proposal, if any -- never calls the
    /// AI provider itself. IsStale tells the officer whether the proposal's own data has changed
    /// since that assessment was made.</summary>
    [HttpGet("cases/proposals/{id:long}/ai-assessment")]
    public async Task<ActionResult<AiProposalAssessmentView>> GetProposalAssessment(
        long id,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new GetProposalAssessmentQuery(id), cancellationToken));

    /// <summary>AIC-04: the officer explicitly asks for a fresh assessment (or gets back the
    /// cached one, if nothing about the proposal has changed since).</summary>
    [HttpPost("cases/proposals/{id:long}/ai-assessment")]
    [EnableRateLimiting("WardAi")]
    public async Task<ActionResult<AiProposalAssessment>> RunProposalAssessment(
        long id,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new RunProposalAssessmentCommand(id), cancellationToken));

    [HttpGet("geo/search")]
    [EnableRateLimiting("WardGeo")]
    public async Task<ActionResult<IReadOnlyList<GeocodeResult>>> Search(
        [FromQuery] string address,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new SearchWardLocationsQuery(address), cancellationToken));

    [HttpPost("geo/verify")]
    [EnableRateLimiting("WardGeo")]
    public async Task<ActionResult<GeofenceResult>> Verify(
        WardLocationRequest request,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(
            new VerifyWardLocationQuery(request.Latitude, request.Longitude),
            cancellationToken));

    /// <summary>WARD-14: fee/penalty collection totals for a period, default the current month to date.</summary>
    [HttpGet("reports/collection")]
    public async Task<ActionResult<CollectionReportDto>> CollectionReport(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        CancellationToken cancellationToken) =>
        Ok(await sender.Send(new GetCollectionReportQuery(from, to), cancellationToken));

    /// <summary>WARD-14: the same report as an .xlsx workbook, with the receipts behind the totals.</summary>
    [HttpGet("reports/collection/export")]
    public async Task<IActionResult> ExportCollectionReport(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        CancellationToken cancellationToken)
    {
        var file = await sender.Send(new ExportCollectionReportQuery(from, to), cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>WARD-15: the ward's current operational snapshot.</summary>
    [HttpGet("dashboard")]
    public async Task<ActionResult<WardDashboardDto>> Dashboard(CancellationToken cancellationToken) =>
        Ok(await sender.Send(new GetWardDashboardQuery(), cancellationToken));
}

public sealed record WardDecisionRequest(
    string Decision,
    string Reason,
    string ExpectedStatus);

public sealed record WardLocationRequest(double Latitude, double Longitude);
