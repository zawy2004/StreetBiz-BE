using StreetBiz.Application.DTOs.BusinessLocations;
using StreetBiz.Application.Features.BusinessLocations;
using StreetBiz.Application.Features.TaxRegistration;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;
using StreetBiz.Application.Features.VendorRegistration.CheckBusinessName;
using StreetBiz.Application.Features.VendorRegistration.FileRegistration;
using StreetBiz.Application.Features.VendorRegistration.GenerateRegistrationDocument;
using StreetBiz.Application.Features.VendorRegistration.GetRegistration;
using StreetBiz.Application.Features.VendorRegistration.PayRegistrationFee;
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
    /// <summary>Bước 6: the documents the procedure issued for this registration (receipt, supplement notice, certificate, tax-office notice).</summary>
    [HttpGet("{registrationId:long}/documents")]
    public async Task<ActionResult<IReadOnlyList<RegistrationDocumentDto>>> Documents(long registrationId, CancellationToken cancellationToken) =>
        Ok(await sender.Send(new ListVendorRegistrationDocumentsQuery(registrationId), cancellationToken));

    /// <summary>Bước 6: one stored document, as issued (PDF or DOCX).</summary>
    [HttpGet("{registrationId:long}/documents/{documentId:long}")]
    public async Task<IActionResult> DownloadDocument(long registrationId, long documentId, CancellationToken cancellationToken)
    {
        var file = await sender.Send(new DownloadVendorRegistrationDocumentQuery(registrationId, documentId), cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return File(file.Content, file.ContentType, file.FileName);
    }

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
    /// <summary>Mẫu số 1 mục 1 as it is typed: the printed name, a reserved word in it, and whether the ward already has it (HKD-04).</summary>
    [HttpGet("name-check")]
    public async Task<ActionResult<BusinessNameCheckDto>> CheckName(
        [FromQuery] string? name, [FromQuery] int wardUnitId, [FromQuery] long? excludeId, CancellationToken cancellationToken)
        => Ok(await sender.Send(new CheckBusinessNameQuery(name, wardUnitId, excludeId), cancellationToken));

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
        // Bước 4: a ward that charges a fee gets the file once it is paid; the draft stays with the household.
        return Ok(new { message = result?.FeeDue is null ? RegMessages.Submitted : RegMessages.FeeDue, data = result });
    }

    /// <summary>
    /// Bước 4: the VietQR paying the registration fee into the ward's payOS account. The payOS webhook
    /// settles it and files the registration. Send the same Idempotency-Key to show the same QR again.
    /// </summary>
    [HttpPost("{registrationId:long}/fee-checkout")]
    public async Task<IActionResult> PayFee(
        long registrationId,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? $"regfee-{registrationId}-{Guid.NewGuid():N}" : idempotencyKey;
        var result = await sender.Send(new PayRegistrationFeeCommand(registrationId, key), cancellationToken);
        return Ok(result);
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
