using System.Text.RegularExpressions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.VendorRegistration;

/// <summary>One finding of the filing check: the field it concerns, its HKD code and wording, and whether it blocks.</summary>
public sealed record RegistrationIssue(string Code, string Field, string Message, bool Blocking);

/// <summary>Everything the filing check needs besides the registration, looked up by the caller.</summary>
public sealed record RegistrationFilingFacts(
    BizRegistration Registration,
    WardRegistrationPolicy Policy,
    bool WardInEffect,
    IReadOnlyDictionary<string, BusinessLineCatalogEntry> Catalog,
    bool NameTakenInWard,
    bool HasOcrData,
    DateOnly FilingDate);

/// <summary>
/// The completeness check run when a registration is filed (POST {id}/submit) or a filed one is
/// re-submitted: Mẫu số 1 Phụ lục II, Thông tư 68/2025/TT-BTC, as the HKD-xx rules. A saved draft is
/// only format-checked (RegistrationFieldsValidator). Every finding is returned at once.
///
/// While the ward's policy has <c>enforce_form68 = 0</c> the HKD rules are reported as warnings,
/// not blockers, because the web and app wizards do not collect the new fields yet. HKD-07 is
/// always a warning; an owner under 18 and an unknown ward always block (they did before).
///
/// What is checked depends on the entry route (Bước 2). Every route checks the person (HKD-01, 02,
/// 05, 15). NEW_REGISTRATION adds the whole Mẫu số 1 (name, lines, scale, members, commitments).
/// EXISTING_CERTIFICATE adds only the certificate the household already holds (HKD-16).
/// EXEMPT_ITINERANT adds the street-vendor exemption: itinerant only, no conditional line, the
/// self-declaration and the food-safety commitment (HKD-17..19). Route rules always block: only a
/// client that chose a route sends one.
/// </summary>
public static class RegistrationFilingRules
{
    private const int AdultYears = 18;
    private static readonly Regex TwelveDigits = new(@"^\d{12}$", RegexOptions.Compiled);

    // "Quận 1", "huyện Hòa Vang", "Thị xã ..." used as an administrative level. Matched on the
    // accent-folded text, so "Quan", "QUẬN" and "quận" all count.
    private static readonly Regex OldAdministrativeLevel =
        new(@"(^|[\s,;.\-–/(])(quan|huyen|thi xa)\s+[\p{L}\d]", RegexOptions.Compiled);

    public static IReadOnlyList<RegistrationIssue> Check(RegistrationFilingFacts facts)
    {
        var r = facts.Registration;
        var form = r.FormOrDefault;
        var enforce = facts.Policy.EnforceForm68;
        var issues = new List<RegistrationIssue>();

        void Add(string code, string field, string message, bool? blocking = null) =>
            issues.Add(new RegistrationIssue(code, field, message, blocking ?? enforce));

        var route = form.EntryRoute;
        if (!EntryRoutes.All.Contains(route))
        {
            Add(RegistrationMessages.HKD17, "EntryRoute", RegistrationMessages.EntryRouteInvalid, blocking: true);
            return issues;
        }

        // ---- HKD-01: the applicant reviewed what OCR pre-filled. ----
        if (facts.HasOcrData && form.OcrConfirmedAt is null)
        {
            Add(RegistrationMessages.HKD01, "OcrConfirmed", RegistrationMessages.OcrNotConfirmed);
        }

        // ---- HKD-02: a Vietnamese citizen of full age, as the card reads. ----
        if (r.OwnerDateOfBirth is { } dob && dob > facts.FilingDate.AddYears(-AdultYears))
        {
            Add(RegistrationMessages.HKD02, "OwnerDateOfBirth", RegistrationMessages.OwnerUnderAge, blocking: true);
        }
        if (form.IdNumber is null || !TwelveDigits.IsMatch(form.IdNumber))
        {
            Add(RegistrationMessages.HKD02, "IdNumber", RegistrationMessages.IdNumberInvalid);
        }
        if (r.IdType is not null && !OwnerIdTypes.ForNewFilings.Contains(r.IdType))
        {
            Add(RegistrationMessages.HKD02, "IdType", RegistrationMessages.CitizenIdOnly);
        }
        if (r.OwnerGender is not null && !OwnerGenders.OnCard.Contains(r.OwnerGender))
        {
            Add(RegistrationMessages.HKD02, "OwnerGender", RegistrationMessages.GenderNotOnCard);
        }

        // ---- HKD-05: the ward and the addresses. ----
        if (!facts.WardInEffect)
        {
            Add(RegistrationMessages.HKD05, "WardUnitId", RegistrationMessages.WardNotInEffect, blocking: true);
        }
        foreach (var (field, address) in new[]
                 {
                     ("DeclaredAddress", r.DeclaredAddress), ("PermanentAddress", r.PermanentAddress),
                     ("CurrentAddress", form.CurrentAddress), ("TaxNoticeAddress", form.TaxNoticeAddress),
                 })
        {
            if (NamesOldAdministrativeLevel(address))
            {
                Add(RegistrationMessages.HKD05, field, RegistrationMessages.AddressHasOldLevel);
            }
        }

        // ---- HKD-15: the card is still valid on the filing day. ----
        if (form.IdExpiryDate is not { } expiry || expiry <= facts.FilingDate)
        {
            Add(RegistrationMessages.HKD15, "IdExpiryDate", RegistrationMessages.IdExpired);
        }

        switch (route)
        {
            case EntryRoutes.ExistingCertificate:
                CheckExistingCertificate(r, facts.FilingDate, issues);
                break;
            case EntryRoutes.ExemptItinerant:
                CheckExemptItinerant(r, facts.Catalog, issues);
                break;
            default:
                CheckNewRegistration(facts, Add);
                break;
        }

        return issues;
    }

