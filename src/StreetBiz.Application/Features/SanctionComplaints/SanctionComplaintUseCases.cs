using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.SanctionComplaints;

/// <summary>The caller's vendor id and user id, for the household's side of every use case.</summary>
internal static class VendorCaller
{
    public static async Task<(long VendorId, long UserId)> RequireAsync(
        IVendorContext vendors, ICurrentUser currentUser, CancellationToken ct)
    {
        var vendorId = await vendors.RequireVendorIdAsync(ct);
        var userId = currentUser.UserId ?? throw new AuthenticationException("Phiên đăng nhập không hợp lệ.");
        return (vendorId, userId);
    }
}

internal static class ComplaintRules
{
    public const int ContentMax = 2000;
    public const int NoteMax = 1000;
    public const int NumberMax = 50;
    public const int MaxAttachments = 5;

    public static bool Filled(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= max;
}

// =============================================================== household: complaints

public sealed record ListComplaintTargetsQuery : IRequest<IReadOnlyList<ComplaintTargetDto>>;

public sealed class ListComplaintTargetsQueryHandler(IVendorContext vendors, ISanctionComplaintService service)
    : IRequestHandler<ListComplaintTargetsQuery, IReadOnlyList<ComplaintTargetDto>>
{
    public async Task<IReadOnlyList<ComplaintTargetDto>> Handle(ListComplaintTargetsQuery request, CancellationToken ct) =>
        await service.ListTargetsAsync(await vendors.RequireVendorIdAsync(ct), ct);
}

public sealed record ListMyComplaintsQuery : IRequest<IReadOnlyList<ComplaintDto>>;

public sealed class ListMyComplaintsQueryHandler(IVendorContext vendors, ISanctionComplaintService service)
    : IRequestHandler<ListMyComplaintsQuery, IReadOnlyList<ComplaintDto>>
{
    public async Task<IReadOnlyList<ComplaintDto>> Handle(ListMyComplaintsQuery request, CancellationToken ct) =>
        await service.ListForVendorAsync(await vendors.RequireVendorIdAsync(ct), ct);
}

public sealed record GetMyComplaintQuery(long ComplaintId) : IRequest<ComplaintDto>;

public sealed class GetMyComplaintQueryHandler(IVendorContext vendors, ISanctionComplaintService service)
    : IRequestHandler<GetMyComplaintQuery, ComplaintDto>
{
    public async Task<ComplaintDto> Handle(GetMyComplaintQuery request, CancellationToken ct) =>
        await service.GetForVendorAsync(await vendors.RequireVendorIdAsync(ct), request.ComplaintId, ct);
}

public sealed record FileComplaintCommand(FileComplaintRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class FileComplaintCommandValidator : AbstractValidator<FileComplaintCommand>
{
    public FileComplaintCommandValidator()
    {
        RuleFor(x => x.Request.TargetType).Must(ComplaintTargets.IsValid)
            .WithMessage("Chọn quyết định bị khiếu nại (quyết định xử phạt hoặc quyết định thu hồi).");
        RuleFor(x => x.Request.TargetId).GreaterThan(0);
        RuleFor(x => x.Request.Content).Must(c => ComplaintRules.Filled(c, ComplaintRules.ContentMax))
            .WithMessage($"Nêu nội dung khiếu nại, lý do và căn cứ (tối đa {ComplaintRules.ContentMax} ký tự).");
        RuleFor(x => x.Request.RequestedOutcome).Must(ComplaintOutcomes.IsRequest)
            .WithMessage("Chọn yêu cầu: hủy quyết định hoặc sửa (giảm) quyết định.");
        RuleFor(x => x.Request.RequestedAmount)
            .Must(a => a is null || (a >= 0 && decimal.Truncate(a.Value) == a.Value))
            .WithMessage("Số tiền đề nghị phải là số nguyên VND không âm.");
        RuleFor(x => x.Request.RequestedAmount).Null()
            .When(x => x.Request.RequestedOutcome != ComplaintOutcomes.Amend)
            .WithMessage("Chỉ ghi số tiền đề nghị khi yêu cầu sửa (giảm) quyết định.");
        RuleFor(x => x.Request.AttachmentUrls)
            .Must(list => list is null || list.Count <= ComplaintRules.MaxAttachments)
            .WithMessage($"Đính kèm tối đa {ComplaintRules.MaxAttachments} tệp.");
        RuleFor(x => x.Request.Declaration).Equal(true).WithMessage(ComplaintMessages.Declaration);
    }
}

public sealed class FileComplaintCommandHandler(
    IVendorContext vendors, ICurrentUser currentUser, ISanctionComplaintService service)
    : IRequestHandler<FileComplaintCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(FileComplaintCommand request, CancellationToken ct)
    {
        var (vendorId, userId) = await VendorCaller.RequireAsync(vendors, currentUser, ct);
        // Attachments are this household's own uploads, never someone else's files.
        foreach (var url in request.Request.AttachmentUrls ?? [])
        {
            if (!EvidenceFiles.TryParseUrl(url, out var owner, out _) || owner != userId)
            {
                throw new DomainRuleException(ComplaintMessages.AttachmentNotYours);
            }
        }

        return await service.FileAsync(vendorId, userId, request.Request, ct);
    }
}

public sealed record WithdrawComplaintCommand(long ComplaintId, string? Reason) : IRequest<ComplaintActionResultDto>;

public sealed class WithdrawComplaintCommandValidator : AbstractValidator<WithdrawComplaintCommand>
{
    public WithdrawComplaintCommandValidator()
    {
        RuleFor(x => x.ComplaintId).GreaterThan(0);
        RuleFor(x => x.Reason).MaximumLength(ComplaintRules.NoteMax);
    }
}

public sealed class WithdrawComplaintCommandHandler(
    IVendorContext vendors, ICurrentUser currentUser, ISanctionComplaintService service)
    : IRequestHandler<WithdrawComplaintCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(WithdrawComplaintCommand request, CancellationToken ct)
    {
        var (vendorId, userId) = await VendorCaller.RequireAsync(vendors, currentUser, ct);
        return await service.WithdrawAsync(vendorId, userId, request.ComplaintId, request.Reason?.Trim(), ct);
    }
}

