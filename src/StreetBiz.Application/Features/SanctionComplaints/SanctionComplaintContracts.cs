using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.SanctionComplaints;

public static class ComplaintMessages
{
    public const string ComplaintNotFound = "Không tìm thấy đơn khiếu nại này.";
    public const string TargetNotFound = "Không tìm thấy quyết định này trong hồ sơ của bạn.";
    public const string RefundNotFound = "Không tìm thấy khoản hoàn tiền phạt này.";
    public const string RevocationNotFound = "Không tìm thấy thông báo hoặc quyết định thu hồi này.";
    public const string NeedsAuthority =
        "Chỉ người có thẩm quyền (Chủ tịch, Phó Chủ tịch UBND phường hoặc người được giao) mới được thực hiện thao tác này.";
    public const string AlreadyOpen = "Quyết định này đang có một đơn khiếu nại chưa giải quyết xong.";
    public const string AlreadyResolved =
        "Khiếu nại lần đầu về quyết định này đã có quyết định giải quyết. Nếu không đồng ý, bạn khiếu nại lần hai "
        + "đến Chủ tịch UBND cấp tỉnh trong 30 ngày hoặc khởi kiện ra Tòa án.";
    public const string Late =
        "Đã quá 90 ngày kể từ ngày có quyết định (Điều 9 Luật Khiếu nại). Nếu có lý do chính đáng (ốm đau, thiên tai...), "
        + "nộp đơn trực tiếp tại UBND phường kèm giấy tờ chứng minh.";
    public const string NotOpen = "Đơn khiếu nại này đã đóng.";
    public const string NotSubmitted = "Đơn đã được xem xét thụ lý.";
    public const string NotAccepted = "Đơn chưa được thụ lý nên chưa làm được việc này.";
    public const string AttachmentNotYours = "Tệp đính kèm không hợp lệ hoặc không phải do bạn tải lên.";
    public const string Declaration =
        "Xác nhận cam đoan nội dung đơn là đúng sự thật. Đơn gửi bằng tài khoản của bạn được coi là đơn có chữ ký (Điều 8 Luật Khiếu nại).";
}

/// <summary>A decision the household may complain about, with the time left to do it.</summary>
public sealed record ComplaintTargetDto(
    string TargetType,
    long TargetId,
    string Title,
    string? DecisionNumber,
    DateOnly DecisionDate,
    decimal? Amount,
    string Status,
    DateOnly LastDayToComplain,
    bool CanComplain,
    string? BlockedReason,
    long? OpenComplaintId);

public sealed record PenaltyRefundDto(
    long RefundId,
    long PenaltyId,
    long? ComplaintId,
    string? PenaltyDecisionNumber,
    string BasisDecisionNumber,
    DateTime BasisDecidedAt,
    decimal FineAmount,
    decimal LateAmount,
    decimal Total,
    string Status,
    string StatusLabel,
    string? AccountHolder,
    string? AccountNumber,
    string? BankName,
    DateTime? AccountSubmittedAt,
    DateOnly? OrderDueOn,
    string? OrderNumber,
    DateOnly? OrderIssuedOn,
    string? TreasuryReference,
    DateOnly? TreasuryRefundedOn,
    DateTime? VendorConfirmedAt,
    DateTime? DisputedAt,
    string? DisputeNote,
    DateTime CreatedAt,
    string? VendorName,
    bool OrderOverdue,
    string NextStep);

public sealed record ComplaintDto(
    long ComplaintId,
    string TargetType,
    long? PenaltyId,
    long? RevocationId,
    long? ViolationId,
    string TargetTitle,
    string? TargetDecisionNumber,
    decimal? TargetAmount,
    DateOnly DecisionDate,
    string Status,
    string Content,
    string RequestedOutcome,
    decimal? RequestedAmount,
    IReadOnlyList<string> Attachments,
    DateTime SubmittedAt,
    DateOnly AcceptanceDueOn,
    DateTime? AcceptedAt,
    string? AcceptanceNote,
    bool IsComplex,
    DateOnly? ResolutionDueOn,
    DateTime? DialogueAt,
    string? DialogueMinutes,
    DateTime? ExecutionSuspendedAt,
    string? SuspensionDecisionNumber,
    string? Outcome,
    string? ResolutionDecisionNumber,
    string? ResolutionSummary,
    decimal? AmendedAmount,
    DateTime? ResolvedAt,
    string? ResolverName,
    string? ResolverTitle,
    DateTime? WithdrawnAt,
    string? VendorName,
    string? SlotCode,
    DateOnly? CurrentDueOn,
    int? DaysLeft,
    bool Overdue,
    string NextStep,
    PenaltyRefundDto? Refund);

