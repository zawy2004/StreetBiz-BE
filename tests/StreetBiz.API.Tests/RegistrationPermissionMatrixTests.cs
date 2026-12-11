using FluentAssertions;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.API.Tests;

/// <summary>
/// Bước 11: the permission matrix of the endpoints added in Bước 4–10. Each endpoint is called by
/// eight callers: anonymous, the file's vendor, another vendor, a customer, a reception-only officer,
/// a specialist, an approver-only officer and a platform admin.
///
/// A cell expects either Ok (the caller is let through: 2xx, or a business answer such as
/// 404/409/422 about the data) or No (403; 401 for anonymous; 404 where another person's file is
/// hidden). The ward's own functions are checked on one file driven through the four steps, so each
/// action is tried in the status it needs. The table is docs/testing/registration-permission-matrix.md.
/// </summary>
public sealed partial class RegistrationWorkflowSystemTests
{
    private const long Customer = 30;
    private const long Admin = 31;
    private const long ReceptionOnly = 24;
    private const long ApproverOnly = 25;
    private const long OtherVendor = 11;

    private enum Cell { Ok, No }

    private static readonly string[] Callers =
        ["anonymous", "ownerVendor", "otherVendor", "customer", "reception", "specialist", "approver", "admin"];

    [Fact]
    public async Task Permission_matrix_of_the_step_4_to_10_endpoints()
    {
        AddMatrixAccounts();
        // The file of vendor 11 (another identification number), approved with its certificate.
        using var owner = Client(OtherVendor, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveWithIdAsync(owner, leader, "Phở Cô Mười", "048190000999");
        long evidenceId;
        using (var db = NewContext())
        {
            evidenceId = db.RegistrationEvidences.AsNoTracking().First(e => e.registration_id == id).evidence_id;
        }

        // Ok/No per caller, in the order of Callers.
        static Cell[] Row(string pattern) => pattern.Select(c => c == '+' ? Cell.Ok : Cell.No).ToArray();
        var vendorOwn = Row("-+------");
        var vendorAny = Row("-++------");
        var ward = Row("----+++-");
        var anyone = Row("++++++++");
        var signedIn = Row("-+++++++");
        // The full number and the ID photo: only the officer handling the file (the assignee, an
        // approver, reception while the file is at reception). This file is past reception.
        var handling = Row("-----++-");

        var matrix = new (string Method, string Url, object? Body, Cell[] Expected)[]
        {
            // Bước 6: documents; Bước 7: filer, food safety, template
            ("GET", $"/api/vendor/registrations/{id}/documents", null, vendorOwn),
            ("GET", $"/api/vendor/registrations/{id}/filer", null, vendorOwn),
            // Any signed-in account may be named household head by a filer, so each reads its own list.
            ("GET", "/api/vendor/filing-consents", null, signedIn),
            ("GET", $"/api/vendor/registrations/{id}/food-safety", null, vendorOwn),
            ("GET", $"/api/vendor/registrations/{id}/household-authorization-template", null, vendorOwn),
            // Bước 8: levels
            ("GET", "/api/vendor/level", null, vendorAny),
            ("GET", $"/api/ward/vendor-levels/vendors/{OtherVendor}", null, ward),
            ("GET", "/api/ward/vendor-levels/inspection-candidates", null, ward),
            ("GET", "/api/ward/vendor-levels/inspections?open=true", null, ward),
            ("GET", "/api/ward/vendor-levels/notices?running=true", null, ward),
            ("GET", $"/api/public/notices?wardUnitId={Ward}", null, anyone),
            // Bước 9: procedures after the certificate
            ("GET", $"/api/vendor/registrations/{id}/change-requests", null, vendorOwn),
            ("GET", $"/api/vendor/registrations/{id}/history", null, vendorOwn),
            ("GET", "/api/ward/change-requests?open=true", null, ward),
            ("GET", $"/api/ward/registrations/{id}/history", null, ward),
            // Bước 10: personal data, consents, post-audit, KPI
            ("POST", $"/api/ward/registrations/{id}/personal-data/id-number", new { purpose = "Đối chiếu hồ sơ" }, handling),
            ("POST", $"/api/ward/registrations/{id}/evidence/{evidenceId}/link", new { purpose = "Đối chiếu hồ sơ" }, handling),
            ("GET", "/api/me/consents", null, signedIn),
            ("GET", "/api/ward/post-audits?open=true", null, ward),
            ("GET", "/api/ward/kpi", null, ward),
            ("GET", "/api/public/data-policy", null, anyone),
            // Bước 5: the officer's own functions
            ("GET", "/api/ward/cases/registrations/my-functions", null, ward),
            ("GET", $"/api/ward/cases/registrations/{id}/timeline", null, ward),
        };

        var report = new StringBuilder();
        var mismatches = new List<string>();
        foreach (var (method, url, body, expected) in matrix)
        {
            var line = new StringBuilder($"{method} {url}:");
            for (var i = 0; i < Callers.Length; i++)
            {
                var status = await CallAsync(Callers[i], OtherVendor, method, url, body);
                var got = Classify(status, Callers[i]);
                line.Append($" {Callers[i]}={(int)status}");
                if (got != expected[i])
                {
                    mismatches.Add($"{method} {url} as {Callers[i]}: expected {expected[i]}, got {(int)status}");
                }
            }
            report.AppendLine(line.ToString());
        }

        // The four steps on one file of vendor 10: each wrong function first (403), then the right one (200).
        using var vendor = Client(VendorUser, "VENDOR");
        var file = await FiledAsync(vendor, "Bánh mì Ma Trận");
        await Step(file, "receive", new { complete = true, expectedStatus = "SUBMITTED" },
            deny: ["specialist", "approver", "admin", "ownerVendor", "customer"], allow: "reception");
        // A specialist may take a file for themself ("Tôi nhận thẩm định") but never hand it to someone else.
        await Step(file, "assign", new { assigneeId = Deputy, expectedStatus = "RECEIVED" },
            deny: ["reception", "specialist", "ownerVendor"], allow: null);
        await Step(file, "assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" },
            deny: ["reception", "ownerVendor"], allow: "approver");
        (await CallAsync("specialist", VendorUser, "POST", $"/api/ward/enrollments/{file}/confirm-identity",
            new { note = "Đã đối chiếu bản chính CCCD." })).Should().Be(HttpStatusCode.OK);
        // RECEPTION or SPECIALIST checks the household's papers (HKD-10); this file has no members, so
        // a caller who holds the function gets 422 (not a household file) instead of 403.
        await Step(file, "authorization-check", new { allMembersSigned = true, notarized = true, note = "Không có thành viên." },
            deny: ["approver", "ownerVendor"], allow: "reception", allowStatus: HttpStatusCode.UnprocessableEntity);
        await Step(file, "opinion", new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" },
            deny: ["reception", "approver", "ownerVendor"], allow: "specialist");
        await PostOkAsync(leader, $"/api/ward/enrollments/{file}/fee", new { exempt = true });
        await Step(file, "decide", new { decision = "APPROVE", reason = "Đồng ý cấp.", expectedStatus = "PENDING_APPROVAL" },
            deny: ["reception", "specialist", "ownerVendor", "admin"], allow: "approver");

        mismatches.Should().BeEmpty("the matrix:\n" + report);

        async Task Step(long registrationId, string action, object body, string[] deny, string? allow,
            HttpStatusCode allowStatus = HttpStatusCode.OK)
        {
            var url = $"/api/ward/cases/registrations/{registrationId}/{action}";
            foreach (var caller in deny)
            {
                var status = await CallAsync(caller, VendorUser, "POST", url, body);
                report.AppendLine($"POST {action} as {caller}: {(int)status}");
                if (status != HttpStatusCode.Forbidden)
                {
                    mismatches.Add($"POST {action} as {caller}: expected 403, got {(int)status}");
                }
            }

            if (allow is not null)
            {
                var status = await CallAsync(allow, VendorUser, "POST", url, body);
                report.AppendLine($"POST {action} as {allow}: {(int)status}");
                if (status != allowStatus)
                {
                    mismatches.Add($"POST {action} as {allow}: expected {(int)allowStatus}, got {(int)status}");
                }
            }
        }
    }

