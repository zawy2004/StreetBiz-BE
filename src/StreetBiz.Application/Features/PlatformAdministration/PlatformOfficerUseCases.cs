using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.PlatformAdministration;

namespace StreetBiz.Application.Features.PlatformAdministration;

public sealed record ListPlatformOfficersQuery(
    int? WardUnitId,
    string? Status,
    string? Search,
    int Page = 1,
    int PageSize = 20) : IRequest<PlatformPageDto<PlatformOfficerDto>>;

public sealed class ListPlatformOfficersQueryValidator : AbstractValidator<ListPlatformOfficersQuery>
{
    public ListPlatformOfficersQueryValidator()
    {
        RuleFor(x => x.WardUnitId).GreaterThan(0).When(x => x.WardUnitId.HasValue);
        RuleFor(x => x.Status)
            .Must(status => string.IsNullOrWhiteSpace(status)
                || status.Trim().ToUpperInvariant() is AccountStatuses.Active
                    or AccountStatuses.Suspended or AccountStatuses.Deactivated)
            .WithMessage("Unsupported account status.");
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.Page).InclusiveBetween(1, 10_000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ListPlatformOfficersQueryHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository)
    : IRequestHandler<ListPlatformOfficersQuery, PlatformPageDto<PlatformOfficerDto>>
{
    public async Task<PlatformPageDto<PlatformOfficerDto>> Handle(
        ListPlatformOfficersQuery request,
        CancellationToken cancellationToken)
    {
        await actorContext.RequireAsync(cancellationToken);
        var page = await repository.ListOfficersAsync(
            request.WardUnitId,
            string.IsNullOrWhiteSpace(request.Status) ? null : request.Status.Trim().ToUpperInvariant(),
            string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(),
            request.Page,
            request.PageSize,
            cancellationToken);
        return page.ToDto(row => row.ToDto());
    }
}

public sealed record CreatePlatformOfficerCommand(
    string PhoneNumber,
    string FullName,
    int WardUnitId,
    string? SanctionAuthorityTitle,
    IReadOnlyList<string>? Functions = null) : IRequest<PlatformOfficerCredentialDto>;

public sealed class CreatePlatformOfficerCommandValidator : AbstractValidator<CreatePlatformOfficerCommand>
{
    public CreatePlatformOfficerCommandValidator()
    {
        RuleFor(x => x.PhoneNumber)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(phone => AuthValidationRules.PhoneRegex().IsMatch(phone.Trim()))
            .WithMessage("Số điện thoại phải có dạng 0xxxxxxxxx hoặc +84xxxxxxxxx.");
        RuleFor(x => x.FullName)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(name => name.Trim().Length is >= 2 and <= 150)
            .WithMessage("Họ tên phải từ 2 đến 150 ký tự.");
        RuleFor(x => x.WardUnitId).GreaterThan(0);
        RuleFor(x => x.SanctionAuthorityTitle).MaximumLength(100);
        RuleFor(x => x.Functions!).Must(PlatformOfficerMapping.ValidFunctions)
            .WithMessage(PlatformOfficerMapping.FunctionsMessage)
            .When(x => x.Functions is not null);
    }
}

public sealed class CreatePlatformOfficerCommandHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository,
    IPasswordHasher passwordHasher)
    : IRequestHandler<CreatePlatformOfficerCommand, PlatformOfficerCredentialDto>
{
    public async Task<PlatformOfficerCredentialDto> Handle(
        CreatePlatformOfficerCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var temporaryPassword = TemporaryPasswords.Create();
        var result = await repository.CreateOfficerAsync(
            new NewOfficer(
                AuthValidationRules.NormalizePhone(request.PhoneNumber),
                request.FullName.Trim(),
                request.WardUnitId,
                PlatformOfficerMapping.CleanTitle(request.SanctionAuthorityTitle),
                passwordHasher.Hash(temporaryPassword),
                request.Functions is null ? null : PlatformOfficerMapping.CleanFunctions(request.Functions)),
            actor.UserId,
            cancellationToken);
        return new PlatformOfficerCredentialDto(result.ToDtoOrThrow(), temporaryPassword);
    }
}

