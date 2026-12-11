using FluentAssertions;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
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
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.API.Tests;

/// <summary>
/// System tests of the Mẫu số 1 registration rules (HKD-xx): the real API, the real handlers and
/// repositories, on an in-memory SQLite copy of the EF model. Signs in with a real session row,
/// so the token goes through the same session check as in production.
/// </summary>
public sealed class HouseholdRegistrationSystemTests : IDisposable
{
    private const string Key = "test-only-signing-key-at-least-32-characters";
    private const int Ward = 1;
    private const long VendorUser = 10;
    private const long OtherVendorUser = 11;
    private const long Session = 1;

    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly WebApplicationFactory<Program> host;
    private readonly HttpClient client;

    public HouseholdRegistrationSystemTests()
    {
        connection.Open();
        using (var db = NewContext())
        {
            db.Database.EnsureCreated();
            Seed(db);
        }

        host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            // Read by Program before the configuration callbacks below run.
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
                // The database is the SQLite copy; the app's background sweepers stay off.
                services.RemoveAll<DbContextOptions<StreetBizDbContext>>();
                services.RemoveAll<StreetBizDbContext>();
                services.AddScoped<StreetBizDbContext>(_ => NewContext());
                foreach (var hosted in services.Where(d => d.ServiceType == typeof(IHostedService)
                             && (d.ImplementationType?.Namespace?.StartsWith("StreetBiz", StringComparison.Ordinal) ?? false))
                         .ToList())
                {
                    services.Remove(hosted);
                }
            });
        });
        client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(VendorUser, Session));
    }

    // ---------------------------------------------------------------- business-line picker

    [Fact]
    public async Task The_business_line_picker_is_public_and_ignores_accents()
    {
        using var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") });

        var byName = await anonymous.GetFromJsonAsync<JsonElement>("/api/business-lines?query=an uong");
        var byCode = await anonymous.GetFromJsonAsync<JsonElement>("/api/business-lines?query=4724");

        byName.EnumerateArray().Select(l => l.GetProperty("code").GetString()).Should().Contain("5610");
        byCode.EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("isConditional").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task The_business_line_picker_finds_a_line_by_an_everyday_word_and_returns_its_examples()
    {
        using var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") });

        // "tra da" is nowhere in "Dịch vụ phục vụ đồ uống": only the keywords find it, accents ignored.
        var byKeyword = await anonymous.GetFromJsonAsync<JsonElement>("/api/business-lines?query=tra da");
        var all = await anonymous.GetFromJsonAsync<JsonElement>("/api/business-lines");

        var line = byKeyword.EnumerateArray().Should().ContainSingle().Subject;
        line.GetProperty("code").GetString().Should().Be("5630");
        line.GetProperty("keywords").GetString().Should().Contain("cà phê");
        // An empty query lists the whole catalogue, so the picker can open on a tap.
        all.EnumerateArray().Select(l => l.GetProperty("code").GetString())
            .Should().BeEquivalentTo(["4724", "5610", "5630"]);
    }

    // ---------------------------------------------------------------- saving a draft

    [Fact]
    public async Task A_draft_gets_the_household_prefix_and_its_old_style_line_becomes_the_main_line()
    {
        var draft = await CreateDraftAsync(LegacyDraft("Bún bò cô Ba"));

        // The shop keeps its name; the official Mẫu số 1 name is derived beside it.
        draft.GetProperty("displayName").GetString().Should().Be("Bún bò cô Ba");
        draft.GetProperty("householdBusinessName").GetString().Should().Be("HỘ KINH DOANH BÚN BÒ CÔ BA");
        draft.GetProperty("registrationStatus").GetString().Should().Be("DRAFT");
        var line = draft.GetProperty("businessLines").EnumerateArray().Should().ContainSingle().Subject;
        line.GetProperty("lineCode").GetString().Should().Be("5610");
        line.GetProperty("isMain").GetBoolean().Should().BeTrue();
        draft.GetProperty("noFixedLocation").GetBoolean().Should().BeTrue("an itinerant household never trades at its address");
        draft.GetProperty("capitalAmountInWords").GetString().Should().Be("Năm triệu đồng");
    }

    [Fact]
    public async Task A_draft_with_an_unknown_line_code_is_a_400_HKD06_not_a_foreign_key_500()
    {
        var body = Complete("Bánh căn") with
        {
            BusinessLines = [new LineBody("9999", "Không có thật", true)],
        };

        using var response = await client.PostAsJsonAsync("/api/vendor/registrations", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("HKD-06");
    }

    // ---------------------------------------------------------------- filing, rules enforced

    [Fact]
    public async Task Filing_an_incomplete_form_lists_every_HKD_finding_at_once()
    {
        Enforce();
        var draft = await CreateDraftAsync(LegacyDraft("Xe chè Bé Na", vendorType: "FIXED_STOREFRONT",
            address: "12 Lý Thường Kiệt, Quận Hải Châu, Đà Nẵng"));
        var id = draft.GetProperty("registrationId").GetInt64();
        AttachIdentityCards(id, withOcr: true);

        using var response = await client.PostAsync($"/api/vendor/registrations/{id}/submit", null);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        foreach (var code in new[] { "HKD-01", "HKD-02", "HKD-05", "HKD-13", "HKD-15" })
        {
            text.Should().Contain(code);
        }
        Status(id).Should().Be("DRAFT");
    }

    [Fact]
    public async Task A_complete_form_is_filed_and_a_conditional_line_only_warns_HKD07()
    {
        Enforce();
        var body = Complete("Tạp hóa Cô Hai") with
        {
            BusinessLines = [new LineBody("5610", "Bán bánh mì", true), new LineBody("4724", "Bán thuốc lá", false)],
        };
        var draft = await CreateDraftAsync(body);
        var id = draft.GetProperty("registrationId").GetInt64();
        AttachIdentityCards(id, withOcr: true);
        SetOwnerIdNumber(id, "048190000123");

        using var response = await client.PostAsync($"/api/vendor/registrations/{id}/submit", null);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var data = JsonDocument.Parse(text).RootElement.GetProperty("data");
        data.GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        data.GetProperty("notices").EnumerateArray().Select(n => n.GetProperty("code").GetString())
            .Should().Equal("HKD-07");
    }

    [Fact]
    public async Task A_name_already_used_in_the_ward_blocks_the_filing_HKD04()
    {
        Enforce();
        using (var db = NewContext())
        {
            db.BusinessRegistrations.Add(new BusinessRegistration
            {
                vendor_id = OtherVendorUser, ward_unit_id = Ward, vendor_type = "ITINERANT", no_fixed_location = true,
                display_name = "HỘ KINH DOANH BÁNH XÈO BÀ BA", registration_status = "APPROVED",
            });
            db.SaveChanges();
        }

        var draft = await CreateDraftAsync(Complete("banh xeo ba ba"));
        var id = draft.GetProperty("registrationId").GetInt64();
        AttachIdentityCards(id, withOcr: false);
        SetOwnerIdNumber(id, "048190000124");

        using var response = await client.PostAsync($"/api/vendor/registrations/{id}/submit", null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("HKD-04");
    }

    [Fact]
    public async Task A_household_form_needs_two_members_and_one_head_HKD09()
    {
        Enforce();
        var body = Complete("Cơm nhà Út") with
        {
            RegistrationForm = "HOUSEHOLD",
            HouseholdMembers = [new MemberBody("Lê Văn Út", "048190000125", "Chủ hộ", IsOwner: true)],
        };
        var draft = await CreateDraftAsync(body);
        var id = draft.GetProperty("registrationId").GetInt64();
        AttachIdentityCards(id, withOcr: false);
        SetOwnerIdNumber(id, "048190000125");

        using var response = await client.PostAsync($"/api/vendor/registrations/{id}/submit", null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("HKD-09");
    }

    // ---------------------------------------------------------------- filing, rules not yet enforced

    [Fact]
    public async Task Where_the_ward_does_not_enforce_them_the_HKD_findings_come_back_as_warnings()
    {
        var draft = await CreateDraftAsync(LegacyDraft("Gánh xôi Bà Tư"));
        var id = draft.GetProperty("registrationId").GetInt64();
        AttachIdentityCards(id, withOcr: false);

        using var response = await client.PostAsync($"/api/vendor/registrations/{id}/submit", null);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var codes = JsonDocument.Parse(text).RootElement.GetProperty("data").GetProperty("notices")
            .EnumerateArray().Select(n => n.GetProperty("code").GetString()).ToList();
        codes.Should().Contain(["HKD-02", "HKD-13", "HKD-15"]);
        Status(id).Should().Be("SUBMITTED");
    }

    // ---------------------------------------------------------------- helpers

    private sealed record LineBody(string? LineCode, string LineName, bool IsMain);

    private sealed record MemberBody(string FullName, string? IdNumber, string? RelationshipToOwner, bool IsOwner);

    private sealed record RegistrationBody(
        string VendorType, string DisplayName, string? DeclaredAddress, int WardUnitId,
        string OwnerDateOfBirth, string OwnerGender, string OwnerNationality, string IdType, string PermanentAddress,
        string BusinessLine, string BusinessLineCode, decimal CapitalAmount, int LaborCount, string PlannedStartDate,
        bool FoodSafetyCommitment,
        string? RegistrationForm = null, string? CurrentAddress = null, string? IdExpiryDate = null,
        bool? CommitDataSharing = null, bool? CommitEligibility = null, bool? CommitPremises = null,
        bool? CommitTruthful = null, bool? OcrConfirmed = null,
        IReadOnlyList<LineBody>? BusinessLines = null, IReadOnlyList<MemberBody>? HouseholdMembers = null);

    /// <summary>What the current web wizard sends: none of the Mẫu số 1 additions.</summary>
    private static RegistrationBody LegacyDraft(string name, string vendorType = "ITINERANT", string? address = null) => new(
        vendorType, name, address, Ward, "1990-01-01", "FEMALE", "Việt Nam", "CCCD",
        "9 Trần Phú, Phường Một, Đà Nẵng", "Bán đồ ăn sáng", "5610", 5_000_000, 1, "2027-01-01", true);

    private static RegistrationBody Complete(string name) => LegacyDraft(name) with
    {
        CurrentAddress = "9 Trần Phú, Phường Một, Đà Nẵng",
        IdExpiryDate = DateTime.UtcNow.AddYears(10).ToString("yyyy-MM-dd"),
        CommitDataSharing = true,
        CommitEligibility = true,
        CommitTruthful = true,
        OcrConfirmed = true,
    };

    private async Task<JsonElement> CreateDraftAsync(RegistrationBody body)
    {
        using var response = await client.PostAsJsonAsync("/api/vendor/registrations", body);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("data").Clone();
    }

    private void Enforce()
    {
        using var db = NewContext();
        db.WardRegistrationPolicies.Add(new WardRegistrationPolicy { ward_unit_id = Ward, enforce_form68 = true });
        db.SaveChanges();
    }

    /// <summary>Both CCCD sides on file, as the wizard's upload step leaves them (BR-07).</summary>
    private void AttachIdentityCards(long registrationId, bool withOcr)
    {
        using var db = NewContext();
        foreach (var (type, name) in new[] { ("IDENTITY_DOCUMENT", "a"), ("IDENTITY_DOCUMENT_BACK", "b") })
        {
            db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = registrationId, evidence_type = type,
                file_url = $"/api/uploads/evidence/{VendorUser}/{registrationId:x16}{name}{new string('0', 15)}.jpg",
                ocr_extracted_data = withOcr ? "{\"idNumber\":\"048190000123\"}" : null,
            });
        }
        db.SaveChanges();
    }

    /// <summary>The owner's number comes from the eKYC scan, never from the form.</summary>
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
        db.Roles.AddRange(new Role { role_code = "VENDOR", role_name = "Vendor" });
        db.AdministrativeUnits.Add(new AdministrativeUnit { unit_id = Ward, unit_type = "WARD", unit_name = "Phường Một" });
        foreach (var id in new[] { VendorUser, OtherVendorUser })
        {
            db.UserAccounts.Add(new UserAccount
            {
                user_id = id, phone_number = $"09050000{id:00}", password_hash = "test-only", full_name = $"Vendor {id}",
                role_code = "VENDOR", ward_unit_id = Ward, account_status = "ACTIVE",
            });
            db.Vendors.Add(new Vendor { vendor_id = id, user_id = id });
        }
        db.UserSessions.Add(new UserSession
        {
            session_id = Session, user_id = VendorUser, refresh_token_hash = new byte[32],
            expires_at = DateTime.UtcNow.AddDays(1), created_at = DateTime.UtcNow,
        });
        db.BusinessLineCatalog.AddRange(
            new BusinessLineCatalog { code = "5610", name = "Nhà hàng và các dịch vụ ăn uống phục vụ lưu động", is_food_related = true },
            new BusinessLineCatalog { code = "4724", name = "Bán lẻ sản phẩm thuốc lá, thuốc lào trong các cửa hàng chuyên doanh", is_conditional = true },
            new BusinessLineCatalog
            {
                code = "5630", name = "Dịch vụ phục vụ đồ uống", is_food_related = true,
                keywords = "trà đá, cà phê, nước mía, sinh tố",
            });
        db.SaveChanges();
    }

    private static string Token(long userId, long sessionId) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("StreetBiz", "StreetBiz",
            [new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()), new Claim("sid", sessionId.ToString()),
             new Claim("phone", $"09050000{userId:00}"), new Claim(ClaimTypes.Role, "VENDOR")],
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(30),
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256)));

    private StreetBizDbContext NewContext() =>
        new SqliteContext(new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(connection).Options);

    public void Dispose()
    {
        client.Dispose();
        host.Dispose();
        connection.Dispose();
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
