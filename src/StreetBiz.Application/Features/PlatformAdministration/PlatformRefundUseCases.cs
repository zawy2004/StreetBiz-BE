using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.PlatformAdministration;
using StreetBiz.Application.Features.OrderRefunds;

namespace StreetBiz.Application.Features.PlatformAdministration;

public sealed record ListPlatformRefundsQuery(string? Status, int Page = 1, int PageSize = 20)
    : IRequest<PlatformPageDto<PlatformRefundDto>>;

public sealed class ListPlatformRefundsQueryValidator : AbstractValidator<ListPlatformRefundsQuery>
{
    public ListPlatformRefundsQueryValidator()
    {
        RuleFor(x => x.Status)
            .Must(status => string.IsNullOrWhiteSpace(status)
                || PlatformRefundStatuses.IsValid(status.Trim().ToUpperInvariant()))
            .WithMessage("Status must be PENDING, SUCCESS or FAILED.");
        RuleFor(x => x.Page).InclusiveBetween(1, 10_000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ListPlatformRefundsQueryHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository,
    TimeProvider clock)
    : IRequestHandler<ListPlatformRefundsQuery, PlatformPageDto<PlatformRefundDto>>
{
    public async Task<PlatformPageDto<PlatformRefundDto>> Handle(
        ListPlatformRefundsQuery request,
        CancellationToken cancellationToken)
    {
        await actorContext.RequireAsync(cancellationToken);
        var page = await repository.ListRefundsAsync(
            string.IsNullOrWhiteSpace(request.Status) ? null : request.Status.Trim().ToUpperInvariant(),
            request.Page,
            request.PageSize,
            cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        return page.ToDto(row => row.ToDto(now));
    }
}

/// <summary>The money went back (bank transfer or the gateway's own refund): record it with the transfer reference.</summary>
public sealed record MarkRefundCompletedCommand(long RefundId, string Reference, string ExpectedStatus)
    : IRequest<PlatformRefundDto>;

public sealed class MarkRefundCompletedCommandValidator : AbstractValidator<MarkRefundCompletedCommand>
{
    public MarkRefundCompletedCommandValidator()
    {
        RuleFor(x => x.RefundId).GreaterThan(0);
        RuleFor(x => x.Reference)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(reference => reference.Trim().Length is >= 3 and <= 100)
            .WithMessage("Mã giao dịch hoàn tiền phải từ 3 đến 100 ký tự.");
        RuleFor(x => x.ExpectedStatus)
            .Equal(PlatformRefundStatuses.Pending)
            .WithMessage("Only a PENDING refund can be recorded.");
    }
}

public sealed class MarkRefundCompletedCommandHandler(
    IPlatformAdminContext actorContext,
    IPlatformAdministrationRepository repository,
    TimeProvider clock)
    : IRequestHandler<MarkRefundCompletedCommand, PlatformRefundDto>
{
    public async Task<PlatformRefundDto> Handle(
        MarkRefundCompletedCommand request,
        CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var result = await repository.MarkRefundCompletedAsync(
            request.RefundId,
            request.ExpectedStatus,
            request.Reference.Trim(),
            actor.UserId,
            cancellationToken);
        return result.Outcome switch
        {
            RefundMarkOutcome.Updated => result.Refund!.ToDto(clock.GetUtcNow().UtcDateTime),
            RefundMarkOutcome.NotFound => throw new NotFoundException(PlatformOperationsMessages.RefundNotFound),
            RefundMarkOutcome.HouseholdRefunds => throw new DomainRuleException(PlatformOperationsMessages.RefundByHousehold),
            _ => throw new ConflictException(PlatformOperationsMessages.RefundConflict),
        };
    }
}

internal static class PlatformRefundMapping
{
    public static PlatformRefundDto ToDto(this PlatformRefundRow row, DateTime now)
    {
        var byHousehold = row.Provider == PaymentProviders.PayOs;
        DateTime? dueAt = byHousehold && row.Status == PlatformRefundStatuses.Pending
            ? OrderRefundPolicy.DueAt(row.RequestedAt, row.DisputedAt)
            : null;
        return new PlatformRefundDto(
            row.RefundId, row.OrderId, row.OrderCode, row.CustomerName, row.StorefrontName, row.Amount,
            row.RefundReason, row.ComplaintId, row.Provider, row.Status, row.Reference, row.RequestedAt,
            row.CompletedAt, byHousehold, dueAt, dueAt is { } due && due < now, row.CustomerConfirmedAt,
            row.DisputedAt, row.DisputeNote);
    }
}
