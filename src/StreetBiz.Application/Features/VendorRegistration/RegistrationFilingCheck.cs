using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Features.VendorRegistration;

/// <summary>Gathers the facts for <see cref="RegistrationFilingRules"/> and turns blocking findings into a 400.</summary>
public static class RegistrationFilingCheck
{
    /// <summary>
    /// Runs the filing check on a stored registration. Throws <see cref="ValidationAppException"/>
    /// with every blocking finding at once; returns the rest (warnings) for the response.
    /// </summary>
    public static async Task<IReadOnlyList<RegistrationIssue>> RunAsync(
        IRegistrationRulesData data,
        IAdministrativeUnitRepository units,
        BizRegistration registration,
        CancellationToken cancellationToken)
    {
        var form = registration.FormOrDefault;
        var codes = form.BusinessLines.Select(l => l.LineCode).OfType<string>().Distinct().ToList();

        var facts = new RegistrationFilingFacts(
            registration,
            await data.GetPolicyAsync(registration.WardUnitId, cancellationToken),
            await units.IsWardAsync(registration.WardUnitId, cancellationToken),
            (await data.FindBusinessLinesAsync(codes, cancellationToken)).ToDictionary(e => e.Code),
            await data.IsNameTakenInWardAsync(
                registration.WardUnitId, registration.DisplayName, registration.RegistrationId, cancellationToken),
            await data.HasIdentityOcrDataAsync(registration.RegistrationId, cancellationToken),
            BusinessCalendar.Today(DateTime.UtcNow));

        var issues = RegistrationFilingRules.Check(facts);
        if (issues.Any(i => i.Blocking))
        {
            throw new ValidationAppException(RegistrationFilingRules.AsValidationErrors(issues));
        }

        return issues;
    }

    /// <summary>
    /// Before a save: business-line codes must exist in the catalogue, or the foreign key would turn
    /// a typo into a 500. Throws HKD-06 listing every unknown code.
    /// </summary>
    public static async Task EnsureKnownLineCodesAsync(
        IRegistrationRulesData data,
        IReadOnlyList<RegistrationBusinessLine> lines,
        CancellationToken cancellationToken)
    {
        var codes = lines.Select(l => l.LineCode).OfType<string>().Distinct().ToList();
        if (codes.Count == 0)
        {
            return;
        }

        var known = (await data.FindBusinessLinesAsync(codes, cancellationToken)).Select(e => e.Code).ToHashSet();
        var unknown = codes.Where(c => !known.Contains(c)).ToList();
        if (unknown.Count > 0)
        {
            throw new ValidationAppException(new Dictionary<string, string[]>
            {
                ["BusinessLines"] = unknown
                    .Select(c => string.Format(Common.Security.RegistrationMessages.LineCodeInvalid, c))
                    .ToArray(),
            });
        }
    }
}