/// <summary>The money of a revocation: frozen in the decision, or as it would be if decided today.</summary>
public sealed record RevocationSettlementDto(
    int UnusedDays,
    decimal RentRefund,
    decimal DepositPaid,
    decimal OutstandingFees,
    decimal DepositRefundEstimate,
    DateOnly? DepositRefundDueOn,
    bool Frozen,
    IReadOnlyList<string> Notes);

public sealed record RevocationDto(
    long RevocationId,
    long ContractId,
    long PermitId,
    string? SlotCode,
    string? VendorName,
    string Kind,
    string KindLabel,
    string Grounds,
    string LegalBasis,
    bool BasedOnThreshold,
    string Status,
    DateTime NoticedAt,
    string ExplanationMethod,
    DateOnly ExplanationDueOn,
    string? ExplanationText,
    DateTime? ExplainedAt,
    string? DecisionNumber,
    DateTime? DecidedAt,
    string? SignerName,
    string? SignerTitle,
    string? DecisionReasoning,
    DateOnly? EffectiveOn,
    DateOnly? HandoverDueOn,
    string? UrgentReason,
    RevocationSettlementDto Settlement,
    DateTime? RentRefundedAt,
    string? RentRefundReference,
    DateTime? ClosedAt,
    string? CloseReason,
    bool? Restored,
    bool DepositRefunded,
    string? DecideBlockedReason,
    long? OpenComplaintId,
    string NextStep);

public sealed record ComplaintActionResultDto(string Message, long? Id = null);

public sealed record ComplaintDocumentDto(byte[] Content, string FileName);

// ------------------------------------------------------------------ requests

public sealed record FileComplaintRequest(
    string TargetType,
    long TargetId,
    string Content,
    string RequestedOutcome,
    decimal? RequestedAmount,
    IReadOnlyList<string>? AttachmentUrls,
    bool Declaration);

public sealed record WithdrawComplaintRequest(string? Reason);

/// <summary>Thụ lý (Accept = true) or the written reason it is not accepted (Điều 11, 27).</summary>
public sealed record ComplaintAcceptanceRequest(bool Accept, bool IsComplex, string? Note);

/// <summary>Điều 30: the dialogue, when it was held and its minutes.</summary>
public sealed record ComplaintDialogueRequest(DateTime HeldAt, string Minutes);

/// <summary>Điều 35: suspension of the decision's execution, by a decision of its own number.</summary>
public sealed record SuspendExecutionRequest(string DecisionNumber);

/// <summary>Điều 31: the resolution decision. AmendedAmount only for AMENDED (a fine lowered to it).</summary>
public sealed record ResolveComplaintRequest(string Outcome, string DecisionNumber, string Summary, decimal? AmendedAmount);

public sealed record RefundAccountRequest(string AccountHolder, string AccountNumber, string BankName);

public sealed record RefundDisputeRequest(string Note);

/// <summary>The Lệnh hoàn trả khoản thu ngân sách nhà nước the ward sends to the State Treasury.</summary>
public sealed record RefundOrderRequest(string OrderNumber, DateOnly IssuedOn);

public sealed record TreasuryRefundRequest(string Reference, DateOnly RefundedOn);

/// <summary>
/// Hủy or sửa a sanction decision by the person who made it (NĐ 118/2021 Điều 13, Điều 18 Luật
/// XLVPHC), outside a complaint: ANNUL, or AMEND to <see cref="NewAmount"/>. Always a numbered decision.
/// </summary>
public sealed record CorrectPenaltyRequest(string Change, decimal? NewAmount, string DecisionNumber, string Reason);

public sealed record NoticeRevocationRequest(
    long PermitId,
    string Kind,
    string Grounds,
    string LegalBasis,
    string ExplanationMethod,
    bool BasedOnThreshold);

public sealed record DecideRevocationRequest(string DecisionNumber, string Reasoning, string? UrgentReason);

public sealed record RevocationExplanationRequest(string Text);

public sealed record RentRefundRequest(string Reference);

public sealed record WithdrawRevocationRequest(string Reason);

// ------------------------------------------------------------------ services

/// <summary>A changed sanction decision: annulled, or a fine lowered to <see cref="NewAmount"/>.</summary>
public sealed record PenaltyDecisionChange(
    string Change,
    decimal? NewAmount,
    string DecisionNumber,
    string Reason,
    long? ComplaintId);

