using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.VendorRegistration;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>Database lookups behind the Mẫu số 1 (HKD-xx) registration rules.</summary>
public sealed class RegistrationRulesData(StreetBizDbContext db) : IRegistrationRulesData
{
    public async Task<Application.Common.Models.WardRegistrationPolicy> GetPolicyAsync(
        int wardUnitId, CancellationToken cancellationToken)
    {
        var row = await db.WardRegistrationPolicies.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ward_unit_id == wardUnitId, cancellationToken);
        if (row is null)
        {
            return Application.Common.Models.WardRegistrationPolicy.Default;
        }

        var words = (row.forbidden_name_words ?? string.Empty)
            .Split(['\n', '\r', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new(row.enforce_form68, row.allow_presumptive_vat, words, row.registration_fee_amount, row.processing_days);
    }

    public async Task<IReadOnlyList<BusinessLineCatalogEntry>> FindBusinessLinesAsync(
        IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        if (codes.Count == 0)
        {
            return [];
        }

        var rows = await db.BusinessLineCatalog.AsNoTracking()
            .Where(c => codes.Contains(c.code))
            .ToListAsync(cancellationToken);
        return rows.Select(ToEntry).ToList();
    }

    public async Task<IReadOnlyList<BusinessLineCatalogEntry>> SearchBusinessLinesAsync(
        string? query, int limit, CancellationToken cancellationToken)
    {
        // The catalogue is a few dozen rows: filtering in memory lets the match ignore accents,
        // which a SQL Server collation and SQLite (tests) would each do differently.
        var rows = await db.BusinessLineCatalog.AsNoTracking().OrderBy(c => c.code).ToListAsync(cancellationToken);
        var key = HkdProcedure.Fold(query ?? string.Empty);
        return rows
            .Where(c => key.Length == 0
                        || c.code.StartsWith(key, StringComparison.Ordinal)
                        || HkdProcedure.Fold(c.name).Contains(key, StringComparison.Ordinal)
                        // "trà đá" finds 5630 Dịch vụ phục vụ đồ uống: vendors know their dish, not the VSIC name.
                        || (c.keywords is not null && HkdProcedure.Fold(c.keywords).Contains(key, StringComparison.Ordinal)))
            .Take(limit)
            .Select(ToEntry)
            .ToList();
    }

    public async Task<bool> IsNameTakenInWardAsync(
        int wardUnitId, string displayName, long excludeRegistrationId, CancellationToken cancellationToken)
    {
        var key = HouseholdBusinessName.LooseKey(displayName);
        if (key.Length == 0)
        {
            return false;
        }

        var names = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.ward_unit_id == wardUnitId
                        && r.registration_id != excludeRegistrationId
                        && r.registration_status != RegistrationStatuses.Rejected
                        && r.registration_status != RegistrationStatuses.Withdrawn)
            .Select(r => r.display_name)
            .ToListAsync(cancellationToken);
        return names.Any(n => HouseholdBusinessName.LooseKey(n) == key);
    }

    public Task<bool> HasIdentityOcrDataAsync(long registrationId, CancellationToken cancellationToken) =>
        db.RegistrationEvidences.AsNoTracking().AnyAsync(
            e => e.registration_id == registrationId
                 && (e.evidence_type == EvidenceTypes.IdentityDocument || e.evidence_type == EvidenceTypes.IdentityDocumentBack)
                 && e.ocr_extracted_data != null,
            cancellationToken);

    private static BusinessLineCatalogEntry ToEntry(ScaffoldedModels.BusinessLineCatalog c) =>
        new(c.code.Trim(), c.name, c.is_conditional, c.is_food_related, c.keywords);
}
