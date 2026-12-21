using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.DTOs.Sidewalk;
using StreetBiz.Application.Features.VendorKyc;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.WardCompliance;

#region DTOs - Enrollment / Registration
public sealed record WardEnrollmentListItemDto(
    string Id,
    string DisplayName,
    string OwnerName,
    string? IdNumber,
    string VendorType,
    string Status,
    string Address,
    DateTime CreatedAt,
    bool FastTrack,
    /// <summary>The real vendor_id a live violation record (RecordWardViolationRequest.VendorId)
    /// must use -- not the registration id in Id above.</summary>
    long VendorId,
    /// <summary>When the current filing was received, and the day its result is due (HkdProcedure).</summary>
    DateTime? SubmittedAt = null,
    DateOnly? ResultDueOn = null,
    bool IsOverdue = false)
{
    /// <summary>Bước 4: the receipt given at reception ({ward}-{yyMMdd}-{0001}), once received.</summary>
    public string? ReceiptNumber { get; init; }

    public DateTime? ReceivedAt { get; init; }

    /// <summary>Working days left until <see cref="ResultDueOn"/> while the file is with the ward (negative once overdue).</summary>
    public int? WorkingDaysLeft { get; init; }

    /// <summary>Bước 5: the specialist reviewing the file.</summary>
    public long? AssignedTo { get; init; }
}

/// <summary>WARD-12 step 1: a household the officer can write a violation record against.</summary>
public sealed record WardViolationTargetDto(
    long VendorId,
    string OwnerName,
    string Phone,
    IReadOnlyList<string> StoreNames,
    IReadOnlyList<WardViolationTargetSlotDto> Slots);

/// <summary>A slot the household holds in this ward under a contract still in force (ACTIVE or SUSPENDED).</summary>
public sealed record WardViolationTargetSlotDto(long ContractId, long SlotId, string SlotCode, string ZoneName, string ContractStatus);

/// <summary>At most <see cref="WardViolationTargets.MaxItems"/> matches; Total counts them all.</summary>
public sealed record WardViolationTargetsDto(IReadOnlyList<WardViolationTargetDto> Items, int Total);

public static class WardViolationTargets
{
    public const int MaxItems = 20;
    public const int MaxQueryLength = 100;
}

public sealed record WardEvidenceDto(
    long EvidenceId,
    string Type,
    string Label,
    string FileUrl);

public sealed record WardEnrollmentDetailDto(
    string Id,
    string DisplayName,
    string OwnerName,
    string? IdNumber,
    string VendorType,
    string Status,
    string Address,
    double? Latitude,
    double? Longitude,
    DateTime CreatedAt,
    string? ReviewReason,
    string? ReviewedBy,
    DateTime? ReviewedAt,
    IReadOnlyList<WardEvidenceDto> Evidence,
    AiDocumentCheckResult? AiCheck,
    // ---- Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC: hồ sơ đầy đủ để cán bộ thẩm định ----
    WardOwnerProfileDto OwnerProfile,
    WardBusinessProfileDto BusinessProfile,
    DateTime? FoodSafetyCommitmentAt,
    IReadOnlyList<WardHouseholdMemberDto> HouseholdMembers,
    // ---- KYC gate: cán bộ phải tự xác nhận trước khi được Duyệt (BR-41) ----
    bool IdentityVerified,
    DateTime? IdentityVerifiedAt,
    string? IdentityVerifiedByName,
    string? IdentityVerificationNote,
    /// <summary>Server-recorded eKYC scores (CCCD OCR, liveness) for this registration.
    /// Evidence for the officer's own decision -- never a substitute for it.</summary>
    IReadOnlyList<KycCheckRecord> KycChecks,
    /// <summary>X01: the vendor filled this in with the voice assistant and accepted its draft
    /// themselves before filing. Shown as "[AI] soạn từ lời kể — người bán đã xác nhận".</summary>
    bool AssistedByAi = false,
    /// <summary>The registration procedure: receipt and due day, the conditions checked before a
    /// certificate is issued, the fee, and the certificate itself (HkdProcedure).</summary>
    WardEnrollmentProcedureDto? Procedure = null)
{
    /// <summary>Bước 2/6: NEW_REGISTRATION, EXISTING_CERTIFICATE (route A) or EXEMPT_ITINERANT.</summary>
    public string? EntryRoute { get; init; }

    /// <summary>Bước 6: the household business code (declared on route A, issued on approval otherwise).</summary>
    public string? HouseholdBusinessCode { get; init; }

    /// <summary>Bước 6: SIMULATED or EXTERNAL once a code is on file.</summary>
    public string? CertificateSource { get; init; }

    public string? ManagingTaxOffice { get; init; }
}

/// <summary>
/// Where a filed registration stands in the procedure at the registration office. Checks lists
/// every condition the office verifies before issuing the certificate; APPROVE is refused while
/// any of them fails.
/// </summary>
public sealed record WardEnrollmentProcedureDto(
    string? ReceiptNumber,
    DateTime? SubmittedAt,
    DateOnly? ResultDueOn,
    bool IsOverdue,
    WardEnrollmentFeeDto? Fee,
    string? CertificateNumber,
    DateTime? CertificateIssuedAt,
    IReadOnlyList<WardProcedureCheckDto> Checks)
{
    /// <summary>Bước 4: when the ward received the file (its receipt number is given then).</summary>
    public DateTime? ReceivedAt { get; init; }

    /// <summary>Bước 4: working days until ResultDueOn while the file is with the ward; negative once overdue.</summary>
    public int? WorkingDaysLeft { get; init; }
}

