using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.WardCompliance;

#region Enrollment / Registration Use Cases
public sealed record SearchWardViolationTargetsQuery(string? Query) : IRequest<WardViolationTargetsDto>;

public sealed class SearchWardViolationTargetsQueryValidator : AbstractValidator<SearchWardViolationTargetsQuery>
{
    public SearchWardViolationTargetsQueryValidator() =>
        RuleFor(x => x.Query).MaximumLength(WardViolationTargets.MaxQueryLength)
            .WithMessage($"Từ khoá tìm kiếm tối đa {WardViolationTargets.MaxQueryLength} ký tự.");
}

public sealed class SearchWardViolationTargetsQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<SearchWardViolationTargetsQuery, WardViolationTargetsDto>
{
    public async Task<WardViolationTargetsDto> Handle(SearchWardViolationTargetsQuery request, CancellationToken cancellationToken) =>
        await complianceService.SearchViolationTargetsAsync(
            await actorContext.RequireAsync(cancellationToken), request.Query, cancellationToken);
}

public sealed record ListWardEnrollmentsQuery(string? Status, int Page = 1, string? VendorType = null, bool AssignedToMe = false)
    : IRequest<IReadOnlyList<WardEnrollmentListItemDto>>;

public sealed class ListWardEnrollmentsQueryValidator : AbstractValidator<ListWardEnrollmentsQuery>
{
    public ListWardEnrollmentsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0);
    }
}

public sealed class ListWardEnrollmentsQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ListWardEnrollmentsQuery, IReadOnlyList<WardEnrollmentListItemDto>>
{
    public async Task<IReadOnlyList<WardEnrollmentListItemDto>> Handle(
        ListWardEnrollmentsQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ListEnrollmentsAsync(
            actor, request.Status, request.Page, cancellationToken, request.VendorType, request.AssignedToMe);
    }
}

public sealed record GetWardEnrollmentDetailQuery(long Id) : IRequest<WardEnrollmentDetailDto>;

public sealed class GetWardEnrollmentDetailQueryValidator : AbstractValidator<GetWardEnrollmentDetailQuery>
{
    public GetWardEnrollmentDetailQueryValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
    }
}

public sealed class GetWardEnrollmentDetailQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetWardEnrollmentDetailQuery, WardEnrollmentDetailDto>
{
    public async Task<WardEnrollmentDetailDto> Handle(
        GetWardEnrollmentDetailQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GetEnrollmentDetailAsync(actor, request.Id, cancellationToken);
    }
}

public sealed record GenerateEnrollmentDocumentQuery(long Id, string Format) : IRequest<(byte[] Content, string FileName)>;

public sealed class GenerateEnrollmentDocumentQueryValidator : AbstractValidator<GenerateEnrollmentDocumentQuery>
{
    public GenerateEnrollmentDocumentQueryValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Format).Must(f => f is "docx" or "pdf").WithMessage("Định dạng phải là docx hoặc pdf.");
    }
}

public sealed class GenerateEnrollmentDocumentQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GenerateEnrollmentDocumentQuery, (byte[] Content, string FileName)>
{
    public async Task<(byte[] Content, string FileName)> Handle(
        GenerateEnrollmentDocumentQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GenerateEnrollmentDocumentAsync(actor, request.Id, request.Format, cancellationToken);
    }
}

public sealed record DecideWardEnrollmentCommand(
    long Id,
    WardEnrollmentDecision Decision) : IRequest<WardEnrollmentDetailDto>;

public sealed class DecideWardEnrollmentCommandValidator : AbstractValidator<DecideWardEnrollmentCommand>
{
    public DecideWardEnrollmentCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Decision.Decision).Must(d => d is "APPROVE" or "REJECT" or "MORE_INFO")
            .WithMessage("Quyết định phải là APPROVE, REJECT hoặc MORE_INFO.");
        RuleFor(x => x.Decision.Reason)
            .NotEmpty().WithMessage("Lý do quyết định không được để trống.")
            .MaximumLength(500).WithMessage("Lý do quyết định không quá 500 ký tự.");
        RuleFor(x => x.Decision.ExpectedStatus).NotEmpty().WithMessage("Thiếu trạng thái hồ sơ kỳ vọng.");
    }
}

public sealed class DecideWardEnrollmentCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<DecideWardEnrollmentCommand, WardEnrollmentDetailDto>
{
    public async Task<WardEnrollmentDetailDto> Handle(
        DecideWardEnrollmentCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.DecideEnrollmentAsync(actor, request.Id, request.Decision, cancellationToken);
    }
}

/// <summary>BR-41 KYC gate: the officer's manual confirmation that they compared the vendor
/// against their physical/chip CCCD. Required before DecideWardEnrollmentCommand's APPROVE.</summary>
public sealed record ConfirmEnrollmentIdentityCommand(
    long Id,
    ConfirmEnrollmentIdentity Request) : IRequest<WardEnrollmentDetailDto>;

public sealed class ConfirmEnrollmentIdentityCommandValidator : AbstractValidator<ConfirmEnrollmentIdentityCommand>
{
    public ConfirmEnrollmentIdentityCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.Note)
            .NotEmpty().WithMessage(RegMessages.IdentityVerificationNoteRequired)
            .MaximumLength(500);
        RuleFor(x => x.Request.IdNumber)
            .Matches(@"^\d{12}$").WithMessage(RegMessages.OfficerIdNumberFormat)
            .When(x => !string.IsNullOrWhiteSpace(x.Request.IdNumber));
    }
}

public sealed class ConfirmEnrollmentIdentityCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ConfirmEnrollmentIdentityCommand, WardEnrollmentDetailDto>
{
    public async Task<WardEnrollmentDetailDto> Handle(
        ConfirmEnrollmentIdentityCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ConfirmIdentityAsync(actor, request.Id, request.Request, cancellationToken);
    }
}
#endregion