    [Fact]
    public async Task Permission_matrix_of_the_step_7_to_10_write_endpoints()
    {
        AddMatrixAccounts();
        using var owner = Client(OtherVendor, "VENDOR");
        using var leader = Client(Leader, "WARD_AUTHORITY");
        var id = await ActiveWithIdAsync(owner, leader, "Phở Cô Mười", "048190000999");

        static Cell[] Row(string pattern) => pattern.Select(c => c == '+' ? Cell.Ok : Cell.No).ToArray();
        var vendorOwn = Row("-+------");
        var ward = Row("----+++-");
        var signedIn = Row("-+++++++");
        // Post-audit: a SPECIALIST or an APPROVER (DataProtectionServices.RecordAsync).
        var auditor = Row("-----++-");
        var today = DateTime.UtcNow.Date;

        // Every body is valid, so a refusal can only come from who is calling.
        var matrix = new (string Method, string Url, object? Body, Cell[] Expected)[]
        {
            // Bước 7: the filer and food safety of the vendor's own file
            ("PUT", $"/api/vendor/registrations/{id}/filer", new { ownerPhone = (string?)null, relationship = (string?)null }, vendorOwn),
            ("POST", $"/api/vendor/registrations/{id}/food-safety/commitment", null, vendorOwn),
            ("GET", $"/api/vendor/registrations/{id}/food-safety/commitment", null, vendorOwn),
            ("PUT", $"/api/vendor/registrations/{id}/food-safety/certificate",
                new { certificateNumber = "123/2026/ATTP-CNĐK", issuedOn = today.AddMonths(-1).ToString("yyyy-MM-dd"), expiresOn = today.AddYears(3).ToString("yyyy-MM-dd") }, vendorOwn),
            // Bước 9: a change of the certificate's content (Mẫu số 2)
            ("POST", $"/api/vendor/registrations/{id}/change-requests",
                new { kind = "CHANGE", change = new { capitalAmount = 12_000_000 }, reason = "Mở rộng." }, vendorOwn),
            // Bước 10: the account's own consents
            ("POST", "/api/me/consents/ETHNICITY", null, signedIn),
            ("DELETE", "/api/me/consents/ETHNICITY", null, signedIn),
            // Bước 8: a site inspection, any officer of the ward
            ("POST", "/api/ward/vendor-levels/inspections",
                new { vendorId = OtherVendor, locationId = (long?)null, scheduledAt = DateTime.UtcNow.AddDays(1), note = "Sáng thứ hai" }, ward),
            // Bước 10: the post-audit record
            ("POST", $"/api/ward/post-audits/{id}", new { result = "PASSED", note = "Đúng hồ sơ." }, auditor),
        };

        var report = new StringBuilder();
        var mismatches = new List<string>();
        foreach (var (method, url, body, expected) in matrix)
        {
            var line = new StringBuilder($"{method} {url}:");
            for (var i = 0; i < Callers.Length; i++)
            {
                var status = await CallAsync(Callers[i], OtherVendor, method, url, body);
                line.Append($" {Callers[i]}={(int)status}");
                if (Classify(status, Callers[i]) != expected[i])
                {
                    mismatches.Add($"{method} {url} as {Callers[i]}: expected {expected[i]}, got {(int)status}");
                }
            }
            report.AppendLine(line.ToString());
        }

        long requestId, inspectionId;
        using (var db = NewContext())
        {
            requestId = db.RegistrationChangeRequests.AsNoTracking().Where(r => r.registration_id == id)
                .OrderBy(r => r.id).First().id;
            inspectionId = db.SiteInspections.AsNoTracking().Where(i => i.vendor_id == OtherVendor)
                .OrderBy(i => i.id).First().id;
        }

        // Bước 9: the change request goes through the same three functions as a registration.
        await Expect($"/api/ward/change-requests/{requestId}/receive", new { complete = true },
            deny: ["specialist", "approver", "admin", "ownerVendor", "customer"], allow: "reception");
        await Expect($"/api/ward/change-requests/{requestId}/opinion", new { opinion = "APPROVE", reason = "Phù hợp." },
            deny: ["reception", "approver", "ownerVendor"], allow: "specialist");
        await Expect($"/api/ward/change-requests/{requestId}/decide", new { decision = "APPROVE", reason = "Đồng ý." },
            deny: ["reception", "specialist", "ownerVendor", "admin"], allow: "approver");
        // Bước 8: the inspection's result, recorded by an officer of the ward.
        var all = new { correctLocation = true, correctBusinessLine = true, hygiene = true, walkwayClear = true };
        await Expect($"/api/ward/vendor-levels/inspections/{inspectionId}/result",
            new { result = "PASS", checklist = all, photos = new[] { "/api/uploads/inspection/1.jpg" }, note = "Đạt." },
            deny: ["ownerVendor", "customer", "admin"], allow: "specialist");

        mismatches.Should().BeEmpty("the matrix:\n" + report);

        async Task Expect(string url, object body, string[] deny, string allow)
        {
            foreach (var caller in deny)
            {
                var status = await CallAsync(caller, OtherVendor, "POST", url, body);
                report.AppendLine($"POST {url} as {caller}: {(int)status}");
                if (status != HttpStatusCode.Forbidden)
                {
                    mismatches.Add($"POST {url} as {caller}: expected 403, got {(int)status}");
                }
            }

            var allowed = await CallAsync(allow, OtherVendor, "POST", url, body);
            report.AppendLine($"POST {url} as {allow}: {(int)allowed}");
            if (allowed != HttpStatusCode.OK)
            {
                mismatches.Add($"POST {url} as {allow}: expected 200, got {(int)allowed}");
            }
        }
    }