public sealed record WardEnrollmentFeeDto(
    string Status,
    decimal? Amount,
    string? ReceiptNumber,
    DateTime RecordedAt,
    string? RecordedByName);

/// <summary>One condition checked before approval: DOCUMENTS, IDENTITY, NAME, BUSINESS_LINE or FEE.</summary>
public sealed record WardProcedureCheckDto(string Key, string Label, bool Passed, string Detail);

/// <summary>The registration fee: paid (with the amount and the receipt number) or exempt.</summary>
public sealed record RecordEnrollmentFee(bool Exempt, decimal? Amount, string? ReceiptNumber);

/// <summary>The procedure documents: the filing receipt, the certificate, the notice of a decision.</summary>
public static class HkdProcedureDocumentKinds
{
    public const string Receipt = "receipt";
    public const string Certificate = "certificate";
    public const string Notice = "notice";
    public static bool IsValid(string? kind) => kind is Receipt or Certificate or Notice;
}

public sealed record WardOwnerProfileDto(
    DateOnly? DateOfBirth,
    string? Gender,
    string? Ethnicity,
    string? Nationality,
    string? IdType,
    DateOnly? IdIssuedDate,
    string? IdIssuedPlace,
    string? PermanentAddress,
    string? ContactAddress);

public sealed record WardBusinessProfileDto(
    string? BusinessLine,
    string? BusinessLineCode,
    decimal? CapitalAmount,
    int? LaborCount,
    DateOnly? PlannedStartDate);

public sealed record WardHouseholdMemberDto(
    string FullName,
    DateOnly? DateOfBirth,
    string? IdNumber,
    string? RelationshipToOwner,
    decimal? CapitalContribution);

public sealed record WardEnrollmentDecision(
    string Decision,
    string Reason,
    string ExpectedStatus);

/// <summary>
/// A Ward Authority officer's manual confirmation that they compared the vendor in person (or
/// the uploaded photo) against the physical/chip CCCD. Required before DecideEnrollmentAsync
/// will accept an APPROVE decision -- AI-OCR alone never satisfies this (BR-41).
/// </summary>
/// <param name="IdNumber">
/// The 12-digit number read off the original CCCD, for a file that has none: the household may
/// decline the AI scan, and the tax gateway needs the number. Ignored when it matches the file.
/// </param>
public sealed record ConfirmEnrollmentIdentity(string Note, string? IdNumber = null);
#endregion

#region DTOs - Temporary Sidewalk Usage Permit / Application
public sealed record WardRentalApplicationListItemDto(
    string Id,
    string ApplicationMethod,
    int RequestedTermDays,
    string Status,
    string VendorName,
    string SlotCode,
    string SlotStreet,
    decimal PricePerDay,
    DateTime CreatedAt);

public sealed record WardRentalApplicationDetailDto(
    string Id,
    string ApplicationMethod,
    int RequestedTermDays,
    string Status,
    long RegistrationId,
    string RegistrationStatus,
    string VendorName,
    string VendorPhone,
    long SlotId,
    string SlotCode,
    string SlotStreet,
    decimal SlotWidth,
    decimal SlotLength,
    decimal PricePerDay,
    DateTime CreatedAt,
    string? ReviewReason,
    string? ReviewedBy,
    DateTime? ReviewedAt,
    bool CanApprove,
    IReadOnlyList<string> Blockers,
    /// <summary>What approving it will bill (rent after any quarterly discount, fees, deposit) --
    /// the same quote the vendor applied against.</summary>
    decimal TotalFee = 0m,
    decimal RentFee = 0m,
    decimal Deposit = 0m);

public sealed record WardRentalApplicationDecision(
    string Decision,
    string Reason,
    string ExpectedStatus);
#endregion

#region DTOs - On-site Inspection & Permit Verification
public sealed record InspectWardPermitRequest(
    string PermitCodeOrPayload,
    double? Latitude,
    double? Longitude,
    string? InspectionPhotoUrl);

public sealed record InspectWardPermitResult(
    bool Found,
    bool IsValid,
    string EffectiveStatus,
    long? PermitId,
    long? ContractId,
    long? VendorId,
    string? VendorName,
    long? SlotId,
    string? SlotCode,
    string? SlotStreet,
    decimal? Width,
    decimal? Length,
    DateOnly? StartDate,
    DateOnly? EndDate,
    double? SlotLatitude,
    double? SlotLongitude,
    double? DistanceMeters,
    bool IsLocationMatched,
    string? LocationWarning,
    AiEncroachmentResult? AiVisionResult,
    /// <summary>False when the slot belongs to another ward: only the permit's validity is shown
    /// (as the public check shows it) and the ids an officer would act on are left out.</summary>
    bool IsOwnWard = true,
    /// <summary>Size, orientation, neighbours and landmarks to check the stall with a tape;
    /// only for a slot of the officer's own ward.</summary>
    SlotSurveyDto? Survey = null,
    /// <summary>This scan, for a record made from it (RecordWardViolationRequest.InspectionScanId); own ward only.</summary>
    long? ScanId = null);