/// <summary>Bước 4: the ward receives a filed registration and gives it a receipt number and due day.</summary>
public sealed record ReceiveWardEnrollmentCommand(long Id) : IRequest<WardEnrollmentDetailDto>;

public sealed class ReceiveWardEnrollmentCommandValidator : AbstractValidator<ReceiveWardEnrollmentCommand>
{
    public ReceiveWardEnrollmentCommandValidator() => RuleFor(x => x.Id).GreaterThan(0);
}

public sealed class ReceiveWardEnrollmentCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ReceiveWardEnrollmentCommand, WardEnrollmentDetailDto>
{
    public async Task<WardEnrollmentDetailDto> Handle(ReceiveWardEnrollmentCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ReceiveEnrollmentAsync(actor, request.Id, cancellationToken);
    }
}

/// <summary>Step 2 of the procedure: the officer records the registration fee before approving.</summary>
public sealed record RecordEnrollmentFeeCommand(long Id, RecordEnrollmentFee Request) : IRequest<WardEnrollmentDetailDto>;

public sealed class RecordEnrollmentFeeCommandValidator : AbstractValidator<RecordEnrollmentFeeCommand>
{
    public RecordEnrollmentFeeCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.Amount)
            .NotNull().WithMessage("Nhập số tiền lệ phí đã thu.")
            .GreaterThan(0).WithMessage("Số tiền lệ phí phải lớn hơn 0.")
            .LessThanOrEqualTo(10_000_000).WithMessage("Số tiền lệ phí không hợp lệ.")
            .When(x => !x.Request.Exempt);
        RuleFor(x => x.Request.ReceiptNumber)
            .NotEmpty().WithMessage("Nhập số biên lai thu lệ phí.")
            .MaximumLength(50)
            .When(x => !x.Request.Exempt);
        RuleFor(x => x.Request.Amount).Null().WithMessage("Hồ sơ miễn lệ phí không ghi số tiền.").When(x => x.Request.Exempt);
    }
}

public sealed class RecordEnrollmentFeeCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<RecordEnrollmentFeeCommand, WardEnrollmentDetailDto>
{
    public async Task<WardEnrollmentDetailDto> Handle(RecordEnrollmentFeeCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.RecordEnrollmentFeeAsync(actor, request.Id, request.Request, cancellationToken);
    }
}

/// <summary>The filing receipt, the certificate or the notice of a decision, as .docx.</summary>
public sealed record GenerateEnrollmentProcedureDocumentQuery(long Id, string Kind)
    : IRequest<(byte[] Content, string FileName)>;

public sealed class GenerateEnrollmentProcedureDocumentQueryValidator : AbstractValidator<GenerateEnrollmentProcedureDocumentQuery>
{
    public GenerateEnrollmentProcedureDocumentQueryValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Kind).Must(HkdProcedureDocumentKinds.IsValid).WithMessage("Loại văn bản không hợp lệ.");
    }
}

public sealed class GenerateEnrollmentProcedureDocumentQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GenerateEnrollmentProcedureDocumentQuery, (byte[] Content, string FileName)>
{
    public async Task<(byte[] Content, string FileName)> Handle(
        GenerateEnrollmentProcedureDocumentQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GenerateEnrollmentProcedureDocumentAsync(actor, request.Id, request.Kind, cancellationToken);
    }
}

public sealed record ClaimWardEnrollmentCommand(long Id) : IRequest<WardEnrollmentDetailDto>;

public sealed class ClaimWardEnrollmentCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ClaimWardEnrollmentCommand, WardEnrollmentDetailDto>
{
    public async Task<WardEnrollmentDetailDto> Handle(ClaimWardEnrollmentCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ClaimEnrollmentAsync(actor, request.Id, cancellationToken);
    }
}

#region Rental Application Use Cases
public sealed record ListWardRentalApplicationsQuery(string? Status, int Page = 1) : IRequest<IReadOnlyList<WardRentalApplicationListItemDto>>;

public sealed class ListWardRentalApplicationsQueryValidator : AbstractValidator<ListWardRentalApplicationsQuery>
{
    public ListWardRentalApplicationsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0);
    }
}

public sealed class ListWardRentalApplicationsQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ListWardRentalApplicationsQuery, IReadOnlyList<WardRentalApplicationListItemDto>>
{
    public async Task<IReadOnlyList<WardRentalApplicationListItemDto>> Handle(
        ListWardRentalApplicationsQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ListRentalApplicationsAsync(actor, request.Status, request.Page, cancellationToken);
    }
}

public sealed record GetWardRentalApplicationDetailQuery(long Id) : IRequest<WardRentalApplicationDetailDto>;

public sealed class GetWardRentalApplicationDetailQueryValidator : AbstractValidator<GetWardRentalApplicationDetailQuery>
{
    public GetWardRentalApplicationDetailQueryValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
    }
}

public sealed class GetWardRentalApplicationDetailQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetWardRentalApplicationDetailQuery, WardRentalApplicationDetailDto>
{
    public async Task<WardRentalApplicationDetailDto> Handle(
        GetWardRentalApplicationDetailQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GetRentalApplicationDetailAsync(actor, request.Id, cancellationToken);
    }
}

public sealed record DecideWardRentalApplicationCommand(
    long Id,
    WardRentalApplicationDecision Decision) : IRequest<WardRentalApplicationDetailDto>;

