using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.RentalContracts.GetContractDocument;

namespace StreetBiz.Application.Features.WardSlots;

/// <summary>
/// WARD-12: the rental contract a transfer request hands over, as the same .docx the household
/// downloads, so the officer reads the terms before deciding. Only for a transfer in the officer's ward.
/// </summary>
public sealed record GetWardTransferContractDocumentQuery(long TransferId) : IRequest<FinanceFile>;

public sealed class GetWardTransferContractDocumentQueryValidator : AbstractValidator<GetWardTransferContractDocumentQuery>
{
    public GetWardTransferContractDocumentQueryValidator() => RuleFor(x => x.TransferId).GreaterThan(0);
}

public sealed class GetWardTransferContractDocumentQueryHandler(
    IWardActorContext actorContext,
    IWardSlots wardSlots,
    IRentalContractRepository contracts,
    IRentalContractDocumentGenerator generator,
    TimeProvider clock) : IRequestHandler<GetWardTransferContractDocumentQuery, FinanceFile>
{
    public async Task<FinanceFile> Handle(GetWardTransferContractDocumentQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var contractId = await wardSlots.TransferContractIdAsync(actor, request.TransferId, cancellationToken);
        var data = await contracts.GetDocumentDataAsync(contractId, cancellationToken)
            ?? throw new NotFoundException(SideMessages.ContractNotFound);
        var content = generator.BuildDocx(data, clock.GetUtcNow().UtcDateTime);
        return new FinanceFile(
            $"HopDongThueO_{data.ContractId}.docx", GetContractDocumentQueryHandler.ContentType, content);
    }
}
