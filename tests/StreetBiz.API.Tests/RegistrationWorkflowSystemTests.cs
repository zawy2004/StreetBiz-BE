using FluentAssertions;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Features.TaxRegistration;
using StreetBiz.Infrastructure.Notifications;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Services;

namespace StreetBiz.API.Tests;

/// <summary>
/// System tests of Bước 5–6: the four steps (tiếp nhận → phân công → thẩm định → quyết định) with
/// two officers, segregation of duties, the function guard (403) and the status guard (409), then
/// the simulated tax gateway, the four official documents and the public QR lookup.
/// </summary>
public sealed partial class RegistrationWorkflowSystemTests : IDisposable
{
    private const string Key = "test-only-signing-key-at-least-32-characters";
    private const int Ward = 1;
    private const long VendorUser = 10;
    /// <summary>Reception and approver (the ward leader).</summary>
    private const long Leader = 20;
    /// <summary>Specialist only.</summary>
    private const long Specialist = 22;
    /// <summary>Specialist and approver: may decide, but not on a file they reviewed.</summary>
    private const long Deputy = 23;
    /// <summary>Reception only (the one-stop desk): receives filings, decides nothing.</summary>
    private const long Desk = 26;
    private const string OwnerName = "Nguyễn Thị Hoa";
    private const string OwnerIdNumber = "048190000301";
    private const string OwnerAddress = "9 Trần Phú, Phường Một, Đà Nẵng";

    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly WebApplicationFactory<Program> host;
    private readonly MemoryStorage storage = new();
    private readonly RecordingSms sms = new();