public sealed record GetMyComplaintDocumentQuery(long ComplaintId, string Kind) : IRequest<ComplaintDocumentDto>;

public sealed class GetMyComplaintDocumentQueryHandler(IVendorContext vendors, ISanctionComplaintService service)
    : IRequestHandler<GetMyComplaintDocumentQuery, ComplaintDocumentDto>
{
    public async Task<ComplaintDocumentDto> Handle(GetMyComplaintDocumentQuery request, CancellationToken ct) =>
        await service.VendorDocumentAsync(await vendors.RequireVendorIdAsync(ct), request.ComplaintId, request.Kind, ct);
}

// =============================================================== household: refunds

public sealed record ListMyPenaltyRefundsQuery : IRequest<IReadOnlyList<PenaltyRefundDto>>;

public sealed class ListMyPenaltyRefundsQueryHandler(IVendorContext vendors, ISanctionComplaintService service)
    : IRequestHandler<ListMyPenaltyRefundsQuery, IReadOnlyList<PenaltyRefundDto>>
{
    public async Task<IReadOnlyList<PenaltyRefundDto>> Handle(ListMyPenaltyRefundsQuery request, CancellationToken ct) =>
        await service.ListRefundsForVendorAsync(await vendors.RequireVendorIdAsync(ct), ct);
}

public sealed record SubmitRefundAccountCommand(long RefundId, RefundAccountRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class SubmitRefundAccountCommandValidator : AbstractValidator<SubmitRefundAccountCommand>
{
    public SubmitRefundAccountCommandValidator()
    {
        RuleFor(x => x.RefundId).GreaterThan(0);
        RuleFor(x => x.Request.AccountHolder).Must(v => ComplaintRules.Filled(v, 150))
            .WithMessage("Nhập tên chủ tài khoản (đứng tên chủ hộ kinh doanh).");
        RuleFor(x => x.Request.AccountNumber)
            .Must(v => !string.IsNullOrWhiteSpace(v) && System.Text.RegularExpressions.Regex.IsMatch(v.Trim(), "^[0-9]{6,30}$"))
            .WithMessage("Số tài khoản chỉ gồm chữ số (6–30 số).");
        RuleFor(x => x.Request.BankName).Must(v => ComplaintRules.Filled(v, 150)).WithMessage("Nhập tên ngân hàng.");
    }
}

public sealed class SubmitRefundAccountCommandHandler(
    IVendorContext vendors, ICurrentUser currentUser, ISanctionComplaintService service)
    : IRequestHandler<SubmitRefundAccountCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(SubmitRefundAccountCommand request, CancellationToken ct)
    {
        var (vendorId, userId) = await VendorCaller.RequireAsync(vendors, currentUser, ct);
        var r = request.Request;
        return await service.SubmitRefundAccountAsync(vendorId, userId, request.RefundId,
            new RefundAccountRequest(r.AccountHolder.Trim(), r.AccountNumber.Trim(), r.BankName.Trim()), ct);
    }
}

