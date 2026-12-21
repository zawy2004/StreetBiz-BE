using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.Features.WardCompliance;

namespace StreetBiz.API.Controllers;

/// <summary>
/// Ward Review, Permit &amp; Compliance (WARD-04..08, 11..13). Role/ward
/// enforcement happens inside each handler via IWardActorContext (re-reads the
/// caller from the database), not via [Authorize(Roles=...)] here -- same
/// pattern as WardReviewsController for WARD-16/17/18.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ward")]
public sealed class WardComplianceController(ISender sender) : ControllerBase
{
    /// <summary>WARD-12: find the household to write a violation record against.</summary>
    [HttpGet("violation-targets")]
    public async Task<ActionResult<WardViolationTargetsDto>> SearchViolationTargets([FromQuery] string? q, CancellationToken ct) =>
        Ok(await sender.Send(new SearchWardViolationTargetsQuery(q), ct));

    #region Enrollments
    [HttpGet("enrollments")]
    public async Task<ActionResult<IReadOnlyList<WardEnrollmentListItemDto>>> ListEnrollments(
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] string? vendorType = null,
        [FromQuery] bool assignedToMe = false,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListWardEnrollmentsQuery(status, page, vendorType, assignedToMe), ct));

    [HttpGet("enrollments/{id:long}")]
    public async Task<ActionResult<WardEnrollmentDetailDto>> GetEnrollment(
        long id,
        CancellationToken ct) =>
        Ok(await sender.Send(new GetWardEnrollmentDetailQuery(id), ct));

    [HttpPost("enrollments/{id:long}/decision")]
    public async Task<ActionResult<WardEnrollmentDetailDto>> DecideEnrollment(
        long id,
        WardEnrollmentDecision decision,
        CancellationToken ct) =>
        Ok(await sender.Send(new DecideWardEnrollmentCommand(id, decision), ct));

    /// <summary>REG-06: which fast-track conditions this registration meets.</summary>
    [HttpGet("enrollments/{id:long}/fast-track-check")]
    public async Task<ActionResult<FastTrackCheckDto>> CheckFastTrack(long id, CancellationToken ct) =>
        Ok(await sender.Send(new CheckWardFastTrackQuery(id), ct));

    /// <summary>WARD-04: take a SUBMITTED file into review (UNDER_REVIEW); the vendor can no longer edit it.</summary>
    [HttpPost("enrollments/{id:long}/claim")]
    public async Task<ActionResult<WardEnrollmentDetailDto>> ClaimEnrollment(long id, CancellationToken ct) =>
        Ok(await sender.Send(new ClaimWardEnrollmentCommand(id), ct));

    /// <summary>BR-41 KYC gate: officer confirms they compared the vendor against their
    /// physical/chip CCCD. Required before a decision/decision with APPROVE succeeds.</summary>
    [HttpPost("enrollments/{id:long}/confirm-identity")]
    public async Task<ActionResult<WardEnrollmentDetailDto>> ConfirmIdentity(
        long id,
        ConfirmEnrollmentIdentity request,
        CancellationToken ct) =>
        Ok(await sender.Send(new ConfirmEnrollmentIdentityCommand(id, request), ct));

    /// <summary>Bước 4: receives a filed registration (receipt number {mã phường}-{yyMMdd}-{0001} and due day).</summary>
    [HttpPost("enrollments/{id:long}/receive")]
    public async Task<ActionResult<WardEnrollmentDetailDto>> ReceiveEnrollment(long id, CancellationToken ct) =>
        Ok(await sender.Send(new ReceiveWardEnrollmentCommand(id), ct));

    /// <summary>Records the registration fee (paid with its receipt, or exempt) before approval.</summary>
    [HttpPost("enrollments/{id:long}/fee")]
    public async Task<ActionResult<WardEnrollmentDetailDto>> RecordEnrollmentFee(
        long id,
        RecordEnrollmentFee request,
        CancellationToken ct) =>
        Ok(await sender.Send(new RecordEnrollmentFeeCommand(id, request), ct));

    /// <summary>The filing receipt, the certificate or the notice of a decision (kind = receipt|certificate|notice), as .docx.</summary>
    [HttpGet("enrollments/{id:long}/procedure-documents/{kind}")]
    public async Task<IActionResult> GetEnrollmentProcedureDocument(long id, string kind, CancellationToken ct)
    {
        var (content, fileName) = await sender.Send(new GenerateEnrollmentProcedureDocumentQuery(id, kind), ct);
        return File(content, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", fileName);
    }

    /// <summary>Mẫu số 01 Phụ lục II, TT 68/2025/TT-BTC, filled with this registration's own data,
    /// as a downloadable .docx or .pdf (?format=docx|pdf, default docx).</summary>
    [HttpGet("enrollments/{id:long}/document")]
    public async Task<IActionResult> GetEnrollmentDocument(
        long id, [FromQuery] string format = "docx", CancellationToken ct = default)
    {
        var (content, fileName) = await sender.Send(new GenerateEnrollmentDocumentQuery(id, format), ct);
        var contentType = format == "pdf"
            ? "application/pdf"
            : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        return File(content, contentType, fileName);
    }

    // ---- Bước 5: tiếp nhận -> phân công -> thẩm định -> quyết định ----

    /// <summary>The calling officer's functions (RECEPTION/SPECIALIST/APPROVER) and the ward's specialists.</summary>
    [HttpGet("cases/registrations/my-functions")]
    public async Task<ActionResult<WardStaffFunctionsDto>> MyFunctions(CancellationToken ct) =>
        Ok(await sender.Send(new GetWardStaffFunctionsQuery(), ct));

    /// <summary>The steps taken on a registration (RegistrationReviews), its supplement requests and what the caller may do next.</summary>
    [HttpGet("cases/registrations/{id:long}/timeline")]
    public async Task<ActionResult<RegistrationWorkflowDto>> Timeline(long id, CancellationToken ct) =>
        Ok(await sender.Send(new GetRegistrationWorkflowQuery(id), ct));

    /// <summary>Reception: complete -> RECEIVED with a receipt; incomplete -> MORE_INFORMATION_REQUIRED with the items to add.</summary>
    [HttpPost("cases/registrations/{id:long}/receive")]
    public async Task<ActionResult<RegistrationWorkflowDto>> ReceiveRegistration(long id, ReceiveRegistrationRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new ReceiveRegistrationCommand(id, request), ct));

    /// <summary>An approver assigns a received file to a specialist (none named: the least-loaded one).</summary>
    [HttpPost("cases/registrations/{id:long}/assign")]
    public async Task<ActionResult<RegistrationWorkflowDto>> AssignRegistration(long id, AssignRegistrationRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new AssignRegistrationCommand(id, request), ct));

    /// <summary>The assigned specialist's opinion (APPROVE/REJECT/MORE_INFO) -> PENDING_APPROVAL.</summary>
    [HttpPost("cases/registrations/{id:long}/opinion")]
    public async Task<ActionResult<RegistrationWorkflowDto>> RegistrationOpinion(long id, RegistrationOpinionRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RecordRegistrationOpinionCommand(id, request), ct));

    /// <summary>The approver's decision; never by the officer who wrote the opinion when the ward has two or more.</summary>
    [HttpPost("cases/registrations/{id:long}/decide")]
    public async Task<ActionResult<RegistrationWorkflowDto>> DecideRegistration(long id, RegistrationDecisionRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new DecideRegistrationCommand(id, request), ct));

    /// <summary>The approver sends the file back to the specialist (PENDING_APPROVAL -> UNDER_REVIEW).</summary>
    [HttpPost("cases/registrations/{id:long}/return")]
    public async Task<ActionResult<RegistrationWorkflowDto>> ReturnRegistration(long id, ReturnRegistrationRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new ReturnRegistrationCommand(id, request), ct));

    /// <summary>Bước 7: the household authorisation checklist (all members signed, notarised/certified), kept in RegistrationReviews.</summary>
    [HttpPost("cases/registrations/{id:long}/authorization-check")]
    public async Task<ActionResult<RegistrationWorkflowDto>> AuthorizationCheck(long id, AuthorizationCheckRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RecordAuthorizationCheckCommand(id, request), ct));
    #endregion

    #region Rental Applications / Temporary Usage Permits
    [HttpGet("rental-applications")]
    public async Task<ActionResult<IReadOnlyList<WardRentalApplicationListItemDto>>> ListRentalApplications(
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListWardRentalApplicationsQuery(status, page), ct));

    [HttpGet("rental-applications/{id:long}")]
    public async Task<ActionResult<WardRentalApplicationDetailDto>> GetRentalApplication(
        long id,
        CancellationToken ct) =>
        Ok(await sender.Send(new GetWardRentalApplicationDetailQuery(id), ct));

    [HttpPost("rental-applications/{id:long}/decision")]
    public async Task<ActionResult<WardRentalApplicationDetailDto>> DecideRentalApplication(
        long id,
        WardRentalApplicationDecision decision,
        CancellationToken ct) =>
        Ok(await sender.Send(new DecideWardRentalApplicationCommand(id, decision), ct));
    #endregion

    #region Renewal Applications (WARD-09)
    [HttpGet("renewals")]
    public async Task<ActionResult<IReadOnlyList<WardRenewalListItemDto>>> ListRenewals(
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListWardRenewalsQuery(status, page), ct));

    [HttpGet("renewals/{id:long}")]
    public async Task<ActionResult<WardRenewalDetailDto>> GetRenewal(
        long id,
        CancellationToken ct) =>
        Ok(await sender.Send(new GetWardRenewalDetailQuery(id), ct));

    [HttpPost("renewals/{id:long}/decision")]
    public async Task<ActionResult<WardRenewalDetailDto>> DecideRenewal(
        long id,
        WardRenewalDecision decision,
        CancellationToken ct) =>
        Ok(await sender.Send(new DecideWardRenewalCommand(id, decision), ct));

    [HttpPost("renewals/batch-decision")]
    public async Task<ActionResult<WardRenewalBatchDecisionResult>> BatchDecideRenewals(
        WardRenewalBatchDecisionRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new BatchDecideWardRenewalsCommand(request), ct));
    #endregion

    #region On-site Inspection & Permit Verification
    [HttpPost("permits/inspect")]
    public async Task<ActionResult<InspectWardPermitResult>> InspectPermit(
        InspectWardPermitRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new InspectWardPermitQuery(request), ct));

    [HttpPost("permits/{id:long}/action")]
    public async Task<ActionResult<bool>> PermitAction(
        long id,
        WardPermitActionRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new ExecuteWardPermitActionCommand(id, request), ct));
    #endregion

    #region Violations & Sanctions
    [HttpGet("penalty-schedules")]
    public async Task<ActionResult<IReadOnlyList<PenaltyScheduleItemDto>>> ListPenaltySchedules(
        [FromQuery] DateOnly? asOf,
        CancellationToken ct) =>
        Ok(await sender.Send(new ListWardPenaltySchedulesQuery(asOf), ct));

    [HttpGet("violations")]
    public async Task<ActionResult<IReadOnlyList<WardViolationListItemDto>>> ListViolations(
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListWardViolationsQuery(status, page), ct));

    [HttpGet("violations/{id:long}")]
    public async Task<ActionResult<WardViolationDetailDto>> GetViolation(
        long id,
        CancellationToken ct) =>
        Ok(await sender.Send(new GetWardViolationDetailQuery(id), ct));

    [HttpPost("violations")]
    public async Task<ActionResult<WardViolationDetailDto>> RecordViolation(
        RecordWardViolationRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new RecordWardViolationCommand(request), ct));

    [HttpPost("violations/{id:long}/explanation")]
    public async Task<ActionResult<WardViolationDetailDto>> RecordExplanation(
        long id,
        RecordExplanationRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new RecordWardExplanationCommand(id, request), ct));

    [HttpPost("violations/{id:long}/deliver")]
    public async Task<ActionResult<WardViolationDetailDto>> DeliverViolation(
        long id,
        DeliverViolationRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new DeliverWardViolationCommand(id, request), ct));

    /// <summary>Điều 125 Luật XLVPHC: an exhibit held at the scene, added before the decision.</summary>
    [HttpPost("violations/{id:long}/exhibits")]
    public async Task<ActionResult<WardViolationDetailDto>> AddExhibit(
        long id,
        ViolationExhibitInput request,
        CancellationToken ct) =>
        Ok(await sender.Send(new AddViolationExhibitCommand(id, request), ct));

    /// <summary>Gives back an exhibit held by mistake, before the decision.</summary>
    [HttpPost("violations/{id:long}/exhibits/{exhibitId:long}/return")]
    public async Task<ActionResult<WardViolationDetailDto>> ReturnExhibit(
        long id,
        long exhibitId,
        ReturnViolationExhibitRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new ReturnViolationExhibitCommand(id, exhibitId, request), ct));

    /// <summary>Điều 125 khoản 2: the hold decision for exhibits held without one.</summary>
    [HttpPost("violations/{id:long}/exhibits/hold-decision")]
    public async Task<ActionResult<WardViolationDetailDto>> DecideExhibitHold(
        long id,
        ExhibitHoldDecisionRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new DecideExhibitHoldCommand(id, request), ct));

    /// <summary>Điều 125 khoản 8: a decision extending the hold.</summary>
    [HttpPost("violations/{id:long}/exhibits/extend-hold")]
    public async Task<ActionResult<WardViolationDetailDto>> ExtendExhibitHold(
        long id,
        ExtendExhibitHoldRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new ExtendExhibitHoldCommand(id, request), ct));

    /// <summary>Điều 125 khoản 9: the biên bản tạm giữ of an exhibit held after the record, as .docx.</summary>
    [HttpGet("violations/{id:long}/exhibits/{exhibitId:long}/document")]
    public async Task<IActionResult> GetExhibitHoldDocument(long id, long exhibitId, CancellationToken ct)
    {
        var doc = await sender.Send(new GenerateExhibitHoldDocumentQuery(id, exhibitId), ct);
        return File(doc.Content, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", doc.FileName);
    }

    [HttpPost("violations/{id:long}/sanction")]
    public async Task<ActionResult<WardViolationDetailDto>> SanctionViolation(
        long id,
        SanctionWardViolationRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new SanctionWardViolationCommand(id, request), ct));

    /// <summary>Mẫu biên bản số 01 (Điều 58 Luật XLVPHC, NĐ 118/2021/NĐ-CP), filled with this
    /// violation's recorded data, as a downloadable .docx.</summary>
    [HttpGet("violations/{id:long}/document")]
    public async Task<IActionResult> GetViolationDocument(long id, CancellationToken ct)
    {
        var doc = await sender.Send(new GenerateViolationDocumentQuery(id), ct);
        return File(
            doc.Content,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            doc.FileName);
    }

    /// <summary>Quyết định xử phạt VPHC (Mẫu quyết định số 02, NĐ 118/2021/NĐ-CP) of this violation, as a .docx.</summary>
    [HttpGet("violations/{id:long}/decision-document")]
    public async Task<IActionResult> GetPenaltyDecisionDocument(long id, CancellationToken ct)
    {
        var doc = await sender.Send(new GeneratePenaltyDecisionDocumentQuery(id), ct);
        return File(
            doc.Content,
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            doc.FileName);
    }
    #endregion

    #region AI Assistance
    /// <summary>Server-authoritative: loads this registration's own evidence, checks biometric
    /// consent, then re-runs AI-OCR. Never accepts a client-supplied evidence list.</summary>
    [HttpPost("ai/document-extract")]
    public async Task<ActionResult<AiDocumentCheckResult>> AiDocumentExtract(
        GetAiDocumentExtractQuery request,
        CancellationToken ct) =>
        Ok(await sender.Send(request, ct));

    [HttpPost("ai/encroachment-check")]
    [EnableRateLimiting("WardAi")]
    public async Task<ActionResult<AiEncroachmentResult>> AiEncroachmentCheck(
        GetAiEncroachmentCheckQuery request,
        CancellationToken ct) =>
        Ok(await sender.Send(request, ct));

    /// <summary>BR-41: the officer accepts or rejects a previously-logged AI suggestion --
    /// never the same action as approving/saving whatever the suggestion was about.</summary>
    [HttpPost("ai/suggestions/{id:long}/feedback")]
    public async Task<ActionResult<AiSuggestionFeedbackDto>> ReviewSuggestion(
        long id,
        AiSuggestionFeedbackRequest request,
        CancellationToken ct) =>
        Ok(await sender.Send(new ReviewAiSuggestionCommand(id, request), ct));
    #endregion

    #region Insights (rule-based, no LLM)
    [HttpGet("insights/risk-queue")]
    public async Task<ActionResult<IReadOnlyList<WardRiskQueueItemDto>>> RiskQueue(
        CancellationToken ct) =>
        Ok(await sender.Send(new GetWardRiskQueueQuery(), ct));

    [HttpGet("insights/patrol-heatmap")]
    public async Task<ActionResult<IReadOnlyList<WardPatrolHeatmapPointDto>>> PatrolHeatmap(
        CancellationToken ct) =>
        Ok(await sender.Send(new GetWardPatrolHeatmapQuery(), ct));

    /// <summary>AIC-06: permits whose QR scans repeatedly land away from their licensed slot.</summary>
    [HttpGet("insights/geofence-drift")]
    public async Task<ActionResult<GeofenceDriftReportDto>> GeofenceDrift(CancellationToken ct) =>
        Ok(await sender.Send(new GetGeofenceDriftQuery(), ct));
    #endregion
}