public sealed record WardPermitActionRequest(
    string Action,
    string Reason,
    /// <summary>SUSPEND only: how long the ward, as the issuer of the permit, suspends it,
    /// 1-24 months. The permit is back in force the day after the last day. Null suspends it
    /// until the ward lifts it. This is a management measure of the issuing authority under the
    /// slot-leasing rules, not the tước-giấy-phép sanction of Điều 25 Luật XLVPHC, which only a
    /// sanction decision imposes (<see cref="SanctionWardViolationRequest.PermitSuspensionMonths"/>).</summary>
    int? SuspensionMonths = null);
#endregion

#region DTOs - Violations & Sanctions
public sealed record PenaltyScheduleItemDto(
    int ScheduleId,
    string ViolationType,
    string ViolationTypeName,
    decimal PenaltyAmount,
    string? LegalBasis,
    /// <summary>What the decree allows for this behaviour besides the fine: a warning (Điều 22),
    /// a tước-giấy-phép frame in months (Điều 25, both or neither), confiscation (Điều 26).</summary>
    bool AllowsWarning = false,
    int? PermitSuspensionMinMonths = null,
    int? PermitSuspensionMaxMonths = null,
    bool AllowsConfiscation = false);

/// <summary>
/// The violator's identity block on Mẫu 01 (họ tên, ngày sinh, số định danh, nơi ở...) is never
/// taken from the request either: it is copied server-side from the vendor's own registration at
/// the moment of recording (see RecordViolationAsync), the same "frozen snapshot" reasoning as the
/// sanction signer -- a later change to that registration must not rewrite past evidence.
/// </summary>
public sealed record RecordWardViolationRequest(
    long? ContractId,
    long? SlotId,
    long? VendorId,
    string ViolationType,
    string Description,
    string? EvidenceUrl,
    /// <summary>Mẫu 01 mục "tại(3)": where the record is being written up. Null defaults to the
    /// slot's own address at RecordViolationAsync time.</summary>
    string? PreparedLocation = null,
    /// <summary>Mẫu 01 mục 2: required only when the violator will not/cannot sign; both null is
    /// the normal case.</summary>
    string? WitnessName = null,
    string? WitnessRole = null,
    string? WitnessOccupation = null,
    string? WitnessAddress = null,
    /// <summary>Mẫu 01 mục 9.</summary>
    string? ContainmentMeasures = null,
    /// <summary>Mẫu 01 mục 10 (Điều 61 Luật XLVPHC). WitnessRole/Method null unless True.</summary>
    bool ExplanationRequired = false,
    string? ExplanationMethod = null,
    /// <summary>WARD-19: the citizen report this record is raised from. It must be PENDING, in the
    /// officer's ward and about the same vendor or slot; the record is then CUSTOMER_REPORT and the
    /// report closes as VIOLATION_RECORDED in the same transaction. One record per report.</summary>
    long? SourceReportId = null,
    /// <summary>Điều 125 Luật XLVPHC: things held at the scene as exhibits, listed on the record.
    /// Each stays HELD until the sanction decision confiscates it or gives it back.</summary>
    IReadOnlyList<ViolationExhibitInput>? Exhibits = null,
    /// <summary>When the violation happened, if not now (the limitation of Điều 6 runs from it). Never
    /// in the future, never more than a year back.</summary>
    DateTime? OccurredAt = null,
    /// <summary>The officer's own QR scan at the slot that found the violation (Điều 58). A record raised
    /// from a citizen's report needs it -- made after the report, near the slot, within 12 hours -- or
    /// a <see cref="VerificationNote"/>.</summary>
    long? InspectionScanId = null,
    /// <summary>Điều 59: the written verification that took the place of finding the violation on the
    /// spot, naming each source it checked (two independent reports, the household's admission, a
    /// public camera).</summary>
    string? VerificationNote = null);

/// <summary>
/// One exhibit as held (Điều 125 Luật XLVPHC): what it is, how many, of what unit, its condition
/// (khoản 9), the ground for holding it (khoản 1: VERIFY, PREVENT or ENFORCE), whether it was
/// sealed in the violator's presence or why not (khoản 3), and its photo (a file the officer
/// uploaded). Held after the record: signed by the violator, or by the witness named.
/// </summary>
public sealed record ViolationExhibitInput(
    string Description,
    decimal Quantity,
    string Unit,
    string? PhotoUrl = null,
    string? Condition = null,
    string? HoldGround = null,
    bool Sealed = false,
    string? UnsealedReason = null,
    bool? ViolatorSigned = null,
    string? WitnessName = null);

/// <summary>
/// Điều 125 khoản 2 and 8: the hold decision of a holder of the power to hold for exhibits an
/// officer held without one, issued within 24 hours of the hold.
/// </summary>
public sealed record ExhibitHoldDecisionRequest(string DecisionNumber, IReadOnlyList<long> ExhibitIds);

