using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Tests.Support;
using static StreetBiz.Infrastructure.Tests.Support.SqliteTestDatabase;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>REG-01..REG-06: a registration from draft to decision, its evidence and the fast-track flag.</summary>
public sealed class BusinessRegistrationRepositoryTests
{
    private static readonly TestClock Clock = new(new DateTime(2026, 11, 1, 3, 0, 0));

    private static NewBizRegistration Data(string type = VendorTypes.FixedStorefront, string name = "Quán C", bool foodSafety = true,
        params NewHouseholdMember[] members) =>
        new(type, name, "12 Lê Duẩn", 16.06m, 108.21m, Ward, new DateOnly(1990, 5, 1), "FEMALE", "Kinh", "Việt Nam", "CCCD",
            new DateOnly(2021, 6, 1), "Cục CS QLHC", "12 Lê Duẩn", null, "Bánh mì", "5610", 20_000_000m, 1, new DateOnly(2026, 12, 1),
            foodSafety, members);

    private static async Task<(SqliteTestDatabase Db, BusinessRegistrationRepository Repo, long Id)> Draft(params NewHouseholdMember[] members)
    {
        var db = await CreateAsync();
        var repo = new BusinessRegistrationRepository(db.Db, Clock);
        var id = await repo.CreateAsync(VendorC, Data(members: members), default);
        return (db, repo, id);
    }

    [Fact]
    public async Task The_shop_keeps_its_name_and_the_official_household_name_follows_it_except_for_a_sellers_file()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        var row = await db.NewContext().BusinessRegistrations.SingleAsync(r => r.registration_id == id);
        Assert.Equal("Quán C", row.display_name);
        Assert.Equal("HỘ KINH DOANH QUÁN C", row.household_business_name);
        Assert.Equal("HỘ KINH DOANH QUÁN C", (await repo.GetByIdAsync(id, default))!.FormOrDefault.HouseholdBusinessName);

