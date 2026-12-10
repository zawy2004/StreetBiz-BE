using System.Text.RegularExpressions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.VendorRegistration;

/// <summary>Turns the submitted form fields into what is saved, for REG-01 (create) and REG-04 (edit).</summary>
public static class RegistrationInput
{
    private static readonly Regex LevelFourCode = new(@"^\d{4}$", RegexOptions.Compiled);

    /// <summary>
    /// The name is tidied (its official "HỘ KINH DOANH " form is derived on save); the business lines are the ones sent
    /// or, from an older client, one line derived from BusinessLine/BusinessLineCode; the legacy
    /// columns mirror the main line so every older reader keeps working.
    /// </summary>
    public static async Task<NewBizRegistration> BuildAsync(
        IRegistrationFields x, IRegistrationRulesData data, CancellationToken cancellationToken)
    {
        IReadOnlyList<RegistrationBusinessLine> lines;
        if (x.BusinessLines is not null)
        {
            lines = x.BusinessLines
                .Select(l => new RegistrationBusinessLine(
                    string.IsNullOrWhiteSpace(l.LineCode) ? null : l.LineCode.Trim(), l.LineName.Trim(), l.IsMain))
                .ToList();
            await RegistrationFilingCheck.EnsureKnownLineCodesAsync(data, lines, cancellationToken);
        }
        else
        {
            lines = await DeriveFromLegacyAsync(x.BusinessLine, x.BusinessLineCode, data, cancellationToken);
        }

        var main = lines.FirstOrDefault(l => l.IsMain) ?? lines.FirstOrDefault();
        var members = x.HouseholdMembers ?? [];

        // The name is kept as typed (it is the shop's name on the map, the marketplace and the
        // ward's queue); the official "HỘ KINH DOANH …" form is derived from it when it is saved
        // (household_business_name), and only for a household business (not a seller's file).
        var name = HouseholdBusinessName.Tidy(x.DisplayName);

        return new NewBizRegistration(
            x.VendorType, name, x.DeclaredAddress,
            x.AddressLatitude, x.AddressLongitude, x.WardUnitId,
            x.OwnerDateOfBirth, x.OwnerGender, x.OwnerEthnicity, x.OwnerNationality,
            x.IdType, x.IdIssuedDate, x.IdIssuedPlace, x.PermanentAddress, x.ContactAddress,
            x.BusinessLines is null ? x.BusinessLine : main?.LineName,
            x.BusinessLines is null ? x.BusinessLineCode : main?.LineCode,
            x.CapitalAmount, x.LaborCount, x.PlannedStartDate,
            x.FoodSafetyCommitment, x.HouseholdMembers,
            new NewRegistrationFormData(
                // An older client never says; members on the form mean the household registers together.
                RegistrationForm: x.RegistrationForm
                    ?? (members.Count > 0 ? RegistrationForms.Household : RegistrationForms.Individual),
                x.BusinessNameForeign, x.BusinessNameShort, x.HqPhone,
                // "Không kinh doanh tại trụ sở" is implied for an itinerant household.
                NoFixedLocation: x.VendorType == VendorTypes.Itinerant ? true : x.NoFixedLocation,
                x.CurrentAddress, x.IdExpiryDate, x.TaxNoticeAddress, x.VatMethod,
                x.CommitDataSharing, x.CommitEligibility, x.CommitPremises, x.CommitTruthful,
                x.EthnicityConsent, x.IdImageConsent, x.OcrConfirmed,
                lines,
                x.EntryRoute,
                string.IsNullOrWhiteSpace(x.HouseholdBusinessCode) ? null : x.HouseholdBusinessCode.Trim().ToUpperInvariant(),
                x.ExistingCertificateIssuedOn,
                string.IsNullOrWhiteSpace(x.ExistingCertificateIssuer) ? null : x.ExistingCertificateIssuer.Trim(),
                x.LowIncomeDeclared));
    }