public sealed record ConfirmRefundCommand(long RefundId) : IRequest<ComplaintActionResultDto>;

public sealed class ConfirmRefundCommandHandler(
    IVendorContext vendors, ICurrentUser currentUser, ISanctionComplaintService service)
    : IRequestHandler<ConfirmRefundCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(ConfirmRefundCommand request, CancellationToken ct)
    {
        var (vendorId, userId) = await VendorCaller.RequireAsync(vendors, currentUser, ct);
        return await service.ConfirmRefundAsync(vendorId, userId, request.RefundId, ct);
    }
}

public sealed record DisputeRefundCommand(long RefundId, string Note) : IRequest<ComplaintActionResultDto>;

public sealed class DisputeRefundCommandValidator : AbstractValidator<DisputeRefundCommand>
{
    public DisputeRefundCommandValidator() =>
        RuleFor(x => x.Note).Must(v => ComplaintRules.Filled(v, 500))
            .WithMessage("Ghi rõ đã kiểm tra tài khoản ngày nào và chưa thấy tiền (tối đa 500 ký tự).");
}

public sealed class DisputeRefundCommandHandler(
    IVendorContext vendors, ICurrentUser currentUser, ISanctionComplaintService service)
    : IRequestHandler<DisputeRefundCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(DisputeRefundCommand request, CancellationToken ct)
    {
        var (vendorId, userId) = await VendorCaller.RequireAsync(vendors, currentUser, ct);
        return await service.DisputeRefundAsync(vendorId, userId, request.RefundId, request.Note.Trim(), ct);
    }
}

// =============================================================== household: revocations

public sealed record ListMyRevocationsQuery : IRequest<IReadOnlyList<RevocationDto>>;

public sealed class ListMyRevocationsQueryHandler(IVendorContext vendors, IPermitRevocationService service)
    : IRequestHandler<ListMyRevocationsQuery, IReadOnlyList<RevocationDto>>
{
    public async Task<IReadOnlyList<RevocationDto>> Handle(ListMyRevocationsQuery request, CancellationToken ct) =>
        await service.ListForVendorAsync(await vendors.RequireVendorIdAsync(ct), ct);
}

public sealed record ExplainRevocationCommand(long RevocationId, string Text) : IRequest<ComplaintActionResultDto>;

public sealed class ExplainRevocationCommandValidator : AbstractValidator<ExplainRevocationCommand>
{
    public ExplainRevocationCommandValidator() =>
        RuleFor(x => x.Text).Must(v => ComplaintRules.Filled(v, ComplaintRules.ContentMax))
            .WithMessage($"Nhập nội dung giải trình (tối đa {ComplaintRules.ContentMax} ký tự).");
}

public sealed class ExplainRevocationCommandHandler(
    IVendorContext vendors, ICurrentUser currentUser, IPermitRevocationService service)
    : IRequestHandler<ExplainRevocationCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(ExplainRevocationCommand request, CancellationToken ct)
    {
        var (vendorId, userId) = await VendorCaller.RequireAsync(vendors, currentUser, ct);
        return await service.ExplainAsync(vendorId, userId, request.RevocationId, request.Text.Trim(), ct);
    }
}

public sealed record GetMyRevocationDocumentQuery(long RevocationId, string Kind) : IRequest<ComplaintDocumentDto>;

public sealed class GetMyRevocationDocumentQueryHandler(IVendorContext vendors, IPermitRevocationService service)
    : IRequestHandler<GetMyRevocationDocumentQuery, ComplaintDocumentDto>
{
    public async Task<ComplaintDocumentDto> Handle(GetMyRevocationDocumentQuery request, CancellationToken ct) =>
        await service.VendorDocumentAsync(await vendors.RequireVendorIdAsync(ct), request.RevocationId, request.Kind, ct);
}

// =============================================================== ward: complaints

public sealed record ListWardComplaintsQuery(string? Status) : IRequest<IReadOnlyList<ComplaintDto>>;

public sealed class ListWardComplaintsQueryHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<ListWardComplaintsQuery, IReadOnlyList<ComplaintDto>>
{
    public async Task<IReadOnlyList<ComplaintDto>> Handle(ListWardComplaintsQuery request, CancellationToken ct) =>
        await service.ListForWardAsync(await actors.RequireAsync(ct), request.Status, ct);
}

public sealed record GetWardComplaintQuery(long ComplaintId) : IRequest<ComplaintDto>;

public sealed class GetWardComplaintQueryHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<GetWardComplaintQuery, ComplaintDto>
{
    public async Task<ComplaintDto> Handle(GetWardComplaintQuery request, CancellationToken ct) =>
        await service.GetForWardAsync(await actors.RequireAsync(ct), request.ComplaintId, ct);
}

public sealed record DecideComplaintAcceptanceCommand(long ComplaintId, ComplaintAcceptanceRequest Request)
    : IRequest<ComplaintActionResultDto>;

public sealed class DecideComplaintAcceptanceCommandValidator : AbstractValidator<DecideComplaintAcceptanceCommand>
{
    public DecideComplaintAcceptanceCommandValidator()
    {
        RuleFor(x => x.Request.Note).Must(n => ComplaintRules.Filled(n, ComplaintRules.NoteMax))
            .When(x => !x.Request.Accept)
            .WithMessage("Không thụ lý phải nêu rõ lý do (Điều 11 Luật Khiếu nại).");
        RuleFor(x => x.Request.Note).MaximumLength(ComplaintRules.NoteMax);
    }
}

public sealed class DecideComplaintAcceptanceCommandHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<DecideComplaintAcceptanceCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(DecideComplaintAcceptanceCommand request, CancellationToken ct) =>
        await service.DecideAcceptanceAsync(await actors.RequireAsync(ct), request.ComplaintId,
            request.Request with { Note = string.IsNullOrWhiteSpace(request.Request.Note) ? null : request.Request.Note.Trim() }, ct);
}

public sealed record RecordComplaintDialogueCommand(long ComplaintId, ComplaintDialogueRequest Request)
    : IRequest<ComplaintActionResultDto>;

public sealed class RecordComplaintDialogueCommandValidator : AbstractValidator<RecordComplaintDialogueCommand>
{
    public RecordComplaintDialogueCommandValidator() =>
        RuleFor(x => x.Request.Minutes).Must(m => ComplaintRules.Filled(m, ComplaintRules.ContentMax))
            .WithMessage("Ghi nội dung đối thoại: thành phần, ý kiến các bên, kết quả (tối đa 2000 ký tự).");
}

public sealed class RecordComplaintDialogueCommandHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<RecordComplaintDialogueCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(RecordComplaintDialogueCommand request, CancellationToken ct) =>
        await service.RecordDialogueAsync(await actors.RequireAsync(ct), request.ComplaintId,
            request.Request with { Minutes = request.Request.Minutes.Trim() }, ct);
}

public sealed record SuspendComplaintExecutionCommand(long ComplaintId, string DecisionNumber) : IRequest<ComplaintActionResultDto>;

public sealed class SuspendComplaintExecutionCommandValidator : AbstractValidator<SuspendComplaintExecutionCommand>
{
    public SuspendComplaintExecutionCommandValidator() =>
        RuleFor(x => x.DecisionNumber).Must(n => ComplaintRules.Filled(n, ComplaintRules.NumberMax))
            .WithMessage("Nhập số quyết định tạm đình chỉ thi hành.");
}

public sealed class SuspendComplaintExecutionCommandHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<SuspendComplaintExecutionCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(SuspendComplaintExecutionCommand request, CancellationToken ct) =>
        await service.SuspendExecutionAsync(await actors.RequireAsync(ct), request.ComplaintId, request.DecisionNumber.Trim(), ct);
}