/// <summary>
/// Điều 125 khoản 8: a decision extending the hold to <paramref name="Until"/>, at most 1 month
/// from the day held on EXPLANATION_OR_VERIFICATION, 2 months on COMPLEX.
/// </summary>
public sealed record ExtendExhibitHoldRequest(
    IReadOnlyList<long> ExhibitIds,
    string Ground,
    DateOnly Until,
    string DecisionNumber,
    string Reason);

/// <summary>Gives back an exhibit held by mistake, before the sanction decision.</summary>
public sealed record ReturnViolationExhibitRequest(string Note);

public sealed record ViolationExhibitDto(
    long ExhibitId,
    string Description,
    decimal Quantity,
    string Unit,
    string? PhotoUrl,
    string Status,
    DateTime HeldAt,
    DateTime? ResolvedAt,
    string? ResolutionNote,
    string Condition,
    string HoldGround,
    bool Sealed,
    string? UnsealedReason,
    bool HeldWithRecord,
    bool? ViolatorSigned,
    string? WitnessName,
    /// <summary>The last day of the hold (7 working days from the day held, or as extended).</summary>
    DateOnly HoldUntil,
    string? HoldDecisionNumber,
    DateTime? HoldDecidedAt,
    string? HoldExtensionGround,
    string? HoldExtensionDecisionNumber,
    string? HoldExtensionReason,
    /// <summary>Still held, with no hold decision more than 24 hours after the hold: to be given back at once.</summary>
    bool HoldDecisionOverdue,
    /// <summary>Still held after the last day of the hold: to be given back unless extended.</summary>
    bool HoldExpired);

public sealed record RecordExplanationRequest(string Content);

/// <summary>Mẫu 01's handover block, or the separate "Biên bản về việc không nhận quyết định..."
/// when the violator refuses -- Refused and RefusalReason go together.</summary>
public sealed record DeliverViolationRequest(
    string? DeliveredToName,
    bool Refused,
    string? RefusalReason);

/// <summary>
/// The signer is never taken from the request: it is the authenticated officer, and only an
/// officer whose account carries UserAccounts.sanction_authority_title (Chairman/Vice-Chairman of
/// the Ward People's Committee, or a written delegate) may sign. The patrolling officer who filed
/// the violation record has no such authority under the Law on Handling of Administrative Violations.
/// </summary>
public sealed record SanctionWardViolationRequest(
    int PenaltyScheduleId,
    string DecisionNumber,
    string? Notes,
    /// <summary>Required (and audited) when the violation is marked ExplanationRequired and its
    /// explanation_deadline_at has not passed with no explanation received yet -- Điều 61 Luật
    /// XLVPHC gives the violator that window before a decision may issue.</summary>
    bool AcknowledgeEarlySanction = false,
    /// <summary>The officer's own figure, inside the legal bracket of the chosen rate (Điều 23
    /// khoản 4 Luật XLVPHC lets the amount move with mitigating/aggravating circumstances). Null
    /// applies the configured rate unchanged; any other figure needs <see cref="AmountReason"/>.</summary>
    long? AmountOverride = null,
    string? AmountReason = null,
    /// <summary>Days the decision gives to pay (Điều 73 Luật XLVPHC: at least 10). Null means 10.</summary>
    int? PaymentDueDays = null,
    /// <summary>The main sanction (Điều 21-22): FINE, the default, or WARNING. A warning still
    /// cites the chosen rate row's legal basis, but costs nothing, takes no amount override and
    /// needs <see cref="WarningReason"/> (first, minor violation, mitigating circumstances).</summary>
    string SanctionForm = "FINE",
    string? WarningReason = null,
    /// <summary>Additional sanction (Điều 25): suspend the contract's permit for a number of
    /// months inside the rate row's frame, from today. Null imposes none. Needs a record against
    /// a contract with a permit in force. A term other than the frame's middle needs
    /// <see cref="PermitSuspensionReason"/> (mitigating or aggravating circumstances).</summary>
    int? PermitSuspensionMonths = null,
    /// <summary>Additional sanction (Điều 26): the held exhibits this decision confiscates, each
    /// under a hold decision, and only for a serious violation committed intentionally
    /// (<see cref="ConfiscationIntentional"/>). Every other exhibit still held is given back.</summary>
    IReadOnlyList<long>? ConfiscatedExhibitIds = null,
    string? PermitSuspensionReason = null,
    bool ConfiscationIntentional = false);

public sealed record WardViolationListItemDto(
    long ViolationId,
    long? ContractId,
    string? SlotCode,
    string? VendorName,
    string ViolationType,
    string ViolationTypeName,
    string Status,
    decimal? PenaltyAmount,
    DateTime RecordedAt,
    string RecordedByName);

