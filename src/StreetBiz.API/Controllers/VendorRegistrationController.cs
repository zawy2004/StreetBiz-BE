using StreetBiz.Application.DTOs.BusinessLocations;
using StreetBiz.Application.Features.BusinessLocations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;
using StreetBiz.Application.Features.VendorRegistration.FileRegistration;
using StreetBiz.Application.Features.VendorRegistration.GenerateRegistrationDocument;
using StreetBiz.Application.Features.VendorRegistration.GetRegistration;
using StreetBiz.Application.Features.VendorRegistration.RemoveEvidence;
using StreetBiz.Application.Features.VendorRegistration.SubmitEvidence;
using StreetBiz.Application.Features.VendorRegistration.SubmitRegistration;
using StreetBiz.Application.Features.VendorRegistration.TrackRegistrations;
using StreetBiz.Application.Features.VendorRegistration.UpdateRegistration;
using StreetBiz.Application.Features.VendorRegistration.WithdrawRegistration;

namespace StreetBiz.API.Controllers;

[ApiController]
[Authorize]
[Route("api/vendor/registrations")]
public sealed class VendorRegistrationController(ISender sender) : ControllerBase
{
    /// <summary>REG-01: create a registration as a draft (use POST {id}/submit to file it).</summary>
    [HttpPost]
    public async Task<ActionResult<BusinessRegistrationDto>> Submit(
        [FromBody] SubmitRegistrationRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SubmitRegistrationCommand(
            request.VendorType ?? string.Empty,
            request.DisplayName ?? string.Empty,
            request.DeclaredAddress,
            request.AddressLatitude,
            request.AddressLongitude,
            request.WardUnitId ?? 0,
            request.OwnerDateOfBirth,
            request.OwnerGender,
            request.OwnerEthnicity,
            request.OwnerNationality,
            request.IdType,
            request.IdIssuedDate,
            request.IdIssuedPlace,
            request.PermanentAddress,
            request.ContactAddress,
            request.BusinessLine,
            request.BusinessLineCode,
            request.CapitalAmount,
            request.LaborCount,
            request.PlannedStartDate,
            request.FoodSafetyCommitment,
            request.HouseholdMembers?.Select(m => m.ToModel()).ToList(),
            request.RegistrationForm,
            request.BusinessNameForeign,
            request.BusinessNameShort,
            request.HqPhone,
            request.NoFixedLocation,
            request.CurrentAddress,
            request.IdExpiryDate,
            request.TaxNoticeAddress,
            request.VatMethod,
            request.CommitDataSharing,
            request.CommitEligibility,
            request.CommitPremises,
            request.CommitTruthful,
            request.EthnicityConsent,
            request.IdImageConsent,
            request.OcrConfirmed,
            request.BusinessLines?.Select(l => l.ToModel()).ToList(),
            request.EntryRoute,
            request.HouseholdBusinessCode,
            request.ExistingCertificateIssuedOn,
            request.ExistingCertificateIssuer,
            request.LowIncomeDeclared), cancellationToken);
        return Ok(new { message = RegMessages.DraftSaved, data = result });
    }

    /// <summary>REG-03: list the caller's registrations and their status.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BusinessRegistrationDto>>> List(CancellationToken cancellationToken)
        => Ok(await sender.Send(new TrackRegistrationsQuery(), cancellationToken));

    /// <summary>REG-03: one registration with its evidence documents.</summary>
    [HttpGet("{registrationId:long}")]
    public async Task<ActionResult<BusinessRegistrationDetailDto>> Get(long registrationId, CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetRegistrationQuery(registrationId), cancellationToken));

    /// <summary>Mẫu số 01 Phụ lục II, TT 68/2025/TT-BTC, filled with this registration's own data,
    /// as a downloadable .docx or .pdf (?format=docx|pdf, default docx).</summary>
    [HttpGet("{registrationId:long}/document")]
    public async Task<IActionResult> GetDocument(
        long registrationId, [FromQuery] string format = "docx", CancellationToken cancellationToken = default)
    {
        var (content, fileName) = await sender.Send(
            new GenerateRegistrationDocumentQuery(registrationId, format), cancellationToken);
        var contentType = format == "pdf"
            ? "application/pdf"
            : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        return File(content, contentType, fileName);
    }

    /// <summary>The filing receipt, the certificate or the notice of a decision (kind = receipt|certificate|notice), as .docx.</summary>
    [HttpGet("{registrationId:long}/procedure-documents/{kind}")]
    public async Task<IActionResult> GetProcedureDocument(long registrationId, string kind, CancellationToken cancellationToken)
    {
        var (content, fileName) = await sender.Send(
            new GetRegistrationProcedureDocumentQuery(registrationId, kind), cancellationToken);
        return File(content, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", fileName);
    }

    /// <summary>REG-02: upload an evidence document for a registration.</summary>
    [HttpPost("{registrationId:long}/evidence")]
    public async Task<ActionResult<RegistrationEvidenceDto>> SubmitEvidence(
        long registrationId, [FromBody] SubmitEvidenceRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SubmitEvidenceCommand(
            registrationId,
            request.EvidenceType ?? string.Empty,
            request.FileUrl ?? string.Empty,
            request.OcrExtractedData,
            request.BiometricConsent), cancellationToken);
        return Ok(result);
    }

    /// <summary>REG-02: remove an attached document while the registration is still editable.</summary>
    [HttpDelete("{registrationId:long}/evidence/{evidenceId:long}")]
    public async Task<IActionResult> RemoveEvidence(long registrationId, long evidenceId, CancellationToken cancellationToken)
    {
        await sender.Send(new RemoveEvidenceCommand(registrationId, evidenceId), cancellationToken);
        return NoContent();
    }

    /// <summary>REG-01: file a completed draft with the ward (requires the mandatory documents).</summary>
    [HttpPost("{registrationId:long}/submit")]
    public async Task<ActionResult<BusinessRegistrationDto>> File(long registrationId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new FileRegistrationCommand(registrationId), cancellationToken);
        return Ok(new { message = RegMessages.Submitted, data = result });
    }

    /// <summary>REG-04: update and re-submit an editable registration.</summary>
    [HttpPut("{registrationId:long}")]
    public async Task<ActionResult<BusinessRegistrationDto>> Update(
        long registrationId, [FromBody] UpdateRegistrationRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new UpdateRegistrationCommand(
            registrationId,
            request.VendorType ?? string.Empty,
            request.DisplayName ?? string.Empty,
            request.DeclaredAddress,
            request.AddressLatitude,
            request.AddressLongitude,
            request.WardUnitId ?? 0,
            request.OwnerDateOfBirth,
            request.OwnerGender,
            request.OwnerEthnicity,
            request.OwnerNationality,
            request.IdType,
            request.IdIssuedDate,
            request.IdIssuedPlace,
            request.PermanentAddress,
            request.ContactAddress,
            request.BusinessLine,
            request.BusinessLineCode,
            request.CapitalAmount,
            request.LaborCount,
            request.PlannedStartDate,
            request.FoodSafetyCommitment,
            request.HouseholdMembers?.Select(m => m.ToModel()).ToList(),
            request.RegistrationForm,
            request.BusinessNameForeign,
            request.BusinessNameShort,
            request.HqPhone,
            request.NoFixedLocation,
            request.CurrentAddress,
            request.IdExpiryDate,
            request.TaxNoticeAddress,
            request.VatMethod,
            request.CommitDataSharing,
            request.CommitEligibility,
            request.CommitPremises,
            request.CommitTruthful,
            request.EthnicityConsent,
            request.IdImageConsent,
            request.OcrConfirmed,
            request.BusinessLines?.Select(l => l.ToModel()).ToList(),
            request.EntryRoute,
            request.HouseholdBusinessCode,
            request.ExistingCertificateIssuedOn,
            request.ExistingCertificateIssuer,
            request.LowIncomeDeclared), cancellationToken);
        return Ok(result);
    }

    /// <summary>REG-05: withdraw a registration.</summary>
    [HttpPost("{registrationId:long}/withdraw")]
    public async Task<IActionResult> Withdraw(long registrationId, CancellationToken cancellationToken)
    {
        await sender.Send(new WithdrawRegistrationCommand(registrationId), cancellationToken);
        return Ok(new { message = RegMessages.Withdrawn });
    }

    /// <summary>BR-06: the household's business locations (head office first).</summary>
    [HttpGet("{registrationId:long}/locations")]
    public async Task<ActionResult<IReadOnlyList<BusinessLocationDto>>> Locations(long registrationId, CancellationToken cancellationToken)
        => Ok(await sender.Send(new ListRegistrationLocationsQuery(registrationId), cancellationToken));

    /// <summary>BR-06: add a point of sale; the ward of that point approves it.</summary>
    [HttpPost("{registrationId:long}/locations")]
    public async Task<ActionResult<BusinessLocationDto>> AddLocation(
        long registrationId, [FromBody] AddBusinessLocationRequest request, CancellationToken cancellationToken)
        => Ok(await sender.Send(new AddBusinessLocationCommand(
            registrationId, request.Address ?? string.Empty, request.WardUnitId ?? 0, request.Latitude, request.Longitude),
            cancellationToken));
}
