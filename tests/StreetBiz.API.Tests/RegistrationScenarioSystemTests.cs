using FluentAssertions;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace StreetBiz.API.Tests;

/// <summary>
/// Bước 11: the five end-to-end scenarios, each through the real API on its own database. They use
/// the same host, accounts and helpers as the step tests:
/// <list type="number">
/// <item>An individual's fixed shop on route B (đăng ký mới) is APPROVED and reaches level 3.</item>
/// <item>A household of three members files with the members' meeting minutes.</item>
/// <item>A low-income street seller, exempt from registration (route C), is confirmed without a certificate.</item>
/// <item>A file is sent back for supplements twice, then approved.</item>
/// <item>One person in two households is stopped (BR-06, HKD-03).</item>
/// </list>
/// </summary>
public sealed partial class RegistrationWorkflowSystemTests
{
    private const string ShopAddress = "12 Lê Lợi, Phường Một, Đà Nẵng";

    [Fact]
    public async Task Scenario1_an_individuals_fixed_shop_on_route_B_is_approved_and_reaches_level_3()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var body = Complete("Cơm gà Cô Lan") with
        {
            VendorType = "FIXED_STOREFRONT", DeclaredAddress = ShopAddress, CommitPremises = true,
        };

        var id = await FileAsync(vendor, body);
        Entry(id).Should().Be("NEW_REGISTRATION");
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" });
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" }))
            .GetProperty("status").GetString().Should().Be("AWAITING_TAX_CODE");
        (await ProcessTaxAsync(id)).Should().BeTrue();

        Status(id).Should().Be("APPROVED");
        using (var db = NewContext())
        {
            var stored = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
            stored.vendor_type.Should().Be("FIXED_STOREFRONT");
            stored.household_business_code.Should().MatchRegex("^SIM[0-9]{10}$");
            stored.food_safety_mode.Should().Be("COMMITMENT");
            // The shop's address becomes the household's head office (Bước 2).
            db.BusinessLocations.AsNoTracking().Should().ContainSingle(l => l.registration_id == id && l.is_head_office)
                .Which.address.Should().Be(ShopAddress);
        }