public sealed record WardViolationDetailDto(
    long ViolationId,
    long? ContractId,
    long? SlotId,
    string? SlotCode,
    long? VendorId,
    string? VendorName,
    string ViolationType,
    string ViolationTypeName,
    string? Description,
    string? EvidenceUrl,
    DateTime RecordedAt,
    string RecordedByName,
    string Status,
    decimal? PenaltyAmount,
    string? SanctionDecisionNumber,
    string? SignerName,
    string? SignerTitle,
    DateTime? SanctionedAt,
    int RecentViolationCount90Days,
    AiLegalSuggestion? AiSuggestion,
    // ---- Mẫu 01 (Biên bản vi phạm hành chính, NĐ 118/2021/NĐ-CP) ----
    string? BienBanSo,
    string? PreparedLocation,
    string? WitnessName,
    string? WitnessRole,
    string? WitnessOccupation,
    string? WitnessAddress,
    string? ViolatorFullName,
    DateOnly? ViolatorDateOfBirth,
    string? ViolatorGender,
    string? ViolatorNationality,
    string? ViolatorIdNumber,
    DateOnly? ViolatorIdIssuedDate,
    string? ViolatorIdIssuedPlace,
    string? ViolatorAddress,
    string? ContainmentMeasures,
    bool ExplanationRequired,
    string? ExplanationMethod,
    DateTime? ExplanationDeadlineAt,
    DateTime? ExplanationReceivedAt,
    string? ExplanationContent,
    DateTime? DeliveredAt,
    string? DeliveredToName,
    bool DeliveryRefused,
    string? DeliveryRefusalReason,
    // ---- Phase A: advisory-only permit-revocation flag (WardCompliancePolicies) ----
    WardComplianceFlagDto ComplianceFlag,
    // ---- Forms of the sanction (Điều 21-26 Luật XLVPHC) ----
    /// <summary>WARNING or FINE once a decision is issued; null while the record awaits one.</summary>
    string? SanctionForm = null,
    string? WarningReason = null,
    int? PermitSuspensionMonths = null,
    /// <summary>The last day of the permit's current suspension, when it has a term.</summary>
    DateOnly? PermitSuspendedUntil = null,
    IReadOnlyList<ViolationExhibitDto>? Exhibits = null,
    string? PermitSuspensionReason = null,
    /// <summary>Điều 22: the violator was 14 to under 16 on the day of the violation, so a
    /// warning may be given whatever the rate row allows.</summary>
    bool ViolatorIsMinorForWarning = false,
    /// <summary>The evidence chain: the scan, the photos and what the server can vouch for, the
    /// limitation and the time to decide.</summary>
    StreetBiz.Application.Features.SanctionComplaints.ViolationEvidenceDto? Evidence = null);

/// <summary>Advisory only -- never blocks or auto-triggers anything (BR-41). Null thresholds
/// mean the ward has not configured that part of the policy, so that half of the flag never
/// lights up. SanctionedViolationCount only counts violations with an issued sanction decision,
/// never a bare biên bản still open or awaiting giải trình (Điều 61).</summary>
public sealed record WardComplianceFlagDto(
    int? ViolationThreshold,
    int SanctionedViolationCount,
    bool ViolationThresholdReached,
    int? UnpaidPenaltyGraceDays,
    bool HasOverduePenalty,
    int? OverduePenaltyDays);

public sealed record WardViolationDocumentDto(byte[] Content, string FileName);
#endregion

#region DTOs - Insights (rule-based, no LLM)
public sealed record RiskScoreBreakdownItem(string Reason, int Points);

public sealed record WardRiskQueueItemDto(
    string RegistrationId,
    string DisplayName,
    int Score,
    IReadOnlyList<RiskScoreBreakdownItem> Breakdown);

public sealed record WardPatrolHeatmapPointDto(
    int? ZoneId,
    string? ZoneName,
    int DayOfWeek,
    int HourOfDay,
    int ViolationCount);
#endregion

#region AI Assistant Models
public sealed record AiDocumentCheckResult(
    int MatchPercentage,
    bool IsMatch,
    bool NeedsManualVerification,
    string Summary,
    IReadOnlyList<string> Discrepancies,
    bool IsAiGenerated,
    long? AiLogId = null);

public sealed record AiEncroachmentResult(
    bool DetectedEncroachment,
    double EncroachmentDistanceCm,
    string Analysis,
    IReadOnlyList<string> VisualCues,
    bool IsAiGenerated,
    long? AiLogId = null);

/// <summary>
/// Fields mirror Mau MBB01 (Nghi dinh 118/2021/ND-CP) instead of one free-form paragraph, so
/// the officer's biên bản is ready to transcribe onto the standard form. LegalBasis is always
/// copied verbatim from the matched PenaltyFeeSchedules row -- the AI drafts HanhViViPham and
/// BienPhapKhacPhuc only, never the legal citation itself.
/// </summary>
public sealed record AiLegalSuggestion(
    string ViolationType,
    int? PenaltyScheduleId,
    string? LegalBasis,
    decimal? SuggestedPenaltyAmount,
    string HanhViViPham,
    string BienPhapKhacPhuc,
    bool IsAiGenerated,
    long? AiLogId = null);

public sealed record AiIdExtractionResult(
    string? IdNumber,
    string? FullName,
    string? Address,
    int ConfidencePercent,
    bool IsAiGenerated,
    string? Source = null,
    string? TamperingAlert = null);
#endregion

