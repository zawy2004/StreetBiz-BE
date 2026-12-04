using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence;

namespace StreetBiz.Infrastructure.Storage;

/// <summary>
/// PRI-06: deletes private uploads (<c>evidence/</c>: CCCD photos, portraits, licences, receipts,
/// scene photos) that no record points at, e.g. a KYC selfie that was only compared, or a wizard
/// abandoned before submitting. Such a file holds personal data with no purpose, and the retention
/// sweep never sees it because no row carries its expiry date.
///
/// Evidence URLs are stored by many features (registrations, KYC, fines, tax receipts, food safety,
/// reports, proposals, audit and chatbot payloads), so the set of referenced names is not a
/// hand-kept list: every text column of every table in the EF model is searched. A file is deleted
/// only when it is older than the grace period and its 32-hex name appears in no column at all.
/// </summary>
public sealed partial class OrphanEvidenceSweeper(StreetBizDbContext db, IFileStorage storage, TimeProvider clock)
{
    public const string Folder = "evidence";

    [GeneratedRegex(@"[a-f0-9]{32}\.(?:jpg|png|webp|pdf)")]
    private static partial Regex StoredNameRegex();

    public async Task<int> SweepAsync(TimeSpan grace, CancellationToken cancellationToken)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime - grace;
        var candidates = (await storage.ListAsync(Folder, cancellationToken))
            .Where(file => file.LastWriteUtc <= cutoff && IsEvidencePath(file.RelativePath))
            .Select(file => file.RelativePath)
            .ToList();
        if (candidates.Count == 0)
        {
            return 0;
        }

        var referenced = await ReferencedFileNamesAsync(cancellationToken);
        var deleted = 0;
        foreach (var path in candidates)
        {
            if (referenced.Contains(Path.GetFileName(path)))
            {
                continue;
            }

            await storage.DeleteAsync(path, cancellationToken);
            deleted++;
        }

        return deleted;
    }

    /// <summary>Every stored evidence file name mentioned in any text column of any table.</summary>
    public async Task<HashSet<string>> ReferencedFileNamesAsync(CancellationToken cancellationToken)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (table is null || entity.GetViewName() is not null)
            {
                continue;
            }

            var schema = entity.GetSchema();
            var store = StoreObjectIdentifier.Table(table, schema);
            foreach (var property in entity.GetProperties().Where(p => p.ClrType == typeof(string)))
            {
                var column = property.GetColumnName(store);
                if (column is null || !seen.Add($"{schema}.{table}.{column}"))
                {
                    continue;
                }

                var quoted = sql.DelimitIdentifier(column);
                var query = $"SELECT {quoted} AS {sql.DelimitIdentifier("Value")} FROM {sql.DelimitIdentifier(table, schema)} " +
                            $"WHERE {quoted} LIKE '%evidence%'";
                foreach (var value in await db.Database.SqlQueryRaw<string>(query).ToListAsync(cancellationToken))
                {
                    foreach (Match match in StoredNameRegex().Matches(value))
                    {
                        names.Add(match.Value);
                    }
                }
            }
        }

        return names;
    }

    private static bool IsEvidencePath(string relativePath)
    {
        var parts = relativePath.Split('/');
        return parts.Length == 3
               && parts[0] == Folder
               && long.TryParse(parts[1], out _)
               && EvidenceFiles.IsValidFileName(parts[2]);
    }
}
