using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.WardCompliance;

// Bước 5: the registration procedure at the ward in four steps -- reception (RECEPTION), assignment
// (APPROVER), review with an opinion (SPECIALIST) and the decision (APPROVER). Every step is
// recorded in RegistrationReviews; each call states the status it expects, and a file another
// officer has moved meanwhile is refused with 409.

#region DTOs
/// <summary>One item the ward asks the vendor to add or correct (SupplementRequests).</summary>
public sealed record SupplementItemInput(string Code, string? Label, string? Reason);

public sealed record ReceiveRegistrationRequest(
    bool Complete,
    IReadOnlyList<SupplementItemInput>? Items,
    string? Reason,
    string ExpectedStatus);

/// <summary>AssigneeId null: the least-loaded specialist of the ward is chosen.</summary>
public sealed record AssignRegistrationRequest(long? AssigneeId, string ExpectedStatus);

/// <summary>The specialist's opinion: APPROVE, REJECT or MORE_INFO, with the reason.</summary>
public sealed record RegistrationOpinionRequest(
    string Opinion,
    string Reason,
    IReadOnlyList<SupplementItemInput>? Items,
    string ExpectedStatus);

/// <summary>
/// The approver's decision: APPROVE, REJECT or MORE_INFO. For a household that already holds a
/// certificate (EXISTING_CERTIFICATE), ConfirmedHouseholdCode is the real code the officer checked
/// on the original (Bước 6, certificate_source EXTERNAL).
/// </summary>
public sealed record RegistrationDecisionRequest(
    string Decision,
    string Reason,
    IReadOnlyList<SupplementItemInput>? Items,
    string ExpectedStatus,
    string? ConfirmedHouseholdCode = null);

/// <summary>The approver sends the file back to the specialist (PENDING_APPROVAL -> UNDER_REVIEW).</summary>
public sealed record ReturnRegistrationRequest(string Reason, string ExpectedStatus);

/// <summary>Bước 7: the officer's checklist on the household authorisation or meeting minutes.</summary>
public sealed record AuthorizationCheckRequest(bool AllMembersSigned, bool Notarized, string? Note);

public sealed record RegistrationTimelineEntryDto(
    long Id,
    string Step,
    string StepLabel,
    string Outcome,
    string OutcomeLabel,
    long OfficerId,
    string OfficerName,
    string? Opinion,
    IReadOnlyList<SupplementItemDto> Items,
    bool SingleOfficerDecision,
    DateTime CreatedAt);

public sealed record SupplementItemDto(string Code, string Label, string? Reason);

public sealed record SupplementRequestDto(
    long Id,
    string Code,
    string Label,
    string? Reason,
    DateTime CreatedAt,
    DateTime? ResolvedAt);

/// <summary>The calling officer's functions, and whether the ward separates review from decision.</summary>
public sealed record WardStaffFunctionsDto(
    long UserId,
    IReadOnlyList<string> Functions,
    bool SeparatedDuties,
    IReadOnlyList<WardStaffMemberDto> Specialists);

public sealed record WardStaffMemberDto(long UserId, string Name, int OpenFiles);

/// <summary>Where a registration stands in the four steps, for the officer's detail page.</summary>
public sealed record RegistrationWorkflowDto(
    string Status,
    long? AssignedTo,
    string? AssignedToName,
    DateTime? AssignedAt,
    IReadOnlyList<RegistrationTimelineEntryDto> Timeline,
    IReadOnlyList<SupplementRequestDto> SupplementRequests,
    IReadOnlyList<string> AllowedActions);

/// <summary>The supplement items an officer can ask for, and what each one unlocks for the vendor.</summary>
public static class SupplementItems
{
    public const string Owner = "HKD-01";
    public const string LegalId = "HKD-02";
    public const string Name = "HKD-04";
    public const string Address = "HKD-05";
    public const string BusinessLines = "HKD-06";
    public const string Capital = "HKD-08";
    public const string Members = "HKD-09";
    public const string Authorization = "HKD-10";
    public const string Commitments = "HKD-13";
    public const string ExistingCertificate = "HKD-16";
    public const string Other = "OTHER";