    /// <summary>The whole Mẫu số 1: name, business lines, scale and tax, members, commitments.</summary>
    private static void CheckNewRegistration(RegistrationFilingFacts facts, Action<string, string, string, bool?> add)
    {
        var r = facts.Registration;
        var form = r.FormOrDefault;
        void Add(string code, string field, string message, bool? blocking = null) => add(code, field, message, blocking);

        // ---- HKD-04: the name (forbidden words, taken in the ward). ----
        if (HouseholdBusinessName.ForbiddenWordIn(r.DisplayName, facts.Policy.ForbiddenNameWords) is { } word)
        {
            Add(RegistrationMessages.HKD04, "DisplayName", string.Format(RegistrationMessages.NameHasForbiddenWord, word));
        }
        if (facts.NameTakenInWard)
        {
            Add(RegistrationMessages.HKD04, "DisplayName", RegistrationMessages.NameTaken);
        }

        // ---- HKD-06 / HKD-07: the business lines. ----
        var lines = form.BusinessLines;
        var mains = lines.Where(l => l.IsMain).ToList();
        if (lines.Count == 0 || mains.Count != 1 || string.IsNullOrWhiteSpace(mains[0].LineCode))
        {
            Add(RegistrationMessages.HKD06, "BusinessLines", RegistrationMessages.MainLineRequired);
        }
        foreach (var code in lines.Select(l => l.LineCode).OfType<string>().Distinct())
        {
            if (!facts.Catalog.TryGetValue(code, out var entry))
            {
                Add(RegistrationMessages.HKD06, "BusinessLines", string.Format(RegistrationMessages.LineCodeInvalid, code));
            }
            else if (entry.IsConditional)
            {
                Add(RegistrationMessages.HKD07, "BusinessLines",
                    string.Format(RegistrationMessages.ConditionalLine, $"{entry.Code} - {entry.Name}"), blocking: false);
            }
        }

        // ---- HKD-08: scale and tax method. ----
        if (r.CapitalAmount < 0 || r.LaborCount < 0 || !VatMethods.All.Contains(form.VatMethod))
        {
            Add(RegistrationMessages.HKD08, "CapitalAmount", RegistrationMessages.ScaleOrVatInvalid, blocking: true);
        }
        else if (form.VatMethod == VatMethods.Presumptive && !facts.Policy.AllowPresumptiveVat)
        {
            Add(RegistrationMessages.HKD08, "VatMethod", RegistrationMessages.PresumptiveNotOffered);
        }

        // ---- HKD-09: household members register together. ----
        if (form.RegistrationForm == RegistrationForms.Household)
        {
            var members = r.HouseholdMembersOrEmpty;
            if (members.Count < 2 || members.Count(m => m.IsOwner) != 1)
            {
                Add(RegistrationMessages.HKD09, "HouseholdMembers", RegistrationMessages.HouseholdMembersInvalid);
            }
        }
        else if (!RegistrationForms.All.Contains(form.RegistrationForm))
        {
            Add(RegistrationMessages.HKD09, "RegistrationForm", RegistrationMessages.RegistrationFormInvalid, blocking: true);
        }

        // ---- HKD-13: the form's commitments (premises only when trading at the registered address). ----
        var missing = new List<string>();
        if (form.CommitDataSharingAt is null) missing.Add(RegistrationMessages.CommitDataSharing);
        if (form.CommitEligibilityAt is null) missing.Add(RegistrationMessages.CommitEligibility);
        if (!form.NoFixedLocation && form.CommitPremisesAt is null) missing.Add(RegistrationMessages.CommitPremises);
        if (form.CommitTruthfulAt is null) missing.Add(RegistrationMessages.CommitTruthful);
        if (missing.Count > 0)
        {
            Add(RegistrationMessages.HKD13, "Commitments", string.Format(RegistrationMessages.CommitmentsMissing, string.Join("; ", missing)));
        }
    }