    private static Cell Classify(HttpStatusCode status, string caller) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Cell.No,
        // Someone else's file is hidden from another vendor rather than refused.
        HttpStatusCode.NotFound when caller is "otherVendor" or "customer" or "admin" => Cell.No,
        _ => Cell.Ok,
    };

    private async Task<HttpStatusCode> CallAsync(string caller, long ownerVendor, string method, string url, object? body)
    {
        using var client = caller switch
        {
            "anonymous" => host.CreateClient(new() { BaseAddress = new("https://localhost") }),
            "ownerVendor" => Client(ownerVendor, "VENDOR"),
            "otherVendor" => Client(ownerVendor == VendorUser ? OtherVendor : VendorUser, "VENDOR"),
            "customer" => Client(Customer, "CUSTOMER"),
            "reception" => Client(ReceptionOnly, "WARD_AUTHORITY"),
            "specialist" => Client(Specialist, "WARD_AUTHORITY"),
            "approver" => Client(ApproverOnly, "WARD_AUTHORITY"),
            "admin" => Client(Admin, "PLATFORM_ADMIN"),
            _ => throw new ArgumentOutOfRangeException(nameof(caller)),
        };
        using var response = method switch
        {
            "GET" => await client.GetAsync(url),
            "POST" => body is null ? await client.PostAsync(url, null) : await client.PostAsJsonAsync(url, body),
            "PUT" => await client.PutAsJsonAsync(url, body),
            "DELETE" => await client.DeleteAsync(url),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
        return response.StatusCode;
    }

    /// <summary>The customer, the admin and two single-function officers, added only for the matrix.</summary>
    private void AddMatrixAccounts()
    {
        using var db = NewContext();
        db.Roles.AddRange(
            new Role { role_code = "CUSTOMER", role_name = "Customer" },
            new Role { role_code = "PLATFORM_ADMIN", role_name = "Admin" });
        foreach (var (id, role, name, ward) in new[]
                 {
                     (Customer, "CUSTOMER", "Khách Hàng", (int?)null), (Admin, "PLATFORM_ADMIN", "Quản Trị", null),
                     (ReceptionOnly, "WARD_AUTHORITY", "Võ Thị Một Cửa", Ward), (ApproverOnly, "WARD_AUTHORITY", "Đỗ Văn Lãnh Đạo", Ward),
                 })
        {
            db.UserAccounts.Add(new UserAccount
            {
                user_id = id, phone_number = $"09050000{id:00}", password_hash = "test-only", full_name = name,
                role_code = role, ward_unit_id = ward, account_status = "ACTIVE",
            });
            db.UserSessions.Add(new UserSession
            {
                session_id = id, user_id = id, refresh_token_hash = BitConverter.GetBytes(id).Concat(new byte[24]).ToArray(),
                expires_at = DateTime.UtcNow.AddDays(1), created_at = DateTime.UtcNow,
            });
        }

        db.WardStaffFunctions.AddRange(
            new WardStaffFunction { account_id = ReceptionOnly, function_code = "RECEPTION", assigned_by = Leader, assigned_at = DateTime.UtcNow },
            new WardStaffFunction { account_id = ApproverOnly, function_code = "APPROVER", assigned_by = Leader, assigned_at = DateTime.UtcNow });
        db.SaveChanges();
    }

    /// <summary>Like ActiveAsync, for another account whose owner holds <paramref name="idNumber"/>.</summary>
    private async Task<long> ActiveWithIdAsync(HttpClient vendor, HttpClient leader, string name, string idNumber)
    {
        using var specialist = Client(Specialist, "WARD_AUTHORITY");
        var id = (await PostOkAsync(vendor, "/api/vendor/registrations", Complete(name))).GetProperty("registrationId").GetInt64();
        AttachEvidence(id, "IDENTITY_DOCUMENT", "IDENTITY_DOCUMENT_BACK");
        SetOwnerIdNumber(id, idNumber);
        await PostOkAsync(vendor, $"/api/vendor/registrations/{id}/submit", null);
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/receive", new { complete = true, expectedStatus = "SUBMITTED" });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/assign", new { assigneeId = Specialist, expectedStatus = "RECEIVED" });
        await PostOkAsync(specialist, $"/api/ward/enrollments/{id}/confirm-identity", new { note = "Đã đối chiếu." });
        await PostOkAsync(specialist, $"/api/ward/cases/registrations/{id}/opinion", new { opinion = "APPROVE", reason = "Hợp lệ.", expectedStatus = "UNDER_REVIEW" });
        await PostOkAsync(leader, $"/api/ward/enrollments/{id}/fee", new { exempt = true });
        await PostOkAsync(leader, $"/api/ward/cases/registrations/{id}/decide", new { decision = "APPROVE", reason = "Đồng ý.", expectedStatus = "PENDING_APPROVAL" });
        (await ProcessTaxAsync(id)).Should().BeTrue();
        return id;
    }
}
