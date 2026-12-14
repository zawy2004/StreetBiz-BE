using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Features.SanctionComplaints;

namespace StreetBiz.API.Controllers;

/// <summary>
/// The household's side of a sanction decision: complaints (Luật Khiếu nại 2011), the Treasury
/// refund of a fine an annulled or amended decision no longer owes, and the explanation it gives
/// before the ward decides to revoke its slot permit. Ownership is checked in each handler.
/// </summary>
[ApiController]
[Authorize]
[Route("api/vendor")]
public sealed class VendorSanctionComplaintsController(ISender sender) : ControllerBase
{
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    /// <summary>The fines and revocation decisions the household can still complain about, with the last day to do so.</summary>
    [HttpGet("sanction-complaints/targets")]
    public async Task<ActionResult<IReadOnlyList<ComplaintTargetDto>>> ListTargets(CancellationToken ct) =>
        Ok(await sender.Send(new ListComplaintTargetsQuery(), ct));

    [HttpGet("sanction-complaints")]
    public async Task<ActionResult<IReadOnlyList<ComplaintDto>>> ListComplaints(CancellationToken ct) =>
        Ok(await sender.Send(new ListMyComplaintsQuery(), ct));

    [HttpGet("sanction-complaints/{complaintId:long}")]
    public async Task<ActionResult<ComplaintDto>> GetComplaint(long complaintId, CancellationToken ct) =>
        Ok(await sender.Send(new GetMyComplaintQuery(complaintId), ct));

    [HttpPost("sanction-complaints")]
    public async Task<ActionResult<ComplaintActionResultDto>> FileComplaint(FileComplaintRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new FileComplaintCommand(request), ct));

    [HttpPost("sanction-complaints/{complaintId:long}/withdraw")]
    public async Task<ActionResult<ComplaintActionResultDto>> WithdrawComplaint(
        long complaintId, WithdrawComplaintRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new WithdrawComplaintCommand(complaintId, request.Reason), ct));

    /// <summary>The complaint as filed, the notice of acceptance or the resolution decision (kind = application|acceptance|resolution), as .docx.</summary>
    [HttpGet("sanction-complaints/{complaintId:long}/documents/{kind}")]
    public async Task<IActionResult> GetComplaintDocument(long complaintId, string kind, CancellationToken ct)
    {
        var doc = await sender.Send(new GetMyComplaintDocumentQuery(complaintId, kind), ct);
        return File(doc.Content, Docx, doc.FileName);
    }

    [HttpGet("penalty-refunds")]
    public async Task<ActionResult<IReadOnlyList<PenaltyRefundDto>>> ListRefunds(CancellationToken ct) =>
        Ok(await sender.Send(new ListMyPenaltyRefundsQuery(), ct));

    /// <summary>The account the Treasury refunds into: the household's own, given once.</summary>
    [HttpPost("penalty-refunds/{refundId:long}/account")]
    public async Task<ActionResult<ComplaintActionResultDto>> SubmitRefundAccount(
        long refundId, RefundAccountRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new SubmitRefundAccountCommand(refundId, request), ct));

    [HttpPost("penalty-refunds/{refundId:long}/confirm")]
    public async Task<ActionResult<ComplaintActionResultDto>> ConfirmRefund(long refundId, CancellationToken ct) =>
        Ok(await sender.Send(new ConfirmRefundCommand(refundId), ct));

    [HttpPost("penalty-refunds/{refundId:long}/dispute")]
    public async Task<ActionResult<ComplaintActionResultDto>> DisputeRefund(
        long refundId, RefundDisputeRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new DisputeRefundCommand(refundId, request.Note), ct));

    [HttpGet("revocations")]
    public async Task<ActionResult<IReadOnlyList<RevocationDto>>> ListRevocations(CancellationToken ct) =>
        Ok(await sender.Send(new ListMyRevocationsQuery(), ct));

    [HttpPost("revocations/{revocationId:long}/explanation")]
    public async Task<ActionResult<ComplaintActionResultDto>> ExplainRevocation(
        long revocationId, RevocationExplanationRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new ExplainRevocationCommand(revocationId, request.Text), ct));

    /// <summary>The notice of the intended revocation or the decision (kind = notice|decision), as .docx.</summary>
    [HttpGet("revocations/{revocationId:long}/documents/{kind}")]
    public async Task<IActionResult> GetRevocationDocument(long revocationId, string kind, CancellationToken ct)
    {
        var doc = await sender.Send(new GetMyRevocationDocumentQuery(revocationId, kind), ct);
        return File(doc.Content, Docx, doc.FileName);
    }
}

/// <summary>
/// The ward's side: accept and resolve complaints against its decisions, record the refund order and
/// the Treasury's refund, and revoke a slot permit in two steps (notice, then decision). Deciding
/// needs the sanction authority; role and ward scoping happen in each handler via IWardActorContext.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ward")]
public sealed class WardSanctionComplaintsController(ISender sender) : ControllerBase
{
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    [HttpGet("sanction-complaints")]
    public async Task<ActionResult<IReadOnlyList<ComplaintDto>>> ListComplaints([FromQuery] string? status, CancellationToken ct) =>
        Ok(await sender.Send(new ListWardComplaintsQuery(status), ct));

    [HttpGet("sanction-complaints/{complaintId:long}")]
    public async Task<ActionResult<ComplaintDto>> GetComplaint(long complaintId, CancellationToken ct) =>
        Ok(await sender.Send(new GetWardComplaintQuery(complaintId), ct));