public sealed class DecideWardRentalApplicationCommandValidator : AbstractValidator<DecideWardRentalApplicationCommand>
{
    public DecideWardRentalApplicationCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Decision.Decision).Must(d => d is "APPROVE" or "REJECT")
            .WithMessage("Quyết định phải là APPROVE hoặc REJECT.");
        RuleFor(x => x.Decision.Reason)
            .NotEmpty().WithMessage("Lý do quyết định không được để trống.")
            .MaximumLength(500).WithMessage("Lý do quyết định không quá 500 ký tự.");
        RuleFor(x => x.Decision.ExpectedStatus).NotEmpty().WithMessage("Thiếu trạng thái hồ sơ kỳ vọng.");
    }
}

public sealed class DecideWardRentalApplicationCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<DecideWardRentalApplicationCommand, WardRentalApplicationDetailDto>
{
    public async Task<WardRentalApplicationDetailDto> Handle(
        DecideWardRentalApplicationCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.DecideRentalApplicationAsync(actor, request.Id, request.Decision, cancellationToken);
    }
}
#endregion

#region Renewal Requests (WARD-09) Use Cases
public sealed record ListWardRenewalsQuery(string? Status, int Page = 1) : IRequest<IReadOnlyList<WardRenewalListItemDto>>;

public sealed class ListWardRenewalsQueryValidator : AbstractValidator<ListWardRenewalsQuery>
{
    public ListWardRenewalsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0);
    }
}

public sealed class ListWardRenewalsQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ListWardRenewalsQuery, IReadOnlyList<WardRenewalListItemDto>>
{
    public async Task<IReadOnlyList<WardRenewalListItemDto>> Handle(
        ListWardRenewalsQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ListRenewalsAsync(actor, request.Status, request.Page, cancellationToken);
    }
}

public sealed record GetWardRenewalDetailQuery(long Id) : IRequest<WardRenewalDetailDto>;

public sealed class GetWardRenewalDetailQueryValidator : AbstractValidator<GetWardRenewalDetailQuery>
{
    public GetWardRenewalDetailQueryValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
    }
}

public sealed class GetWardRenewalDetailQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetWardRenewalDetailQuery, WardRenewalDetailDto>
{
    public async Task<WardRenewalDetailDto> Handle(
        GetWardRenewalDetailQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GetRenewalDetailAsync(actor, request.Id, cancellationToken);
    }
}

public sealed record DecideWardRenewalCommand(
    long Id,
    WardRenewalDecision Decision) : IRequest<WardRenewalDetailDto>;

public sealed class DecideWardRenewalCommandValidator : AbstractValidator<DecideWardRenewalCommand>
{
    public DecideWardRenewalCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Decision.Decision).Must(d => d is "APPROVE" or "REJECT")
            .WithMessage("Quyết định phải là APPROVE hoặc REJECT.");
        RuleFor(x => x.Decision.Reason)
            .NotEmpty().WithMessage("Lý do quyết định không được để trống.")
            .MaximumLength(500).WithMessage("Lý do quyết định không quá 500 ký tự.");
        RuleFor(x => x.Decision.ExpectedStatus).NotEmpty().WithMessage("Thiếu trạng thái hồ sơ kỳ vọng.");
    }
}

public sealed class DecideWardRenewalCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<DecideWardRenewalCommand, WardRenewalDetailDto>
{
    public async Task<WardRenewalDetailDto> Handle(
        DecideWardRenewalCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.DecideRenewalAsync(actor, request.Id, request.Decision, cancellationToken);
    }
}

public sealed record BatchDecideWardRenewalsCommand(
    WardRenewalBatchDecisionRequest Request) : IRequest<WardRenewalBatchDecisionResult>;

public sealed class BatchDecideWardRenewalsCommandValidator : AbstractValidator<BatchDecideWardRenewalsCommand>
{
    public BatchDecideWardRenewalsCommandValidator()
    {
        RuleFor(x => x.Request.Items).NotEmpty().WithMessage("Danh sách hồ sơ không được để trống.");
        RuleFor(x => x.Request.Items.Count).LessThanOrEqualTo(50).WithMessage("Số lượng hồ sơ duyệt cùng lúc tối đa là 50.");
        RuleForEach(x => x.Request.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.RenewalId).GreaterThan(0);
            item.RuleFor(i => i.ExpectedStatus).NotEmpty().WithMessage("Thiếu trạng thái kỳ vọng của hồ sơ.");
        });
        RuleFor(x => x.Request.Decision).Must(d => d is "APPROVE" or "REJECT")
            .WithMessage("Quyết định phải là APPROVE hoặc REJECT.");
        RuleFor(x => x.Request.Reason)
            .NotEmpty().WithMessage("Lý do quyết định không được để trống.")
            .MaximumLength(500).WithMessage("Lý do quyết định không quá 500 ký tự.");
    }
}

public sealed class BatchDecideWardRenewalsCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<BatchDecideWardRenewalsCommand, WardRenewalBatchDecisionResult>
{
    public async Task<WardRenewalBatchDecisionResult> Handle(
        BatchDecideWardRenewalsCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.BatchDecideRenewalsAsync(actor, request.Request, cancellationToken);
    }
}
#endregion

#region On-site Inspection & Permit Use Cases
public sealed record InspectWardPermitQuery(InspectWardPermitRequest Request) : IRequest<InspectWardPermitResult>;

public sealed class InspectWardPermitQueryValidator : AbstractValidator<InspectWardPermitQuery>
{
    public InspectWardPermitQueryValidator()
    {
        RuleFor(x => x.Request.PermitCodeOrPayload).NotEmpty().WithMessage("Mã giấy phép hoặc payload QR không được để trống.")
            .MaximumLength(500).WithMessage("Nội dung mã QR không quá 500 ký tự.");
        RuleFor(x => x.Request.Latitude).InclusiveBetween(-90, 90).When(x => x.Request.Latitude.HasValue);
        RuleFor(x => x.Request.Longitude).InclusiveBetween(-180, 180).When(x => x.Request.Longitude.HasValue);
    }
}