public interface ISanctionComplaintService
{
    // household
    Task<IReadOnlyList<ComplaintTargetDto>> ListTargetsAsync(long vendorId, CancellationToken ct);
    Task<IReadOnlyList<ComplaintDto>> ListForVendorAsync(long vendorId, CancellationToken ct);
    Task<ComplaintDto> GetForVendorAsync(long vendorId, long complaintId, CancellationToken ct);
    Task<ComplaintActionResultDto> FileAsync(long vendorId, long userId, FileComplaintRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> WithdrawAsync(long vendorId, long userId, long complaintId, string? reason, CancellationToken ct);
    Task<IReadOnlyList<PenaltyRefundDto>> ListRefundsForVendorAsync(long vendorId, CancellationToken ct);
    Task<ComplaintActionResultDto> SubmitRefundAccountAsync(long vendorId, long userId, long refundId, RefundAccountRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> ConfirmRefundAsync(long vendorId, long userId, long refundId, CancellationToken ct);
    Task<ComplaintActionResultDto> DisputeRefundAsync(long vendorId, long userId, long refundId, string note, CancellationToken ct);
    Task<ComplaintDocumentDto> VendorDocumentAsync(long vendorId, long complaintId, string kind, CancellationToken ct);

    // ward
    Task<IReadOnlyList<ComplaintDto>> ListForWardAsync(WardActor actor, string? status, CancellationToken ct);
    Task<ComplaintDto> GetForWardAsync(WardActor actor, long complaintId, CancellationToken ct);
    Task<ComplaintActionResultDto> DecideAcceptanceAsync(WardActor actor, long complaintId, ComplaintAcceptanceRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> RecordDialogueAsync(WardActor actor, long complaintId, ComplaintDialogueRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> SuspendExecutionAsync(WardActor actor, long complaintId, string decisionNumber, CancellationToken ct);
    Task<ComplaintActionResultDto> ResolveAsync(WardActor actor, long complaintId, ResolveComplaintRequest request, CancellationToken ct);
    Task<ComplaintDocumentDto> WardDocumentAsync(WardActor actor, long complaintId, string kind, CancellationToken ct);
    Task<IReadOnlyList<PenaltyRefundDto>> ListRefundsForWardAsync(WardActor actor, string? status, CancellationToken ct);
    Task<ComplaintActionResultDto> RecordRefundOrderAsync(WardActor actor, long refundId, RefundOrderRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> RecordTreasuryRefundAsync(WardActor actor, long refundId, TreasuryRefundRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> CorrectPenaltyAsync(WardActor actor, long penaltyId, CorrectPenaltyRequest request, CancellationToken ct);
}

public interface IPermitRevocationService
{
    Task<RevocationSettlementDto> PreviewAsync(WardActor actor, long permitId, string kind, CancellationToken ct);
    Task<ComplaintActionResultDto> NoticeAsync(WardActor actor, NoticeRevocationRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> DecideAsync(WardActor actor, long revocationId, DecideRevocationRequest request, CancellationToken ct);
    Task<ComplaintActionResultDto> WithdrawAsync(WardActor actor, long revocationId, string reason, CancellationToken ct);
    Task<ComplaintActionResultDto> RecordRentRefundAsync(WardActor actor, long revocationId, string reference, CancellationToken ct);
    Task<IReadOnlyList<RevocationDto>> ListForWardAsync(WardActor actor, string? status, CancellationToken ct);
    Task<RevocationDto> GetForWardAsync(WardActor actor, long revocationId, CancellationToken ct);
    Task<ComplaintDocumentDto> WardDocumentAsync(WardActor actor, long revocationId, string kind, CancellationToken ct);
    Task<IReadOnlyList<RevocationDto>> ListForVendorAsync(long vendorId, CancellationToken ct);
    Task<ComplaintActionResultDto> ExplainAsync(long vendorId, long userId, long revocationId, string text, CancellationToken ct);
    Task<ComplaintDocumentDto> VendorDocumentAsync(long vendorId, long revocationId, string kind, CancellationToken ct);
}

/// <summary>
/// Who may open an evidence file of the sanction workflow besides its uploader: the ward's officers
/// (the file of a violation, an inspection or a complaint of their ward) and the household the
/// violation is against (the evidence used against it, so it can answer or complain).
/// </summary>
public interface ISanctionEvidenceAccess
{
    Task<bool> BelongsToWardAsync(string fileUrl, int wardId, CancellationToken ct);
    Task<bool> VisibleToVendorUserAsync(string fileUrl, long userId, CancellationToken ct);
}

/// <summary>Deadline reminders for complaints, refunds and revocations, run on a timer.</summary>
public interface ISanctionDeadlineSweeper
{
    Task<int> SweepAsync(CancellationToken ct);
}

/// <summary>The documents each record prints.</summary>
public static class ComplaintDocumentKinds
{
    /// <summary>Đơn khiếu nại (Điều 8).</summary>
    public const string Application = "application";
    /// <summary>Thông báo thụ lý / không thụ lý (Điều 27, 11).</summary>
    public const string Acceptance = "acceptance";
    /// <summary>Quyết định giải quyết khiếu nại lần đầu (Điều 31).</summary>
    public const string Resolution = "resolution";
    /// <summary>Thông báo dự kiến thu hồi.</summary>
    public const string RevocationNotice = "notice";
    /// <summary>Quyết định thu hồi.</summary>
    public const string RevocationDecision = "decision";
}