    private static readonly Regex HouseholdCode = new(@"^[A-Z0-9][A-Z0-9\-]{0,29}$", RegexOptions.Compiled);

    /// <summary>HKD-16: the code, date and issuer of the certificate the household already holds.</summary>
    private static void CheckExistingCertificate(BizRegistration r, DateOnly filingDate, List<RegistrationIssue> issues)
    {
        var form = r.FormOrDefault;
        void Block(string field, string message) =>
            issues.Add(new RegistrationIssue(RegistrationMessages.HKD16, field, message, Blocking: true));

        if (string.IsNullOrWhiteSpace(form.HouseholdBusinessCode) || form.ExistingCertificateIssuedOn is null
            || string.IsNullOrWhiteSpace(form.ExistingCertificateIssuer))
        {
            Block("HouseholdBusinessCode", RegistrationMessages.CertificateDetailsMissing);
        }
        else if (!HouseholdCode.IsMatch(form.HouseholdBusinessCode))
        {
            Block("HouseholdBusinessCode", RegistrationMessages.HouseholdCodeInvalid);
        }

        if (form.ExistingCertificateIssuedOn > filingDate)
        {
            Block("ExistingCertificateIssuedOn", RegistrationMessages.CertificateIssuedInFuture);
        }
    }

    /// <summary>
    /// HKD-17..19 and HKD-06: an itinerant, low-income seller outside every conditional line, with a
    /// line of goods, the self-declaration and the food-safety commitment (khoản 3 Điều 82 Nghị định
    /// 168/2025/NĐ-CP; Điều 17 Nghị định 46/2026/NĐ-CP).
    /// </summary>
    private static void CheckExemptItinerant(
        BizRegistration r, IReadOnlyDictionary<string, BusinessLineCatalogEntry> catalog, List<RegistrationIssue> issues)
    {
        var form = r.FormOrDefault;
        void Block(string code, string field, string message) =>
            issues.Add(new RegistrationIssue(code, field, message, Blocking: true));

        if (r.VendorType != VendorTypes.Itinerant)
        {
            Block(RegistrationMessages.HKD17, "EntryRoute", RegistrationMessages.ExemptOnlyItinerant);
        }

        var lines = form.BusinessLines;
        if (lines.Count == 0)
        {
            Block(RegistrationMessages.HKD06, "BusinessLines", RegistrationMessages.ExemptLineRequired);
        }
        foreach (var code in lines.Select(l => l.LineCode).OfType<string>().Distinct())
        {
            if (!catalog.TryGetValue(code, out var entry))
            {
                Block(RegistrationMessages.HKD06, "BusinessLines", string.Format(RegistrationMessages.LineCodeInvalid, code));
            }
            else if (entry.IsConditional)
            {
                Block(RegistrationMessages.HKD18, "BusinessLines",
                    string.Format(RegistrationMessages.ExemptConditionalLine, $"{entry.Code} - {entry.Name}"));
            }
        }

        if (form.LowIncomeDeclaredAt is null)
        {
            Block(RegistrationMessages.HKD19, "LowIncomeDeclared", RegistrationMessages.ExemptDeclarationMissing);
        }
        if (r.FoodSafetyCommitmentAt is null)
        {
            Block(RegistrationMessages.HKD19, "FoodSafetyCommitment", RegistrationMessages.FoodSafetyCommitmentMissing);
        }
    }

    /// <summary>True when the address names a district-level unit ("Quận", "Huyện", "Thị xã"), abolished from 01/7/2025.</summary>
    public static bool NamesOldAdministrativeLevel(string? address) =>
        !string.IsNullOrWhiteSpace(address) && OldAdministrativeLevel.IsMatch(HkdProcedure.Fold(address));

    /// <summary>The blocking findings as the 400 body the API returns for validation errors (field -> messages).</summary>
    public static Dictionary<string, string[]> AsValidationErrors(IEnumerable<RegistrationIssue> issues) =>
        issues.Where(i => i.Blocking)
            .GroupBy(i => i.Field)
            .ToDictionary(g => g.Key, g => g.Select(i => i.Message).Distinct().ToArray());
}