public sealed class InspectWardPermitQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<InspectWardPermitQuery, InspectWardPermitResult>
{
    internal const string InspectionPhotoMustBeUploaded = "Ảnh hiện trường phải được tải lên từ hệ thống.";

    public async Task<InspectWardPermitResult> Handle(
        InspectWardPermitQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);

        // The scene photo is sent to the AI, so it must be one this officer uploaded: not a link the
        // server would fetch for them, and not another person's identity document.
        var photoUrl = request.Request.InspectionPhotoUrl;
        if (!string.IsNullOrWhiteSpace(photoUrl) && !EvidenceFiles.IsOwnUpload(photoUrl, actor.UserId))
        {
            throw new DomainRuleException(InspectionPhotoMustBeUploaded);
        }

        return await complianceService.InspectPermitAsync(actor, request.Request, cancellationToken);
    }
}

public sealed record ExecuteWardPermitActionCommand(
    long PermitId,
    WardPermitActionRequest Request) : IRequest<bool>;

public sealed class ExecuteWardPermitActionCommandValidator : AbstractValidator<ExecuteWardPermitActionCommand>
{
    public ExecuteWardPermitActionCommandValidator()
    {
        RuleFor(x => x.PermitId).GreaterThan(0);
        RuleFor(x => x.Request.Action).Must(a => a is "SUSPEND" or "REINSTATE")
            .WithMessage(StreetBiz.Application.Features.SanctionComplaints.RevocationTerms.UseTwoStepRevocation);
        RuleFor(x => x.Request.Reason).NotEmpty().WithMessage("Lý do xử lý giấy phép không được để trống.")
            .MaximumLength(500).WithMessage("Lý do không quá 500 ký tự.");
        RuleFor(x => x.Request.SuspensionMonths)
            .InclusiveBetween(PermitSuspensionTerms.MinMonths, PermitSuspensionTerms.MaxMonths)
            .When(x => x.Request.SuspensionMonths is not null)
            .WithMessage("Thời hạn đình chỉ từ 1 đến 24 tháng.");
        RuleFor(x => x.Request.SuspensionMonths)
            .Null()
            .When(x => x.Request.Action != "SUSPEND")
            .WithMessage("Chỉ ghi thời hạn khi đình chỉ giấy phép.");
    }
}

public sealed class ExecuteWardPermitActionCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ExecuteWardPermitActionCommand, bool>
{
    public async Task<bool> Handle(
        ExecuteWardPermitActionCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ExecutePermitActionAsync(actor, request.PermitId, request.Request, cancellationToken);
    }
}
#endregion

#region Violations & Sanctions Use Cases
/// <summary>Rates in force on <paramref name="AsOf"/> (default: today, Vietnam time). Pass the violation
/// date when sanctioning: the rate that applies is the one in force when the violation happened.</summary>
public sealed record ListWardPenaltySchedulesQuery(DateOnly? AsOf = null) : IRequest<IReadOnlyList<PenaltyScheduleItemDto>>;

public sealed class ListWardPenaltySchedulesQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ListWardPenaltySchedulesQuery, IReadOnlyList<PenaltyScheduleItemDto>>
{
    public async Task<IReadOnlyList<PenaltyScheduleItemDto>> Handle(
        ListWardPenaltySchedulesQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ListPenaltySchedulesAsync(actor, request.AsOf, cancellationToken);
    }
}

public sealed record ListWardViolationsQuery(string? Status, int Page = 1) : IRequest<IReadOnlyList<WardViolationListItemDto>>;

/// <summary>
/// The stage a violation shows in the ward list: PENDING_SANCTION until a sanction decision
/// exists, then its penalty's own status. The list filters on exactly these values.
/// </summary>
public static class WardViolationListStatuses
{
    public const string PendingSanction = "PENDING_SANCTION";

    public static bool IsValid(string value) => value == PendingSanction || PenaltyStatuses.IsValid(value);

    /// <summary>
    /// "?status=" takes one stage or several, comma-separated (e.g. "UNPAID,PAID,WARNED,WAIVED,CANCELLED"
    /// for every decided case), case-insensitive. Empty means every stage.
    /// </summary>
    public static IReadOnlyList<string> Parse(string? status) =>
        string.IsNullOrWhiteSpace(status)
            ? []
            : status.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToList();
}

public sealed class ListWardViolationsQueryValidator : AbstractValidator<ListWardViolationsQuery>
{
    public ListWardViolationsQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0);
        // An unknown stage is refused rather than ignored: ignoring it silently returned every case.
        RuleFor(x => x.Status)
            .Must(s => WardViolationListStatuses.Parse(s).All(WardViolationListStatuses.IsValid))
            .WithMessage("Trạng thái chỉ được là PENDING_SANCTION, UNPAID, PAID, WARNED, WAIVED hoặc CANCELLED.");
    }
}

public sealed class ListWardViolationsQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ListWardViolationsQuery, IReadOnlyList<WardViolationListItemDto>>
{
    public async Task<IReadOnlyList<WardViolationListItemDto>> Handle(
        ListWardViolationsQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ListViolationsAsync(actor, request.Status, request.Page, cancellationToken);
    }
}

public sealed record GetWardViolationDetailQuery(long Id) : IRequest<WardViolationDetailDto>;

public sealed class GetWardViolationDetailQueryValidator : AbstractValidator<GetWardViolationDetailQuery>
{
    public GetWardViolationDetailQueryValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
    }
}

public sealed class GetWardViolationDetailQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetWardViolationDetailQuery, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(
        GetWardViolationDetailQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GetViolationDetailAsync(actor, request.Id, cancellationToken);
    }
}