#region DTOs - Renewal Requests (WARD-09)
public sealed record WardRenewalListItemDto(
    string Id,
    long ContractId,
    string SlotCode,
    string SlotStreet,
    string VendorName,
    string Status,
    int RequestedTermDays,
    DateOnly CurrentEndDate,
    DateOnly ProposedEndDate,
    decimal PricePerDay,
    decimal TotalFee,
    bool IsFastTrackEligible,
    int ViolationCount,
    DateTime CreatedAt,
    /// <summary>NĐ 241/2026 Điều 21 (sửa NĐ 165/2024): hạn xử lý hồ sơ 3 ngày làm việc, tính từ
    /// ngày kế tiếp ngày nộp đến hết ngày làm việc thứ ba (BusinessCalendar, có ngày nghỉ lễ). Ngày
    /// lễ chưa công bố khi phát hành phải được thêm vào cấu hình BusinessCalendar.</summary>
    DateTime SlaDueAt,
    bool IsOverdue);

public sealed record WardVendorComplianceScorecardDto(
    int TotalInspections,
    int ViolationCount,
    int UnpaidPenaltyCount,
    decimal TotalPenaltyAmount,
    int ReportCount,
    string CurrentPermitStatus,
    bool IsCleanRecord);

public sealed record WardRenewalDetailDto(
    string Id,
    long ContractId,
    string Status,
    int RequestedTermDays,
    DateOnly CurrentEndDate,
    DateOnly ProposedEndDate,
    int RemainingDaysOnCurrentContract,
    // Slot info
    long SlotId,
    string SlotCode,
    string SlotStreet,
    decimal SlotWidth,
    decimal SlotLength,
    decimal PricePerDay,
    decimal TotalEstimatedFee,
    // Vendor info
    long VendorId,
    string VendorName,
    string VendorPhone,
    string VendorType,
    long RegistrationId,
    string RegistrationStatus,
    // Review info
    string? ReviewReason,
    string? ReviewedBy,
    DateTime? ReviewedAt,
    bool CanApprove,
    bool IsFastTrackEligible,
    IReadOnlyList<string> Blockers,
    // Compliance Scorecard
    WardVendorComplianceScorecardDto Scorecard,
    DateTime CreatedAt,
    DateTime SlaDueAt,
    bool IsOverdue);

public sealed record WardRenewalDecision(
    string Decision,
    string Reason,
    string ExpectedStatus);

public sealed record WardRenewalBatchDecisionItemRequest(
    long RenewalId,
    string ExpectedStatus);

public sealed record WardRenewalBatchDecisionRequest(
    IReadOnlyList<WardRenewalBatchDecisionItemRequest> Items,
    string Decision,
    string Reason);

public sealed record WardRenewalBatchDecisionItemResult(
    long RenewalId,
    bool Success,
    string? ErrorMessage = null,
    DateOnly? NewEndDate = null);

public sealed record WardRenewalBatchDecisionResult(
    int TotalRequested,
    int SuccessCount,
    int FailureCount,
    IReadOnlyList<WardRenewalBatchDecisionItemResult> Results);
#endregion

#region Service Interfaces
public interface IWardComplianceService
{
    // Enrollment / Registration
    Task<IReadOnlyList<WardEnrollmentListItemDto>> ListEnrollmentsAsync(
        WardActor actor, string? status, int page, CancellationToken ct, string? vendorType = null, bool assignedToMe = false);

    /// <summary>REG-06: which fast-track conditions a filed registration meets (advisory; the officer still decides).</summary>
    Task<FastTrackCheckDto> CheckFastTrackAsync(WardActor actor, long registrationId, CancellationToken ct);
    Task<WardEnrollmentDetailDto> GetEnrollmentDetailAsync(WardActor actor, long registrationId, CancellationToken ct);
    /// <summary>Mẫu số 01 Phụ lục II, TT 68/2025/TT-BTC, filled with this registration's data, as
    /// a downloadable .docx or .pdf ("docx"|"pdf") -- same content as the vendor's own copy, plus
    /// the officer's name once approved.</summary>
    Task<(byte[] Content, string FileName)> GenerateEnrollmentDocumentAsync(WardActor actor, long registrationId, string format, CancellationToken ct);
    Task<WardEnrollmentDetailDto> DecideEnrollmentAsync(WardActor actor, long registrationId, WardEnrollmentDecision decision, CancellationToken ct);

    /// <summary>
    /// Records the officer's manual identity-verification confirmation (BR-41 KYC gate).
    /// DecideEnrollmentAsync refuses an APPROVE decision until this has been called.
    /// </summary>
    Task<WardEnrollmentDetailDto> ConfirmIdentityAsync(WardActor actor, long registrationId, ConfirmEnrollmentIdentity request, CancellationToken ct);
    Task<WardEnrollmentDetailDto> ClaimEnrollmentAsync(WardActor actor, long registrationId, CancellationToken ct);

    /// <summary>Bước 4: receives a filed registration (SUBMITTED → RECEIVED) with its receipt number and due day.</summary>
    Task<WardEnrollmentDetailDto> ReceiveEnrollmentAsync(WardActor actor, long registrationId, CancellationToken ct);