        var level = await LevelAsync(vendor);
        level.GetProperty("currentLevel").GetInt32().Should().Be(3);
        level.GetProperty("nextMissing").EnumerateArray().Select(m => m.GetProperty("code").GetString())
            .Should().BeEquivalentTo(["SITE_INSPECTION_PASSED", "PUBLIC_NOTICE_CLEARED"]);
    }

    [Fact]
    public async Task Scenario2_a_household_of_three_members_files_with_the_meeting_minutes_and_is_approved()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var body = Complete("Bún bò Nhà Bảy") with
        {
            RegistrationForm = "HOUSEHOLD",
            HouseholdMembers =
            [
                new MemberBody(OwnerName, null, null, true),
                new MemberBody("Nguyễn Văn Bình", "048190000302", "Chồng", false),
                new MemberBody("Nguyễn Thị Cúc", "048190000303", "Con", false),
            ],
        };
        var id = (await PostOkAsync(vendor, "/api/vendor/registrations", body)).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK", "HOUSEHOLD_MEMBER_ID", "HOUSEHOLD_MEMBER_ID");
        SetOwnerIdNumber(id, OwnerIdNumber);

        // Without the minutes (or the authorisation) the filing stops at HKD-10.
        (await SubmitTextAsync(vendor, id)).Should().Contain("HKD-10");
        AttachEvidence(id, "HOUSEHOLD_MEETING_MINUTES");
        (await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/submit", null))
            .GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");

        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu CCCD của ba thành viên." });
        // The specialist checks the minutes against the members (HKD-10, recorded in the timeline).
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/authorization-check",
            new { allMembersSigned = true, notarized = true, note = "Biên bản họp có chữ ký đủ ba thành viên." });
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" });
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        var decided = await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" });
        decided.GetProperty("timeline").EnumerateArray().Select(t => t.GetProperty("step").GetString())
            .Should().Contain("AUTHORIZATION");
        (await ProcessTaxAsync(id)).Should().BeTrue();

        Status(id).Should().Be("APPROVED");
        using var db = NewContext();
        db.BusinessRegistrationHouseholdMembers.AsNoTracking().Count(m => m.registration_id == id).Should().Be(3);
        // The three numbers are now held by this one live household (BR-06 lock).
        db.RegistrationIdentityClaims.AsNoTracking().Where(c => c.registration_id == id).Select(c => c.id_number).ToList()
            .Should().BeEquivalentTo([OwnerIdNumber, "048190000302", "048190000303"]);
    }

    [Fact]
    public async Task Scenario3_a_low_income_street_seller_on_route_C_is_confirmed_without_a_certificate()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var body = Complete("Gánh chè Cô Tư") with { EntryRoute = "EXEMPT_ITINERANT", LowIncomeDeclared = true };

        var id = await FileAsync(vendor, body);
        Entry(id).Should().Be("EXEMPT_ITINERANT");
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Thuộc diện không phải đăng ký hộ kinh doanh.", expectedStatus = "UNDER_REVIEW" });
        // A seller outside registration pays no registration fee.
        (await PostAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true })).Should().Be(HttpStatusCode.UnprocessableEntity);

        // No tax code to wait for: the decision confirms the seller directly.
        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Xác nhận người bán hàng rong.", expectedStatus = "PENDING_APPROVAL" }))
            .GetProperty("status").GetString().Should().Be("APPROVED");

        using var db = NewContext();
        var stored = db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == id);
        stored.household_business_code.Should().BeNull();
        stored.household_business_name.Should().BeNull("a seller's file is not a household business");
        stored.low_income_declared_at.Should().NotBeNull();
        db.RegistrationDocuments.AsNoTracking().Any(d => d.registration_id == id && d.kind == "CERTIFICATE").Should().BeFalse();
    }

    [Fact]
    public async Task Scenario4_a_file_sent_back_for_supplements_twice_is_then_approved()
    {
        using var vendor = Client(VendorUser, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var body = Complete("Bánh căn Cô Năm");
        var id = await FileAsync(vendor, body);

        // 1st: reception finds the back of the CCCD unreadable.
        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new
        {
            complete = false,
            items = new[] { new { code = "HKD-02", label = (string?)null, reason = "Ảnh CCCD mặt sau bị mờ." } },
            reason = "Bổ sung ảnh CCCD.",
            expectedStatus = "SUBMITTED",
        })).GetProperty("status").GetString().Should().Be("MORE_INFORMATION_REQUIRED");
        AttachEvidence(id, "IDENTITY_DOCUMENT_BACK");
        await ResubmitAsync(vendor, id, body);

        // 2nd: the approver sends it back after the review.
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion", new
        {
            opinion = "MORE_INFO",
            reason = "Ngành nghề ghi chưa rõ.",
            items = new[] { new { code = "HKD-06", label = (string?)null, reason = "Ghi rõ món bán." } },
            expectedStatus = "UNDER_REVIEW",
        });
        (await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "MORE_INFO", reason = "Ghi rõ ngành nghề.", expectedStatus = "PENDING_APPROVAL" }))
            .GetProperty("status").GetString().Should().Be("MORE_INFORMATION_REQUIRED");
        await ResubmitAsync(vendor, id, body with { BusinessLine = "Bán bánh căn, bánh xèo" });

        // Then through: received, reviewed, approved, the code issued.
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu bản chính CCCD." });
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion",
            new { opinion = "APPROVE", reason = "Đã bổ sung đủ.", expectedStatus = "UNDER_REVIEW" });
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide",
            new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" });
        (await ProcessTaxAsync(id)).Should().BeTrue();

        Status(id).Should().Be("APPROVED");
        using var db = NewContext();
        db.RegistrationReviews.AsNoTracking().Count(r => r.registration_id == id && r.outcome == "MORE_INFO")
            .Should().BeGreaterThanOrEqualTo(2);
        db.SupplementRequests.AsNoTracking().Where(s => s.registration_id == id).ToList()
            .Should().HaveCountGreaterThanOrEqualTo(2).And.OnlyContain(s => s.resolved_at != null);
        db.RegistrationDocuments.AsNoTracking().Count(d => d.registration_id == id && d.kind == "SUPPLEMENT_NOTICE" && d.file_format == "PDF")
            .Should().Be(2);
    }

    [Fact]
    public async Task Scenario5_one_person_in_two_households_is_stopped_HKD03()
    {
        using var first = Client(VendorUser, "VENDOR");
        using var second = Client(11, "VENDOR");
        var held = await FileAsync(first, Complete("Bánh mì Cô Hoa"));

        // Another account files a household naming the same identification number as a member.
        var body = Complete("Bánh bèo Nhà Mười") with
        {
            RegistrationForm = "HOUSEHOLD",
            HouseholdMembers =
            [
                new MemberBody("Trần Văn Mười", null, null, true),
                new MemberBody(OwnerName, OwnerIdNumber, "Vợ", false),
            ],
        };
        using var refused = await second.PostAsJsonAsync("/api/vendor/registrations", body);
        var text = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, text);
        text.Should().Contain("HKD-03");

        // ...and as the owner of a second household.
        var draft = (await PostOkAsync(second, "/api/vendor/registrations", Complete("Bánh bèo Cô Mười"))).GetProperty("registrationId").GetInt64();
        AttachEvidence(draft, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(draft, OwnerIdNumber);
        (await SubmitTextAsync(second, draft)).Should().Contain("HKD-03");

        Status(held).Should().Be("SUBMITTED");
        Status(draft).Should().Be("DRAFT");
        using var db = NewContext();
        db.RegistrationIdentityClaims.AsNoTracking().Where(c => c.id_number == OwnerIdNumber).Select(c => c.registration_id).ToList()
            .Should().Equal(held);
    }

    // ---------------------------------------------------------------- scenario helpers

    /// <summary>A draft from <paramref name="body"/>, the CCCD attached, filed (SUBMITTED).</summary>
    private async Task<long> FileAsync(HttpClient vendor, RegistrationBody body)
    {
        var id = (await PostOkAsync(vendor, "/api/vendor/registrations", body)).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, OwnerIdNumber);
        (await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/submit", null))
            .GetProperty("registrationStatus").GetString().Should().Be("SUBMITTED");
        return id;
    }

    /// <summary>The vendor saves the file again after a supplement request, which files it again.</summary>
    private async Task ResubmitAsync(HttpClient vendor, long id, RegistrationBody body)
    {
        using var response = await vendor.PutAsJsonAsync($"/api/vendor/registrations/{id}", body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Status(id).Should().Be("SUBMITTED");
    }

    private string Entry(long registrationId)
    {
        using var db = NewContext();
        return db.BusinessRegistrations.AsNoTracking().Single(r => r.registration_id == registrationId).entry_route;
    }
}
