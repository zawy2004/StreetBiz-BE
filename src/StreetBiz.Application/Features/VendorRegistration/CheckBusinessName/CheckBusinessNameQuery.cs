using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.VendorRegistration.CheckBusinessName;

/// <summary>
/// Mẫu số 1 mục 1, as the household types it: the name the form will print ("HỘ KINH DOANH …" in
/// capitals), whether it holds a word reserved for enterprises or barred by the ward, and whether
/// another live file in the ward already has it (HKD-04). Advisory: filing checks it again.
/// </summary>
public sealed record CheckBusinessNameQuery(string? Name, int WardUnitId, long? ExcludeRegistrationId)
    : IRequest<BusinessNameCheckDto>;

/// <param name="HouseholdBusinessName">The name as the form prints it.</param>
/// <param name="ForbiddenWord">The first reserved or barred word it holds, or null.</param>
/// <param name="Taken">Another live file in the ward has the same name (prefix, case, spacing and accents ignored).</param>
public sealed record BusinessNameCheckDto(string HouseholdBusinessName, string? ForbiddenWord, bool Taken);

public sealed class CheckBusinessNameQueryValidator : AbstractValidator<CheckBusinessNameQuery>
{
    public CheckBusinessNameQueryValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(RegistrationFieldLimits.DisplayName);
        RuleFor(x => x.WardUnitId).GreaterThan(0);
    }
}

public sealed class CheckBusinessNameQueryHandler(
    ICurrentUser currentUser,
    IRegistrationRulesData data) : IRequestHandler<CheckBusinessNameQuery, BusinessNameCheckDto>
{
    public async Task<BusinessNameCheckDto> Handle(CheckBusinessNameQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is null) throw new Common.Exceptions.AuthenticationException(AppMessages.SessionExpired);
        var policy = await data.GetPolicyAsync(request.WardUnitId, cancellationToken);
        var official = HouseholdBusinessName.Normalize(request.Name);
        return new BusinessNameCheckDto(
            official,
            HouseholdBusinessName.ForbiddenWordIn(official, policy.ForbiddenNameWords),
            await data.IsNameTakenInWardAsync(
                request.WardUnitId, request.Name!, request.ExcludeRegistrationId ?? 0, cancellationToken));
    }
}