    /// <summary>Records the registration fee (paid with its receipt, or exempt) on a file under review.</summary>
    Task<WardEnrollmentDetailDto> RecordEnrollmentFeeAsync(WardActor actor, long registrationId, RecordEnrollmentFee request, CancellationToken ct);

    /// <summary>A procedure document of a filed registration in the officer's ward (<see cref="HkdProcedureDocumentKinds"/>).</summary>
    Task<(byte[] Content, string FileName)> GenerateEnrollmentProcedureDocumentAsync(WardActor actor, long registrationId, string kind, CancellationToken ct);

    /// <summary>
    /// Re-runs AI-OCR against the registration's own stored evidence (server-authoritative --
    /// never trusts a client-supplied evidence list or declared name/address). Refuses with an
    /// honest, non-AI result when biometric_consent_at is not set.
    /// </summary>
    Task<AiDocumentCheckResult> ReRunDocumentCheckAsync(WardActor actor, long registrationId, CancellationToken ct);

    // Rental Applications
    Task<IReadOnlyList<WardRentalApplicationListItemDto>> ListRentalApplicationsAsync(WardActor actor, string? status, int page, CancellationToken ct);
    Task<WardRentalApplicationDetailDto> GetRentalApplicationDetailAsync(WardActor actor, long applicationId, CancellationToken ct);
    Task<WardRentalApplicationDetailDto> DecideRentalApplicationAsync(WardActor actor, long applicationId, WardRentalApplicationDecision decision, CancellationToken ct);

    // Renewal Requests (WARD-09)
    Task<IReadOnlyList<WardRenewalListItemDto>> ListRenewalsAsync(WardActor actor, string? status, int page, CancellationToken ct);
    Task<WardRenewalDetailDto> GetRenewalDetailAsync(WardActor actor, long renewalId, CancellationToken ct);
    Task<WardRenewalDetailDto> DecideRenewalAsync(WardActor actor, long renewalId, WardRenewalDecision decision, CancellationToken ct);
    Task<WardRenewalBatchDecisionResult> BatchDecideRenewalsAsync(WardActor actor, WardRenewalBatchDecisionRequest request, CancellationToken ct);

    // On-site Inspection & Permit
    Task<InspectWardPermitResult> InspectPermitAsync(WardActor actor, InspectWardPermitRequest request, CancellationToken ct);
    Task<bool> ExecutePermitActionAsync(WardActor actor, long permitId, WardPermitActionRequest request, CancellationToken ct);

    // Violations & Sanctions
    Task<IReadOnlyList<PenaltyScheduleItemDto>> ListPenaltySchedulesAsync(WardActor actor, DateOnly? asOf, CancellationToken ct);
    Task<IReadOnlyList<WardViolationListItemDto>> ListViolationsAsync(WardActor actor, string? status, int page, CancellationToken ct);
    Task<WardViolationDetailDto> GetViolationDetailAsync(WardActor actor, long violationId, CancellationToken ct);
    Task<WardViolationDetailDto> RecordViolationAsync(WardActor actor, RecordWardViolationRequest request, CancellationToken ct);

    /// <summary>
    /// WARD-12: households of the officer's ward to record a violation against: those with an approved
    /// registration here, or a contract in force on one of its slots. The query matches store name, owner
    /// name, phone number or slot code, ignoring case and Vietnamese accents; empty lists the first ones.
    /// </summary>
    Task<WardViolationTargetsDto> SearchViolationTargetsAsync(WardActor actor, string? query, CancellationToken ct);
    /// <summary>Mẫu 01 mục 10: records the violator's giải trình before a sanction decision.</summary>
    Task<WardViolationDetailDto> RecordExplanationAsync(WardActor actor, long violationId, RecordExplanationRequest request, CancellationToken ct);
    /// <summary>Mẫu 01's handover block / the refusal-to-receive record.</summary>
    Task<WardViolationDetailDto> DeliverViolationAsync(WardActor actor, long violationId, DeliverViolationRequest request, CancellationToken ct);
    Task<WardViolationDetailDto> SanctionViolationAsync(WardActor actor, long violationId, SanctionWardViolationRequest request, CancellationToken ct);
    /// <summary>Điều 125: an exhibit held at the scene, added to a record still awaiting its decision.</summary>
    Task<WardViolationDetailDto> AddExhibitAsync(WardActor actor, long violationId, ViolationExhibitInput request, CancellationToken ct);
    /// <summary>Gives back an exhibit held by mistake, before the decision.</summary>
    Task<WardViolationDetailDto> ReturnExhibitAsync(WardActor actor, long violationId, long exhibitId, ReturnViolationExhibitRequest request, CancellationToken ct);
    /// <summary>Điều 125 khoản 2: the hold decision for exhibits held without one (sanction authority only).</summary>
    Task<WardViolationDetailDto> DecideExhibitHoldAsync(WardActor actor, long violationId, ExhibitHoldDecisionRequest request, CancellationToken ct);
    /// <summary>Điều 125 khoản 8: extends the hold of exhibits under a hold decision (sanction authority only).</summary>
    Task<WardViolationDetailDto> ExtendExhibitHoldAsync(WardActor actor, long violationId, ExtendExhibitHoldRequest request, CancellationToken ct);
    /// <summary>Điều 125 khoản 9: the biên bản tạm giữ of an exhibit held after the record, as .docx.</summary>
    Task<WardViolationDocumentDto> GenerateExhibitHoldDocumentAsync(WardActor actor, long violationId, long exhibitId, CancellationToken ct);
    /// <summary>Fills Mẫu biên bản số 01 (Điều 58 Luật XLVPHC, NĐ 118/2021/NĐ-CP) with this
    /// violation's recorded data and returns it as a downloadable .docx.</summary>
    Task<WardViolationDocumentDto> GenerateViolationDocumentAsync(WardActor actor, long violationId, CancellationToken ct);

