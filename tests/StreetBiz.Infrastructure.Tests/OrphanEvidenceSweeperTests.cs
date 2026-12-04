using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Storage;
using StreetBiz.Infrastructure.Tests.Support;
using static StreetBiz.Infrastructure.Tests.Support.SqliteTestDatabase;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// PRI-06: private uploads that no record points at (a KYC selfie only compared, an abandoned
/// wizard) are deleted after a grace period. Anything referenced anywhere is kept.
/// </summary>
public sealed class OrphanEvidenceSweeperTests : IDisposable
{
    private static readonly TimeSpan Grace = TimeSpan.FromDays(7);
    private readonly string root = Path.Combine(Path.GetTempPath(), "sb-orphan-evidence-" + Guid.NewGuid().ToString("N"));
    private readonly LocalFileStorage storage;
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    public OrphanEvidenceSweeperTests() =>
        storage = new LocalFileStorage(Options.Create(new StorageSettings { RootPath = root }));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    /// <summary>Stores an evidence file of the given age and returns its public URL.</summary>
    private async Task<string> Upload(char name, TimeSpan age, string extension = ".jpg")
    {
        var fileName = new string(name, 32) + extension;
        var path = EvidenceFiles.StoragePath(VendorA, fileName);
        await storage.SaveAsync(path, new MemoryStream([1, 2, 3]), default);
        File.SetLastWriteTimeUtc(Path.Combine(root, path), clock.GetUtcNow().UtcDateTime - age);
        return EvidenceFiles.BuildUrl(VendorA, fileName);
    }

    private async Task<bool> Exists(string url)
    {
        Assert.True(EvidenceFiles.TryParseUrl(url, out var owner, out var file));
        return await storage.ExistsAsync(EvidenceFiles.StoragePath(owner, file), default);
    }

    [Fact]
    public async Task Deletes_only_old_evidence_that_no_record_mentions()
    {
        using var database = await CreateAsync();
        var db = database.Db;
        var old = TimeSpan.FromDays(10);

        var abandoned = await Upload('a', old);
        var recent = await Upload('b', TimeSpan.FromDays(2));
        var attached = await Upload('c', old);
        var proposalPhoto = await Upload('d', old);
        var onlyInAudit = await Upload('e', old, ".pdf");
        var menuPhoto = $"menu/{VendorA}/{new string('f', 32)}.jpg";
        await storage.SaveAsync(menuPhoto, new MemoryStream([1]), default);
        File.SetLastWriteTimeUtc(Path.Combine(root, menuPhoto), clock.GetUtcNow().UtcDateTime - old);

        db.RegistrationEvidences.Add(new RegistrationEvidence
        {
            registration_id = RegistrationA,
            evidence_type = EvidenceTypes.IdentityDocument,
            file_url = attached,
            uploaded_at = clock.GetUtcNow().UtcDateTime - old,
        });
        var slot = await db.SidewalkSlots.SingleAsync(s => s.slot_id == SlotFree);
        slot.proposal_photo_url = proposalPhoto;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = Officer,
            action = "TEST",
            entity_type = "Test",
            entity_id = 1,
            details = $"{{\"files\":[\"{onlyInAudit}\"]}}",
            created_at = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();

        var deleted = await new OrphanEvidenceSweeper(db, storage, clock).SweepAsync(Grace, default);

        Assert.Equal(1, deleted);
        Assert.False(await Exists(abandoned));
        Assert.True(await Exists(recent));
        Assert.True(await Exists(attached));
        Assert.True(await Exists(proposalPhoto));
        Assert.True(await Exists(onlyInAudit));
        Assert.True(await storage.ExistsAsync(menuPhoto, default));
    }

    [Fact]
    public async Task Finds_references_in_every_table_without_a_hand_kept_list()
    {
        using var database = await CreateAsync();
        var db = database.Db;
        var attached = EvidenceFiles.BuildUrl(VendorA, new string('a', 32) + ".png");
        db.RegistrationEvidences.Add(new RegistrationEvidence
        {
            registration_id = RegistrationA,
            evidence_type = EvidenceTypes.IdentityDocument,
            file_url = attached,
            uploaded_at = clock.GetUtcNow().UtcDateTime,
        });
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = Officer,
            action = "TEST",
            entity_type = "Test",
            entity_id = 1,
            details = $"two files: {EvidenceFiles.BuildUrl(VendorB, new string('b', 32) + ".webp")} and {EvidenceFiles.BuildUrl(VendorB, new string('c', 32) + ".pdf")}",
            created_at = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();

        var names = await new OrphanEvidenceSweeper(db, storage, clock).ReferencedFileNamesAsync(default);

        Assert.Contains(new string('a', 32) + ".png", names);
        Assert.Contains(new string('b', 32) + ".webp", names);
        Assert.Contains(new string('c', 32) + ".pdf", names);
    }

    [Fact]
    public async Task Does_nothing_when_no_file_is_old_enough()
    {
        using var database = await CreateAsync();
        var recent = await Upload('a', TimeSpan.FromHours(1));

        var deleted = await new OrphanEvidenceSweeper(database.Db, storage, clock).SweepAsync(Grace, default);

        Assert.Equal(0, deleted);
        Assert.True(await Exists(recent));
    }
}