public sealed record RecordWardViolationCommand(RecordWardViolationRequest Request) : IRequest<WardViolationDetailDto>;

public sealed class RecordWardViolationCommandValidator : AbstractValidator<RecordWardViolationCommand>
{
    public RecordWardViolationCommandValidator()
    {
        RuleFor(x => x.Request.ViolationType).NotEmpty().WithMessage("Loại vi phạm không được để trống.");
        RuleFor(x => x.Request.Description).NotEmpty().WithMessage("Mô tả vi phạm không được để trống.")
            .MaximumLength(1000).WithMessage("Mô tả không quá 1000 ký tự.");
        RuleFor(x => x.Request.ExplanationMethod)
            .Must(m => m is "DIRECT" or "WRITTEN")
            .When(x => x.Request.ExplanationRequired)
            .WithMessage("Chọn hình thức giải trình (trực tiếp hoặc bằng văn bản).");
        RuleFor(x => x.Request.WitnessRole)
            .Must(r => r is "WITNESS" or "WARD_REPRESENTATIVE")
            .When(x => x.Request.WitnessRole is not null)
            .WithMessage("Vai trò người chứng kiến không hợp lệ.");
        RuleFor(x => x.Request.SourceReportId).GreaterThan(0).When(x => x.Request.SourceReportId.HasValue);
        RuleFor(x => x.Request.Exhibits)
            .Must(e => e!.Count <= ViolationExhibitRules.MaxPerRecord)
            .When(x => x.Request.Exhibits is not null)
            .WithMessage($"Mỗi biên bản ghi tối đa {ViolationExhibitRules.MaxPerRecord} tang vật.");
        RuleFor(x => x.Request.InspectionScanId).GreaterThan(0).When(x => x.Request.InspectionScanId.HasValue);
        RuleFor(x => x.Request.VerificationNote)
            .Must(note => note!.Trim().Length is >= StreetBiz.Application.Features.SanctionComplaints.EvidenceRules.VerificationNoteMinLength
                and <= StreetBiz.Application.Features.SanctionComplaints.EvidenceRules.VerificationNoteMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.Request.VerificationNote))
            .WithMessage($"Biên bản xác minh ghi rõ từng nguồn đối chứng, từ {StreetBiz.Application.Features.SanctionComplaints.EvidenceRules.VerificationNoteMinLength} đến {StreetBiz.Application.Features.SanctionComplaints.EvidenceRules.VerificationNoteMaxLength} ký tự.");
        RuleForEach(x => x.Request.Exhibits).SetValidator(new ViolationExhibitInputValidator());
    }
}

/// <summary>Limits of the exhibits written on one record.</summary>
public static class ViolationExhibitRules
{
    public const int MaxPerRecord = 20;
}

public sealed class ViolationExhibitInputValidator : AbstractValidator<ViolationExhibitInput>
{
    public ViolationExhibitInputValidator()
    {
        RuleFor(x => x.Description).NotEmpty().WithMessage("Ghi rõ tang vật, phương tiện bị tạm giữ.")
            .MaximumLength(300).WithMessage("Mô tả tang vật không quá 300 ký tự.");
        RuleFor(x => x.Quantity).GreaterThan(0).WithMessage("Số lượng tang vật phải lớn hơn 0.")
            .LessThan(1_000_000).WithMessage("Số lượng tang vật quá lớn.");
        RuleFor(x => x.Unit).NotEmpty().WithMessage("Ghi đơn vị tính của tang vật (cái, chiếc, kg...).")
            .MaximumLength(30).WithMessage("Đơn vị tính không quá 30 ký tự.");
        RuleFor(x => x.Condition).NotEmpty().WithMessage("Ghi tình trạng của tang vật khi tạm giữ (Điều 125 khoản 9 Luật XLVPHC).")
            .MaximumLength(300).WithMessage("Tình trạng tang vật không quá 300 ký tự.");
        RuleFor(x => x.HoldGround).Must(ExhibitHoldGrounds.IsValid)
            .WithMessage("Chọn căn cứ tạm giữ: xác minh tình tiết, ngăn chặn ngay vi phạm, hoặc bảo đảm thi hành quyết định xử phạt (Điều 125 khoản 1).");
        RuleFor(x => x.UnsealedReason).NotEmpty()
            .When(x => !x.Sealed)
            .WithMessage("Tang vật không niêm phong thì ghi rõ lý do (Điều 125 khoản 3).");
        RuleFor(x => x.UnsealedReason).MaximumLength(300).WithMessage("Lý do không niêm phong không quá 300 ký tự.");
        RuleFor(x => x.WitnessName).MaximumLength(150).WithMessage("Tên người chứng kiến không quá 150 ký tự.");
    }
}

/// <summary>Things held after the record get their own biên bản tạm giữ, signed by the violator
/// or, when the violator does not sign, by at least one witness (Điều 125 khoản 9).</summary>
public sealed class LaterExhibitInputValidator : AbstractValidator<ViolationExhibitInput>
{
    public LaterExhibitInputValidator()
    {
        Include(new ViolationExhibitInputValidator());
        RuleFor(x => x.WitnessName).NotEmpty()
            .When(x => x.ViolatorSigned != true)
            .WithMessage("Người vi phạm không ký biên bản tạm giữ thì phải có ít nhất một người chứng kiến ký (Điều 125 khoản 9).");
    }
}

public sealed record AddViolationExhibitCommand(
    long ViolationId,
    ViolationExhibitInput Request) : IRequest<WardViolationDetailDto>;

public sealed class AddViolationExhibitCommandValidator : AbstractValidator<AddViolationExhibitCommand>
{
    public AddViolationExhibitCommandValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.Request).SetValidator(new LaterExhibitInputValidator());
    }
}

