using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Features.VendorRegistration;

namespace StreetBiz.API.Controllers;

/// <summary>
/// Bước 7: filing on the household head's behalf (HKD-11, confirmed in the head's own account, no
/// SMS), the household authorisation template (HKD-10), and food safety (ATTP-01/02).
/// </summary>
[ApiController]
[Authorize]
[Route("api/vendor")]
public sealed class VendorRegistrationPartiesController(IRegistrationPartiesService parties) : ControllerBase
{
    [HttpGet("registrations/{registrationId:long}/filer")]
    public async Task<ActionResult<RegistrationFilerDto?>> Filer(long registrationId, CancellationToken ct) =>
        Ok(await parties.GetFilerAsync(registrationId, ct));

    /// <summary>The household head's phone (their StreetBiz account) and the relationship; an empty phone clears it.</summary>
    [HttpPut("registrations/{registrationId:long}/filer")]
    public async Task<ActionResult<RegistrationFilerDto?>> SetFiler(long registrationId, SetFilerRequest request, CancellationToken ct) =>
        Ok(await parties.SetFilerAsync(registrationId, request, ct));

    /// <summary>Filings made in the caller's name by someone else.</summary>
    [HttpGet("filing-consents")]
    public async Task<ActionResult<IReadOnlyList<OwnerConsentRequestDto>>> Consents(CancellationToken ct) =>
        Ok(await parties.ListOwnerConsentsAsync(ct));

    [HttpPost("filing-consents/{registrationId:long}/confirm")]
    public async Task<ActionResult<OwnerConsentRequestDto>> Confirm(long registrationId, CancellationToken ct) =>
        Ok(await parties.ConfirmOwnerAsync(registrationId, ct));

    [HttpGet("registrations/{registrationId:long}/food-safety")]
    public async Task<ActionResult<RegistrationFoodSafetyDto>> FoodSafety(long registrationId, CancellationToken ct) =>
        Ok(await parties.GetFoodSafetyAsync(registrationId, ct));

    [HttpPost("registrations/{registrationId:long}/food-safety/commitment")]
    public async Task<ActionResult<RegistrationFoodSafetyDto>> SignCommitment(long registrationId, CancellationToken ct) =>
        Ok(await parties.SignFoodSafetyCommitmentAsync(registrationId, ct));

    [HttpGet("registrations/{registrationId:long}/food-safety/commitment")]
    public async Task<IActionResult> CommitmentPdf(long registrationId, CancellationToken ct) => Send(await parties.FoodSafetyCommitmentPdfAsync(registrationId, ct));

    [HttpPut("registrations/{registrationId:long}/food-safety/certificate")]
    public async Task<ActionResult<RegistrationFoodSafetyDto>> SetCertificate(
        long registrationId, FoodSafetyCertificateRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.CertificateNumber) || request.CertificateNumber.Length > 50)
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                ["CertificateNumber"] = ["Nhập số Giấy chứng nhận (tối đa 50 ký tự)."],
            }));
        }

        if (request.ExpiresOn <= request.IssuedOn)
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                ["ExpiresOn"] = ["Ngày hết hạn phải sau ngày cấp."],
            }));
        }

        return Ok(await parties.SetFoodSafetyCertificateAsync(registrationId, request, ct));
    }

    [HttpGet("registrations/{registrationId:long}/household-authorization-template")]
    public async Task<IActionResult> AuthorizationTemplate(long registrationId, CancellationToken ct) =>
        Send(await parties.HouseholdAuthorizationTemplateAsync(registrationId, ct));

    private FileContentResult Send(GeneratedFile file)
    {
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }
}
