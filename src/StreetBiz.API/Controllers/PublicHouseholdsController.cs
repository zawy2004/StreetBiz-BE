using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StreetBiz.Application.Features.TaxRegistration;

namespace StreetBiz.API.Controllers;

/// <summary>
/// Bước 6: what the QR on a household business certificate opens. Only the code, the name, the
/// business line, the ward and the status -- never the owner's name, ID number or address.
/// </summary>
[ApiController]
[Route("api/public/households")]
public sealed class PublicHouseholdsController(ISender sender) : ControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting("PublicPermitCheck")]
    [HttpGet("{code}")]
    public async Task<ActionResult<PublicHouseholdDto>> Lookup(string code, CancellationToken cancellationToken) =>
        Ok(await sender.Send(new GetPublicHouseholdQuery(code), cancellationToken));
}