public sealed class AddViolationExhibitCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<AddViolationExhibitCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(AddViolationExhibitCommand request, CancellationToken ct)
    {
        var actor = await actorContext.RequireAsync(ct);
        return await complianceService.AddExhibitAsync(actor, request.ViolationId, request.Request, ct);
    }
}

public sealed record ReturnViolationExhibitCommand(
    long ViolationId,
    long ExhibitId,
    ReturnViolationExhibitRequest Request) : IRequest<WardViolationDetailDto>;

public sealed class ReturnViolationExhibitCommandValidator : AbstractValidator<ReturnViolationExhibitCommand>
{
    public ReturnViolationExhibitCommandValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.ExhibitId).GreaterThan(0);
        RuleFor(x => x.Request.Note).NotEmpty().WithMessage("Ghi lý do trả lại tang vật.")
            .MaximumLength(500).WithMessage("Lý do không quá 500 ký tự.");
    }
}

public sealed record DecideExhibitHoldCommand(
    long ViolationId,
    ExhibitHoldDecisionRequest Request) : IRequest<WardViolationDetailDto>;

public sealed class DecideExhibitHoldCommandValidator : AbstractValidator<DecideExhibitHoldCommand>
{
    public DecideExhibitHoldCommandValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.Request.DecisionNumber).NotEmpty().WithMessage("Số quyết định tạm giữ không được để trống.")
            .MaximumLength(50).WithMessage("Số quyết định không quá 50 ký tự.");
        RuleFor(x => x.Request.ExhibitIds).NotEmpty().WithMessage("Chọn tang vật thuộc quyết định tạm giữ.");
    }
}

public sealed class DecideExhibitHoldCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<DecideExhibitHoldCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(DecideExhibitHoldCommand request, CancellationToken ct)
    {
        var actor = await actorContext.RequireAsync(ct);
        return await complianceService.DecideExhibitHoldAsync(actor, request.ViolationId, request.Request, ct);
    }
}

public sealed record ExtendExhibitHoldCommand(
    long ViolationId,
    ExtendExhibitHoldRequest Request) : IRequest<WardViolationDetailDto>;

public sealed class ExtendExhibitHoldCommandValidator : AbstractValidator<ExtendExhibitHoldCommand>
{
    public ExtendExhibitHoldCommandValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.Request.ExhibitIds).NotEmpty().WithMessage("Chọn tang vật được kéo dài thời hạn tạm giữ.");
        RuleFor(x => x.Request.Ground).Must(ExhibitHoldTerms.IsValidExtension)
            .WithMessage("Chọn căn cứ kéo dài: vụ việc phải giải trình/xác minh thêm (đến 01 tháng) hoặc vụ việc phức tạp (đến 02 tháng).");
        RuleFor(x => x.Request.DecisionNumber).NotEmpty().WithMessage("Số quyết định kéo dài thời hạn tạm giữ không được để trống.")
            .MaximumLength(50).WithMessage("Số quyết định không quá 50 ký tự.");
        RuleFor(x => x.Request.Reason).NotEmpty().WithMessage("Ghi lý do kéo dài thời hạn tạm giữ.")
            .MaximumLength(500).WithMessage("Lý do không quá 500 ký tự.");
    }
}

public sealed class ExtendExhibitHoldCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ExtendExhibitHoldCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(ExtendExhibitHoldCommand request, CancellationToken ct)
    {
        var actor = await actorContext.RequireAsync(ct);
        return await complianceService.ExtendExhibitHoldAsync(actor, request.ViolationId, request.Request, ct);
    }
}

public sealed record GenerateExhibitHoldDocumentQuery(long ViolationId, long ExhibitId) : IRequest<WardViolationDocumentDto>;

public sealed class GenerateExhibitHoldDocumentQueryValidator : AbstractValidator<GenerateExhibitHoldDocumentQuery>
{
    public GenerateExhibitHoldDocumentQueryValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.ExhibitId).GreaterThan(0);
    }
}

public sealed class GenerateExhibitHoldDocumentQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GenerateExhibitHoldDocumentQuery, WardViolationDocumentDto>
{
    public async Task<WardViolationDocumentDto> Handle(GenerateExhibitHoldDocumentQuery request, CancellationToken ct)
    {
        var actor = await actorContext.RequireAsync(ct);
        return await complianceService.GenerateExhibitHoldDocumentAsync(actor, request.ViolationId, request.ExhibitId, ct);
    }
}

public sealed class ReturnViolationExhibitCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<ReturnViolationExhibitCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(ReturnViolationExhibitCommand request, CancellationToken ct)
    {
        var actor = await actorContext.RequireAsync(ct);
        return await complianceService.ReturnExhibitAsync(actor, request.ViolationId, request.ExhibitId, request.Request, ct);
    }
}

public sealed class RecordWardViolationCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<RecordWardViolationCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(
        RecordWardViolationCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.RecordViolationAsync(actor, request.Request, cancellationToken);
    }
}

public sealed record RecordWardExplanationCommand(
    long ViolationId,
    RecordExplanationRequest Request) : IRequest<WardViolationDetailDto>;

public sealed class RecordWardExplanationCommandValidator : AbstractValidator<RecordWardExplanationCommand>
{
    public RecordWardExplanationCommandValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.Request.Content).NotEmpty().WithMessage("Nội dung giải trình không được để trống.")
            .MaximumLength(1000).WithMessage("Nội dung giải trình không quá 1000 ký tự.");
    }
}

public sealed class RecordWardExplanationCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<RecordWardExplanationCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(RecordWardExplanationCommand request, CancellationToken ct)
    {
        var actor = await actorContext.RequireAsync(ct);
        return await complianceService.RecordExplanationAsync(actor, request.ViolationId, request.Request, ct);
    }
}