public sealed record ResolveComplaintCommand(long ComplaintId, ResolveComplaintRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class ResolveComplaintCommandValidator : AbstractValidator<ResolveComplaintCommand>
{
    public ResolveComplaintCommandValidator()
    {
        RuleFor(x => x.Request.Outcome).Must(ComplaintOutcomes.IsDecision)
            .WithMessage("Chọn kết quả: giữ nguyên, sửa hoặc hủy quyết định.");
        RuleFor(x => x.Request.DecisionNumber).Must(n => ComplaintRules.Filled(n, ComplaintRules.NumberMax))
            .WithMessage("Nhập số quyết định giải quyết khiếu nại.");
        RuleFor(x => x.Request.Summary).Must(s => ComplaintRules.Filled(s, ComplaintRules.ContentMax))
            .WithMessage("Ghi kết quả xác minh, đối thoại và kết luận (Điều 31 Luật Khiếu nại), tối đa 2000 ký tự.");
        RuleFor(x => x.Request.AmendedAmount).NotNull().GreaterThan(0)
            .When(x => x.Request.Outcome == ComplaintOutcomes.Amended)
            .WithMessage("Sửa quyết định: nhập số tiền phạt mới, lớn hơn 0 và nhỏ hơn số tiền hiện tại.");
        RuleFor(x => x.Request.AmendedAmount).Null()
            .When(x => x.Request.Outcome != ComplaintOutcomes.Amended)
            .WithMessage("Chỉ ghi số tiền mới khi sửa quyết định.");
    }
}

public sealed class ResolveComplaintCommandHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<ResolveComplaintCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(ResolveComplaintCommand request, CancellationToken ct) =>
        await service.ResolveAsync(await actors.RequireAsync(ct), request.ComplaintId,
            request.Request with
            {
                DecisionNumber = request.Request.DecisionNumber.Trim(),
                Summary = request.Request.Summary.Trim(),
                AmendedAmount = request.Request.AmendedAmount is { } a ? decimal.Truncate(a) : null,
            }, ct);
}

public sealed record GetWardComplaintDocumentQuery(long ComplaintId, string Kind) : IRequest<ComplaintDocumentDto>;

public sealed class GetWardComplaintDocumentQueryHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<GetWardComplaintDocumentQuery, ComplaintDocumentDto>
{
    public async Task<ComplaintDocumentDto> Handle(GetWardComplaintDocumentQuery request, CancellationToken ct) =>
        await service.WardDocumentAsync(await actors.RequireAsync(ct), request.ComplaintId, request.Kind, ct);
}

// =============================================================== ward: refunds and corrections

public sealed record ListWardPenaltyRefundsQuery(string? Status) : IRequest<IReadOnlyList<PenaltyRefundDto>>;

public sealed class ListWardPenaltyRefundsQueryHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<ListWardPenaltyRefundsQuery, IReadOnlyList<PenaltyRefundDto>>
{
    public async Task<IReadOnlyList<PenaltyRefundDto>> Handle(ListWardPenaltyRefundsQuery request, CancellationToken ct) =>
        await service.ListRefundsForWardAsync(await actors.RequireAsync(ct), request.Status, ct);
}

public sealed record RecordRefundOrderCommand(long RefundId, RefundOrderRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class RecordRefundOrderCommandValidator : AbstractValidator<RecordRefundOrderCommand>
{
    public RecordRefundOrderCommandValidator() =>
        RuleFor(x => x.Request.OrderNumber).Must(n => ComplaintRules.Filled(n, ComplaintRules.NumberMax))
            .WithMessage("Nhập số Lệnh hoàn trả khoản thu ngân sách nhà nước.");
}

public sealed class RecordRefundOrderCommandHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<RecordRefundOrderCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(RecordRefundOrderCommand request, CancellationToken ct) =>
        await service.RecordRefundOrderAsync(await actors.RequireAsync(ct), request.RefundId,
            request.Request with { OrderNumber = request.Request.OrderNumber.Trim() }, ct);
}

public sealed record RecordTreasuryRefundCommand(long RefundId, TreasuryRefundRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class RecordTreasuryRefundCommandValidator : AbstractValidator<RecordTreasuryRefundCommand>
{
    public RecordTreasuryRefundCommandValidator() =>
        RuleFor(x => x.Request.Reference).Must(n => ComplaintRules.Filled(n, 100))
            .WithMessage("Nhập số chứng từ hoàn trả của Kho bạc.");
}

public sealed class RecordTreasuryRefundCommandHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<RecordTreasuryRefundCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(RecordTreasuryRefundCommand request, CancellationToken ct) =>
        await service.RecordTreasuryRefundAsync(await actors.RequireAsync(ct), request.RefundId,
            request.Request with { Reference = request.Request.Reference.Trim() }, ct);
}

