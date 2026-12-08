using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.RentalContracts.GetContractDocument;

/// <summary>SIDE-05: the caller's rental contract as a .docx, filled from its own records.</summary>
public sealed record GetContractDocumentQuery(long ContractId) : IRequest<FinanceFile>;

public sealed class GetContractDocumentQueryValidator : AbstractValidator<GetContractDocumentQuery>
{
    public GetContractDocumentQueryValidator() => RuleFor(x => x.ContractId).GreaterThan(0);
}

public sealed class GetContractDocumentQueryHandler(
    IVendorContext vendorContext,
    IRentalContractRepository contracts,
    IRentalContractDocumentGenerator generator,
    TimeProvider clock) : IRequestHandler<GetContractDocumentQuery, FinanceFile>
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    public async Task<FinanceFile> Handle(GetContractDocumentQuery request, CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        var data = await contracts.GetDocumentDataAsync(request.ContractId, cancellationToken)
            ?? throw new NotFoundException(SideMessages.ContractNotFound);
        if (data.VendorId != vendorId)
        {
            throw new ForbiddenException(AppMessages.Forbidden);
        }

        var content = generator.BuildDocx(data, clock.GetUtcNow().UtcDateTime);
        return new FinanceFile($"HopDongThueO_{data.ContractId}.docx", ContentType, content);
    }
}