public sealed record DeliverWardViolationCommand(
    long ViolationId,
    DeliverViolationRequest Request) : IRequest<WardViolationDetailDto>;

public sealed class DeliverWardViolationCommandValidator : AbstractValidator<DeliverWardViolationCommand>
{
    public DeliverWardViolationCommandValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.Request.RefusalReason).NotEmpty()
            .When(x => x.Request.Refused)
            .WithMessage("Ghi rõ lý do từ chối nhận biên bản.");
        RuleFor(x => x.Request.DeliveredToName).NotEmpty()
            .When(x => !x.Request.Refused)
            .WithMessage("Ghi rõ tên người nhận biên bản.");
    }
}

public sealed class DeliverWardViolationCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<DeliverWardViolationCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(DeliverWardViolationCommand request, CancellationToken ct)
    {
        var actor = await actorContext.RequireAsync(ct);
        return await complianceService.DeliverViolationAsync(actor, request.ViolationId, request.Request, ct);
    }
}

public sealed record SanctionWardViolationCommand(
    long ViolationId,
    SanctionWardViolationRequest Request) : IRequest<WardViolationDetailDto>;

public sealed class SanctionWardViolationCommandValidator : AbstractValidator<SanctionWardViolationCommand>
{
    public SanctionWardViolationCommandValidator()
    {
        RuleFor(x => x.ViolationId).GreaterThan(0);
        RuleFor(x => x.Request.PenaltyScheduleId).GreaterThan(0).WithMessage("Phải chọn biểu khung phạt hợp lệ.");
        RuleFor(x => x.Request.DecisionNumber).NotEmpty().WithMessage("Số quyết định xử phạt không được để trống.");
        RuleFor(x => x.Request.PaymentDueDays)
            .InclusiveBetween(
                StreetBiz.Application.Features.PenaltyReceipts.PenaltyPaymentTerms.DefaultDueDays,
                StreetBiz.Application.Features.PenaltyReceipts.PenaltyPaymentTerms.MaxDueDays)
            .When(x => x.Request.PaymentDueDays is not null)
            .WithMessage("Thời hạn nộp phạt từ 10 đến 180 ngày (Điều 73 Luật XLVPHC: tối thiểu 10 ngày).");
        RuleFor(x => x.Request.SanctionForm).Must(SanctionForms.IsValid)
            .WithMessage("Hình thức xử phạt chính phải là cảnh cáo hoặc phạt tiền.");
        RuleFor(x => x.Request.WarningReason).NotEmpty()
            .When(x => x.Request.SanctionForm == SanctionForms.Warning)
            .WithMessage("Ghi rõ lý do áp dụng hình thức cảnh cáo (vi phạm lần đầu, không nghiêm trọng, có tình tiết giảm nhẹ...).");
        RuleFor(x => x.Request.WarningReason).MaximumLength(500).WithMessage("Lý do cảnh cáo không quá 500 ký tự.");
        RuleFor(x => x.Request.AmountOverride).Null()
            .When(x => x.Request.SanctionForm == SanctionForms.Warning)
            .WithMessage("Hình thức cảnh cáo không kèm số tiền phạt.");
        RuleFor(x => x.Request.PermitSuspensionMonths)
            .InclusiveBetween(PermitSuspensionTerms.MinMonths, PermitSuspensionTerms.MaxMonths)
            .When(x => x.Request.PermitSuspensionMonths is not null)
            .WithMessage("Thời hạn tước quyền sử dụng giấy phép từ 1 đến 24 tháng (Điều 25 Luật XLVPHC).");
        RuleFor(x => x.Request.PermitSuspensionReason).MaximumLength(500)
            .WithMessage("Lý do áp dụng thời hạn tước giấy phép không quá 500 ký tự.");
        RuleFor(x => x.Request.ConfiscationIntentional).Equal(true)
            .When(x => x.Request.ConfiscatedExhibitIds is { Count: > 0 })
            .WithMessage("Chỉ tịch thu tang vật khi vi phạm là nghiêm trọng và do lỗi cố ý (Điều 26 Luật XLVPHC); xác nhận điều này trước khi tịch thu.");
    }
}

public sealed class SanctionWardViolationCommandHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<SanctionWardViolationCommand, WardViolationDetailDto>
{
    public async Task<WardViolationDetailDto> Handle(
        SanctionWardViolationCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.SanctionViolationAsync(actor, request.ViolationId, request.Request, cancellationToken);
    }
}

public sealed record GeneratePenaltyDecisionDocumentQuery(long ViolationId) : IRequest<WardViolationDocumentDto>;

public sealed class GeneratePenaltyDecisionDocumentQueryValidator : AbstractValidator<GeneratePenaltyDecisionDocumentQuery>
{
    public GeneratePenaltyDecisionDocumentQueryValidator() => RuleFor(x => x.ViolationId).GreaterThan(0);
}

public sealed class GeneratePenaltyDecisionDocumentQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GeneratePenaltyDecisionDocumentQuery, WardViolationDocumentDto>
{
    public async Task<WardViolationDocumentDto> Handle(GeneratePenaltyDecisionDocumentQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GeneratePenaltyDecisionDocumentAsync(actor, request.ViolationId, cancellationToken);
    }
}

public sealed record GetVendorPenaltyDecisionDocumentQuery(long PenaltyId) : IRequest<WardViolationDocumentDto>;

public sealed class GetVendorPenaltyDecisionDocumentQueryValidator : AbstractValidator<GetVendorPenaltyDecisionDocumentQuery>
{
    public GetVendorPenaltyDecisionDocumentQueryValidator() => RuleFor(x => x.PenaltyId).GreaterThan(0);
}

