using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// Bước 5: while a file waits for a supplement (MORE_INFORMATION_REQUIRED) and the ward listed what
/// to add (SupplementRequests), the vendor may change only those fields and documents. A request
/// with no items locks nothing (the old one-officer "bổ sung").
/// </summary>
internal static class SupplementLocks
{
    public static async Task<IReadOnlyList<SupplementRequest>> OpenAsync(
        StreetBizDbContext db, long registrationId, string status, CancellationToken ct)
    {
        if (status != RegistrationStatuses.MoreInformationRequired)
        {
            return [];
        }
        return await db.SupplementRequests.AsNoTracking()
            .Where(s => s.registration_id == registrationId && s.resolved_at == null)
            .ToListAsync(ct);
    }

    public static void EnsureEvidence(IReadOnlyList<SupplementRequest> open, string evidenceType)
    {
        if (open.Count == 0)
        {
            return;
        }
        var allowed = open.SelectMany(s => SupplementItems.EvidenceTypesOf(s.item_code)).ToHashSet();
        if (!allowed.Contains(evidenceType))
        {
            throw Locked(open);
        }
    }

    /// <summary>Each lockable group of the file, as a comparable string.</summary>
    public static Dictionary<string, string> Signature(
        BusinessRegistration e,
        IEnumerable<BusinessRegistrationHouseholdMember> members,
        IEnumerable<(string? Code, string Name, bool Main)> lines)
    {
        static string J(params object?[] values) =>
            string.Join("|", values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""));

        return new Dictionary<string, string>
        {
            [SupplementItems.Owner] = J(e.owner_date_of_birth, e.owner_gender, e.owner_ethnicity, e.owner_nationality,
                e.permanent_address, e.contact_address, e.current_address),
            [SupplementItems.LegalId] = J(e.id_number, e.id_type, e.id_issued_date, e.id_issued_place, e.id_expiry_date),
            [SupplementItems.Name] = J(e.display_name, e.business_name_foreign, e.business_name_short),
            [SupplementItems.Address] = J(e.declared_address, e.address_latitude, e.address_longitude, e.ward_unit_id,
                e.no_fixed_location, e.hq_phone, e.vendor_type),
            [SupplementItems.BusinessLines] = J(e.business_line, e.business_line_code)
                + "#" + string.Join(";", lines.OrderBy(l => l.Code).ThenBy(l => l.Name).Select(l => J(l.Code, l.Name, l.Main))),
            [SupplementItems.Capital] = J(e.capital_amount, e.labor_count),
            [SupplementItems.Members] = J(e.registration_form) + "#" + string.Join(";", members
                .OrderBy(m => m.id_number).ThenBy(m => m.full_name)
                .Select(m => J(m.full_name, m.date_of_birth, m.id_number, m.relationship_to_owner, m.capital_contribution,
                    m.gender, m.nationality, m.ethnicity, m.permanent_address, m.current_address, m.is_owner))),
            [SupplementItems.Commitments] = J(e.commit_data_sharing_at is null, e.commit_eligibility_at is null,
                e.commit_premises_at is null, e.commit_truthful_at is null, e.food_safety_commitment_at is null),
        };
    }

    public static void EnsureFields(
        IReadOnlyList<SupplementRequest> open, Dictionary<string, string> before, Dictionary<string, string> after)
    {
        if (open.Count == 0)
        {
            return;
        }
        var allowed = open.Select(s => s.item_code).ToHashSet();
        // The owner's details and legal ID are asked for together as often as apart.
        if (allowed.Contains(SupplementItems.Owner) || allowed.Contains(SupplementItems.LegalId))
        {
            allowed.Add(SupplementItems.Owner);
            allowed.Add(SupplementItems.LegalId);
        }
        if (allowed.Contains(SupplementItems.Authorization))
        {
            allowed.Add(SupplementItems.Members);
        }
        var changed = before.Keys.Where(k => before[k] != after[k] && !allowed.Contains(k)).ToList();
        if (changed.Count > 0)
        {
            throw Locked(open);
        }
    }

    private static DomainRuleException Locked(IReadOnlyList<SupplementRequest> open) =>
        new(string.Format(RegistrationWorkflowMessages.ItemLocked, string.Join("; ", open.Select(s => s.item_label).Distinct())));
}
