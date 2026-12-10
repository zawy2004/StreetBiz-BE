using System.Globalization;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.VendorRegistration;

/// <summary>
/// Bước 7: ATTP-01 (street food without the signed commitment) and ATTP-02 (a food business without a
/// valid certificate). Notices only: food safety is a condition for selling (vendor level 2+), never
/// for the household business certificate.
/// </summary>
public static class FoodSafetyNotices
{
    public static IEnumerable<RegistrationIssue> Of(RegistrationFilingParty? party, DateOnly today)
    {
        if (party is null)
        {
            yield break;
        }

        switch (party.FoodSafetyMode)
        {
            case FoodSafetyModes.Commitment when party.FoodSafetyCommitmentAt is null:
                yield return new(RegistrationMessages.ATTP01, "FoodSafetyCommitment", RegistrationMessages.FoodSafetyCommitmentNeeded, false);
                break;
            case FoodSafetyModes.Certificate when party.FoodSafetyCertificateExpiresOn is { } expires && expires < today:
                yield return new(RegistrationMessages.ATTP02, "FoodSafetyCertificate",
                    string.Format(CultureInfo.InvariantCulture, RegistrationMessages.FoodSafetyCertificateExpired, expires.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
                    false);
                break;
            case FoodSafetyModes.Certificate when string.IsNullOrWhiteSpace(party.FoodSafetyCertificateNumber) || party.FoodSafetyCertificateExpiresOn is null:
                yield return new(RegistrationMessages.ATTP02, "FoodSafetyCertificate", RegistrationMessages.FoodSafetyCertificateNeeded, false);
                break;
        }
    }

    /// <summary>True once the household meets its food safety condition (level 2 and above, Bước 8).</summary>
    public static bool Satisfied(RegistrationFilingParty? party, DateOnly today) => party is not null && !Of(party, today).Any();
}