public sealed class GetVendorPenaltyDecisionDocumentQueryHandler(
    IVendorContext vendorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetVendorPenaltyDecisionDocumentQuery, WardViolationDocumentDto>
{
    public async Task<WardViolationDocumentDto> Handle(GetVendorPenaltyDecisionDocumentQuery request, CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        return await complianceService.GenerateVendorPenaltyDecisionDocumentAsync(vendorId, request.PenaltyId, cancellationToken);
    }
}

public sealed record GenerateViolationDocumentQuery(long Id) : IRequest<WardViolationDocumentDto>;

public sealed class GenerateViolationDocumentQueryValidator : AbstractValidator<GenerateViolationDocumentQuery>
{
    public GenerateViolationDocumentQueryValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
    }
}

public sealed class GenerateViolationDocumentQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GenerateViolationDocumentQuery, WardViolationDocumentDto>
{
    public async Task<WardViolationDocumentDto> Handle(
        GenerateViolationDocumentQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GenerateViolationDocumentAsync(actor, request.Id, cancellationToken);
    }
}
#endregion

#region AI Assistance Queries
/// <summary>
/// Takes only a registration id -- never a client-supplied evidence list or declared
/// name/address (an earlier draft did, and its FE/BE request shapes drifted out of sync as a
/// result). The handler loads the registration's own stored evidence and checks biometric
/// consent server-side, the same way GetEnrollmentDetailAsync's first-view backfill does.
/// </summary>
public sealed record GetAiDocumentExtractQuery(long RegistrationId) : IRequest<AiDocumentCheckResult>;

public sealed class GetAiDocumentExtractQueryValidator : AbstractValidator<GetAiDocumentExtractQuery>
{
    public GetAiDocumentExtractQueryValidator()
    {
        RuleFor(x => x.RegistrationId).GreaterThan(0);
    }
}

public sealed class GetAiDocumentExtractQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetAiDocumentExtractQuery, AiDocumentCheckResult>
{
    public async Task<AiDocumentCheckResult> Handle(GetAiDocumentExtractQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.ReRunDocumentCheckAsync(actor, request.RegistrationId, cancellationToken);
    }
}

/// <summary>
/// An earlier draft had no ward-actor check at all, so any authenticated account -- not just a
/// ward officer -- could spend AI credits here and have the server fetch an arbitrary http(s)
/// URL on their behalf. SlotId is optional: when given, the slot's own stored width/length are
/// used (SlotWidth/SlotLength from the client are ignored) and the result is logged against that
/// slot; without it the client-supplied dimensions are used as before and the log is against the
/// ward itself.
/// </summary>
public sealed record GetAiEncroachmentCheckQuery(
    string PhotoUrl,
    double? SlotWidth,
    double? SlotLength,
    long? SlotId = null) : IRequest<AiEncroachmentResult>;

public sealed class GetAiEncroachmentCheckQueryValidator : AbstractValidator<GetAiEncroachmentCheckQuery>
{
    public GetAiEncroachmentCheckQueryValidator()
    {
        RuleFor(x => x.PhotoUrl).NotEmpty().MaximumLength(2000);
    }
}

public sealed class GetAiEncroachmentCheckQueryHandler(
    IWardActorContext actorContext,
    IWardAiInsights insights) : IRequestHandler<GetAiEncroachmentCheckQuery, AiEncroachmentResult>
{
    public async Task<AiEncroachmentResult> Handle(GetAiEncroachmentCheckQuery request, CancellationToken cancellationToken)
    {
        // Ward officers only, and only photos we store ourselves (or an inline image): the URL is
        // caller-supplied, so fetching anything else would be a server-side request forgery vector.
        var actor = await actorContext.RequireAsync(cancellationToken);
        if (!EvidenceFiles.TryParseUrl(request.PhotoUrl, out _, out _)
            && request.PhotoUrl?.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) != true)
        {
            throw new DomainRuleException(InspectWardPermitQueryHandler.InspectionPhotoMustBeUploaded);
        }

        return await insights.CheckEncroachmentAsync(
            actor, request.PhotoUrl, request.SlotWidth, request.SlotLength, request.SlotId, cancellationToken);
    }
}
#endregion

#region Insights Use Cases (rule-based, no LLM)
public sealed record GetWardRiskQueueQuery : IRequest<IReadOnlyList<WardRiskQueueItemDto>>;

public sealed class GetWardRiskQueueQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetWardRiskQueueQuery, IReadOnlyList<WardRiskQueueItemDto>>
{
    public async Task<IReadOnlyList<WardRiskQueueItemDto>> Handle(
        GetWardRiskQueueQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GetRiskQueueAsync(actor, cancellationToken);
    }
}

public sealed record GetWardPatrolHeatmapQuery : IRequest<IReadOnlyList<WardPatrolHeatmapPointDto>>;

public sealed class GetWardPatrolHeatmapQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<GetWardPatrolHeatmapQuery, IReadOnlyList<WardPatrolHeatmapPointDto>>
{
    public async Task<IReadOnlyList<WardPatrolHeatmapPointDto>> Handle(
        GetWardPatrolHeatmapQuery request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.GetPatrolHeatmapAsync(actor, cancellationToken);
    }
}
#endregion

public sealed record CheckWardFastTrackQuery(long Id) : IRequest<FastTrackCheckDto>;

public sealed class CheckWardFastTrackQueryHandler(
    IWardActorContext actorContext,
    IWardComplianceService complianceService)
    : IRequestHandler<CheckWardFastTrackQuery, FastTrackCheckDto>
{
    public async Task<FastTrackCheckDto> Handle(CheckWardFastTrackQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await complianceService.CheckFastTrackAsync(actor, request.Id, cancellationToken);
    }
}