    /// <summary>Quyết định xử phạt VPHC (Mẫu quyết định số 02, NĐ 118/2021/NĐ-CP) of a violation in the ward.</summary>
    Task<WardViolationDocumentDto> GeneratePenaltyDecisionDocumentAsync(WardActor actor, long violationId, CancellationToken ct);

    /// <summary>The same decision, for the household it was issued against.</summary>
    Task<WardViolationDocumentDto> GenerateVendorPenaltyDecisionDocumentAsync(long vendorId, long penaltyId, CancellationToken ct);

    // Insights (rule-based)
    Task<IReadOnlyList<WardRiskQueueItemDto>> GetRiskQueueAsync(WardActor actor, CancellationToken ct);
    Task<IReadOnlyList<WardPatrolHeatmapPointDto>> GetPatrolHeatmapAsync(WardActor actor, CancellationToken ct);
}

public interface IAiComplianceService
{
    /// Extracts id_number/full_name/address from a citizen ID photo (multimodal). Never compares
    /// against phone number -- the caller passes only the evidence file URLs to analyze.
    Task<AiIdExtractionResult> ExtractIdDocumentAsync(IReadOnlyList<WardEvidenceDto> evidence, CancellationToken ct);

    /// Compares AI-extracted identity data against the vendor's self-declared profile (SRS AIC-02, "cross-check
    /// registration authenticity"): the declared name and the declared CCCD number are both checked against what the
    /// card says, and any difference is returned as a discrepancy for the officer. The declared id number is the one
    /// the vendor typed in the registration, not the one OCR read.
    Task<AiDocumentCheckResult> CompareDeclaredProfileAsync(
        string declaredName, string? declaredIdNumber, string declaredAddress,
        AiIdExtractionResult extraction, CancellationToken ct);

    /// Multimodal analysis of an on-site inspection photo against the permitted slot dimensions.
    /// photoUrl must resolve to real image bytes fetchable by this service -- never passed as a
    /// bare string inside a text-only prompt.
    Task<AiEncroachmentResult> AnalyzeInspectionPhotoAsync(string photoUrl, double? slotWidth, double? slotLength, CancellationToken ct);

    /// Classifies a violation description into a violation_type and drafts record wording FROM a
    /// pre-existing PenaltyFeeSchedules row -- never invents a legal citation or amount itself.
    Task<AiLegalSuggestion> ClassifyAndDraftAsync(
        string? description, IReadOnlyList<PenaltyScheduleItemDto> availableSchedules, CancellationToken ct);

    /// Answers vendor or officer regulatory inquiries about Road Law 2024, Decree 165/2024/ND-CP,
    /// sidewalk usage permits, and compliance guidelines using fast Groq LLM reasoning.
    Task<string> AnswerVendorAssistantAsync(string question, string? context, CancellationToken ct);

    /// <summary>AIC-04: multimodal assessment of a proposed slot's feasibility from a satellite
    /// crop and/or the vendor's own proposal photo, merged with the system's own rule checks.
    /// Advisory only -- the model never decides; WardAiInsights.AssessProposalAsync (via
    /// AiInsightRules.MergeProposal) is what turns this into a recommendation (BR-41).</summary>
    Task<AiProposalAssessment> AssessProposalSiteAsync(AiProposalSiteInput input, CancellationToken ct);

    /// <summary>AIC-06: writes one short Vietnamese explanation per drifting permit. The numbers
    /// (distance, bearing, pattern) are already decided by AiInsightRules -- this only puts them
    /// into words and suggests a patrol check, never a violation finding.</summary>
    Task<IReadOnlyDictionary<long, string>?> ExplainGeofenceDriftAsync(
        IReadOnlyList<GeofenceDriftFacts> items, CancellationToken ct);

    /// <summary>AIC-07: proposes a price within [MinAllowedPricePerDay, MaxAllowedPricePerDay]
    /// (already computed by AiInsightRules.PriceBaseline) and explains it. Null means no
    /// provider was available; the caller falls back to the baseline price.</summary>
    Task<AiPriceAdvice?> AdviseZonePriceAsync(ZonePriceFacts facts, CancellationToken ct);
}
#endregion

/// <summary>One condition of the REG-06 fast-track check.</summary>
public sealed record FastTrackCriterionDto(string Code, string Label, bool Passed);

/// <summary>Whether every fast-track condition is met. Only orders the queue; never approves.</summary>
public sealed record FastTrackCheckDto(bool Eligible, IReadOnlyList<FastTrackCriterionDto> Criteria);
