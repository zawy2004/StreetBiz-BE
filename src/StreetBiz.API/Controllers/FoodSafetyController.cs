using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.API.Extensions;
using StreetBiz.Application.Features.FoodSafety;

namespace StreetBiz.API.Controllers;

/// <summary>Vendor side of the ATTP certificate workflow.</summary>
[ApiController]
[Authorize]
[Route("api/vendor/food-safety")]
public sealed class VendorFoodSafetyController(IFoodSafetyService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<FoodSafetyApplicationDto>>> List(CancellationToken ct) =>
        Ok(await service.VendorList(ct));

    [HttpGet("{id:long}")]
    public async Task<ActionResult<FoodSafetyApplicationDto>> Get(long id, CancellationToken ct) =>
        Ok(await service.VendorGet(id, ct));

    [HttpPost]
    public async Task<ActionResult<FoodSafetyApplicationDto>> Submit(FoodSafetySubmitInput input, CancellationToken ct) =>
        Ok(await service.Submit(input, ct));

    [HttpPut("{id:long}")]
    public async Task<ActionResult<FoodSafetyApplicationDto>> Resubmit(long id, FoodSafetySubmitInput input, CancellationToken ct) =>
        Ok(await service.Resubmit(id, input, ct));

    [HttpPost("{id:long}/withdraw")]
    public async Task<ActionResult<FoodSafetyApplicationDto>> Withdraw(long id, CancellationToken ct) =>
        Ok(await service.Withdraw(id, ct));

    /// <summary>
    /// Mẫu số 01 (Phụ lục I NĐ 155/2018/NĐ-CP) prefilled for one stall, to sign and attach as the
    /// application form: ?storefrontId=1&amp;menuItemIds=3&amp;menuItemIds=4&amp;format=docx|pdf.
    /// </summary>
    [HttpGet("application-form")]
    public async Task<IActionResult> ApplicationForm(
        [FromQuery] long storefrontId, [FromQuery] long[]? menuItemIds, [FromQuery] string format = "pdf",
        CancellationToken ct = default)
    {
        var (content, fileName) = await service.ApplicationForm(storefrontId, menuItemIds, format, ct);
        var contentType = format == "pdf"
            ? "application/pdf"
            : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        return File(content, contentType, fileName);
    }
}

/// <summary>Ward side: review, forward to the department, record the department's result.</summary>
[ApiController]
[Authorize]
[Route("api/ward/food-safety")]
public sealed class WardFoodSafetyController(IFoodSafetyService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<FoodSafetyApplicationDto>>> List(
        [FromQuery] string? status, CancellationToken ct) =>
        Ok(await service.WardList(status, ct));

    [HttpGet("{id:long}")]
    public async Task<ActionResult<FoodSafetyApplicationDto>> Get(long id, CancellationToken ct) =>
        Ok(await service.WardGet(id, ct));

    [HttpPost("{id:long}/decision")]
    // A pass puts the file's high-risk dishes on the public menu, a fail keeps them off: buyers see it at once.
    [EvictsPublicCache(PublicCache.MarketplaceTag)]
    public async Task<ActionResult<FoodSafetyApplicationDto>> Decide(
        long id, FoodSafetyDecisionInput input, CancellationToken ct) =>
        Ok(await service.Decide(id, input, ct));
}
