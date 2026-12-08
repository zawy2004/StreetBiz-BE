using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardCompliance;

namespace StreetBiz.Application.Features.VendorRegistration.GenerateRegistrationDocument;

/// <summary>
/// The household's own procedure documents (HkdProcedure): the receipt of its filing, the
/// registration certificate once approved, or the written notice when the office asks for more
/// or refuses.
/// </summary>
public sealed record GetRegistrationProcedureDocumentQuery(long RegistrationId, string Kind)
    : IRequest<(byte[] Content, string FileName)>;

public sealed class GetRegistrationProcedureDocumentQueryValidator : AbstractValidator<GetRegistrationProcedureDocumentQuery>
{
    public GetRegistrationProcedureDocumentQueryValidator()
    {
        RuleFor(x => x.RegistrationId).GreaterThan(0);
        RuleFor(x => x.Kind).Must(HkdProcedureDocumentKinds.IsValid).WithMessage("Loại văn bản không hợp lệ.");
    }
}

public sealed class GetRegistrationProcedureDocumentQueryHandler(
    IVendorContext vendorContext,
    IHkdProcedureDocuments documents)
    : IRequestHandler<GetRegistrationProcedureDocumentQuery, (byte[] Content, string FileName)>
{
    public async Task<(byte[] Content, string FileName)> Handle(
        GetRegistrationProcedureDocumentQuery request, CancellationToken cancellationToken)
    {
        var registration = await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);
        return await documents.BuildAsync(
            registration.RegistrationId, request.Kind, registration.VendorId, wardId: null, cancellationToken);
    }
}
