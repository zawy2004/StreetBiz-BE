using MediatR;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.DTOs.VendorRegistration;
using StreetBiz.Application.Features.VendorRegistration.SearchBusinessLines;

namespace StreetBiz.API.Controllers;

[ApiController]
[Route("api/business-lines")]
public sealed class BusinessLinesController(ISender sender) : ControllerBase
{
    /// <summary>
    /// Business-line codes for the registration form (Mẫu số 1 mục 4). Anonymous: public
    /// reference data, like the ward list.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BusinessLineDto>>> Search(
        [FromQuery] string? query, CancellationToken cancellationToken)
        => Ok(await sender.Send(new SearchBusinessLinesQuery(query), cancellationToken));
}