public sealed record SuspendPlatformOfficerCommand(long UserId, string Reason, string ExpectedStatus)
    : IRequest<PlatformOfficerDto>;

public sealed class SuspendPlatformOfficerCommandValidator : AbstractValidator<SuspendPlatformOfficerCommand>
{
    public SuspendPlatformOfficerCommandValidator()
    {
        RuleFor(x => x.UserId).GreaterThan(0);
        RuleFor(x => x.Reason)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(reason => reason.Trim().Length is >= 3 and <= 500)
            .WithMessage("Reason must be 3 to 500 characters.");
        RuleFor(x => x.ExpectedStatus)
            .Equal(AccountStatuses.Active)
            .WithMessage("Only an ACTIVE account can be suspended.");
    }
}

public sealed class SuspendPlatformOfficerCommandHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository)
    : IRequestHandler<SuspendPlatformOfficerCommand, PlatformOfficerDto>
{
    public async Task<PlatformOfficerDto> Handle(
        SuspendPlatformOfficerCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var result = await repository.ChangeOfficerStatusAsync(
            request.UserId,
            AccountStatuses.Suspended,
            request.ExpectedStatus,
            request.Reason.Trim(),
            actor.UserId,
            cancellationToken);
        return result.ToDtoOrThrow();
    }
}

public sealed record ReactivatePlatformOfficerCommand(long UserId, string? Note, string ExpectedStatus)
    : IRequest<PlatformOfficerDto>;

public sealed class ReactivatePlatformOfficerCommandValidator
    : AbstractValidator<ReactivatePlatformOfficerCommand>
{
    public ReactivatePlatformOfficerCommandValidator()
    {
        RuleFor(x => x.UserId).GreaterThan(0);
        RuleFor(x => x.Note).MaximumLength(500);
        RuleFor(x => x.ExpectedStatus)
            .Equal(AccountStatuses.Suspended)
            .WithMessage("Only a SUSPENDED account can be reactivated.");
    }
}

public sealed class ReactivatePlatformOfficerCommandHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository)
    : IRequestHandler<ReactivatePlatformOfficerCommand, PlatformOfficerDto>
{
    public async Task<PlatformOfficerDto> Handle(
        ReactivatePlatformOfficerCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var result = await repository.ChangeOfficerStatusAsync(
            request.UserId,
            AccountStatuses.Active,
            request.ExpectedStatus,
            string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            actor.UserId,
            cancellationToken);
        return result.ToDtoOrThrow();
    }
}

public sealed record SetOfficerSanctionAuthorityCommand(long UserId, string? Title)
    : IRequest<PlatformOfficerDto>;

public sealed class SetOfficerSanctionAuthorityCommandValidator
    : AbstractValidator<SetOfficerSanctionAuthorityCommand>
{
    public SetOfficerSanctionAuthorityCommandValidator()
    {
        RuleFor(x => x.UserId).GreaterThan(0);
        RuleFor(x => x.Title).MaximumLength(100);
    }
}

public sealed class SetOfficerSanctionAuthorityCommandHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository)
    : IRequestHandler<SetOfficerSanctionAuthorityCommand, PlatformOfficerDto>
{
    public async Task<PlatformOfficerDto> Handle(
        SetOfficerSanctionAuthorityCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var result = await repository.SetSanctionAuthorityAsync(
            request.UserId,
            PlatformOfficerMapping.CleanTitle(request.Title),
            actor.UserId,
            cancellationToken);
        return result.ToDtoOrThrow();
    }
}

public sealed record ResetOfficerPasswordCommand(long UserId) : IRequest<PlatformOfficerCredentialDto>;

