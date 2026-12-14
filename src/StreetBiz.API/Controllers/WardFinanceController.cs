using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Features.WardFinance;

namespace StreetBiz.API.Controllers;

/// <summary>
/// The ward's manual money handling: correct or waive an instalment, waive a penalty, record a
/// payment taken in person, price one slot by hand, refund a deposit. Role and ward scoping happen
/// inside each handler via IWardActorContext, same as WardConfigurationController.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ward/finance")]
public sealed class WardFinanceController(ISender sender) : ControllerBase
{
    [HttpGet("contracts")]
    public async Task<ActionResult<IReadOnlyList<WardFinanceContractListItemDto>>> ListContracts(CancellationToken ct) =>
        Ok(await sender.Send(new ListWardFinanceContractsQuery(), ct));

    [HttpGet("contracts/{contractId:long}")]
    public async Task<ActionResult<WardFinanceContractDetailDto>> GetContract(long contractId, CancellationToken ct) =>
        Ok(await sender.Send(new GetWardFinanceContractQuery(contractId), ct));

    [HttpPost("fee-items/{feeItemId:long}/adjust")]
    public async Task<ActionResult<WardFinanceActionResultDto>> AdjustFeeItem(
        long feeItemId, AdjustFeeItemRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new AdjustFeeItemCommand(feeItemId, request), ct));

    [HttpPost("fee-items/{feeItemId:long}/waive")]
    public async Task<ActionResult<WardFinanceActionResultDto>> WaiveFeeItem(
        long feeItemId, ReasonRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new WaiveFeeItemCommand(feeItemId, request.Reason), ct));

    /// <summary>The State Treasury account the ward's sanction decisions name (Điều 78 Luật XLVPHC).</summary>
    [HttpGet("treasury-account")]
    public async Task<ActionResult<TreasuryAccountDto>> GetTreasuryAccount(CancellationToken ct) =>
        Ok(await sender.Send(new GetWardTreasuryAccountQuery(), ct));

    /// <summary>Sets the ward's Treasury account (sanction authority only; every officer is told).</summary>
    [HttpPut("treasury-account")]
    public async Task<ActionResult<TreasuryAccountDto>> SaveTreasuryAccount(
        SaveTreasuryAccountRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new SaveWardTreasuryAccountCommand(request), ct));

    /// <summary>Treasury statements imported so far, and how many accepted receipts no statement confirmed yet.</summary>
    [HttpGet("treasury-statements")]
    public async Task<ActionResult<TreasuryImportsDto>> ListTreasuryStatements(CancellationToken ct) =>
        Ok(await sender.Send(new ListTreasuryImportsQuery(), ct));

    /// <summary>The lines of one imported statement and the fine each matched.</summary>
    [HttpGet("treasury-statements/{importId:long}")]
    public async Task<ActionResult<IReadOnlyList<TreasuryLineResult>>> GetTreasuryStatement(long importId, CancellationToken ct) =>
        Ok(await sender.Send(new GetTreasuryImportQuery(importId), ct));

    /// <summary>The blank Excel template for a Treasury statement.</summary>
    [HttpGet("treasury-statements/template")]
    public async Task<IActionResult> TreasuryStatementTemplate(CancellationToken ct) =>
        File(await sender.Send(new GetTreasuryTemplateQuery(), ct),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "Bang-ke-thu-phat-Kho-bac.xlsx");

    /// <summary>
    /// Imports the Treasury's statement of collected fines (.xlsx) and matches it to the ward's fines:
    /// waiting receipts it confirms are accepted, fines paid without a receipt are recorded as paid.
    /// </summary>
    [HttpPost("treasury-statements")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ImportTreasuryStatementCommandValidator.MaxBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportTreasuryStatementCommandValidator.MaxBytes + 64 * 1024)]
    public async Task<ActionResult<TreasuryImportSummaryDto>> ImportTreasuryStatement(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest(new ProblemDetails { Title = "Chọn tệp bảng kê Kho bạc (.xlsx)." });
        }

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        return Ok(await sender.Send(new ImportTreasuryStatementCommand(file.FileName, buffer.ToArray()), ct));
    }

    /// <summary>Every unpaid fine of this ward, the longest overdue first (a read: fines are paid to the Treasury).</summary>
    [HttpGet("penalties/unpaid")]
    public async Task<ActionResult<IReadOnlyList<WardUnpaidPenaltyDto>>> ListUnpaidPenalties(CancellationToken ct) =>
        Ok(await sender.Send(new ListWardUnpaidPenaltiesQuery(), ct));

    /// <summary>Treasury receipts households sent for fines of this ward, waiting ones first.</summary>
    [HttpGet("penalty-receipts")]
    public async Task<ActionResult<IReadOnlyList<WardPenaltyReceiptDto>>> ListPenaltyReceipts(
        [FromQuery] string? status, CancellationToken ct) =>
        Ok(await sender.Send(new ListPenaltyReceiptsQuery(status), ct));

    /// <summary>The officer has checked the receipt: the fine is recorded as paid to the Treasury, with its invoice.</summary>
    [HttpPost("penalty-receipts/{receiptId:long}/accept")]
    public async Task<ActionResult<WardFinanceActionResultDto>> AcceptPenaltyReceipt(
        long receiptId, AcceptPenaltyReceiptRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new AcceptPenaltyReceiptCommand(receiptId, request.Note), ct));

    [HttpPost("penalty-receipts/{receiptId:long}/reject")]
    public async Task<ActionResult<WardFinanceActionResultDto>> RejectPenaltyReceipt(
        long receiptId, ReasonRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RejectPenaltyReceiptCommand(receiptId, request.Reason), ct));

    /// <summary>The decider annuls or amends its own sanction decision (Điều 13 NĐ 118/2021). A fine already
    /// paid is refunded by the Treasury on the decider's refund order (mục Hoàn tiền phạt).</summary>
    [HttpPost("penalties/{penaltyId:long}/correct")]
    public async Task<ActionResult<ComplaintActionResultDto>> CorrectPenalty(
        long penaltyId, CorrectPenaltyRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new CorrectPenaltyDecisionCommand(penaltyId, request), ct));

    /// <summary>Điều 77: waives a fine by a decision of the person who imposed it (sanction authority only).</summary>
    [HttpPost("penalties/{penaltyId:long}/waive")]
    public async Task<ActionResult<WardFinanceActionResultDto>> WaivePenalty(
        long penaltyId, WaivePenaltyRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new WaivePenaltyCommand(penaltyId, request.Reason, request.DecisionNumber), ct));

    /// <summary>Điều 77: reduces a fine by a decision of the person who imposed it (sanction authority only).</summary>
    [HttpPost("penalties/{penaltyId:long}/reduce")]
    public async Task<ActionResult<WardFinanceActionResultDto>> ReducePenalty(
        long penaltyId, ReducePenaltyRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new ReducePenaltyCommand(penaltyId, request), ct));

    [HttpPost("offline-payments")]
    public async Task<ActionResult<WardFinanceActionResultDto>> RecordOfflinePayment(
        RecordOfflinePaymentRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RecordOfflinePaymentCommand(request), ct));

    [HttpPut("slots/{slotId:long}/price")]
    public async Task<ActionResult<WardFinanceActionResultDto>> SetSlotPrice(
        long slotId, SetSlotPriceRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new SetSlotPriceCommand(slotId, request), ct));

    [HttpPost("contracts/{contractId:long}/deposit-refund")]
    public async Task<ActionResult<WardFinanceActionResultDto>> RefundDeposit(
        long contractId, RefundDepositRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RefundDepositCommand(contractId, request), ct));
}
