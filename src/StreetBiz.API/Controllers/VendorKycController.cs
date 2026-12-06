using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StreetBiz.Application.Features.VendorKyc;

namespace StreetBiz.API.Controllers;

/// <summary>
/// REG-02 eKYC helpers used while the registration wizard is being filled in: read the
/// applicant's CCCD to pre-fill the Mẫu số 01 fields, and check that their portrait was taken of
/// a live person.
///
/// Both routes spend real VNPT eKYC requests per call, so both are [Authorize]d, vendor-only
/// (enforced in the handlers via IVendorContext) and rate limited per account.
/// </summary>
[ApiController]
[Authorize]
[Route("api/vendor/kyc")]
[EnableRateLimiting("VendorKycAi")]
public sealed class VendorKycController(ISender sender) : ControllerBase
{
    /// <summary>Reads both sides of a CCCD. Dân tộc / ngày cấp / nơi cấp need the back photo.</summary>
    [HttpPost("id-card")]
    public async Task<ActionResult<KycIdCardExtraction>> ExtractIdCard(
        [FromBody] ExtractKycIdCardCommand request,
        CancellationToken ct) =>
        Ok(await sender.Send(request, ct));

    /// <summary>Liveness of the portrait. Decision support only (BR-41): it does not say whose face it is.</summary>
    [HttpPost("liveness")]
    public async Task<ActionResult<KycLivenessResult>> CheckLiveness(
        [FromBody] CheckKycLivenessCommand request,
        CancellationToken ct) =>
        Ok(await sender.Send(request, ct));
}