        // Renamed: the official name follows. Turned into a seller's file: it has none.
        await repo.UpdateAndResubmitAsync(id, Data(name: "Bánh mì  Cô Ba"), default);
        Assert.Equal("HỘ KINH DOANH BÁNH MÌ CÔ BA",
            (await db.NewContext().BusinessRegistrations.SingleAsync(r => r.registration_id == id)).household_business_name);
        await repo.UpdateAndResubmitAsync(id, Data(type: VendorTypes.Itinerant, name: "Xe chè") with
        {
            Form = new NewRegistrationFormData(EntryRoute: EntryRoutes.ExemptItinerant),
        }, default);
        var seller = await db.NewContext().BusinessRegistrations.SingleAsync(r => r.registration_id == id);
        Assert.Equal("Xe chè", seller.display_name);
        Assert.Null(seller.household_business_name);
    }

    [Fact]
    public async Task A_new_registration_is_a_draft_with_its_owner_business_and_household_data()
    {
        var (db, repo, id) = await Draft(new NewHouseholdMember("Nguyễn Văn B", null, "048090000999", "Chồng", 5_000_000m));
        using var _ = db;

        var row = (await new BusinessRegistrationRepository(db.NewContext(), Clock).GetByIdAsync(id, default))!;

        Assert.Equal(RegistrationStatuses.Draft, row.RegistrationStatus);
        Assert.False(row.FastTrackFlag);
        Assert.Equal("Bánh mì", row.BusinessLine);
        Assert.Equal(20_000_000m, row.CapitalAmount);
        Assert.Equal(Clock.UtcNow, row.FoodSafetyCommitmentAt);
        Assert.Equal("Nguyễn Văn B", Assert.Single(row.HouseholdMembersOrEmpty).FullName);
        Assert.Equal(new[] { id }, (await repo.ListByVendorAsync(VendorC, default)).Select(r => r.RegistrationId));
        Assert.Null(await repo.GetByIdAsync(999, default));
    }

    [Fact]
    public async Task Only_submitted_or_under_review_files_count_as_pending()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        Assert.False(await repo.HasActivePendingAsync(VendorC, default));
        await repo.SetStatusAsync(id, RegistrationStatuses.Submitted, default);
        Assert.True(await repo.HasActivePendingAsync(VendorC, default));
        Assert.False(await repo.HasActivePendingAsync(VendorC, default, excludeRegistrationId: id));
        await repo.SetStatusAsync(id, RegistrationStatuses.UnderReview, default);
        Assert.True(await repo.HasActivePendingAsync(VendorC, default));
        await repo.SetStatusAsync(999, RegistrationStatuses.Approved, default); // unknown id: ignored
    }

    [Theory]
    [InlineData(RegistrationStatuses.Draft, RegistrationStatuses.Submitted, true)]
    [InlineData(RegistrationStatuses.Draft, RegistrationStatuses.Approved, false)]
    [InlineData(RegistrationStatuses.Rejected, RegistrationStatuses.Submitted, false)]
    [InlineData(RegistrationStatuses.Withdrawn, RegistrationStatuses.Approved, false)]
    [InlineData(RegistrationStatuses.Approved, RegistrationStatuses.Withdrawn, true)]
    public async Task Status_changes_follow_the_transition_table(string from, string to, bool allowed)
    {
        var (db, repo, id) = await Draft();
        using var _ = db;
        await repo.SetStatusAsync(id, from, default);

        if (allowed)
        {
            Assert.True(await repo.TryTransitionAsync(id, to, default));
            Assert.Equal(to, (await new BusinessRegistrationRepository(db.NewContext(), Clock).GetByIdAsync(id, default))!.RegistrationStatus);
        }
        else
        {
            await Assert.ThrowsAsync<DomainRuleException>(() => repo.TryTransitionAsync(id, to, default));
        }
    }

    [Fact]
    public async Task Transitioning_an_unknown_registration_is_not_found()
    {
        var (db, repo, _) = await Draft();
        using var __ = db;

        await Assert.ThrowsAsync<NotFoundException>(() => repo.TryTransitionAsync(999, RegistrationStatuses.Submitted, default));
    }

    [Fact]
    public async Task Editing_a_filed_registration_refiles_it_and_clears_the_stale_identity_check()
    {
        var (db, repo, id) = await Draft(new NewHouseholdMember("Old member", null, null, null, null));
        using var _ = db;
        var e = await db.Db.BusinessRegistrations.SingleAsync(r => r.registration_id == id);
        e.registration_status = RegistrationStatuses.MoreInformationRequired;
        e.identity_verified_by = Officer;
        e.identity_verified_at = Clock.UtcNow.AddDays(-1);
        e.review_decision_reason = "Bổ sung";
        await db.Db.SaveChangesAsync();
        db.Db.ChangeTracker.Clear();

        await repo.UpdateAndResubmitAsync(id, Data(name: "Quán C v2", members: new NewHouseholdMember("New member", null, null, null, null)), default);

        var row = (await new BusinessRegistrationRepository(db.NewContext(), Clock).GetByIdAsync(id, default))!;
        Assert.Equal(RegistrationStatuses.Submitted, row.RegistrationStatus);
        Assert.Equal("Quán C v2", row.DisplayName);
        Assert.Null(row.IdentityVerifiedAt);
        Assert.Null(row.ReviewDecisionReason);
        Assert.Equal("New member", Assert.Single(row.HouseholdMembersOrEmpty).FullName);
        var read = db.NewContext();
        Assert.True(await read.AuditLogs.AnyAsync(a => a.action == "ENROLLMENT_RESUBMITTED" && a.entity_id == id));
        Assert.True(await read.Notifications.AnyAsync(n => n.user_id == Officer && n.related_entity_id == id));
    }

    [Fact]
    public async Task Saving_a_draft_keeps_it_a_draft_without_telling_the_ward()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        await repo.UpdateAndResubmitAsync(id, Data(name: "Nháp 2"), default);

        var read = db.NewContext();
        Assert.Equal(RegistrationStatuses.Draft, (await read.BusinessRegistrations.SingleAsync(r => r.registration_id == id)).registration_status);
        Assert.False(await read.Notifications.AnyAsync());
    }

    [Fact]
    public async Task A_decided_registration_can_no_longer_be_edited()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;
        await repo.SetStatusAsync(id, RegistrationStatuses.Approved, default);

        await Assert.ThrowsAsync<DomainRuleException>(() => repo.UpdateAndResubmitAsync(id, Data(), default));
        await Assert.ThrowsAsync<NotFoundException>(() => repo.UpdateAndResubmitAsync(999, Data(), default));
    }

    [Fact]
    public async Task Filing_notifies_every_active_officer_of_the_ward()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        await repo.RecordSubmittedAsync(id, default);
        await repo.RecordSubmittedAsync(999, default); // unknown: nothing

        var read = db.NewContext();
        var note = Assert.Single(await read.Notifications.Where(n => n.user_id == Officer).ToListAsync());
        Assert.Equal("WARD_REVIEW", note.notification_type);
        Assert.Contains("Quán C", note.body);
        Assert.Single(await read.AuditLogs.Where(a => a.action == "ENROLLMENT_SUBMITTED").ToListAsync());
    }

    [Fact]
    public async Task Filing_is_sent_to_the_ward_with_a_provisional_due_day_three_working_days_on()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        await repo.RecordSubmittedAsync(id, default);

        var read = db.NewContext();
        var row = await read.BusinessRegistrations.SingleAsync(r => r.registration_id == id);
        Assert.Equal(Clock.UtcNow, row.submitted_at);
        Assert.Equal(1, row.filing_count);
        // Received Sunday 01/11/2026 (Vietnam time): Monday, Tuesday, Wednesday.
        Assert.Equal(new DateOnly(2026, 11, 4), row.result_due_on);
        Assert.Null(row.receipt_number);
        var sent = await read.Notifications.SingleAsync(n => n.user_id != Officer);
        Assert.Equal("Đã gửi hồ sơ tới phường", sent.title);
        Assert.Contains("số biên nhận", sent.body);
    }

    [Fact]
    public async Task A_business_licence_on_a_fixed_storefront_turns_fast_track_on_and_its_removal_turns_it_off()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(EvidenceTypes.IdentityDocument, "/api/uploads/evidence/12/a.jpg", null), default);
        Assert.False((await new BusinessRegistrationRepository(db.NewContext(), Clock).GetByIdAsync(id, default))!.FastTrackFlag);

        var licence = await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(EvidenceTypes.BusinessLicense, "/api/uploads/evidence/12/b.jpg", null), default);
        Assert.True((await new BusinessRegistrationRepository(db.NewContext(), Clock).GetByIdAsync(id, default))!.FastTrackFlag);
        Assert.Equal(2, (await repo.ListEvidenceAsync(id, default)).Count);
        Assert.True(await repo.IsEvidenceFileUsedAsync("/api/uploads/evidence/12/b.jpg", default));

        var stored = await db.NewContext().RegistrationEvidences.SingleAsync(e => e.evidence_id == licence);
        Assert.Equal(Clock.UtcNow.Add(EvidenceFiles.RetentionPeriod), stored.retention_expires_at);

        Assert.True(await new BusinessRegistrationRepository(db.NewContext(), Clock).RemoveEvidenceAsync(id, licence, default));
        Assert.False(await repo.RemoveEvidenceAsync(id, licence, default));
        Assert.False((await new BusinessRegistrationRepository(db.NewContext(), Clock).GetByIdAsync(id, default))!.FastTrackFlag);
        Assert.False(await repo.IsEvidenceFileUsedAsync("/api/uploads/evidence/12/b.jpg", default));
    }

    [Fact]
    public async Task An_itinerant_vendor_never_gets_fast_track_even_with_a_licence()
    {
        using var db = await CreateAsync();
        var repo = new BusinessRegistrationRepository(db.Db, Clock);
        var id = await repo.CreateAsync(VendorC, Data(type: VendorTypes.Itinerant), default);

        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(EvidenceTypes.BusinessLicense, "/api/uploads/evidence/12/c.jpg", null), default);

        Assert.False((await new BusinessRegistrationRepository(db.NewContext(), Clock).GetByIdAsync(id, default))!.FastTrackFlag);
    }

    [Fact]
    public async Task A_new_document_of_the_same_type_replaces_the_old_one()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;
        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(EvidenceTypes.IdentityDocument, "/api/uploads/evidence/12/old.jpg", null), default);
        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(EvidenceTypes.IdentityDocumentBack, "/api/uploads/evidence/12/back.jpg", null), default);

        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(EvidenceTypes.IdentityDocument, "/api/uploads/evidence/12/new.jpg", null), default);

        var rows = await repo.ListEvidenceAsync(id, default);
        Assert.Equal(2, rows.Count);
        Assert.Equal("/api/uploads/evidence/12/new.jpg", Assert.Single(rows, r => r.EvidenceType == EvidenceTypes.IdentityDocument).FileUrl);
        Assert.Single(rows, r => r.EvidenceType == EvidenceTypes.IdentityDocumentBack);
        Assert.False(await repo.IsEvidenceFileUsedAsync("/api/uploads/evidence/12/old.jpg", default));
    }

    [Theory]
    [InlineData(EvidenceTypes.Other, 2)]
    [InlineData(EvidenceTypes.HouseholdMemberId, 2)] // one per member
    [InlineData(EvidenceTypes.HouseholdMeetingMinutes, 1)]
    [InlineData(EvidenceTypes.HouseholdAuthorization, 1)]
    public async Task Free_form_documents_and_member_ids_pile_up_while_other_types_replace_each_other(string type, int kept)
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(type, "/api/uploads/evidence/12/o1.jpg", null), default);
        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(type, "/api/uploads/evidence/12/o2.jpg", null), default);

        Assert.Equal(kept, (await repo.ListEvidenceAsync(id, default)).Count);
    }

    [Fact]
    public async Task Evidence_is_visible_only_to_its_own_ward_and_owner()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;
        await repo.AddEvidenceAsync(id, new NewRegistrationEvidence(EvidenceTypes.IdentityDocument, "/api/uploads/evidence/12/d.jpg", null), default);

        Assert.True(await repo.EvidenceBelongsToWardAsync(VendorC, "/api/uploads/evidence/12/d.jpg", Ward, default));
        Assert.False(await repo.EvidenceBelongsToWardAsync(VendorC, "/api/uploads/evidence/12/d.jpg", 2, default));
        Assert.False(await repo.EvidenceBelongsToWardAsync(VendorA, "/api/uploads/evidence/12/d.jpg", Ward, default));
    }

    [Fact]
    public async Task Approval_and_active_contract_lookups()
    {
        using var db = await CreateAsync();
        var repo = new BusinessRegistrationRepository(db.Db, Clock);

        Assert.True(await repo.HasApprovedRegistrationAsync(VendorA, default));
        Assert.False(await repo.HasApprovedRegistrationAsync(VendorC, default));
        Assert.True(await repo.HasActiveContractAsync(RegistrationA, default));
        Assert.False(await repo.HasActiveContractAsync(RegistrationB, default));
    }

    [Fact]
    public async Task Biometric_consent_is_stamped_once()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        await repo.RecordBiometricConsentAsync(id, default);
        Clock.UtcNow = Clock.UtcNow.AddHours(1);
        await repo.RecordBiometricConsentAsync(id, default);
        await repo.RecordBiometricConsentAsync(999, default);

        var stored = await db.NewContext().BusinessRegistrations.SingleAsync(r => r.registration_id == id);
        Assert.Equal(new DateTime(2026, 11, 1, 3, 0, 0, DateTimeKind.Utc), stored.biometric_consent_at);
        Clock.UtcNow = new DateTime(2026, 11, 1, 3, 0, 0, DateTimeKind.Utc);
    }

    // ---- One household business per person (CCCD of the owner or any member, across accounts) ----

    private const string TakenId = "048090001234";

    private static async Task GiveRegistrationA(SqliteTestDatabase db, string status, string? ownerId = null, string? memberId = null)
    {
        using var ctx = db.NewContext();
        var a = await ctx.BusinessRegistrations.SingleAsync(r => r.registration_id == RegistrationA);
        a.registration_status = status;
        a.id_number = ownerId;
        if (memberId is not null)
        {
            ctx.BusinessRegistrationHouseholdMembers.Add(new()
            {
                registration_id = RegistrationA, full_name = "Thành viên A", id_number = memberId, created_at = Clock.UtcNow,
            });
        }

        await ctx.SaveChangesAsync();
    }

    private static async Task SetOwnerId(SqliteTestDatabase db, long registrationId, string idNumber)
    {
        using var ctx = db.NewContext();
        (await ctx.BusinessRegistrations.SingleAsync(r => r.registration_id == registrationId)).id_number = idNumber;
        await ctx.SaveChangesAsync();
    }

    [Theory]
    [InlineData(RegistrationStatuses.Draft)]
    [InlineData(RegistrationStatuses.Submitted)]
    [InlineData(RegistrationStatuses.UnderReview)]
    [InlineData(RegistrationStatuses.MoreInformationRequired)]
    [InlineData(RegistrationStatuses.Approved)]
    public async Task An_owner_already_heading_another_accounts_live_household_is_a_conflict(string status)
    {
        var (db, repo, id) = await Draft();
        using var _ = db;
        await GiveRegistrationA(db, status, ownerId: TakenId);
        await SetOwnerId(db, id, TakenId);

        Assert.True(await repo.HasHouseholdIdentityConflictAsync(id, null, default));
    }

    [Theory]
    [InlineData(RegistrationStatuses.Rejected)]
    [InlineData(RegistrationStatuses.Withdrawn)]
    [InlineData(RegistrationStatuses.Terminated)]
    public async Task A_rejected_withdrawn_or_terminated_household_elsewhere_holds_no_one(string status)
    {
        var (db, repo, id) = await Draft();
        using var _ = db;
        await GiveRegistrationA(db, status, ownerId: TakenId);
        await SetOwnerId(db, id, TakenId);

        Assert.False(await repo.HasHouseholdIdentityConflictAsync(id, null, default));
    }

    [Fact]
    public async Task A_household_member_counts_on_either_side()
    {
        // This file's member is the head of A's household.
        var (db, repo, id) = await Draft(new NewHouseholdMember("Nguyễn Văn B", null, TakenId, "Chồng", null));
        using var _ = db;
        await GiveRegistrationA(db, RegistrationStatuses.Approved, ownerId: TakenId);
        Assert.True(await repo.HasHouseholdIdentityConflictAsync(id, null, default));

        // This file's owner is a member of B's household.
        var (db2, repo2, id2) = await Draft();
        using var __ = db2;
        await GiveRegistrationA(db2, RegistrationStatuses.Approved, memberId: TakenId);
        await SetOwnerId(db2, id2, TakenId);
        Assert.True(await repo2.HasHouseholdIdentityConflictAsync(id2, null, default));
    }

    // ---- BR-06 (Bước 2): one live file per account, one live file per identification number ----

    [Fact]
    public async Task An_account_with_a_live_file_cannot_open_a_second_one_until_the_first_ends()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;

        var error = await Assert.ThrowsAsync<ConflictException>(() => repo.CreateAsync(VendorC, Data(name: "Quán C 2"), default));
        Assert.StartsWith("HKD-03", error.Message);
        Assert.Equal(id, (await repo.FindLiveRegistrationAsync(VendorC, default))!.Value);
        Assert.Null(await repo.FindLiveRegistrationAsync(VendorC, default, excludeRegistrationId: id));

        await repo.SetStatusAsync(id, RegistrationStatuses.Withdrawn, default);
        var second = await repo.CreateAsync(VendorC, Data(name: "Quán C 2"), default);

        Assert.Equal(second, (await repo.FindLiveRegistrationAsync(VendorC, default))!.Value);
    }

    [Fact]
    public async Task A_claimed_number_is_released_when_its_file_ends()
    {
        var (db, repo, id) = await Draft(new NewHouseholdMember("Nguyễn Văn B", null, " 048090000777 ", "Chồng", null));
        using var _ = db;
        await SetOwnerId(db, id, TakenId);

        await repo.ClaimIdentitiesAsync(id, default);
        Assert.Equal(new[] { "048090000777", TakenId },
            await db.NewContext().RegistrationIdentityClaims.Where(c => c.registration_id == id)
                .OrderBy(c => c.id_number).Select(c => c.id_number).ToListAsync());

        await repo.SetStatusAsync(id, RegistrationStatuses.Rejected, default);

        Assert.Empty(await db.NewContext().RegistrationIdentityClaims.ToListAsync());
    }

    [Fact]
    public async Task A_number_claimed_by_another_live_file_is_refused_with_HKD_03()
    {
        var (db, repo, id) = await Draft();
        using var _ = db;
        await GiveRegistrationA(db, RegistrationStatuses.Approved, memberId: TakenId);
        await new BusinessRegistrationRepository(db.NewContext(), Clock).ClaimIdentitiesAsync(RegistrationA, default);
        await SetOwnerId(db, id, TakenId);

        var error = await Assert.ThrowsAsync<ConflictException>(() => repo.ClaimIdentitiesAsync(id, default));

        Assert.Equal(RegistrationMessages.IdentityTaken, error.Message);
        Assert.Equal(RegistrationA, (await db.NewContext().RegistrationIdentityClaims.SingleAsync()).registration_id);
    }

    [Fact]
    public async Task Two_requests_at_once_cannot_put_one_number_into_two_live_files()
    {
        using var db = await SqliteTestDatabase.CreateFileAsync();
        long first, second;
        using (var ctx = db.NewIsolatedContext())
        {
            var repo = new BusinessRegistrationRepository(ctx, Clock);
            first = await repo.CreateAsync(VendorC, Data(name: "Quán C"), default);
        }

        using (var ctx = db.NewIsolatedContext())
        {
            // Vendor A's approved file is withdrawn so that account may open a new one.
            (await ctx.BusinessRegistrations.SingleAsync(r => r.registration_id == RegistrationA)).registration_status = RegistrationStatuses.Withdrawn;
            await ctx.SaveChangesAsync();
            second = await new BusinessRegistrationRepository(ctx, Clock).CreateAsync(VendorA, Data(name: "Quán A mới"), default);
        }

        using (var ctx = db.NewIsolatedContext())
        {
            foreach (var registration in await ctx.BusinessRegistrations.Where(r => r.registration_id == first || r.registration_id == second).ToListAsync())
            {
                registration.id_number = TakenId;
            }

            await ctx.SaveChangesAsync();
        }

        // Two vendors file at the same moment, each in its own request (context and connection).
        using var left = db.NewIsolatedContext();
        using var right = db.NewIsolatedContext();
        var outcomes = await Task.WhenAll(
            Attempt(() => new BusinessRegistrationRepository(left, Clock).ClaimIdentitiesAsync(first, default)),
            Attempt(() => new BusinessRegistrationRepository(right, Clock).ClaimIdentitiesAsync(second, default)));

        Assert.Single(outcomes, o => o is null);
        Assert.Equal(RegistrationMessages.IdentityTaken, Assert.IsType<ConflictException>(Assert.Single(outcomes, o => o is not null)).Message);
        using var check = db.NewIsolatedContext();
        Assert.Single(await check.RegistrationIdentityClaims.Where(c => c.id_number == TakenId).ToListAsync());
    }

    [Fact]
    public async Task Two_drafts_at_once_for_one_account_leave_exactly_one_live_file()
    {
        using var db = await SqliteTestDatabase.CreateFileAsync();
        using var left = db.NewIsolatedContext();
        using var right = db.NewIsolatedContext();

        var outcomes = await Task.WhenAll(
            Attempt(() => new BusinessRegistrationRepository(left, Clock).CreateAsync(VendorC, Data(name: "Quán C"), default)),
            Attempt(() => new BusinessRegistrationRepository(right, Clock).CreateAsync(VendorC, Data(name: "Quán C bis"), default)));

        Assert.Single(outcomes, o => o is null);
        Assert.StartsWith("HKD-03", Assert.IsType<ConflictException>(Assert.Single(outcomes, o => o is not null)).Message);
        using var check = db.NewIsolatedContext();
        Assert.Equal(1, await check.BusinessRegistrations.CountAsync(r => r.vendor_id == VendorC));
    }

    private static async Task<Exception?> Attempt(Func<Task> work)
    {
        await Task.Yield();
        try
        {
            await work();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    [Fact]
    public async Task A_members_number_is_stored_without_surrounding_spaces()
    {
        var (db, _, id) = await Draft(new NewHouseholdMember("Nguyễn Văn B", null, " 04809000123 ", "Chồng", null),
            new NewHouseholdMember("Trần Thị C", null, "   ", "Con", null));
        using var __ = db;

        var stored = await db.NewContext().BusinessRegistrationHouseholdMembers
            .Where(m => m.registration_id == id).OrderBy(m => m.full_name).Select(m => m.id_number).ToListAsync();
        Assert.Equal(new[] { "04809000123", null }, stored);
    }

    [Fact]
    public async Task Members_about_to_be_saved_replace_the_stored_ones()
    {
        var (db, repo, id) = await Draft(new NewHouseholdMember("Nguyễn Văn B", null, TakenId, "Chồng", null));
        using var _ = db;
        await GiveRegistrationA(db, RegistrationStatuses.Approved, ownerId: TakenId);

        Assert.False(await repo.HasHouseholdIdentityConflictAsync(id, [], default));
        Assert.False(await repo.HasHouseholdIdentityConflictAsync(id, [null, "  "], default));
        Assert.True(await repo.HasHouseholdIdentityConflictAsync(id, ["048090009999", " " + TakenId + " "], default));
        Assert.False(await repo.HasHouseholdIdentityConflictAsync(999, null, default));
    }
}