    /// <summary>Code -> default label.</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [Owner] = "Thông tin chủ hộ và ảnh CCCD",
        [LegalId] = "Giấy tờ pháp lý của cá nhân",
        [Name] = "Tên hộ kinh doanh",
        [Address] = "Địa chỉ trụ sở / giấy tờ chứng minh địa điểm",
        [BusinessLines] = "Ngành, nghề kinh doanh",
        [Capital] = "Vốn kinh doanh, số lao động",
        [Members] = "Thành viên hộ gia đình",
        [Authorization] = "Văn bản ủy quyền / biên bản họp thành viên hộ",
        [Commitments] = "Các cam kết trong Mẫu số 1",
        [ExistingCertificate] = "Giấy chứng nhận đăng ký hộ kinh doanh đã có",
        [Other] = "Nội dung khác",
    };

    public static bool IsValid(string? code) => code is not null && Labels.ContainsKey(code);

    /// <summary>The evidence types the vendor may add or replace while this item is open.</summary>
    public static IReadOnlyList<string> EvidenceTypesOf(string code) => code switch
    {
        Owner => [EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack],
        LegalId => [EvidenceTypes.IdentityDocument, EvidenceTypes.IdentityDocumentBack],
        Address => [EvidenceTypes.AddressProof],
        Members => [EvidenceTypes.HouseholdMeetingMinutes, EvidenceTypes.HouseholdMemberId],
        Authorization => [EvidenceTypes.HouseholdMeetingMinutes, EvidenceTypes.HouseholdAuthorization],
        ExistingCertificate => [EvidenceTypes.BusinessCertificate],
        BusinessLines => [EvidenceTypes.BusinessLicense],
        _ => [EvidenceTypes.Other],
    };
}

public static class RegistrationWorkflowMessages
{
    public const string NotInWard = "Không tìm thấy hồ sơ đăng ký điểm bán tại địa bàn phường của bạn.";
    public const string StatusChanged = "Hồ sơ đã được cán bộ khác xử lý hoặc thay đổi trạng thái. Vui lòng tải lại.";
    public const string NeedsReception = "Chỉ cán bộ bộ phận tiếp nhận được tiếp nhận hồ sơ.";
    public const string NeedsApprover = "Chỉ lãnh đạo phê duyệt được thực hiện thao tác này.";
    public const string NeedsSpecialist = "Chỉ chuyên viên thẩm định được ghi ý kiến thẩm định.";
    public const string NeedsIdentityFunction = "Chỉ bộ phận tiếp nhận hoặc chuyên viên thẩm định được xác nhận danh tính.";
    public const string NotAssignee = "Hồ sơ đã được phân công cho chuyên viên khác.";
    public const string SelfApproval = "Cán bộ đã ghi ý kiến thẩm định không được tự quyết định hồ sơ này (phường có từ hai cán bộ trở lên).";
    public const string AssigneeInvalid = "Người được phân công phải là chuyên viên thẩm định đang hoạt động của phường.";
    public const string NoSpecialist = "Phường chưa có chuyên viên thẩm định nào để phân công.";
    public const string ItemsRequired = "Chọn ít nhất một nội dung cần bổ sung.";
    public const string NotHousehold = "Hồ sơ không đăng ký theo hình thức hộ gia đình nên không có văn bản ủy quyền để kiểm tra.";
    public const string ItemLocked = "Phường chỉ yêu cầu bổ sung: {0}. Nội dung khác của hồ sơ chưa được sửa.";
}
#endregion

public interface IRegistrationWorkflowService
{
    Task<WardStaffFunctionsDto> GetStaffFunctionsAsync(WardActor actor, CancellationToken ct);
    Task<RegistrationWorkflowDto> GetWorkflowAsync(WardActor actor, long registrationId, CancellationToken ct);
    Task<RegistrationWorkflowDto> ReceiveAsync(WardActor actor, long registrationId, ReceiveRegistrationRequest request, CancellationToken ct);
    Task<RegistrationWorkflowDto> AssignAsync(WardActor actor, long registrationId, AssignRegistrationRequest request, CancellationToken ct);
    Task<RegistrationWorkflowDto> RecordOpinionAsync(WardActor actor, long registrationId, RegistrationOpinionRequest request, CancellationToken ct);
    Task<RegistrationWorkflowDto> DecideAsync(WardActor actor, long registrationId, RegistrationDecisionRequest request, CancellationToken ct);
    Task<RegistrationWorkflowDto> ReturnAsync(WardActor actor, long registrationId, ReturnRegistrationRequest request, CancellationToken ct);
    Task<RegistrationWorkflowDto> RecordAuthorizationCheckAsync(WardActor actor, long registrationId, AuthorizationCheckRequest request, CancellationToken ct);
}

