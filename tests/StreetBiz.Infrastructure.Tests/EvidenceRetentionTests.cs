using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services;
using StreetBiz.Infrastructure.Storage;
using StreetBiz.Infrastructure.Tests.Support;
using static StreetBiz.Infrastructure.Tests.Support.SqliteTestDatabase;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>BR-47 / PRI-06: CCCD photos and other registration papers are deleted once their retention date passes.</summary>
public sealed class EvidenceRetentionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "sb-retention-" + Guid.NewGuid().ToString("N"));
    private readonly LocalFileStorage storage;
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2028, 12, 1, 0, 0, 0, TimeSpan.Zero));

    public EvidenceRetentionTests() =>
        storage = new LocalFileStorage(Options.Create(new StorageSettings { RootPath = root }));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private async Task<RegistrationEvidence> Evidence(SqliteTestDatabase db, long registrationId, char name, DateTime? expires, string? ocr = "{\"id\":\"048099000111\"}")
    {
        var fileName = new string(name, 32) + ".jpg";
        await storage.SaveAsync(EvidenceFiles.StoragePath(VendorA, fileName), new MemoryStream([1, 2, 3]), default);
        var row = new RegistrationEvidence
        {
            registration_id = registrationId,
            evidence_type = EvidenceTypes.IdentityDocument,
            file_url = EvidenceFiles.BuildUrl(VendorA, fileName),
            ocr_extracted_data = ocr,
            uploaded_at = clock.GetUtcNow().UtcDateTime.AddYears(-3),
            retention_expires_at = expires,
        };
        db.Db.RegistrationEvidences.Add(row);
        await db.Db.SaveChangesAsync();
        return row;
    }

    private static string PathOf(string url)
    {
        Assert.True(EvidenceFiles.TryParseUrl(url, out var owner, out var file));
        return EvidenceFiles.StoragePath(owner, file);
    }

    [Fact]
    public async Task Disposes_of_expired_papers_of_decided_registrations_only()
    {
        using var db = await CreateAsync();
        var now = clock.GetUtcNow().UtcDateTime;
        var decided = await db.Db.BusinessRegistrations.SingleAsync(r => r.registration_id == RegistrationA);
        decided.registration_status = RegistrationStatuses.Approved;
        var reviewing = await db.Db.BusinessRegistrations.SingleAsync(r => r.registration_id == RegistrationB);
        reviewing.registration_status = RegistrationStatuses.UnderReview;
        await db.Db.SaveChangesAsync();

        var expired = await Evidence(db, RegistrationA, 'a', now.AddDays(-1));
        var notYet = await Evidence(db, RegistrationA, 'b', now.AddDays(30));
        var noDate = await Evidence(db, RegistrationA, 'c', null);
        var underReview = await Evidence(db, RegistrationB, 'd', now.AddDays(-400));
        var expiredPath = PathOf(expired.file_url);

        var disposed = await new EvidenceRetentionSweeper(db.Db, storage, clock).SweepAsync(default);

        Assert.Equal(1, disposed);
        Assert.False(await storage.ExistsAsync(expiredPath, default));
        await using var read = db.NewContext();
        var row = await read.RegistrationEvidences.SingleAsync(e => e.evidence_id == expired.evidence_id);
        Assert.Equal(EvidenceFiles.DisposedUrl, row.file_url);
        Assert.Null(row.ocr_extracted_data);
        Assert.NotNull(row.retention_expires_at);
        Assert.False(EvidenceFiles.TryParseUrl(row.file_url, out _, out _));

        foreach (var kept in new[] { notYet, noDate, underReview })
        {
            var stored = await read.RegistrationEvidences.SingleAsync(e => e.evidence_id == kept.evidence_id);
            Assert.Equal(kept.file_url, stored.file_url);
            Assert.NotNull(stored.ocr_extracted_data);
            Assert.True(await storage.ExistsAsync(PathOf(stored.file_url), default));
        }

        // A second run finds nothing left to do, and a file already gone is not an error.
        Assert.Equal(0, await new EvidenceRetentionSweeper(db.NewContext(), storage, clock).SweepAsync(default));
    }

    [Fact]
    public async Task Works_through_more_rows_than_one_batch()
    {
        using var db = await CreateAsync();
        var decided = await db.Db.BusinessRegistrations.SingleAsync(r => r.registration_id == RegistrationA);
        decided.registration_status = RegistrationStatuses.Rejected;
        await db.Db.SaveChangesAsync();
        var expires = clock.GetUtcNow().UtcDateTime.AddDays(-1);
        for (var i = 0; i < EvidenceRetentionSweeper.BatchSize + 5; i++)
        {
            db.Db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = RegistrationA,
                evidence_type = EvidenceTypes.IdentityDocument,
                file_url = EvidenceFiles.BuildUrl(VendorA, $"{i:x32}.jpg"),
                uploaded_at = expires.AddYears(-2),
                retention_expires_at = expires,
            });
        }
        await db.Db.SaveChangesAsync();

        Assert.Equal(EvidenceRetentionSweeper.BatchSize + 5, await new EvidenceRetentionSweeper(db.Db, storage, clock).SweepAsync(default));
        Assert.Equal(0, await db.NewContext().RegistrationEvidences.CountAsync(e => e.file_url != EvidenceFiles.DisposedUrl && e.registration_id == RegistrationA));
    }
}

/// <summary>An identity provider's answer is logged by its status fields only, never its data.</summary>
public sealed class ProviderLogTextTests
{
    [Fact]
    public void Keeps_status_fields_and_drops_the_citizen_data()
    {
        var body = """{"errorCode":0,"errorMessage":"","data":[{"id":"048099000111","name":"NGUYEN VAN A","dob":"01/01/1990"}]}""";
        var text = ProviderLogText.ErrorSummary(body);
        Assert.Equal("errorCode=0 errorMessage=", text);
        Assert.DoesNotContain("048099000111", text);
        Assert.DoesNotContain("NGUYEN", text);
    }

    [Fact]
    public void Keeps_VNPT_status_fields_and_drops_the_card_reading()
    {
        var body = """{"status":"BAD_REQUEST","message":"IDG-00000102","statusCode":"400","errors":["id 048099000111"],"object":{"id":"048099000111","name":"NGUYỄN VĂN A"}}""";
        var text = ProviderLogText.ErrorSummary(body);
        Assert.Equal("status=BAD_REQUEST statusCode=400 message=IDG-00000102", text);
        Assert.DoesNotContain("048099000111", text);
        Assert.DoesNotContain("NGUY", text);
    }

    [Fact]
    public void Never_echoes_nested_values_or_raw_text()
    {
        Assert.Equal("code=407 message=(omitted)", ProviderLogText.ErrorSummary("""{"code":"407","message":{"id":"048099000111"}}"""));
        Assert.Equal("(non-JSON answer, 18 chars)", ProviderLogText.ErrorSummary("ID 048099000111 ok"));
        Assert.Equal("(non-object answer, 16 chars)", ProviderLogText.ErrorSummary("[\"048099000111\"]"));
        Assert.Equal("(no status fields, 17 chars)", ProviderLogText.ErrorSummary("""{"id":"04809900"}"""));
        Assert.Equal("(empty)", ProviderLogText.ErrorSummary(null));
        Assert.True(ProviderLogText.ErrorSummary($$"""{"message":"{{new string('x', 500)}}"}""").Length <= 200);
    }
}
