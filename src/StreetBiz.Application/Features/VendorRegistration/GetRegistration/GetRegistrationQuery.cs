using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.VendorRegistration;

namespace StreetBiz.Application.Features.VendorRegistration.GetRegistration;

/// <summary>REG-03 detail: one of the caller's registrations with its evidence documents.</summary>
public sealed record GetRegistrationQuery(long RegistrationId) : IRequest<BusinessRegistrationDetailDto>;

public sealed class GetRegistrationQueryHandler(
    IVendorContext vendorContext,
    IBusinessRegistrationRepository repository,
    RegistrationFees? fees = null)
    : IRequestHandler<GetRegistrationQuery, BusinessRegistrationDetailDto>
{
    public async Task<BusinessRegistrationDetailDto> Handle(GetRegistrationQuery request, CancellationToken cancellationToken)
    {
        var registration = await vendorContext.RequireOwnedRegistrationAsync(request.RegistrationId, cancellationToken);
        var evidence = await repository.ListEvidenceAsync(request.RegistrationId, cancellationToken);

        // Bước 4: a draft that owes the ward's fee says so, with the latest payment attempt.
        var feeDue = fees is null ? null : await fees.DueAsync(registration, cancellationToken);
        return new BusinessRegistrationDetailDto(
            registration.ToDto() with { FeeDue = feeDue }, evidence.Select(e => e.ToDto()).ToList());
    }
}