public sealed record CorrectPenaltyDecisionCommand(long PenaltyId, CorrectPenaltyRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class CorrectPenaltyDecisionCommandValidator : AbstractValidator<CorrectPenaltyDecisionCommand>
{
    public CorrectPenaltyDecisionCommandValidator()
    {
        RuleFor(x => x.Request.Change).Must(ComplaintOutcomes.IsRequest)
            .WithMessage("Chọn hủy quyết định hoặc sửa số tiền phạt.");
        RuleFor(x => x.Request.DecisionNumber).Must(n => ComplaintRules.Filled(n, ComplaintRules.NumberMax))
            .WithMessage("Nhập số quyết định hủy bỏ / sửa đổi quyết định xử phạt.");
        RuleFor(x => x.Request.Reason).Must(r => ComplaintRules.Filled(r, 500))
            .WithMessage("Nêu căn cứ hủy hoặc sửa (sai sót nào, phát hiện ra sao), tối đa 500 ký tự.");
        RuleFor(x => x.Request.NewAmount).NotNull().GreaterThan(0)
            .When(x => x.Request.Change == ComplaintOutcomes.Amend)
            .WithMessage("Nhập số tiền phạt đúng, lớn hơn 0 và nhỏ hơn số tiền hiện tại.");
        RuleFor(x => x.Request.NewAmount).Null()
            .When(x => x.Request.Change == ComplaintOutcomes.Annul)
            .WithMessage("Hủy quyết định thì không ghi số tiền mới.");
    }
}

public sealed class CorrectPenaltyDecisionCommandHandler(IWardActorContext actors, ISanctionComplaintService service)
    : IRequestHandler<CorrectPenaltyDecisionCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(CorrectPenaltyDecisionCommand request, CancellationToken ct) =>
        await service.CorrectPenaltyAsync(await actors.RequireAsync(ct), request.PenaltyId,
            request.Request with
            {
                DecisionNumber = request.Request.DecisionNumber.Trim(),
                Reason = request.Request.Reason.Trim(),
                NewAmount = request.Request.NewAmount is { } a ? decimal.Truncate(a) : null,
            }, ct);
}

// =============================================================== ward: revocations

public sealed record PreviewRevocationQuery(long PermitId, string Kind) : IRequest<RevocationSettlementDto>;

public sealed class PreviewRevocationQueryValidator : AbstractValidator<PreviewRevocationQuery>
{
    public PreviewRevocationQueryValidator() =>
        RuleFor(x => x.Kind).Must(RevocationKinds.IsValid).WithMessage("Chọn loại thu hồi.");
}

public sealed class PreviewRevocationQueryHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<PreviewRevocationQuery, RevocationSettlementDto>
{
    public async Task<RevocationSettlementDto> Handle(PreviewRevocationQuery request, CancellationToken ct) =>
        await service.PreviewAsync(await actors.RequireAsync(ct), request.PermitId, request.Kind, ct);
}

public sealed record NoticeRevocationCommand(NoticeRevocationRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class NoticeRevocationCommandValidator : AbstractValidator<NoticeRevocationCommand>
{
    public NoticeRevocationCommandValidator()
    {
        RuleFor(x => x.Request.PermitId).GreaterThan(0);
        RuleFor(x => x.Request.Kind).Must(RevocationKinds.IsValid).WithMessage("Chọn loại thu hồi.");
        RuleFor(x => x.Request.Grounds).Must(g => ComplaintRules.Filled(g, 1000))
            .WithMessage("Nêu hành vi / sự việc dẫn đến thu hồi, kèm số biên bản, số quyết định liên quan (tối đa 1000 ký tự).");
        RuleFor(x => x.Request.LegalBasis).Must(g => ComplaintRules.Filled(g, 500))
            .WithMessage("Nêu căn cứ: điều khoản hợp đồng / giấy phép và văn bản pháp luật (tối đa 500 ký tự).");
        RuleFor(x => x.Request.ExplanationMethod).Must(RevocationTerms.IsMethod)
            .WithMessage("Chọn hình thức giải trình: trực tiếp (2 ngày làm việc) hoặc bằng văn bản (5 ngày làm việc).");
    }
}

public sealed class NoticeRevocationCommandHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<NoticeRevocationCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(NoticeRevocationCommand request, CancellationToken ct) =>
        await service.NoticeAsync(await actors.RequireAsync(ct),
            request.Request with { Grounds = request.Request.Grounds.Trim(), LegalBasis = request.Request.LegalBasis.Trim() }, ct);
}

public sealed record DecideRevocationCommand(long RevocationId, DecideRevocationRequest Request) : IRequest<ComplaintActionResultDto>;

