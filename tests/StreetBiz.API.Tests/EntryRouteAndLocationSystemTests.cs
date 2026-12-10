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
/// System tests of Bước 2: the three entry routes from draft to the ward's decision, BR-06 (one live
/// file per account, one identification number in one live file), business locations decided by
/// the ward they lie in, and an adjacent-slot application made for a location. The real API,
/// handlers and repositories on an in-memory SQLite copy of the EF model; every request carries a
/// token backed by a real session row.
/// </summary>
public sealed class EntryRouteAndLocationSystemTests : IDisposable
{
    private const string Key = "test-only-signing-key-at-least-32-characters";
    private const int Ward = 1;
    private const int OtherWard = 2;
    private const long VendorUser = 10;
    private const long OtherVendorUser = 11;
    private const long Officer = 20;
    private const long OtherWardOfficer = 21;

    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly WebApplicationFactory<Program> host;

    public EntryRouteAndLocationSystemTests()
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
                // Entry routes and locations, not the vendor ladder (Bước 8 has its own system tests).
                ["VendorLevels:Enforce"] = "false",
            }));
            builder.ConfigureServices(services =>
            {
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
    }

    // ---------------------------------------------------------------- A. existing certificate

    [Fact]
    public async Task Route_A_an_existing_certificate_is_compared_and_confirmed_without_a_fee_or_a_new_certificate()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var officer = Client(Officer, "WARD_AUTHORITY");
        var body = Complete("Quán chè Cô Năm", "FIXED_STOREFRONT", "12 Lý Thường Kiệt, Phường Một, Đà Nẵng") with
        {
            EntryRoute = "EXISTING_CERTIFICATE",
            HouseholdBusinessCode = "40a8012345",
            ExistingCertificateIssuedOn = "2024-05-02",
            ExistingCertificateIssuer = "UBND Phường Một",
        };
        var id = (await CreateDraftAsync(vendor, body)).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK", "BUSINESS_CERTIFICATE");
        SetOwnerIdNumber(id, "048190000201");

        var filed = await SubmitAsync(vendor, id);
        filed.GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        filed.GetProperty("householdBusinessCode").GetString().Should().Be("40A8012345");

        await ApproveAsync(officer, id);

        using var db = NewContext();
        var stored = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
        stored.registration_status.Should().Be("APPROVED");
        stored.certificate_number.Should().BeNull("the household already holds its certificate");
        stored.fee_status.Should().BeNull("no fee for comparing an existing certificate");
        var view = Unwrap(await vendor.GetFromJsonAsync<JsonElement>($"/api/vendor/registrations/{id}"));
        view.GetProperty("registration").GetProperty("resultKind").GetString().Should().Be("Hộ kinh doanh");

        // An approved storefront household gets its head office as a business location.
        var locations = Unwrap(await vendor.GetFromJsonAsync<JsonElement>($"/api/vendor/registrations/{id}/locations"));
        var headOffice = locations.EnumerateArray().Should().ContainSingle().Subject;
        headOffice.GetProperty("isHeadOffice").GetBoolean().Should().BeTrue();
        headOffice.GetProperty("status").GetString().Should().Be("ACTIVE");
    }

    [Fact]
    public async Task Route_A_without_the_certificate_details_is_a_400_HKD16()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        Enforce();
        var body = Complete("Bánh căn Bà Bảy") with { EntryRoute = "EXISTING_CERTIFICATE" };
        var id = (await CreateDraftAsync(vendor, body)).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK", "BUSINESS_CERTIFICATE");
        SetOwnerIdNumber(id, "048190000202");

        using var response = await vendor.PostAsync($"/api/vendor/registrations/{id}/submit", null);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        text.Should().Contain("HKD-16");
        Status(id).Should().Be("DRAFT");
    }

    // ---------------------------------------------------------------- B. new registration

    [Fact]
    public async Task Route_A_without_the_certificate_photo_is_refused_naming_the_missing_paper()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        var body = Complete("Bánh lọc Cô Tám") with
        {
            EntryRoute = "EXISTING_CERTIFICATE", HouseholdBusinessCode = "40A8012346",
            ExistingCertificateIssuedOn = "2024-05-02", ExistingCertificateIssuer = "UBND Phường Một",
        };
        var id = (await CreateDraftAsync(vendor, body)).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, "048190000207");

        using var response = await vendor.PostAsync($"/api/vendor/registrations/{id}/submit", null);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Giấy chứng nhận đăng ký hộ kinh doanh");
        Status(id).Should().Be("DRAFT");
    }

    [Fact]
    public async Task Route_B_the_full_procedure_takes_the_fee_and_issues_a_simulated_certificate()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var officer = Client(Officer, "WARD_AUTHORITY");
        Enforce();
        var id = (await CreateDraftAsync(vendor, Complete("Bánh mì Cô Sáu"))).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, "048190000203");

        (await SubmitAsync(vendor, id)).GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        await PostOkAsync(officer, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        await ApproveAsync(officer, id);
        // Bước 6: the approval waits for the household business code from the (simulated) tax gateway.
        Status(id).Should().Be("AWAITING_TAX_CODE");
        using (var scope = host.Services.CreateScope())
        {
            (await scope.ServiceProvider.GetRequiredService<StreetBiz.Application.Features.TaxRegistration.ITaxRegistrationProcessor>()
                .ProcessAsync(id, CancellationToken.None)).Should().BeTrue();
        }

        using var db = NewContext();
        var stored = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
        stored.registration_status.Should().Be("APPROVED");
        stored.household_business_code.Should().StartWith("SIM");
        stored.certificate_number.Should().NotBeNullOrEmpty();
        db.RegistrationIdentityClaims.AsNoTracking().Single(c => c.id_number == "048190000203").registration_id.Should().Be(id);
    }

    // ---------------------------------------------------------------- C. exempt itinerant seller

    [Fact]
    public async Task Route_C_a_low_income_street_seller_gets_a_sellers_file_not_a_household_business()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var officer = Client(Officer, "WARD_AUTHORITY");
        Enforce();
        var body = Exempt("Gánh bún Dì Tư");
        var draft = await CreateDraftAsync(vendor, body);
        var id = draft.GetProperty("registrationId").GetInt64();
        draft.GetProperty("displayName").GetString().Should().NotStartWith("HỘ KINH DOANH");
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, "048190000204");

        (await SubmitAsync(vendor, id)).GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        await ApproveAsync(officer, id);

        using var db = NewContext();
        var stored = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
        stored.registration_status.Should().Be("APPROVED");
        stored.certificate_number.Should().BeNull("an exempt seller is not a household business");
        stored.household_business_code.Should().BeNull();
        stored.low_income_declared_at.Should().NotBeNull();
        var view = Unwrap(await vendor.GetFromJsonAsync<JsonElement>($"/api/vendor/registrations/{id}"));
        view.GetProperty("registration").GetProperty("resultKind").GetString().Should().Be("Hồ sơ người bán");
        // A seller's file has no business locations to add.
        using var add = await vendor.PostAsJsonAsync($"/api/vendor/registrations/{id}/locations",
            new { address = "5 Lê Lợi, Phường Một, Đà Nẵng", wardUnitId = Ward });
        add.StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Route_C_with_a_conditional_line_is_refused_HKD18_and_points_to_route_B()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        Enforce();
        var body = Exempt("Xe thuốc lá Út") with
        {
            BusinessLines = [new LineBody("4724", "Bán thuốc lá", true)],
            BusinessLineCode = "4724",
        };
        var id = (await CreateDraftAsync(vendor, body)).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, "048190000205");

        using var response = await vendor.PostAsync($"/api/vendor/registrations/{id}/submit", null);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        text.Should().Contain("HKD-18");
    }

    [Fact]
    public async Task Route_C_is_only_for_an_itinerant_seller_HKD17()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        var body = Exempt("Quán cơm Bà Hai") with
        {
            VendorType = "FIXED_STOREFRONT",
            DeclaredAddress = "8 Lê Lợi, Phường Một, Đà Nẵng",
        };

        using var response = await vendor.PostAsJsonAsync("/api/vendor/registrations", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("HKD-17");
    }

    // ---------------------------------------------------------------- BR-06

    [Fact]
    public async Task An_account_with_a_live_file_cannot_open_a_second_one_HKD03()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        await CreateDraftAsync(vendor, Complete("Bánh tráng Cô Ba"));

        using var response = await vendor.PostAsJsonAsync("/api/vendor/registrations", Complete("Bánh tráng Cô Ba 2"));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("HKD-03");
    }

    [Fact]
    public async Task A_person_already_in_another_accounts_live_file_cannot_file_again_HKD03()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var other = Client(OtherVendorUser, "VENDOR");
        var first = (await CreateDraftAsync(vendor, Complete("Chè Cô Mười"))).GetProperty("registrationId").GetInt64();
        AttachEvidence(first, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(first, "048190000206");
        await SubmitAsync(vendor, first);

        var second = (await CreateDraftAsync(other, Complete("Chè Cô Mười Một"))).GetProperty("registrationId").GetInt64();
        AttachEvidence(second, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK", OtherVendorUser);
        SetOwnerIdNumber(second, "048190000206");

        using var response = await other.PostAsync($"/api/vendor/registrations/{second}/submit", null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("HKD-03");
        Status(second).Should().Be("DRAFT");
    }

    // ---------------------------------------------------------------- business locations + adjacent slot

    [Fact]
    public async Task A_second_point_of_sale_in_another_ward_is_decided_by_that_ward_and_takes_an_adjacent_slot()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        var id = ApprovedStorefront();

        using var add = await vendor.PostAsJsonAsync($"/api/vendor/registrations/{id}/locations",
            new { address = "77 Hàm Nghi, Phường Hai, Đà Nẵng", wardUnitId = OtherWard, latitude = 16.061700m, longitude = 108.210800m });
        var addText = await add.Content.ReadAsStringAsync();
        add.StatusCode.Should().Be(HttpStatusCode.OK, addText);
        var location = Unwrap(JsonDocument.Parse(addText).RootElement);
        location.GetProperty("status").GetString().Should().Be("PENDING");
        var locationId = location.GetProperty("locationId").GetInt64();

        // The registration's own ward does not decide it; the ward the place lies in does.
        using (var ownWard = Client(Officer, "WARD_AUTHORITY"))
        {
            Unwrap(await ownWard.GetFromJsonAsync<JsonElement>("/api/ward/locations")).EnumerateArray().Should().BeEmpty();
            using var wrongWard = await ownWard.PostAsJsonAsync($"/api/ward/locations/{locationId}/approve", new { reason = "ok" });
            wrongWard.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using var otherWard = Client(OtherWardOfficer, "WARD_AUTHORITY");
        Unwrap(await otherWard.GetFromJsonAsync<JsonElement>("/api/ward/locations")).EnumerateArray()
            .Should().ContainSingle(l => l.GetProperty("locationId").GetInt64() == locationId);
        using (var approve = await otherWard.PostAsJsonAsync($"/api/ward/locations/{locationId}/approve", new { reason = "Đủ điều kiện." }))
        {
            approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());
        }

        using (var again = await otherWard.PostAsJsonAsync($"/api/ward/locations/{locationId}/approve", new { reason = "x" }))
        {
            again.StatusCode.Should().Be(HttpStatusCode.Conflict, "a location is decided once");
        }

        // An adjacent slot next to that place (about 15 m away), applied for by location.
        using var apply = await vendor.PostAsJsonAsync("/api/vendor/rental-applications/adjacent",
            new { registrationId = id, slotId = 2, requestedTermDays = 30, locationId });
        var applyText = await apply.Content.ReadAsStringAsync();
        apply.StatusCode.Should().Be(HttpStatusCode.OK, applyText);

        using var db = NewContext();
        var application = db.RentalApplications.AsNoTracking().Single(a => a.registration_id == id);
        application.application_method.Should().Be("AUTO_ADJACENT");
        application.location_id.Should().Be(locationId);
    }

    [Fact]
    public async Task An_adjacent_application_for_a_location_not_yet_approved_is_refused()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        var id = ApprovedStorefront();
        using var add = await vendor.PostAsJsonAsync($"/api/vendor/registrations/{id}/locations",
            new { address = "77 Hàm Nghi, Phường Hai, Đà Nẵng", wardUnitId = OtherWard, latitude = 16.061700m, longitude = 108.210800m });
        var locationId = Unwrap(JsonDocument.Parse(await add.Content.ReadAsStringAsync()).RootElement).GetProperty("locationId").GetInt64();

        using var apply = await vendor.PostAsJsonAsync("/api/vendor/rental-applications/adjacent",
            new { registrationId = id, slotId = 2, requestedTermDays = 30, locationId });

        apply.StatusCode.Should().NotBe(HttpStatusCode.OK);
        using var db = NewContext();
        db.RentalApplications.AsNoTracking().Any(a => a.registration_id == id).Should().BeFalse();
    }

    // ---------------------------------------------------------------- helpers

    private sealed record LineBody(string? LineCode, string LineName, bool IsMain);

    private sealed record RegistrationBody(
        string VendorType, string DisplayName, string? DeclaredAddress, int WardUnitId,
        string OwnerDateOfBirth, string OwnerGender, string OwnerNationality, string IdType, string PermanentAddress,
        string BusinessLine, string BusinessLineCode, decimal? CapitalAmount, int? LaborCount, string? PlannedStartDate,
        bool FoodSafetyCommitment,
        string? CurrentAddress = null, string? IdExpiryDate = null,
        bool? CommitDataSharing = null, bool? CommitEligibility = null, bool? CommitPremises = null,
        bool? CommitTruthful = null, bool? OcrConfirmed = null,
        IReadOnlyList<LineBody>? BusinessLines = null,
        string? EntryRoute = null, string? HouseholdBusinessCode = null, string? ExistingCertificateIssuedOn = null,
        string? ExistingCertificateIssuer = null, bool? LowIncomeDeclared = null);

    private static RegistrationBody Complete(string name, string vendorType = "ITINERANT", string? address = null) => new(
        vendorType, name, address, Ward, "1990-01-01", "FEMALE", "Việt Nam", "CCCD", "9 Trần Phú, Phường Một, Đà Nẵng",
        "Bán đồ ăn sáng", "5610", 5_000_000, 1, "2027-01-01", true,
        CurrentAddress: "9 Trần Phú, Phường Một, Đà Nẵng",
        IdExpiryDate: DateTime.UtcNow.AddYears(10).ToString("yyyy-MM-dd"),
        CommitDataSharing: true, CommitEligibility: true, CommitPremises: address is null ? null : true,
        CommitTruthful: true, OcrConfirmed: true);

    /// <summary>Route C asks only for identity, the line and the food-safety commitment.</summary>
    private static RegistrationBody Exempt(string name) => new(
        "ITINERANT", name, null, Ward, "1965-03-01", "FEMALE", "Việt Nam", "CCCD", "9 Trần Phú, Phường Một, Đà Nẵng",
        "Bán bún gánh", "5610", null, null, null, true,
        CurrentAddress: "9 Trần Phú, Phường Một, Đà Nẵng",
        IdExpiryDate: DateTime.UtcNow.AddYears(10).ToString("yyyy-MM-dd"),
        OcrConfirmed: true, EntryRoute: "EXEMPT_ITINERANT", LowIncomeDeclared: true);

    private HttpClient Client(long userId, string role)
    {
        var client = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(userId, userId, role));
        return client;
    }

    private static JsonElement Unwrap(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data.Clone() : root.Clone();

    private static async Task<JsonElement> CreateDraftAsync(HttpClient client, RegistrationBody body)
    {
        using var response = await client.PostAsJsonAsync("/api/vendor/registrations", body);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return Unwrap(JsonDocument.Parse(text).RootElement);
    }

    private static async Task<JsonElement> SubmitAsync(HttpClient client, long id)
    {
        using var response = await client.PostAsync($"/api/vendor/registrations/{id}/submit", null);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return Unwrap(JsonDocument.Parse(text).RootElement);
    }

    private static async Task PostOkAsync(HttpClient client, string url, object body)
    {
        using var response = await client.PostAsJsonAsync(url, body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task ApproveAsync(HttpClient officer, long id)
    {
        await PostOkAsync(officer, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        await PostOkAsync(officer, $"/api/ward/enrollments/{id}/decision",
            new { decision = "APPROVE", reason = "Đạt yêu cầu.", expectedStatus = "SUBMITTED" });
    }

    private void Enforce()
    {
        using var db = NewContext();
        db.WardRegistrationPolicies.Add(new WardRegistrationPolicy { ward_unit_id = Ward, enforce_form68 = true });
        db.SaveChanges();
    }

    private void AttachEvidence(long registrationId, params string[] types) => AttachEvidence(registrationId, types, VendorUser);

    private void AttachEvidence(long registrationId, string a, string b, long owner) => AttachEvidence(registrationId, [a, b], owner);

    private void AttachEvidence(long registrationId, string[] types, long owner)
    {
        using var db = NewContext();
        var n = 0;
        foreach (var type in types)
        {
            db.RegistrationEvidences.Add(new RegistrationEvidence
            {
                registration_id = registrationId, evidence_type = type,
                file_url = $"/api/uploads/evidence/{owner}/{registrationId:x16}{n++:x2}{new string('0', 14)}.jpg",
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

    /// <summary>An approved storefront household of the vendor, as a ward approval leaves it.</summary>
    private long ApprovedStorefront()
    {
        using var db = NewContext();
        var registration = new BusinessRegistration
        {
            vendor_id = VendorUser, ward_unit_id = Ward, vendor_type = "FIXED_STOREFRONT", display_name = "HỘ KINH DOANH QUÁN BÚN CÔ LAN",
            declared_address = "1 Lê Lợi, Phường Một, Đà Nẵng", address_latitude = 16.070000m, address_longitude = 108.220000m,
            registration_status = "APPROVED", reviewed_at = DateTime.UtcNow,
        };
        db.BusinessRegistrations.Add(registration);
        db.SaveChanges();
        db.BusinessLocations.Add(new BusinessLocation
        {
            registration_id = registration.registration_id, address = registration.declared_address, ward_unit_id = Ward,
            latitude = 16.070000m, longitude = 108.220000m, location_status = "ACTIVE", is_head_office = true,
        });
        db.SaveChanges();
        return registration.registration_id;
    }

    private static void Seed(StreetBizDbContext db)
    {
        db.Roles.AddRange(
            new Role { role_code = "VENDOR", role_name = "Vendor" },
            new Role { role_code = "WARD_AUTHORITY", role_name = "Ward" });
        db.AdministrativeUnits.AddRange(
            new AdministrativeUnit { unit_id = Ward, unit_type = "WARD", unit_name = "Phường Một" },
            new AdministrativeUnit { unit_id = OtherWard, unit_type = "WARD", unit_name = "Phường Hai" });
        foreach (var (id, role, ward) in new[]
                 {
                     (VendorUser, "VENDOR", Ward), (OtherVendorUser, "VENDOR", Ward),
                     (Officer, "WARD_AUTHORITY", Ward), (OtherWardOfficer, "WARD_AUTHORITY", OtherWard),
                 })
        {
            db.UserAccounts.Add(new UserAccount
            {
                user_id = id, phone_number = $"09050000{id:00}", password_hash = "test-only", full_name = $"User {id}",
                role_code = role, ward_unit_id = ward, account_status = "ACTIVE",
            });
            db.UserSessions.Add(new UserSession
            {
                session_id = id, user_id = id, refresh_token_hash = BitConverter.GetBytes(id).Concat(new byte[24]).ToArray(),
                expires_at = DateTime.UtcNow.AddDays(1), created_at = DateTime.UtcNow,
            });
        }

        db.Vendors.AddRange(new Vendor { vendor_id = VendorUser, user_id = VendorUser }, new Vendor { vendor_id = OtherVendorUser, user_id = OtherVendorUser });
        db.WardTaxOffices.Add(new WardTaxOffice { ward_unit_id = Ward, ward_unit_type = "WARD", tax_office_name = "Thuế thành phố Đà Nẵng" });
        db.BusinessLineCatalog.AddRange(
            new BusinessLineCatalog { code = "5610", name = "Nhà hàng và các dịch vụ ăn uống phục vụ lưu động", is_food_related = true },
            new BusinessLineCatalog { code = "4724", name = "Bán lẻ sản phẩm thuốc lá, thuốc lào trong các cửa hàng chuyên doanh", is_conditional = true });
        // One open slot on Hàm Nghi in the other ward, ~15 m from the place added there.
        db.PricingZones.Add(new PricingZone
        {
            zone_id = 1, ward_unit_id = OtherWard, ward_unit_type = "WARD", zone_name = "Hàm Nghi", price_per_day = 30000, created_by = OtherWardOfficer,
            price_display_unit = "DAY", rental_mode = "STANDARD",
        });
        db.SidewalkSlots.AddRange(
            new SidewalkSlot { slot_id = 1, zone_id = 1, slot_code = "HN-01", latitude = 16.050000m, longitude = 108.200000m, slot_status = "AVAILABLE", source = "WARD_DEFINED", width_meters = 2m, length_meters = 3m },
            new SidewalkSlot { slot_id = 2, zone_id = 1, slot_code = "HN-02", latitude = 16.061800m, longitude = 108.210850m, slot_status = "AVAILABLE", source = "WARD_DEFINED", width_meters = 2m, length_meters = 3m });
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