    public RegistrationWorkflowSystemTests()
    {
        connection.Open();
        using (var db = NewContext())
        {
            db.Database.EnsureCreated();
            // The two SQL Server views behind /api/community/vendors are not created by
            // EnsureCreated; empty tables of the same shape stand in (as in CommunityVendorRepositoryTests).
            db.Database.ExecuteSqlRaw("""
                CREATE TABLE IF NOT EXISTS vw_PermitValidity (permit_id INTEGER, contract_id INTEGER, qr_payload TEXT, slot_id INTEGER,
                  vendor_id INTEGER, start_date TEXT, end_date TEXT, permit_status TEXT, contract_status TEXT, effective_status TEXT);
                CREATE TABLE IF NOT EXISTS vw_VendorRatings (vendor_id INTEGER, verified_count INTEGER, verified_rating TEXT, community_count INTEGER, community_rating TEXT);
                """);
            Seed(db);
        }

        host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:StreetBizDatabase", "Server=unused;Database=unused;Integrated Security=True");
            builder.UseSetting("Jwt:SigningKey", Key);
            builder.UseSetting("Jwt:Issuer", "StreetBiz");
            builder.UseSetting("Jwt:Audience", "StreetBiz");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:StreetBizDatabase"] = "Server=unused;Database=unused;Integrated Security=True",
                ["Jwt:SigningKey"] = Key,
                ["Jwt:Issuer"] = "StreetBiz",
                ["Jwt:Audience"] = "StreetBiz",
                ["Permit:SigningKey"] = Key,
                ["OrderPickup:SigningKey"] = Key,
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<StreetBizDbContext>>();
                services.RemoveAll<StreetBizDbContext>();
                services.AddScoped<StreetBizDbContext>(_ => NewContext());
                services.RemoveAll<IFileStorage>();
                services.AddSingleton<IFileStorage>(storage);
                services.RemoveAll<ISmsSender>();
                services.AddSingleton<ISmsSender>(sms);
                foreach (var hosted in services.Where(d => d.ServiceType == typeof(IHostedService)
                             && (d.ImplementationType?.Namespace?.StartsWith("StreetBiz", StringComparison.Ordinal) ?? false))
                         .ToList())
                {
                    services.Remove(hosted);
                }
            });
        });
    }

    // ---------------------------------------------------------------- Bước 5: four steps, two officers

    [Fact]
    public async Task Two_officers_take_a_file_through_the_four_steps_then_the_tax_code_approves_it_with_four_documents()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var id = await FiledAsync(vendor, "Bánh mì Cô Sáu");

        // 1. Tiếp nhận (RECEPTION).
        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive",
            new { complete = true, expectedStatus = "SUBMITTED" })).GetProperty("status").GetString().Should().Be("RECEIVED");
        // 2. Phân công (APPROVER assigns the specialist).
        var assigned = await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign",
            new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        assigned.GetProperty("status").GetString().Should().Be("UNDER_REVIEW");
        assigned.GetProperty("assignedTo").GetInt64().Should().Be(Specialist);
        // 3. Thẩm định (the assigned SPECIALIST checks the identity and gives the opinion).
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        (await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hồ sơ hợp lệ, đề nghị cấp.", expectedStatus = "UNDER_REVIEW" }))
            .GetProperty("status").GetString().Should().Be("PENDING_APPROVAL");
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        // 4. Quyết định (APPROVER, not the reviewer).
        var decided = await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" });
        decided.GetProperty("status").GetString().Should().Be("AWAITING_TAX_CODE");
        decided.GetProperty("timeline").EnumerateArray().Select(t => t.GetProperty("step").GetString())
            .Should().ContainInOrder("RECEPTION", "ASSIGN", "IDENTITY", "REVIEW", "DECISION");
        decided.GetProperty("timeline").EnumerateArray().Last().GetProperty("singleOfficerDecision").GetBoolean().Should().BeFalse();

        // Bước 6: the simulated tax gateway answers.
        (await ProcessTaxAsync(id)).Should().BeTrue();

        using (var db = NewContext())
        {
            var stored = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            stored.registration_status.Should().Be("APPROVED");
            stored.household_business_code.Should().MatchRegex("^SIM[0-9]{10}$");
            stored.certificate_source.Should().Be("SIMULATED");
            stored.managing_tax_office.Should().Contain("Thuế thành phố Đà Nẵng");
            stored.certificate_number.Should().NotBeNullOrEmpty();
            db.RegistrationDocuments.AsNoTracking().Where(d => d.registration_id == id)
                .Select(d => d.kind + "/" + d.file_format).ToList()
                .Should().BeEquivalentTo([
                    "RECEIPT/PDF", "RECEIPT/DOCX", "CERTIFICATE/PDF", "CERTIFICATE/DOCX", "TAX_NOTICE/PDF", "TAX_NOTICE/DOCX",
                ]);
        }

        // The vendor lists and downloads them.
        var documents = Unwrap(await vendor.GetFromJsonAsync<JsonElement>($"/api/vendor/registrations/{id}/documents"));
        documents.GetArrayLength().Should().Be(6);
        var certificate = documents.EnumerateArray()
            .Single(d => d.GetProperty("kind").GetString() == "CERTIFICATE" && d.GetProperty("format").GetString() == "PDF");
        using var download = await vendor.GetAsync($"/api/vendor/registrations/{id}/documents/{certificate.GetProperty("id").GetInt64()}");
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        var pdf = await download.Content.ReadAsByteArrayAsync();
        Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");
        // Vietnamese diacritics survive: the embedded font maps back to ộ, ư, ơ, đ and the Ấ of "GIẤY"
        // (the certificate's body has no lower-case ấ).
        PdfUnicode(pdf).Should().Contain(['ộ', 'ư', 'ơ', 'đ', 'Ấ', 'Ộ']);

        // Another account never reads them.
        using var stranger = Client(11, "VENDOR");
        using var foreign = await stranger.GetAsync($"/api/vendor/registrations/{id}/documents");
        foreign.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// Hình 1 of the procedure (Mẫu số 1, a fixed shop): the household files, the one-stop desk sends
    /// it back once for a supplement, then receives it with a receipt and a due date; the leader
    /// assigns a specialist; the specialist checks the original CCCD and proposes; the leader approves;
    /// the simulated tax gateway issues the SIM code and the household holds a certificate at level 3.
    /// Every officer button is checked against the officer's function on the server: each lane is
    /// tried by someone outside it first, and answers 403.
    /// </summary>
    [Fact]
    public async Task The_four_lane_flow_runs_end_to_end_and_every_button_is_guarded_by_function()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var desk = Client(Desk, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        const string shop = "12 Lý Thường Kiệt, Phường Một, Đà Nẵng";

        // Hộ kinh doanh: Mẫu số 1 for a fixed shop, CCCD read and confirmed, food safety committed, filed.
        var form = Complete("Quán chè Cô Năm") with
        {
            VendorType = "FIXED_STOREFRONT",
            DeclaredAddress = shop,
            CommitPremises = true,
        };
        var draft = await PostOkAsync(vendor, "/api/vendor/registrations", form);
        var id = draft.GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, OwnerIdNumber);
        (await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/submit", null))
            .GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        using (var db = NewContext())
        {
            var filed = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            filed.entry_route.Should().Be("NEW_REGISTRATION");
            filed.food_safety_commitment_at.Should().NotBeNull();
        }

        // A vendor token never reaches the ward lanes.
        (await PostAsync(vendor, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" }))
            .Should().Be(HttpStatusCode.Forbidden);

        // Một cửa, first pass: not enough, back to the household for one item.
        (await PostAsync(specialist, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" }))
            .Should().Be(HttpStatusCode.Forbidden);
        (await PostOkAsync(desk, $"/api/ward/cases/registrations/{id}/receive", new
        {
            complete = false,
            items = new[] { new { code = "HKD-02", label = (string?)null, reason = "Ảnh CCCD mặt sau bị mờ." } },
            reason = "Bổ sung ảnh CCCD.",
            expectedStatus = "SUBMITTED",
        })).GetProperty("status").GetString().Should().Be("MORE_INFORMATION_REQUIRED");
        using (var db = NewContext())
        {
            db.Notifications.AsNoTracking().Should().Contain(n => n.user_id == VendorUser && n.related_entity_id == id);
        }

        // The household adds the item and files again (REG-04: saving a returned file resubmits it).
        AttachEvidence(id, "IDENTITY_DOCUMENT_BACK");
        using (var resubmit = await vendor.PutAsJsonAsync($"/api/vendor/registrations/{id}", form))
        {
            var text = await resubmit.Content.ReadAsStringAsync();
            resubmit.StatusCode.Should().Be(HttpStatusCode.OK, text);
            Unwrap(JsonDocument.Parse(text).RootElement).GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        }

        // Một cửa, second pass: complete -> receipt number and due date.
        (await PostOkAsync(desk, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" }))
            .GetProperty("status").GetString().Should().Be("RECEIVED");
        using (var db = NewContext())
        {
            var received = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            received.receipt_number.Should().NotBeNullOrEmpty();
            received.received_at.Should().NotBeNull();
            received.due_date.Should().NotBeNull();
            received.due_date!.Value.Should().BeAfter(DateOnly.FromDateTime(received.received_at!.Value));
            db.RegistrationDocuments.AsNoTracking().Where(d => d.registration_id == id).Select(d => d.kind)
                .Should().Contain("RECEIPT");
        }

        // Lãnh đạo: assigns. The desk may not; a specialist may only take a file themselves, never hand it to another.
        (await PostAsync(desk, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" }))
            .Should().Be(HttpStatusCode.Forbidden);
        (await PostAsync(specialist, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Deputy, expectedStatus = "RECEIVED" }))
            .Should().Be(HttpStatusCode.Forbidden);
        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" }))
            .GetProperty("assignedTo").GetInt64().Should().Be(Specialist);

        // Chuyên viên: checks the original CCCD (a reception or specialist task; never the household's own token),
        // then proposes. The desk may not write the opinion.
        (await PostAsync(vendor, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu." }))
            .Should().Be(HttpStatusCode.Forbidden);
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        (await PostAsync(desk, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" })).Should().Be(HttpStatusCode.Forbidden);
        (await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hồ sơ hợp lệ, đề xuất cấp.", expectedStatus = "UNDER_REVIEW" }))
            .GetProperty("status").GetString().Should().Be("PENDING_APPROVAL");

        // Lãnh đạo: decides. Neither the desk nor the reviewing specialist may.
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        foreach (var outsider in new[] { desk, specialist })
        {
            (await PostAsync(outsider, $"/api/ward/cases/registrations/{id}/decide",
                new { decision = "APPROVE", reason = "Đồng ý.", expectedStatus = "PENDING_APPROVAL" })).Should().Be(HttpStatusCode.Forbidden);
        }
        var decided = await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" });
        decided.GetProperty("status").GetString().Should().Be("AWAITING_TAX_CODE");
        var steps = decided.GetProperty("timeline").EnumerateArray().Select(t => t.GetProperty("step").GetString()).ToList();
        steps.Should().ContainInOrder("RECEPTION", "RECEPTION", "ASSIGN", "IDENTITY", "REVIEW", "DECISION");
        // Each lane was worked by its own officer.
        var officers = decided.GetProperty("timeline").EnumerateArray()
            .GroupBy(t => t.GetProperty("step").GetString()!)
            .ToDictionary(g => g.Key, g => g.Select(t => t.GetProperty("officerId").GetInt64()).Distinct().ToList());
        officers["RECEPTION"].Should().Equal(Desk);
        officers["ASSIGN"].Should().Equal(Leader);
        officers["IDENTITY"].Should().Equal(Specialist);
        officers["REVIEW"].Should().Equal(Specialist);
        officers["DECISION"].Should().Equal(Leader);

        // Hệ thống: the simulated tax gateway answers with a SIM code.
        (await ProcessTaxAsync(id)).Should().BeTrue();

        // Hộ kinh doanh: approved, the certificate and its PDF on file, the shop is the head office, level 3.
        using (var db = NewContext())
        {
            var approved = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            approved.registration_status.Should().Be("APPROVED");
            approved.household_business_code.Should().MatchRegex("^SIM[0-9]{10}$");
            approved.certificate_source.Should().Be("SIMULATED");
            approved.certificate_number.Should().NotBeNullOrEmpty();
            db.RegistrationDocuments.AsNoTracking().Where(d => d.registration_id == id)
                .Select(d => d.kind + "/" + d.file_format).ToList()
                .Should().Contain(["CERTIFICATE/PDF", "CERTIFICATE/DOCX", "TAX_NOTICE/PDF"]);
            db.BusinessLocations.AsNoTracking().Should().ContainSingle(l =>
                l.registration_id == id && l.is_head_office && l.location_status == "ACTIVE" && l.address == shop);
        }
        (await LevelAsync(vendor)).GetProperty("currentLevel").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task The_four_documents_include_a_supplement_notice_when_reception_finds_the_file_incomplete()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await FiledAsync(vendor, "Xôi Bà Tư");

        var returned = await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new
        {
            complete = false,
            items = new[] { new { code = "HKD-02", label = (string?)null, reason = "Ảnh CCCD mặt sau bị mờ." } },
            reason = "Bổ sung ảnh CCCD.",
            expectedStatus = "SUBMITTED",
        });

        returned.GetProperty("status").GetString().Should().Be("MORE_INFORMATION_REQUIRED");
        returned.GetProperty("supplementRequests").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("code").GetString().Should().Be("HKD-02");
        using var db = NewContext();
        db.RegistrationDocuments.AsNoTracking().Where(d => d.registration_id == id).Select(d => d.kind).Distinct().ToList()
            .Should().Equal("SUPPLEMENT_NOTICE");
    }

    [Fact]
    public async Task An_officer_without_the_function_gets_403()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var id = await FiledAsync(vendor, "Chè Cô Bảy");

        // A specialist does not receive filings...
        (await PostAsync(specialist, $"/api/ward/cases/registrations/{id}/receive",
            new { complete = true, expectedStatus = "SUBMITTED" })).Should().Be(HttpStatusCode.Forbidden);

        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        // ...nor assigns a file to someone else...
        (await PostAsync(specialist, $"/api/ward/cases/registrations/{id}/assign",
            new { assigneeId = Deputy, expectedStatus = "RECEIVED" })).Should().Be(HttpStatusCode.Forbidden);
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        // ...and a leader who is not the assignee does not write the specialist's opinion.
        (await PostAsync(leader, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" })).Should().Be(HttpStatusCode.Forbidden);
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" });
        // A specialist never decides.
        (await PostAsync(specialist, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý.", expectedStatus = "PENDING_APPROVAL" })).Should().Be(HttpStatusCode.Forbidden);
        Status(id).Should().Be("PENDING_APPROVAL");
    }

    [Fact]
    public async Task The_officer_who_reviewed_a_file_cannot_approve_it_when_the_ward_has_two()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var deputy = Client(Deputy, "WARD_AUTHORITY");
        var id = await FiledAsync(vendor, "Bún chả Cô Mai");
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Deputy, expectedStatus = "RECEIVED" });
        await PostOkAsync(deputy, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "REJECT", reason = "Ngành nghề không phù hợp địa điểm.", expectedStatus = "UNDER_REVIEW" });

        var timeline = Unwrap(await deputy.GetFromJsonAsync<JsonElement>($"/api/ward/cases/registrations/{id}/timeline"));
        timeline.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()).Should().NotContain("decide");
        (await PostAsync(deputy, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "REJECT", reason = "Từ chối.", expectedStatus = "PENDING_APPROVAL" })).Should().Be(HttpStatusCode.Forbidden);
        Status(id).Should().Be("PENDING_APPROVAL");

        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "REJECT", reason = "Ngành nghề không phù hợp địa điểm.", expectedStatus = "PENDING_APPROVAL" }))
            .GetProperty("status").GetString().Should().Be("REJECTED");
    }

    [Fact]
    public async Task The_second_of_two_officers_acting_on_the_same_status_gets_409()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var deputyLeader = Client(Deputy, "WARD_AUTHORITY");
        var id = await FiledAsync(vendor, "Cơm gà Cô Út");
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });

        // Both approvers opened the file while it was RECEIVED; the first assignment wins.
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        (await PostAsync(deputyLeader, $"/api/ward/cases/registrations/{id}/assign",
            new { assigneeId = Deputy, expectedStatus = "RECEIVED" })).Should().Be(HttpStatusCode.Conflict);
        // A stale reception is refused the same way.
        (await PostAsync(leader, $"/api/ward/cases/registrations/{id}/receive",
            new { complete = true, expectedStatus = "SUBMITTED" })).Should().Be(HttpStatusCode.Conflict);

        using var db = NewContext();
        db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).assigned_to.Should().Be(Specialist);
    }

    // ---------------------------------------------------------------- Bước 6: gateway error, public lookup

    [Fact]
    public async Task A_gateway_error_sends_the_file_back_to_the_approver()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ApprovedByLeaderAsync(vendor, leader, "Bánh xèo Cô Hai");
        using (var db = NewContext())
        {
            // No managing tax office for the ward: the simulated gateway refuses.
            db.WardTaxOffices.RemoveRange(db.WardTaxOffices);
            db.SaveChanges();
        }

        (await ProcessTaxAsync(id)).Should().BeFalse();

        using var check = NewContext();
        var stored = check.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
        stored.registration_status.Should().Be("PENDING_APPROVAL");
        stored.household_business_code.Should().BeNull();
        check.RegistrationReviews.AsNoTracking().Where(r => r.registration_id == id).OrderBy(r => r.review_id).Last()
            .outcome.Should().Be("TAX_CODE_FAILED");
        check.RegistrationDocuments.AsNoTracking().Any(d => d.registration_id == id && d.kind == "CERTIFICATE").Should().BeFalse();
    }

    [Fact]
    public async Task The_public_lookup_shows_the_register_entry_and_no_personal_data()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ApprovedByLeaderAsync(vendor, leader, "Mì Quảng Cô Ba");
        (await ProcessTaxAsync(id)).Should().BeTrue();
        string code;
        using (var db = NewContext())
        {
            code = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).household_business_code!;
        }

        using var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var response = await anonymous.GetAsync($"/api/public/households/{code}");
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var entry = Unwrap(JsonDocument.Parse(text).RootElement);
        entry.GetProperty("code").GetString().Should().Be(code);
        entry.GetProperty("status").GetString().Should().Be("APPROVED");
        entry.GetProperty("simulated").GetBoolean().Should().BeTrue();
        entry.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["code", "name", "businessLine", "ward", "status", "statusLabel", "simulated"]);
        text.Should().NotContain(OwnerName).And.NotContain(OwnerIdNumber).And.NotContain("Trần Phú")
            .And.NotContain($"09050000{VendorUser:00}");

        using var missing = await anonymous.GetAsync("/api/public/households/SIM0000000000");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---------------------------------------------------------------- Bước 7: authorisation, filer, food safety

    [Fact]
    public async Task Household_members_filing_without_the_authorisation_or_minutes_are_stopped_HKD10()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        var body = Complete("Bánh canh Nhà Năm") with
        {
            RegistrationForm = "HOUSEHOLD",
            HouseholdMembers =
            [
                new MemberBody(OwnerName, null, null, true),
                new MemberBody("Nguyễn Văn Bình", "048190000302", "Chồng", false),
            ],
        };
        var id = (await PostOkAsync(vendor, "/api/vendor/registrations", body)).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK", "HOUSEHOLD_MEMBER_ID");
        SetOwnerIdNumber(id, OwnerIdNumber);

        using (var refused = await vendor.PostAsync($"/api/vendor/registrations/{id}/submit", null))
        {
            ((int)refused.StatusCode).Should().BeInRange(400, 422);
            (await refused.Content.ReadAsStringAsync()).Should().Contain("HKD-10");
        }

        AttachEvidence(id, "HOUSEHOLD_MEETING_MINUTES");
        (await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/submit", null))
            .GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
    }

    [Fact]
    public async Task A_filing_for_someone_else_waits_for_the_household_heads_own_confirmation_HKD11_and_sends_no_SMS()
    {
        using var filer = Client(VendorUser, "VENDOR");
        using var owner = Client(11, "VENDOR");
        var id = (await PostOkAsync(filer, "/api/vendor/registrations", Complete("Cơm tấm Cô Ba"))).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, OwnerIdNumber);

        using (var set = await filer.PutAsJsonAsync($"/api/vendor/registrations/{id}/filer", new { ownerPhone = "0905000011", relationship = "Con" }))
        {
            set.StatusCode.Should().Be(HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        }

        // Without the written authorisation, then without the head's confirmation: both HKD-11.
        (await SubmitTextAsync(filer, id)).Should().Contain("HKD-11");
        AttachEvidence(id, "FILER_AUTHORIZATION");
        (await SubmitTextAsync(filer, id)).Should().Contain("HKD-11").And.Contain("xác nhận");
        Status(id).Should().Be("DRAFT");

        // The household head sees the request in their own account and agrees.
        var waiting = Unwrap(await owner.GetFromJsonAsync<JsonElement>("/api/vendor/filing-consents"));
        waiting.EnumerateArray().Should().ContainSingle().Which.GetProperty("registrationId").GetInt64().Should().Be(id);
        (await PostOkAsync(owner, $"/api/vendor/filing-consents/{id}/confirm", null))
            .GetProperty("confirmedAt").ValueKind.Should().NotBe(JsonValueKind.Null);

        (await PostOkAsync(filer, $"/api/vendor/registrations/{id}/submit", null))
            .GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        sms.Sent.Should().BeEmpty("the household head confirms in the app; no SMS is ever sent");
    }

    [Fact]
    public async Task Street_food_gets_the_commitment_mode_and_signs_it_in_the_app()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        var id = (await PostOkAsync(vendor, "/api/vendor/registrations", Complete("Bánh tráng Cô Hai")))
            .GetProperty("registrationId").GetInt64();
        // The form's tick is the intent; the signed commitment (ATTP-01) is a separate act. A draft
        // saved before Bước 7 has the tick but no signature.
        using (var db = NewContext())
        {
            db.BusinessRegistrations.Where(r => r.registration_id == id)
                .ExecuteUpdate(set => set.SetProperty(r => r.food_safety_commitment_at, (DateTime?)null));
        }

        var before = Unwrap(await vendor.GetFromJsonAsync<JsonElement>($"/api/vendor/registrations/{id}/food-safety"));
        before.GetProperty("mode").GetString().Should().Be("COMMITMENT");
        before.GetProperty("notices").EnumerateArray().Single().GetProperty("code").GetString().Should().Be("ATTP-01");

        var signed = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/food-safety/commitment", null);
        signed.GetProperty("satisfied").GetBoolean().Should().BeTrue();
        using var pdf = await vendor.GetAsync($"/api/vendor/registrations/{id}/food-safety/commitment");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK);
        PdfUnicode(await pdf.Content.ReadAsByteArrayAsync()).Should().Contain(['ả', 'ự', 'ố']);
    }

    // ---------------------------------------------------------------- Bước 8: vendor levels 0-5

    [Fact]
    public async Task A_vendor_climbs_from_level_0_to_4_and_the_gates_answer_403_with_the_missing_checks()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        (await LevelAsync(vendor)).GetProperty("currentLevel").GetInt32().Should().Be(0);

        // Level 0: selling needs 2, a slot needs 3 -- each 403 names its level and the to-do list.
        var sell = await ForbiddenAsync(vendor, "/api/seller/storefronts",
            new { registrationId = 1, contractId = 1, name = "Quầy thử", description = (string?)null, availabilityStatus = "OPEN" });
        sell.GetProperty("code").GetString().Should().Be("LEVEL-REQUIRED");
        sell.GetProperty("requiredLevel").GetInt32().Should().Be(2);
        sell.GetProperty("currentLevel").GetInt32().Should().Be(0);
        sell.GetProperty("missing").EnumerateArray().Select(m => m.GetProperty("code").GetString())
            .Should().Contain(["IDENTITY_VERIFIED", "REGISTRATION_APPROVED"]);
        var rent = await ForbiddenAsync(vendor, "/api/vendor/rental-applications/open-slot",
            new { registrationId = 1, slotId = 1, requestedTermDays = 30, commitmentsAccepted = true });
        rent.GetProperty("requiredLevel").GetInt32().Should().Be(3);

        // Level 1: the ward confirms the CCCD.
        var id = await FiledAsync(vendor, "Bánh cuốn Cô Ba");
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        (await LevelAsync(vendor)).GetProperty("currentLevel").GetInt32().Should().Be(1);

        // Level 3: approved, the code issued, food safety signed, no penalties or violations.
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" });
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" });
        (await ProcessTaxAsync(id)).Should().BeTrue();
        var three = await LevelAsync(vendor);
        three.GetProperty("currentLevel").GetInt32().Should().Be(3);
        three.GetProperty("nextMissing").EnumerateArray().Select(m => m.GetProperty("code").GetString())
            .Should().BeEquivalentTo(["SITE_INSPECTION_PASSED", "PUBLIC_NOTICE_CLEARED"]);

        // Level 4: the ward inspects (all four points for a pass), then the notice runs its 7 days.
        var candidates = Unwrap(await leader.GetFromJsonAsync<JsonElement>("/api/ward/vendor-levels/inspection-candidates"));
        candidates.EnumerateArray().Select(c => c.GetProperty("vendorId").GetInt64()).Should().Contain(VendorUser);
        var inspection = (await PostOkAsync(leader, "/api/ward/vendor-levels/inspections",
            new { vendorId = VendorUser, locationId = (long?)null, scheduledAt = DateTime.UtcNow.AddDays(1), note = "Sáng thứ hai" }))
            .GetProperty("id").GetInt64();
        var halfway = new { correctLocation = true, correctBusinessLine = true, hygiene = false, walkwayClear = true };
        (await PostAsync(leader, $"/api/ward/vendor-levels/inspections/{inspection}/result",
            new { result = "PASS", checklist = halfway, photos = Array.Empty<string>(), note = (string?)null }))
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        var all = new { correctLocation = true, correctBusinessLine = true, hygiene = true, walkwayClear = true };
        (await PostOkAsync(leader, $"/api/ward/vendor-levels/inspections/{inspection}/result",
            new { result = "PASS", checklist = all, photos = new[] { "/api/uploads/inspection/1.jpg" }, note = "Đạt." }))
            .GetProperty("result").GetString().Should().Be("PASS");
        (await LevelAsync(vendor)).GetProperty("currentLevel").GetInt32().Should().Be(3, "the notice is still running");
        var running = Unwrap(await leader.GetFromJsonAsync<JsonElement>("/api/ward/vendor-levels/notices?running=true"));
        running.EnumerateArray().Should().ContainSingle(n => n.GetProperty("vendorId").GetInt64() == VendorUser);
        using (var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") }))
        {
            var text = await anonymous.GetStringAsync($"/api/public/notices?wardUnitId={Ward}");
            text.Should().Contain("BÁNH CUỐN CÔ BA").And.NotContain(OwnerName).And.NotContain(OwnerIdNumber);
        }

        using (var db = NewContext())
        {
            db.PublicNotices.ExecuteUpdate(set => set.SetProperty(n => n.ends_at, DateTime.UtcNow.AddMinutes(-1)));
        }
        await SweepLevelsAsync();
        (await LevelAsync(vendor)).GetProperty("currentLevel").GetInt32().Should().Be(4);
        using (var db = NewContext())
        {
            db.LevelEvents.AsNoTracking().Where(e => e.vendor_id == VendorUser).OrderBy(e => e.id)
                .Select(e => new { e.from_level, e.to_level }).ToList()
                .Should().Equal(new { from_level = (byte)0, to_level = (byte)1 }, new { from_level = (byte)1, to_level = (byte)3 },
                    new { from_level = (byte)3, to_level = (byte)4 });
        }
    }

    [Fact]
    public async Task The_daily_sweep_demotes_on_an_expired_CCCD_and_a_suspended_file_and_says_why()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ApprovedByLeaderAsync(vendor, leader, "Xôi Bà Tư");
        (await ProcessTaxAsync(id)).Should().BeTrue();
        (await LevelAsync(vendor)).GetProperty("currentLevel").GetInt32().Should().Be(3);

        using (var db = NewContext())
        {
            db.BusinessRegistrations.Where(r => r.registration_id == id)
                .ExecuteUpdate(set => set.SetProperty(r => r.registration_status, "SUSPENDED"));
        }
        await SweepLevelsAsync();
        using (var db = NewContext())
        {
            db.VendorLevels.AsNoTracking().Single(l => l.vendor_id == VendorUser).current_level.Should().Be(1);
            db.LevelEvents.AsNoTracking().OrderBy(e => e.id).Last().reason_code.Should().Be("REGISTRATION_NOT_ACTIVE");
            db.BusinessRegistrations.Where(r => r.registration_id == id).ExecuteUpdate(set => set
                .SetProperty(r => r.registration_status, "APPROVED")
                .SetProperty(r => r.id_expiry_date, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2))));
        }
        await SweepLevelsAsync();
        using (var db = NewContext())
        {
            db.VendorLevels.AsNoTracking().Single(l => l.vendor_id == VendorUser).current_level.Should().Be(0);
            var last = db.LevelEvents.AsNoTracking().OrderBy(e => e.id).Last();
            (last.from_level, last.to_level, last.reason_code).Should().Be(((byte)1, (byte)0, "ID_EXPIRED"));
            db.Notifications.AsNoTracking().Count(n => n.user_id == VendorUser && n.notification_type == "VENDOR_LEVEL")
                .Should().BeGreaterThanOrEqualTo(2);
        }
        sms.Sent.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- Bước 9: Mẫu số 2-6

    [Fact]
    public async Task A_change_goes_through_the_ward_steps_keeps_the_old_version_and_reissues_the_certificate()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Bún cá Cô Hoa");

        // Nothing different from the certificate: refused. A new household head without new minutes: refused.
        (await PostAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "CHANGE", change = new { capitalAmount = 5_000_000 } })).Should().Be(HttpStatusCode.UnprocessableEntity);
        (await PostAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "CHANGE", change = new { ownerName = "Trần Văn Mới", ownerIdNumber = "048190000999" } }))
            .Should().Be(HttpStatusCode.UnprocessableEntity);

        var filed = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "CHANGE", change = new { capitalAmount = 12_000_000, businessLine = "Bán bún cá và nước giải khát" }, reason = "Mở rộng." });
        var requestId = filed.GetProperty("id").GetInt64();
        filed.GetProperty("form").GetString().Should().Contain("Mẫu số 2");
        filed.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("field").GetString())
            .Should().BeEquivalentTo("capital", "businessLine");
        (await PostAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "CHANGE", change = new { capitalAmount = 13_000_000 } })).Should().Be(HttpStatusCode.Conflict);

        // The ward's queue, then the same three steps as a registration.
        var queue = Unwrap(await leader.GetFromJsonAsync<JsonElement>("/api/ward/change-requests"));
        queue.EnumerateArray().Single().GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()).Should().Contain("receive");
        (await PostAsync(specialist, $"/api/ward/change-requests/{requestId}/receive", new { complete = true }))
            .Should().Be(HttpStatusCode.Forbidden);
        var received = await PostOkAsync(leader, $"/api/ward/change-requests/{requestId}/receive", new { complete = true });
        received.GetProperty("status").GetString().Should().Be("RECEIVED");
        received.GetProperty("receiptNumber").GetString().Should().NotBeNullOrEmpty();
        received.GetProperty("dueDate").ValueKind.Should().Be(JsonValueKind.String);
        await PostOkAsync(specialist, $"/api/ward/change-requests/{requestId}/opinion", new { opinion = "APPROVE", reason = "Phù hợp." });
        var decided = await PostOkAsync(leader, $"/api/ward/change-requests/{requestId}/decide", new { decision = "APPROVE", reason = "Đồng ý." });
        decided.GetProperty("status").GetString().Should().Be("APPROVED");
        decided.GetProperty("timeline").GetArrayLength().Should().Be(3);

        using (var db = NewContext())
        {
            var reg = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            (reg.capital_amount, reg.business_line, reg.certificate_change_count).Should().Be((12_000_000m, "Bán bún cá và nước giải khát", 1));
            reg.certificate_changed_at.Should().NotBeNull();
            db.RegistrationReviews.AsNoTracking().Count(r => r.change_request_id == requestId).Should().Be(3);
        }

        // The ward portal shows the version before the change; so does the vendor's own history.
        var history = Unwrap(await leader.GetFromJsonAsync<JsonElement>($"/api/ward/registrations/{id}/history"));
        var version = history.EnumerateArray().Single();
        version.GetProperty("version").GetInt32().Should().Be(1);
        version.GetProperty("changeRequestId").GetInt64().Should().Be(requestId);
        using (var snapshot = JsonDocument.Parse(version.GetProperty("snapshot").GetString()!))
        {
            snapshot.RootElement.GetProperty("capital_amount").GetDecimal().Should().Be(5_000_000m);
            snapshot.RootElement.GetProperty("business_line").GetString().Should().Be("Bán đồ ăn sáng");
        }
        Unwrap(await vendor.GetFromJsonAsync<JsonElement>($"/api/vendor/registrations/{id}/history")).GetArrayLength().Should().Be(1);

        // Mẫu số 2 as filed, with the simulation note.
        using var form = await vendor.GetAsync($"/api/vendor/registrations/{id}/change-requests/{requestId}/form");
        form.StatusCode.Should().Be(HttpStatusCode.OK);
        form.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        (await form.Content.ReadAsByteArrayAsync()).Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public async Task A_suspension_is_recorded_at_reception_hides_the_stall_and_resumes_early_on_request()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Bánh canh Cô Hoa");
        var today = VnToday();

        (await PostAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "SUSPEND", fromDate = today.AddDays(-1).ToString("yyyy-MM-dd"), toDate = today.AddDays(5).ToString("yyyy-MM-dd"), reason = "Nghỉ." }))
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        var suspend = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "SUSPEND", fromDate = today.ToString("yyyy-MM-dd"), toDate = today.AddDays(14).ToString("yyyy-MM-dd"), reason = "Về quê." });
        var recorded = await PostOkAsync(leader, $"/api/ward/change-requests/{suspend.GetProperty("id").GetInt64()}/receive", new { complete = true });
        recorded.GetProperty("status").GetString().Should().Be("RECORDED");
        recorded.GetProperty("dueDate").ValueKind.Should().Be(JsonValueKind.Null);
        using (var db = NewContext())
        {
            var reg = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            reg.registration_status.Should().Be("SUSPENDED");
            (reg.suspended_from, reg.suspended_to).Should().Be((today, today.AddDays(14)));
            db.VendorLevels.AsNoTracking().Single(l => l.vendor_id == VendorUser).current_level.Should().BeLessThan(2);
        }

        var resume = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests", new { kind = "RESUME" });
        (await PostOkAsync(leader, $"/api/ward/change-requests/{resume.GetProperty("id").GetInt64()}/receive", new { complete = true }))
            .GetProperty("status").GetString().Should().Be("RECORDED");
        using (var db = NewContext())
        {
            var reg = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            (reg.registration_status, reg.suspended_from, reg.suspended_to).Should().Be(("APPROVED", (DateOnly?)null, (DateOnly?)null));
            db.VendorLevels.AsNoTracking().Single(l => l.vendor_id == VendorUser).current_level.Should().Be(3);
        }
    }

    [Fact]
    public async Task The_daily_job_resumes_a_suspension_whose_end_date_has_passed_and_starts_a_future_one()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Chè Cô Hoa");
        var today = VnToday();
        var suspend = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "SUSPEND", fromDate = today.AddDays(2).ToString("yyyy-MM-dd"), toDate = today.AddDays(9).ToString("yyyy-MM-dd"), reason = "Sửa xe." });
        await PostOkAsync(leader, $"/api/ward/change-requests/{suspend.GetProperty("id").GetInt64()}/receive", new { complete = true });
        using (var db = NewContext())
        {
            // Notified for later: still trading today.
            db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).registration_status.Should().Be("APPROVED");
            db.BusinessRegistrations.Where(r => r.registration_id == id).ExecuteUpdate(set => set
                .SetProperty(r => r.suspended_from, today.AddDays(-1)));
        }
        (await SweepSuspensionsAsync()).Should().Be(1);
        using (var db = NewContext())
        {
            db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).registration_status.Should().Be("SUSPENDED");
            db.BusinessRegistrations.Where(r => r.registration_id == id).ExecuteUpdate(set => set
                .SetProperty(r => r.suspended_from, today.AddDays(-10))
                .SetProperty(r => r.suspended_to, today.AddDays(-1)));
        }
        (await SweepSuspensionsAsync()).Should().Be(1);
        using (var db = NewContext())
        {
            var reg = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            (reg.registration_status, reg.suspended_to).Should().Be(("APPROVED", (DateOnly?)null));
            db.Notifications.AsNoTracking().Should().Contain(n => n.user_id == VendorUser && n.title == "Hộ kinh doanh tự động tiếp tục kinh doanh");
        }
        (await SweepSuspensionsAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Termination_is_blocked_while_a_slot_is_rented_HKD14_then_closes_the_household()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Cơm Cô Hoa");
        AddRentalContract(VendorUser, "ACTIVE");
        using (var db = NewContext())
        {
            // An itinerant file gets no head office on approval; give it one place of business so
            // the test sees termination close it (Bước 9 §3).
            db.BusinessLocations.Add(new BusinessLocation
            {
                registration_id = id, address = OwnerAddress, ward_unit_id = Ward, location_status = "ACTIVE",
                is_head_office = false, created_at = DateTime.UtcNow,
            });
            db.SaveChanges();
        }

        using (var blocked = await vendor.PostAsJsonAsync($"/api/vendor/registrations/{id}/change-requests", new { kind = "TERMINATE", reason = "Nghỉ bán." }))
        {
            blocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await blocked.Content.ReadAsStringAsync()).Should().Contain("HKD-14");
        }

        using (var db = NewContext())
        {
            db.RentalContracts.ExecuteUpdate(set => set.SetProperty(c => c.contract_status, "TERMINATED"));
        }
        var terminate = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests", new { kind = "TERMINATE", reason = "Nghỉ bán." });
        terminate.GetProperty("form").GetString().Should().Contain("Mẫu số 4");
        (await PostOkAsync(leader, $"/api/ward/change-requests/{terminate.GetProperty("id").GetInt64()}/receive", new { complete = true }))
            .GetProperty("status").GetString().Should().Be("RECORDED");
        using var check = NewContext();
        var reg = check.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
        reg.registration_status.Should().Be("TERMINATED");
        reg.terminated_at.Should().NotBeNull();
        check.BusinessLocations.AsNoTracking().Where(l => l.registration_id == id).Should().NotBeEmpty()
            .And.OnlyContain(l => l.location_status == "CLOSED");
        check.AuditLogs.AsNoTracking().Should().Contain(a => a.action == "REGISTRATION_TERMINATE" && a.entity_id == id);
    }

    [Fact]
    public async Task A_reissue_is_decided_and_counts_on_the_certificate()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Bánh bèo Cô Hoa");
        (await PostAsync(vendor, $"/api/vendor/registrations/{id}/change-requests", new { kind = "REISSUE" }))
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        var reissue = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests", new { kind = "REISSUE", reason = "Bị mất bản giấy." });
        var requestId = reissue.GetProperty("id").GetInt64();
        await PostOkAsync(leader, $"/api/ward/change-requests/{requestId}/receive", new { complete = true });
        await PostOkAsync(specialist, $"/api/ward/change-requests/{requestId}/opinion", new { opinion = "APPROVE", reason = "Đúng chủ hộ." });
        (await PostOkAsync(leader, $"/api/ward/change-requests/{requestId}/decide", new { decision = "APPROVE", reason = "Cấp lại." }))
            .GetProperty("status").GetString().Should().Be("APPROVED");
        using var db = NewContext();
        db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).certificate_reissue_count.Should().Be(1);
    }

    [Fact]
    public async Task Stopping_a_procedure_withdraws_a_file_without_a_decision_and_an_open_request()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");

        // The registration itself, while the ward has not decided it.
        var filed = await FiledAsync(vendor, "Gỏi cuốn Cô Hoa");
        var stop = await PostOkAsync(vendor, $"/api/vendor/registrations/{filed}/change-requests", new { kind = "WITHDRAW_PROCEDURE", reason = "Đổi ý." });
        stop.GetProperty("status").GetString().Should().Be("RECORDED");
        stop.GetProperty("form").GetString().Should().Contain("Mẫu số 6");
        using (var db = NewContext())
        {
            db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == filed).registration_status.Should().Be("WITHDRAWN");
        }
        (await PostAsync(vendor, $"/api/vendor/registrations/{filed}/change-requests", new { kind = "WITHDRAW_PROCEDURE" }))
            .Should().Be(HttpStatusCode.UnprocessableEntity);

        // A request still at the ward.
        var id = await ActiveAsync(vendor, leader, "Bánh xèo Cô Hoa");
        var change = await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "CHANGE", change = new { capitalAmount = 9_000_000 } });
        var changeId = change.GetProperty("id").GetInt64();
        await PostOkAsync(leader, $"/api/ward/change-requests/{changeId}/receive", new { complete = true });
        await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/change-requests",
            new { kind = "WITHDRAW_PROCEDURE", targetChangeRequestId = changeId, reason = "Không đổi nữa." });
        var list = Unwrap(await vendor.GetFromJsonAsync<JsonElement>($"/api/vendor/registrations/{id}/change-requests"));
        list.EnumerateArray().Single(r => r.GetProperty("id").GetInt64() == changeId).GetProperty("status").GetString().Should().Be("WITHDRAWN");
        using var check = NewContext();
        check.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).registration_status.Should().Be("APPROVED");
    }

    // ---------------------------------------------------------------- Bước 10: personal data

    [Fact]
    public async Task Public_endpoints_return_no_identification_number_birth_date_ethnicity_or_residence()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Bún riêu Cô Hoa");
        string code;
        using (var db = NewContext())
        {
            db.BusinessRegistrations.Where(r => r.registration_id == id).ExecuteUpdate(set => set
                .SetProperty(r => r.owner_ethnicity, "Kinh")
                .SetProperty(r => r.owner_date_of_birth, new DateOnly(1990, 1, 1)));
            code = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).household_business_code!;
        }

        using var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        string[] forbidden = ["idnumber", "id_number", "dateofbirth", "ownerdateofbirth", "ethnicity", "ownerethnicity", "permanentaddress", "currentaddress", "contactaddress"];
        foreach (var url in new[] { $"/api/public/households/{code}", "/api/public/notices?wardUnitId=1", "/api/public/data-policy" })
        {
            using var response = await anonymous.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, url + ": " + body);
            Keys(JsonDocument.Parse(body).RootElement).Should().NotContain(k => forbidden.Contains(k.ToLowerInvariant()), url);
            body.Should().NotContain(OwnerIdNumber).And.NotContain("1990-01-01").And.NotContain("Kinh\"").And.NotContain(OwnerAddress);
        }

        // The household lookup answers exactly this shape (snapshot of its keys).
        using var lookup = await anonymous.GetAsync($"/api/public/households/{code}");
        Keys(Unwrap(JsonDocument.Parse(await lookup.Content.ReadAsStringAsync()).RootElement)).Order()
            .Should().Equal(new[] { "businessLine", "code", "name", "simulated", "status", "statusLabel", "ward" }.Order());
    }

    [Fact]
    public async Task The_ward_sees_a_masked_number_and_each_full_view_or_ID_photo_is_logged_with_its_purpose()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Bánh cuốn Cô Hoa");

        var detail = Unwrap(await leader.GetFromJsonAsync<JsonElement>($"/api/ward/enrollments/{id}"));
        var masked = detail.GetProperty("idNumber").GetString()!;
        masked.Should().Be("0xx*****0301").And.NotBe(OwnerIdNumber);

        (await PostAsync(leader, $"/api/ward/registrations/{id}/personal-data/id-number", new { purpose = "xem" }))
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        var full = await PostOkAsync(leader, $"/api/ward/registrations/{id}/personal-data/id-number",
            new { purpose = "Đối chiếu với CCCD bản chính khi hộ đến phường" });
        full.GetProperty("idNumber").GetString().Should().Be(OwnerIdNumber);

        // The ID photo through a link that is signed and short-lived.
        long evidenceId;
        using (var db = NewContext())
        {
            var evidence = db.RegistrationEvidences.AsNoTracking().First(e => e.registration_id == id && e.evidence_type == "IDENTITY_DOCUMENT");
            evidenceId = evidence.evidence_id;
            EvidenceFiles.TryParseUrl(evidence.file_url, out var owner, out var fileName).Should().BeTrue();
            await storage.SaveAsync(EvidenceFiles.StoragePath(owner, fileName), new MemoryStream([1, 2, 3]), CancellationToken.None);
        }
        var link = await PostOkAsync(leader, $"/api/ward/registrations/{id}/evidence/{evidenceId}/link",
            new { purpose = "Thẩm định ảnh CCCD mặt trước" });
        DateTime.Parse(link.GetProperty("expiresAt").GetString()!, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal)
            .Should().BeOnOrBefore(DateTime.UtcNow.AddMinutes(5).AddSeconds(5));
        using var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        var url = link.GetProperty("url").GetString()!;
        (await anonymous.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await anonymous.GetAsync(url[..^2] + (url[^2] == 'A' ? "BB" : "AA"))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var check = NewContext();
        var logs = check.PersonalDataAccessLogs.AsNoTracking().Where(l => l.registration_id == id).OrderBy(l => l.id).ToList();
        logs.Select(l => (l.actor_id, l.field_or_file)).Should().Equal(((long?)Leader, "ID_NUMBER_FULL"), ((long?)Leader, "IDENTITY_DOCUMENT"));
        logs[0].purpose.Should().Be("Đối chiếu với CCCD bản chính khi hộ đến phường");
    }

    [Fact]
    public async Task Withdrawing_the_ethnicity_consent_clears_the_value_and_the_filing_recorded_its_consents()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Hủ tiếu Cô Hoa");
        using (var db = NewContext())
        {
            db.BusinessRegistrations.Where(r => r.registration_id == id).ExecuteUpdate(set => set.SetProperty(r => r.owner_ethnicity, "Kinh"));
        }
        var consents = Unwrap(await vendor.GetFromJsonAsync<JsonElement>("/api/me/consents"));
        consents.EnumerateArray().Single(c => c.GetProperty("purpose").GetString() == "REGISTRATION_PROCESSING")
            .GetProperty("granted").GetBoolean().Should().BeTrue();
        consents.EnumerateArray().Single(c => c.GetProperty("purpose").GetString() == "REGISTRATION_PROCESSING")
            .GetProperty("version").GetString().Should().Be("2026-12");
        await PostOkAsync(vendor, "/api/me/consents/ETHNICITY", null);

        using (var withdraw = await vendor.DeleteAsync("/api/me/consents/ETHNICITY"))
        {
            withdraw.StatusCode.Should().Be(HttpStatusCode.OK);
            Unwrap(JsonDocument.Parse(await withdraw.Content.ReadAsStringAsync()).RootElement).EnumerateArray()
                .Single(c => c.GetProperty("purpose").GetString() == "ETHNICITY").GetProperty("granted").GetBoolean().Should().BeFalse();
        }
        using var check = NewContext();
        check.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id).owner_ethnicity.Should().BeNull();
        check.ConsentRecords.AsNoTracking().Single(c => c.account_id == VendorUser && c.purpose == "ETHNICITY").withdrawn_at.Should().NotBeNull();
        (await vendor.DeleteAsync("/api/me/consents/NOT_A_PURPOSE")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task The_retention_job_deletes_ID_photos_of_abandoned_drafts_and_old_closed_files_and_logs_it()
    {
        long draft, withdrawn, recent;
        using (var db = NewContext())
        {
            var old = DateTime.UtcNow.AddDays(-31);
            var veryOld = DateTime.UtcNow.AddDays(-91);
            BusinessRegistration Reg(string status, DateTime at) => new()
            {
                vendor_id = VendorUser, vendor_type = "ITINERANT", display_name = "Thử " + status, ward_unit_id = Ward,
                registration_status = status, created_at = at, updated_at = at, no_fixed_location = true,
            };
            var a = Reg("DRAFT", old);
            var b = Reg("WITHDRAWN", veryOld);
            var c = Reg("WITHDRAWN", old);
            db.BusinessRegistrations.AddRange(a, b, c);
            db.SaveChanges();
            (draft, withdrawn, recent) = (a.registration_id, b.registration_id, c.registration_id);
        }
        AttachEvidence(draft, "IDENTITY_DOCUMENT", "PORTRAIT_SELFIE", "OTHER");
        AttachEvidence(withdrawn, "IDENTITY_DOCUMENT_BACK");
        AttachEvidence(recent, "IDENTITY_DOCUMENT");

        using (var scope = host.Services.CreateScope())
        {
            (await scope.ServiceProvider.GetRequiredService<DataRetention>().SweepAsync(CancellationToken.None)).Should().Be(3);
            (await scope.ServiceProvider.GetRequiredService<DataRetention>().SweepAsync(CancellationToken.None)).Should().Be(0);
        }
        using var check = NewContext();
        var evidence = check.RegistrationEvidences.AsNoTracking().ToList();
        evidence.Where(e => e.registration_id == draft && e.evidence_type != "OTHER").Should().OnlyContain(e => e.file_url == EvidenceFiles.DisposedUrl);
        evidence.Single(e => e.registration_id == draft && e.evidence_type == "OTHER").file_url.Should().NotBe(EvidenceFiles.DisposedUrl);
        evidence.Single(e => e.registration_id == withdrawn).file_url.Should().Be(EvidenceFiles.DisposedUrl);
        evidence.Single(e => e.registration_id == recent).file_url.Should().NotBe(EvidenceFiles.DisposedUrl);
        check.PersonalDataAccessLogs.AsNoTracking().Count(l => l.purpose == "RETENTION_PURGE" && l.actor_id == null).Should().Be(3);
    }

    [Fact]
    public async Task The_post_audit_draws_the_same_five_percent_for_a_fixed_seed_and_a_violation_demotes()
    {
        var monday = new DateOnly(2026, 11, 30);
        using (var db = NewContext())
        {
            for (var i = 0; i < 40; i++)
            {
                // One live registration per vendor (BR-06): forty households, forty accounts.
                db.UserAccounts.Add(new UserAccount
                {
                    user_id = 100 + i, phone_number = $"0906{i:000000}", password_hash = "test-only", full_name = $"Chủ hộ {i:00}",
                    role_code = "VENDOR", ward_unit_id = Ward, account_status = "ACTIVE",
                });
                db.Vendors.Add(new Vendor { vendor_id = 100 + i, user_id = 100 + i });
                db.BusinessRegistrations.Add(new BusinessRegistration
                {
                    vendor_id = 100 + i, vendor_type = "ITINERANT", display_name = $"Hộ {i:00}", ward_unit_id = Ward,
                    registration_status = "APPROVED", no_fixed_location = true, created_at = DateTime.UtcNow,
                    certificate_number = $"GCN-{i:00}", certificate_issued_at = monday.ToDateTime(new TimeOnly(3, 0)).AddDays(i % 7),
                });
            }
            db.SaveChanges();
        }
        async Task<IReadOnlyList<long>> DrawAsync()
        {
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<PostAuditSampler>().SampleAsync(monday, CancellationToken.None);
        }
        var first = await DrawAsync();
        first.Should().HaveCount(2);
        (await DrawAsync()).Should().BeEmpty("a week is drawn once");
        using (var db = NewContext())
        {
            db.BusinessRegistrations.ExecuteUpdate(set => set.SetProperty(r => r.post_audit_status, (string?)null));
        }
        (await DrawAsync()).Should().Equal(first, "the seed is fixed");

        // A real file of the ward, sampled: the officer finds a violation.
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveAsync(vendor, leader, "Bánh tráng Cô Hoa");
        using (var db = NewContext())
        {
            db.BusinessRegistrations.Where(r => r.registration_id == id).ExecuteUpdate(set => set.SetProperty(r => r.post_audit_status, "PENDING"));
        }
        Unwrap(await leader.GetFromJsonAsync<JsonElement>("/api/ward/post-audits")).EnumerateArray()
            .Should().Contain(r => r.GetProperty("registrationId").GetInt64() == id);
        (await PostAsync(leader, $"/api/ward/post-audits/{id}", new { result = "VIOLATION" })).Should().Be(HttpStatusCode.UnprocessableEntity);
        (await PostOkAsync(leader, $"/api/ward/post-audits/{id}", new { result = "VIOLATION", note = "Bán sai ngành nghề đã đăng ký." }))
            .GetProperty("status").GetString().Should().Be("VIOLATION");
        (await LevelAsync(vendor)).GetProperty("currentLevel").GetInt32().Should().BeLessThan(2);

        var kpi = Unwrap(await leader.GetFromJsonAsync<JsonElement>("/api/ward/kpi"));
        kpi.GetProperty("byStatus").EnumerateArray().Should().Contain(k => k.GetProperty("key").GetString() == "APPROVED");
        kpi.GetProperty("decided").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        kpi.GetProperty("postAudited").GetInt32().Should().Be(1);
        kpi.GetProperty("postAuditPassRate").GetDouble().Should().Be(0);
    }

    private static IEnumerable<string> Keys(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => new[] { p.Name }.Concat(Keys(p.Value))),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Keys),
        _ => [],
    };

    /// <summary>A registration with its certificate (APPROVED, level 3).</summary>
    private async Task<long> ActiveAsync(HttpClient vendor, HttpClient leader, string name)
    {
        var id = await ApprovedByLeaderAsync(vendor, leader, name);
        (await ProcessTaxAsync(id)).Should().BeTrue();
        return id;
    }

    private static DateOnly VnToday() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));

    private async Task<int> SweepSuspensionsAsync()
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<RegistrationSuspensionSweeper>().SweepAsync(CancellationToken.None);
    }

    /// <summary>A slot contract, without the application and slot rows it hangs from (only HKD-14 reads it).</summary>
    private void AddRentalContract(long vendorId, string status)
    {
        using var db = NewContext();
        db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = OFF;");
        db.RentalContracts.Add(new RentalContract
        {
            application_id = 900, slot_id = 900, vendor_id = vendorId, contract_status = status,
            start_date = VnToday().AddDays(-30), end_date = VnToday().AddDays(60), created_at = DateTime.UtcNow,
        });
        db.SaveChanges();
        db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = ON;");
    }

    private static async Task<JsonElement> LevelAsync(HttpClient vendor) =>
        Unwrap(await vendor.GetFromJsonAsync<JsonElement>("/api/vendor/level"));

    private static async Task<JsonElement> ForbiddenAsync(HttpClient client, string url, object body)
    {
        using var response = await client.PostAsJsonAsync(url, body);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task SweepLevelsAsync()
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<VendorLevelSweeper>().SweepAsync(CancellationToken.None);
    }

    private static async Task<string> SubmitTextAsync(HttpClient client, long id)
    {
        using var response = await client.PostAsync($"/api/vendor/registrations/{id}/submit", null);
        ((int)response.StatusCode).Should().BeInRange(400, 422);
        return await response.Content.ReadAsStringAsync();
    }

    // ---------------------------------------------------------------- helpers

    private sealed record MemberBody(string FullName, string? IdNumber, string? RelationshipToOwner, bool IsOwner);

    private sealed record RegistrationBody(
        string VendorType, string DisplayName, string? DeclaredAddress, int WardUnitId,
        string OwnerDateOfBirth, string OwnerGender, string OwnerNationality, string IdType, string PermanentAddress,
        string BusinessLine, string BusinessLineCode, decimal? CapitalAmount, int? LaborCount, string? PlannedStartDate,
        bool FoodSafetyCommitment,
        string? CurrentAddress = null, string? IdExpiryDate = null,
        bool? CommitDataSharing = null, bool? CommitEligibility = null, bool? CommitPremises = null,
        bool? CommitTruthful = null, bool? OcrConfirmed = null,
        string? RegistrationForm = null, IReadOnlyList<MemberBody>? HouseholdMembers = null,
        string? EntryRoute = null, bool? LowIncomeDeclared = null);

    private static RegistrationBody Complete(string name) => new(
        "ITINERANT", name, null, Ward, "1990-01-01", "FEMALE", "Việt Nam", "CCCD", OwnerAddress,
        "Bán đồ ăn sáng", "5610", 5_000_000, 1, "2027-01-01", true,
        CurrentAddress: OwnerAddress,
        IdExpiryDate: DateTime.UtcNow.AddYears(10).ToString("yyyy-MM-dd"),
        CommitDataSharing: true, CommitEligibility: true, CommitTruthful: true, OcrConfirmed: true);

    /// <summary>A complete route B filing (SUBMITTED), identity papers on file.</summary>
    private async Task<long> FiledAsync(HttpClient vendor, string name)
    {
        var draft = await PostOkAsync(vendor, "/api/vendor/registrations", Complete(name));
        var id = draft.GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, OwnerIdNumber);
        (await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/submit", null))
            .GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        return id;
    }

    /// <summary>Received, reviewed by the specialist, approved by the leader: AWAITING_TAX_CODE.</summary>
    private async Task<long> ApprovedByLeaderAsync(HttpClient vendor, HttpClient leader, string name)
    {
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var id = await FiledAsync(vendor, name);
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" });
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" }))
            .GetProperty("status").GetString().Should().Be("AWAITING_TAX_CODE");
        return id;
    }

    private async Task<bool> ProcessTaxAsync(long id)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ITaxRegistrationProcessor>().ProcessAsync(id, CancellationToken.None);
    }

    private HttpClient Client(long userId, string role)
    {
        var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(userId, userId, role));
        return client;
    }

    private static JsonElement Unwrap(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data.Clone() : root.Clone();

    private static async Task<JsonElement> PostOkAsync(HttpClient client, string url, object? body)
    {
        using var response = body is null ? await client.PostAsync(url, null) : await client.PostAsJsonAsync(url, body);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{url}: {text}");
        return text.Length == 0 ? default : Unwrap(JsonDocument.Parse(text).RootElement);
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string url, object body)
    {
        using var response = await client.PostAsJsonAsync(url, body);
        return response.StatusCode;
    }

    /// <summary>Every character the PDF's ToUnicode maps name: what a reader (or pdftotext) gets back.</summary>
    private static HashSet<char> PdfUnicode(byte[] pdf)
    {
        var raw = Encoding.Latin1.GetString(pdf);
        var chars = new HashSet<char>();
        foreach (Match stream in Regex.Matches(raw, @"stream\r?\n"))
        {
            var start = stream.Index + stream.Length;
            var end = raw.IndexOf("endstream", start, StringComparison.Ordinal);
            if (end < 0)
            {
                continue;
            }

            string text;
            try
            {
                using var input = new MemoryStream(pdf, start, end - start);
                using var inflater = new ZLibStream(input, CompressionMode.Decompress);
                using var reader = new StreamReader(inflater, Encoding.Latin1);
                text = reader.ReadToEnd();
            }
            catch (InvalidDataException)
            {
                text = raw[start..end];
            }

            if (!text.Contains("beginbfrange", StringComparison.Ordinal) && !text.Contains("beginbfchar", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (Match hex in Regex.Matches(text, "<([0-9A-Fa-f]{4})>"))
            {
                chars.Add((char)Convert.ToInt32(hex.Groups[1].Value, 16));
            }
        }

        return chars;
    }

    private void AttachEvidence(long registrationId, params string[] types)
    {
        using var db = NewContext();
        var n = 0;
        foreach (var type in types)
        {
            db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = registrationId, evidence_type = type,
                file_url = $"/api/uploads/evidence/{VendorUser}/{registrationId:x16}{n++:x2}{new string('0', 14)}.jpg",
            });
        }

        db.SaveChanges();
    }

    private void SetOwnerIdNumber(long registrationId, string idNumber)
    {
        using var db = NewContext();
        db.BusinessRegistrations.Single(r => r.registration_id == registrationId).id_number = idNumber;
        db.SaveChanges();
    }

    private string Status(long registrationId)
    {
        using var db = NewContext();
        return db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == registrationId).registration_status;
    }

    private static void Seed(StreetBizDbContext db)
    {
        db.Roles.AddRange(
            new Role { role_code = "VENDOR", role_name = "Vendor" },
            new Role { role_code = "WARD_AUTHORITY", role_name = "Ward" });
        db.AdministrativeUnits.Add(new AdministrativeUnit { unit_id = Ward, unit_type = "WARD", unit_name = "Phường Một" });
        foreach (var (id, role, name) in new[]
                 {
                     (VendorUser, "VENDOR", OwnerName), (11L, "VENDOR", "Vendor 11"),
                     (Leader, "WARD_AUTHORITY", "Lê Văn Trưởng"), (Specialist, "WARD_AUTHORITY", "Phan Văn Đức"),
                     (Deputy, "WARD_AUTHORITY", "Trần Thị Phó"), (Desk, "WARD_AUTHORITY", "Hồ Thị Tiếp Nhận"),
                 })
        {
            db.UserAccounts.Add(new UserAccount
            {
                user_id = id, phone_number = $"09050000{id:00}", password_hash = "test-only", full_name = name,
                role_code = role, ward_unit_id = Ward, account_status = "ACTIVE",
                sanction_authority_title = id == Leader ? "Chủ tịch UBND Phường Một" : null,
            });
            db.UserSessions.Add(new UserSession
            {
                session_id = id, user_id = id, refresh_token_hash = BitConverter.GetBytes(id).Concat(new byte[24]).ToArray(),
                expires_at = DateTime.UtcNow.AddDays(1), created_at = DateTime.UtcNow,
            });
        }

        db.Vendors.AddRange(new Vendor { vendor_id = VendorUser, user_id = VendorUser }, new Vendor { vendor_id = 11, user_id = 11 });
        foreach (var (account, function) in new[]
                 {
                     (Leader, "RECEPTION"), (Leader, "APPROVER"), (Specialist, "SPECIALIST"),
                     (Deputy, "SPECIALIST"), (Deputy, "APPROVER"), (Desk, "RECEPTION"),
                 })
        {
            db.WardStaffFunctions.Add(new WardStaffFunction
            {
                account_id = account, function_code = function, assigned_by = Leader, assigned_at = DateTime.UtcNow,
            });
        }

        db.WardTaxOffices.Add(new WardTaxOffice
        {
            ward_unit_id = Ward, ward_unit_type = "WARD",
            tax_office_name = "Thuế thành phố Đà Nẵng (cơ quan thuế quản lý Phường Một)",
        });
        db.BusinessLineCatalog.Add(new BusinessLineCatalog
        {
            code = "5610", name = "Nhà hàng và các dịch vụ ăn uống phục vụ lưu động", is_food_related = true,
        });
        db.SaveChanges();
    }

    private static string Token(long userId, long sessionId, string role) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("StreetBiz", "StreetBiz",
            [new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()), new Claim("sid", sessionId.ToString()),
             new Claim("phone", $"09050000{userId:00}"), new Claim(ClaimTypes.Role, role)],
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(30),
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256)));

    private StreetBizDbContext NewContext() =>
        new SqliteContext(new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(connection).Options);

    public void Dispose()
    {
        host.Dispose();
        connection.Dispose();
    }

    /// <summary>Records every SMS the app would send; Bước 7 must send none.</summary>
    private sealed class RecordingSms : ISmsSender
    {
        public ConcurrentBag<string> Sent { get; } = [];

        public Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken)
        {
            Sent.Add(phoneNumber);
            return Task.CompletedTask;
        }
    }

    /// <summary>Files kept in memory, so the issued documents can be read back.</summary>
    private sealed class MemoryStorage : IFileStorage
    {
        private readonly ConcurrentDictionary<string, byte[]> files = new();

        public async Task SaveAsync(string relativePath, Stream content, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            files[relativePath] = buffer.ToArray();
        }

        public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken) =>
            Task.FromResult<Stream?>(files.TryGetValue(relativePath, out var bytes) ? new MemoryStream(bytes) : null);

        public Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken) =>
            Task.FromResult(files.ContainsKey(relativePath));

        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken)
        {
            files.TryRemove(relativePath, out _);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<StoredFile>> ListAsync(string folder, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredFile>>(files.Keys
                .Where(k => k.StartsWith(folder + "/", StringComparison.Ordinal))
                .Select(k => new StoredFile(k, DateTime.UtcNow)).ToList());
    }

    /// <summary>The EF model with the SQL Server-only defaults and computed columns translated for SQLite.</summary>
    private sealed class SqliteContext(DbContextOptions<StreetBizDbContext> options) : StreetBizDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
            {
                if (property.GetComputedColumnSql() is not null)
                {
                    property.SetComputedColumnSql(null);
                    property.ValueGenerated = ValueGenerated.Never;
                }

                if (property.GetDefaultValueSql() is { } sql)
                {
                    property.SetDefaultValueSql(sql.Contains("CONVERT([date]", StringComparison.OrdinalIgnoreCase)
                        ? "(date('now'))"
                        : sql.Contains("sysutcdatetime", StringComparison.OrdinalIgnoreCase)
                            ? "(strftime('%Y-%m-%d %H:%M:%f','now'))"
                            : null);
                }
            }
        }
    }
}