    /// <summary>Accepts the complaint or refuses it with the reason (Điều 11, 27 Luật Khiếu nại).</summary>
    [HttpPost("sanction-complaints/{complaintId:long}/acceptance")]
    public async Task<ActionResult<ComplaintActionResultDto>> DecideAcceptance(
        long complaintId, ComplaintAcceptanceRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new DecideComplaintAcceptanceCommand(complaintId, request), ct));

    /// <summary>The meeting with the complainant and its minutes (Điều 30).</summary>
    [HttpPost("sanction-complaints/{complaintId:long}/dialogue")]
    public async Task<ActionResult<ComplaintActionResultDto>> RecordDialogue(
        long complaintId, ComplaintDialogueRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RecordComplaintDialogueCommand(complaintId, request), ct));

    /// <summary>Suspends the execution of the fine while the complaint is resolved (Điều 35).</summary>
    [HttpPost("sanction-complaints/{complaintId:long}/suspend-execution")]
    public async Task<ActionResult<ComplaintActionResultDto>> SuspendExecution(
        long complaintId, SuspendExecutionRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new SuspendComplaintExecutionCommand(complaintId, request.DecisionNumber), ct));

    /// <summary>The resolution decision: uphold, amend or annul (Điều 31).</summary>
    [HttpPost("sanction-complaints/{complaintId:long}/resolve")]
    public async Task<ActionResult<ComplaintActionResultDto>> Resolve(
        long complaintId, ResolveComplaintRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new ResolveComplaintCommand(complaintId, request), ct));

    [HttpGet("sanction-complaints/{complaintId:long}/documents/{kind}")]
    public async Task<IActionResult> GetComplaintDocument(long complaintId, string kind, CancellationToken ct)
    {
        var doc = await sender.Send(new GetWardComplaintDocumentQuery(complaintId, kind), ct);
        return File(doc.Content, Docx, doc.FileName);
    }

    [HttpGet("penalty-refunds")]
    public async Task<ActionResult<IReadOnlyList<PenaltyRefundDto>>> ListRefunds([FromQuery] string? status, CancellationToken ct) =>
        Ok(await sender.Send(new ListWardPenaltyRefundsQuery(status), ct));

    /// <summary>The refund order (Lệnh hoàn trả) the decider issued and sent to the Treasury.</summary>
    [HttpPost("penalty-refunds/{refundId:long}/order")]
    public async Task<ActionResult<ComplaintActionResultDto>> RecordOrder(
        long refundId, RefundOrderRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RecordRefundOrderCommand(refundId, request), ct));

    /// <summary>The Treasury's reference once it paid the household back.</summary>
    [HttpPost("penalty-refunds/{refundId:long}/treasury")]
    public async Task<ActionResult<ComplaintActionResultDto>> RecordTreasuryRefund(
        long refundId, TreasuryRefundRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RecordTreasuryRefundCommand(refundId, request), ct));

    /// <summary>What revoking this permit settles today: rent back, deposit and the fees owed.</summary>
    [HttpGet("revocations/preview")]
    public async Task<ActionResult<RevocationSettlementDto>> Preview(
        [FromQuery] long permitId, [FromQuery] string kind, CancellationToken ct) =>
        Ok(await sender.Send(new PreviewRevocationQuery(permitId, kind), ct));

    [HttpGet("revocations")]
    public async Task<ActionResult<IReadOnlyList<RevocationDto>>> ListRevocations([FromQuery] string? status, CancellationToken ct) =>
        Ok(await sender.Send(new ListWardRevocationsQuery(status), ct));

    [HttpGet("revocations/{revocationId:long}")]
    public async Task<ActionResult<RevocationDto>> GetRevocation(long revocationId, CancellationToken ct) =>
        Ok(await sender.Send(new GetWardRevocationQuery(revocationId), ct));

    /// <summary>Step one: the notice of the intended revocation, which opens the time to explain.</summary>
    [HttpPost("revocations")]
    public async Task<ActionResult<ComplaintActionResultDto>> Notice(NoticeRevocationRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new NoticeRevocationCommand(request), ct));

    /// <summary>Step two: the revocation decision, once the household explained or its time ran out.</summary>
    [HttpPost("revocations/{revocationId:long}/decide")]
    public async Task<ActionResult<ComplaintActionResultDto>> Decide(
        long revocationId, DecideRevocationRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new DecideRevocationCommand(revocationId, request), ct));

    [HttpPost("revocations/{revocationId:long}/withdraw")]
    public async Task<ActionResult<ComplaintActionResultDto>> Withdraw(
        long revocationId, WithdrawRevocationRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new WithdrawRevocationCommand(revocationId, request.Reason), ct));

    /// <summary>The transfer that paid the unused rent back.</summary>
    [HttpPost("revocations/{revocationId:long}/rent-refund")]
    public async Task<ActionResult<ComplaintActionResultDto>> RecordRentRefund(
        long revocationId, RentRefundRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RecordRentRefundCommand(revocationId, request.Reference), ct));

    [HttpGet("revocations/{revocationId:long}/documents/{kind}")]
    public async Task<IActionResult> GetRevocationDocument(long revocationId, string kind, CancellationToken ct)
    {
        var doc = await sender.Send(new GetWardRevocationDocumentQuery(revocationId, kind), ct);
        return File(doc.Content, Docx, doc.FileName);
    }
}