#region Commands
public sealed record GetWardStaffFunctionsQuery : IRequest<WardStaffFunctionsDto>;

public sealed class GetWardStaffFunctionsQueryHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<GetWardStaffFunctionsQuery, WardStaffFunctionsDto>
{
    public async Task<WardStaffFunctionsDto> Handle(GetWardStaffFunctionsQuery request, CancellationToken ct) =>
        await workflow.GetStaffFunctionsAsync(await actors.RequireAsync(ct), ct);
}

public sealed record GetRegistrationWorkflowQuery(long Id) : IRequest<RegistrationWorkflowDto>;

public sealed class GetRegistrationWorkflowQueryHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<GetRegistrationWorkflowQuery, RegistrationWorkflowDto>
{
    public async Task<RegistrationWorkflowDto> Handle(GetRegistrationWorkflowQuery request, CancellationToken ct) =>
        await workflow.GetWorkflowAsync(await actors.RequireAsync(ct), request.Id, ct);
}

public sealed record ReceiveRegistrationCommand(long Id, ReceiveRegistrationRequest Request) : IRequest<RegistrationWorkflowDto>;

public sealed class ReceiveRegistrationCommandValidator : AbstractValidator<ReceiveRegistrationCommand>
{
    public ReceiveRegistrationCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.ExpectedStatus).NotEmpty();
        RuleFor(x => x.Request.Reason).MaximumLength(500);
        RuleFor(x => x.Request.Items).NotEmpty().WithMessage(RegistrationWorkflowMessages.ItemsRequired)
            .When(x => !x.Request.Complete);
        RuleForEach(x => x.Request.Items).SetValidator(new SupplementItemValidator());
    }
}

public sealed class ReceiveRegistrationCommandHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<ReceiveRegistrationCommand, RegistrationWorkflowDto>
{
    public async Task<RegistrationWorkflowDto> Handle(ReceiveRegistrationCommand request, CancellationToken ct) =>
        await workflow.ReceiveAsync(await actors.RequireAsync(ct), request.Id, request.Request, ct);
}

public sealed record AssignRegistrationCommand(long Id, AssignRegistrationRequest Request) : IRequest<RegistrationWorkflowDto>;

public sealed class AssignRegistrationCommandValidator : AbstractValidator<AssignRegistrationCommand>
{
    public AssignRegistrationCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.ExpectedStatus).NotEmpty();
        RuleFor(x => x.Request.AssigneeId).GreaterThan(0).When(x => x.Request.AssigneeId is not null);
    }
}

public sealed class AssignRegistrationCommandHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<AssignRegistrationCommand, RegistrationWorkflowDto>
{
    public async Task<RegistrationWorkflowDto> Handle(AssignRegistrationCommand request, CancellationToken ct) =>
        await workflow.AssignAsync(await actors.RequireAsync(ct), request.Id, request.Request, ct);
}

public sealed record RecordRegistrationOpinionCommand(long Id, RegistrationOpinionRequest Request) : IRequest<RegistrationWorkflowDto>;

public sealed class RecordRegistrationOpinionCommandValidator : AbstractValidator<RecordRegistrationOpinionCommand>
{
    public RecordRegistrationOpinionCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.ExpectedStatus).NotEmpty();
        RuleFor(x => x.Request.Opinion).Must(o => ReviewOutcomes.Opinions.Contains(o?.ToUpperInvariant()))
            .WithMessage("Ý kiến thẩm định phải là APPROVE, REJECT hoặc MORE_INFO.");
        RuleFor(x => x.Request.Reason).NotEmpty().WithMessage("Nhập ý kiến thẩm định.").MaximumLength(1000);
        RuleForEach(x => x.Request.Items).SetValidator(new SupplementItemValidator());
    }
}

public sealed class RecordRegistrationOpinionCommandHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<RecordRegistrationOpinionCommand, RegistrationWorkflowDto>
{
    public async Task<RegistrationWorkflowDto> Handle(RecordRegistrationOpinionCommand request, CancellationToken ct) =>
        await workflow.RecordOpinionAsync(await actors.RequireAsync(ct), request.Id, request.Request, ct);
}

public sealed record DecideRegistrationCommand(long Id, RegistrationDecisionRequest Request) : IRequest<RegistrationWorkflowDto>;

public sealed class DecideRegistrationCommandValidator : AbstractValidator<DecideRegistrationCommand>
{
    public DecideRegistrationCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.ExpectedStatus).NotEmpty();
        RuleFor(x => x.Request.Decision).Must(o => ReviewOutcomes.Opinions.Contains(o?.ToUpperInvariant()))
            .WithMessage("Quyết định phải là APPROVE, REJECT hoặc MORE_INFO.");
        RuleFor(x => x.Request.Reason).NotEmpty().WithMessage("Nhập lý do quyết định.").MaximumLength(500);
        RuleFor(x => x.Request.ConfirmedHouseholdCode).MaximumLength(30)
            .Matches("^[A-Za-z0-9-]+$").WithMessage("Mã số hộ kinh doanh chỉ gồm chữ, số và dấu gạch ngang.")
            .When(x => !string.IsNullOrWhiteSpace(x.Request.ConfirmedHouseholdCode));
        RuleForEach(x => x.Request.Items).SetValidator(new SupplementItemValidator());
    }
}

public sealed class DecideRegistrationCommandHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<DecideRegistrationCommand, RegistrationWorkflowDto>
{
    public async Task<RegistrationWorkflowDto> Handle(DecideRegistrationCommand request, CancellationToken ct) =>
        await workflow.DecideAsync(await actors.RequireAsync(ct), request.Id, request.Request, ct);
}

public sealed record ReturnRegistrationCommand(long Id, ReturnRegistrationRequest Request) : IRequest<RegistrationWorkflowDto>;

public sealed class ReturnRegistrationCommandValidator : AbstractValidator<ReturnRegistrationCommand>
{
    public ReturnRegistrationCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.ExpectedStatus).NotEmpty();
        RuleFor(x => x.Request.Reason).NotEmpty().WithMessage("Nhập lý do trả lại chuyên viên.").MaximumLength(500);
    }
}

public sealed class ReturnRegistrationCommandHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<ReturnRegistrationCommand, RegistrationWorkflowDto>
{
    public async Task<RegistrationWorkflowDto> Handle(ReturnRegistrationCommand request, CancellationToken ct) =>
        await workflow.ReturnAsync(await actors.RequireAsync(ct), request.Id, request.Request, ct);
}

public sealed record RecordAuthorizationCheckCommand(long Id, AuthorizationCheckRequest Request) : IRequest<RegistrationWorkflowDto>;

public sealed class RecordAuthorizationCheckCommandValidator : AbstractValidator<RecordAuthorizationCheckCommand>
{
    public RecordAuthorizationCheckCommandValidator()
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Request.Note).MaximumLength(500);
    }
}

public sealed class RecordAuthorizationCheckCommandHandler(IWardActorContext actors, IRegistrationWorkflowService workflow)
    : IRequestHandler<RecordAuthorizationCheckCommand, RegistrationWorkflowDto>
{
    public async Task<RegistrationWorkflowDto> Handle(RecordAuthorizationCheckCommand request, CancellationToken ct) =>
        await workflow.RecordAuthorizationCheckAsync(await actors.RequireAsync(ct), request.Id, request.Request, ct);
}

public sealed class SupplementItemValidator : AbstractValidator<SupplementItemInput>
{
    public SupplementItemValidator()
    {
        RuleFor(x => x.Code).Must(SupplementItems.IsValid).WithMessage("Nội dung cần bổ sung không hợp lệ.");
        RuleFor(x => x.Label).MaximumLength(200);
        RuleFor(x => x.Label).NotEmpty().WithMessage("Ghi rõ nội dung khác cần bổ sung.")
            .When(x => x.Code == SupplementItems.Other);
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}
#endregion
