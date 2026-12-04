using MediatR;
using StreetBiz.Application.Common.Interfaces;

namespace StreetBiz.Application.Features.RentalContracts.ExpireContracts;

/// <summary>
/// Run on a schedule (see FeeReminderHostedService): closes contracts past their last day so their
/// slots can be rented again. Returns how many were closed.
/// </summary>
public sealed record ExpireEndedContractsCommand(DateOnly Today) : IRequest<int>;

public sealed class ExpireEndedContractsCommandHandler(IRentalContractRepository contracts)
    : IRequestHandler<ExpireEndedContractsCommand, int>
{
    public Task<int> Handle(ExpireEndedContractsCommand request, CancellationToken cancellationToken) =>
        contracts.ExpireEndedAsync(request.Today, cancellationToken);
}