public sealed class ResetOfficerPasswordCommandValidator : AbstractValidator<ResetOfficerPasswordCommand>
{
    public ResetOfficerPasswordCommandValidator() => RuleFor(x => x.UserId).GreaterThan(0);
}

public sealed class ResetOfficerPasswordCommandHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository,
    IPasswordHasher passwordHasher)
    : IRequestHandler<ResetOfficerPasswordCommand, PlatformOfficerCredentialDto>
{
    public async Task<PlatformOfficerCredentialDto> Handle(
        ResetOfficerPasswordCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var temporaryPassword = TemporaryPasswords.Create();
        var result = await repository.ResetOfficerPasswordAsync(
            request.UserId,
            passwordHasher.Hash(temporaryPassword),
            actor.UserId,
            cancellationToken);
        return new PlatformOfficerCredentialDto(result.ToDtoOrThrow(), temporaryPassword);
    }
}

/// <summary>Bước 5: what the officer does in the registration procedure; at least one function.</summary>
public sealed record SetOfficerFunctionsCommand(long UserId, IReadOnlyList<string> Functions)
    : IRequest<PlatformOfficerDto>;

public sealed class SetOfficerFunctionsCommandValidator : AbstractValidator<SetOfficerFunctionsCommand>
{
    public SetOfficerFunctionsCommandValidator()
    {
        RuleFor(x => x.UserId).GreaterThan(0);
        RuleFor(x => x.Functions).Must(PlatformOfficerMapping.ValidFunctions)
            .WithMessage(PlatformOfficerMapping.FunctionsMessage);
    }
}

public sealed class SetOfficerFunctionsCommandHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository)
    : IRequestHandler<SetOfficerFunctionsCommand, PlatformOfficerDto>
{
    public async Task<PlatformOfficerDto> Handle(SetOfficerFunctionsCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var result = await repository.SetOfficerFunctionsAsync(
            request.UserId, PlatformOfficerMapping.CleanFunctions(request.Functions), actor.UserId, cancellationToken);
        return result.ToDtoOrThrow();
    }
}

internal static class PlatformOfficerMapping
{
    public const string FunctionsMessage =
        "Chọn ít nhất một chức năng: RECEPTION (tiếp nhận), SPECIALIST (chuyên viên), APPROVER (lãnh đạo phê duyệt).";

    public static bool ValidFunctions(IReadOnlyList<string>? functions) =>
        functions is { Count: > 0 } && functions.All(f => WardFunctions.IsValid(f?.Trim().ToUpperInvariant()));

    public static IReadOnlyList<string> CleanFunctions(IReadOnlyList<string> functions) =>
        WardFunctions.All.Where(f => functions.Any(g => string.Equals(g?.Trim(), f, StringComparison.OrdinalIgnoreCase))).ToList();

    public static string? CleanTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? null : title.Trim();

    public static PlatformOfficerDto ToDto(this PlatformOfficerRow row) => new(
        row.UserId, row.FullName, row.PhoneNumber, row.WardUnitId, row.WardName, row.AccountStatus,
        row.SanctionAuthorityTitle, row.CreatedAt, row.LastLoginAt, row.ActiveSessions)
    {
        Functions = row.Functions,
    };

    public static PlatformOfficerDto ToDtoOrThrow(this OfficerChangeResult result) =>
        result.Outcome switch
        {
            OfficerChangeOutcome.Updated => result.Officer!.ToDto(),
            OfficerChangeOutcome.NotFound => throw new NotFoundException(PlatformOperationsMessages.OfficerNotFound),
            OfficerChangeOutcome.PhoneTaken => throw new ConflictException(PlatformOperationsMessages.OfficerPhoneTaken),
            OfficerChangeOutcome.WardNotFound => throw new DomainRuleException(PlatformOperationsMessages.OfficerWardNotFound),
            _ => throw new ConflictException(PlatformOperationsMessages.OfficerConflict),
        };
}