public sealed class DecideRevocationCommandValidator : AbstractValidator<DecideRevocationCommand>
{
    public DecideRevocationCommandValidator()
    {
        RuleFor(x => x.Request.DecisionNumber).Must(n => ComplaintRules.Filled(n, ComplaintRules.NumberMax))
            .WithMessage("Nhập số quyết định thu hồi.");
        RuleFor(x => x.Request.Reasoning).Must(r => ComplaintRules.Filled(r, ComplaintRules.ContentMax))
            .WithMessage("Ghi ý kiến về giải trình của hộ kinh doanh và lý do quyết định (tối đa 2000 ký tự).");
        RuleFor(x => x.Request.UrgentReason).MaximumLength(500);
    }
}

public sealed class DecideRevocationCommandHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<DecideRevocationCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(DecideRevocationCommand request, CancellationToken ct) =>
        await service.DecideAsync(await actors.RequireAsync(ct), request.RevocationId,
            new DecideRevocationRequest(
                request.Request.DecisionNumber.Trim(),
                request.Request.Reasoning.Trim(),
                string.IsNullOrWhiteSpace(request.Request.UrgentReason) ? null : request.Request.UrgentReason.Trim()), ct);
}

public sealed record WithdrawRevocationCommand(long RevocationId, string Reason) : IRequest<ComplaintActionResultDto>;

public sealed class WithdrawRevocationCommandValidator : AbstractValidator<WithdrawRevocationCommand>
{
    public WithdrawRevocationCommandValidator() =>
        RuleFor(x => x.Reason).Must(r => ComplaintRules.Filled(r, ComplaintRules.NoteMax))
            .WithMessage("Nêu lý do không thu hồi nữa (ví dụ: giải trình được chấp nhận).");
}

public sealed class WithdrawRevocationCommandHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<WithdrawRevocationCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(WithdrawRevocationCommand request, CancellationToken ct) =>
        await service.WithdrawAsync(await actors.RequireAsync(ct), request.RevocationId, request.Reason.Trim(), ct);
}

public sealed record RecordRentRefundCommand(long RevocationId, string Reference) : IRequest<ComplaintActionResultDto>;

public sealed class RecordRentRefundCommandValidator : AbstractValidator<RecordRentRefundCommand>
{
    public RecordRentRefundCommandValidator() =>
        RuleFor(x => x.Reference).Must(r => ComplaintRules.Filled(r, 100))
            .WithMessage("Nhập số chứng từ chuyển trả tiền thuê.");
}

public sealed class RecordRentRefundCommandHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<RecordRentRefundCommand, ComplaintActionResultDto>
{
    public async Task<ComplaintActionResultDto> Handle(RecordRentRefundCommand request, CancellationToken ct) =>
        await service.RecordRentRefundAsync(await actors.RequireAsync(ct), request.RevocationId, request.Reference.Trim(), ct);
}

public sealed record ListWardRevocationsQuery(string? Status) : IRequest<IReadOnlyList<RevocationDto>>;

public sealed class ListWardRevocationsQueryHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<ListWardRevocationsQuery, IReadOnlyList<RevocationDto>>
{
    public async Task<IReadOnlyList<RevocationDto>> Handle(ListWardRevocationsQuery request, CancellationToken ct) =>
        await service.ListForWardAsync(await actors.RequireAsync(ct), request.Status, ct);
}

public sealed record GetWardRevocationQuery(long RevocationId) : IRequest<RevocationDto>;

public sealed class GetWardRevocationQueryHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<GetWardRevocationQuery, RevocationDto>
{
    public async Task<RevocationDto> Handle(GetWardRevocationQuery request, CancellationToken ct) =>
        await service.GetForWardAsync(await actors.RequireAsync(ct), request.RevocationId, ct);
}

public sealed record GetWardRevocationDocumentQuery(long RevocationId, string Kind) : IRequest<ComplaintDocumentDto>;

public sealed class GetWardRevocationDocumentQueryHandler(IWardActorContext actors, IPermitRevocationService service)
    : IRequestHandler<GetWardRevocationDocumentQuery, ComplaintDocumentDto>
{
    public async Task<ComplaintDocumentDto> Handle(GetWardRevocationDocumentQuery request, CancellationToken ct) =>
        await service.WardDocumentAsync(await actors.RequireAsync(ct), request.RevocationId, request.Kind, ct);
}