    /// <summary>
    /// The registration as it will read once <paramref name="data"/> is saved over it, for checking
    /// a re-submission before anything is written. Mirrors BusinessRegistrationRepository's update.
    /// </summary>
    public static BizRegistration Project(BizRegistration existing, NewBizRegistration data, DateTime now)
    {
        var before = existing.FormOrDefault;
        var form = data.Form ?? new NewRegistrationFormData();

        static DateTime? Tick(bool? ticked, DateTime? stored, DateTime now) =>
            ticked switch { null => stored, true => stored ?? now, false => null };

        return existing with
        {
            VendorType = data.VendorType,
            DisplayName = data.DisplayName,
            DeclaredAddress = data.DeclaredAddress,
            AddressLatitude = data.AddressLatitude,
            AddressLongitude = data.AddressLongitude,
            WardUnitId = data.WardUnitId,
            OwnerDateOfBirth = data.OwnerDateOfBirth,
            OwnerGender = data.OwnerGender,
            OwnerEthnicity = data.OwnerEthnicity,
            OwnerNationality = data.OwnerNationality,
            IdType = data.IdType,
            IdIssuedDate = data.IdIssuedDate,
            IdIssuedPlace = data.IdIssuedPlace,
            PermanentAddress = data.PermanentAddress,
            ContactAddress = data.ContactAddress,
            BusinessLine = data.BusinessLine,
            BusinessLineCode = data.BusinessLineCode,
            CapitalAmount = data.CapitalAmount,
            LaborCount = data.LaborCount,
            PlannedStartDate = data.PlannedStartDate,
            FoodSafetyCommitmentAt = data.FoodSafetyCommitment ? existing.FoodSafetyCommitmentAt ?? now : existing.FoodSafetyCommitmentAt,
            HouseholdMembers = data.HouseholdMembersOrEmpty
                .Select(m => new BizHouseholdMember(0, m.FullName, m.DateOfBirth, m.IdNumber, m.RelationshipToOwner,
                    m.CapitalContribution, m.Gender, m.Nationality, m.Ethnicity, m.PermanentAddress, m.CurrentAddress, m.IsOwner))
                .ToList(),
            Form = before with
            {
                RegistrationForm = form.RegistrationForm ?? before.RegistrationForm,
                BusinessNameForeign = form.BusinessNameForeign,
                BusinessNameShort = form.BusinessNameShort,
                HqPhone = form.HqPhone,
                NoFixedLocation = form.NoFixedLocation ?? before.NoFixedLocation,
                CurrentAddress = form.CurrentAddress,
                IdExpiryDate = form.IdExpiryDate,
                TaxNoticeAddress = form.TaxNoticeAddress,
                VatMethod = form.VatMethod ?? before.VatMethod,
                CommitDataSharingAt = Tick(form.CommitDataSharing, before.CommitDataSharingAt, now),
                CommitEligibilityAt = Tick(form.CommitEligibility, before.CommitEligibilityAt, now),
                CommitPremisesAt = Tick(form.CommitPremises, before.CommitPremisesAt, now),
                CommitTruthfulAt = Tick(form.CommitTruthful, before.CommitTruthfulAt, now),
                EthnicityConsentAt = Tick(form.EthnicityConsent, before.EthnicityConsentAt, now),
                IdImageConsentAt = Tick(form.IdImageConsent, before.IdImageConsentAt, now),
                OcrConfirmedAt = Tick(form.OcrConfirmed, before.OcrConfirmedAt, now),
                BusinessLines = form.BusinessLines ?? before.BusinessLines,
                EntryRoute = form.EntryRoute ?? before.EntryRoute,
                HouseholdBusinessName = EntryRoutes.IsHousehold(form.EntryRoute ?? before.EntryRoute)
                    ? HouseholdBusinessName.Normalize(data.DisplayName)
                    : null,
                HouseholdBusinessCode = form.HouseholdBusinessCode,
                ExistingCertificateIssuedOn = form.ExistingCertificateIssuedOn,
                ExistingCertificateIssuer = form.ExistingCertificateIssuer,
                LowIncomeDeclaredAt = Tick(form.LowIncomeDeclared, before.LowIncomeDeclaredAt, now),
            },
        };
    }

    /// <summary>
    /// The single line an older client describes. It is the main line only when its code is a
    /// level-4 code in the catalogue; otherwise it is kept without a code (HKD-06 asks for one
    /// when the file is submitted) instead of failing the save on a value the client never validated.
    /// </summary>
    private static async Task<IReadOnlyList<RegistrationBusinessLine>> DeriveFromLegacyAsync(
        string? name, string? code, IRegistrationRulesData data, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return [];
        }

        var trimmed = code?.Trim();
        var known = trimmed is not null && LevelFourCode.IsMatch(trimmed)
            && (await data.FindBusinessLinesAsync([trimmed], cancellationToken)).Count > 0;
        return [new RegistrationBusinessLine(known ? trimmed : null, name.Trim(), IsMain: known)];
    }
}
