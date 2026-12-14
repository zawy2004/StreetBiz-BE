using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.SanctionComplaints;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// A record rests on what the officer found, not on a citizen's photo (Điều 3, 58, 59 Luật XLVPHC):
/// a record raised from a report needs the officer's own scan at the slot after the report, or a
/// written verification; the limitation of a year bars a record and a decision; the evidence chain
/// tells a lead from what the ward captured itself.
/// </summary>
public sealed partial class WardComplianceServiceTests
{
    private const string VerifiedInWriting =
        "Đã mời hộ kinh doanh làm việc ngày hôm nay, hộ thừa nhận bày hàng ra ngoài ranh giới ô; có hai phản ánh độc lập cùng nội dung.";

    [Fact]
    public async Task A_citizens_report_alone_never_makes_a_record()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);

        var refused = await Assert.ThrowsAsync<WardException>(() => f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null, SourceReportId: reportId),
            default));

        Assert.Equal("report_needs_inspection", refused.Code);
        using var verify = f.NewDb();
        Assert.False(await verify.Violations.AnyAsync());
        Assert.Equal("PENDING", (await verify.VendorReports.SingleAsync()).report_status);
    }

    [Fact]
    public async Task A_record_from_a_report_rests_on_the_officers_scan_at_the_slot_after_the_report()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);
        var (ownPayload, _) = await SeedPermitsInTwoWards(f);
        var scan = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest(ownPayload, 10.0001, 106.0001, null), default);

        var detail = await f.NewService().RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null,
            SourceReportId: reportId, InspectionScanId: scan.ScanId), default);

        var evidence = detail.Evidence!;
        Assert.Equal((scan.ScanId, "CUSTOMER_REPORT"), (evidence.InspectionScanId, evidence.Source));
        var report = Assert.Single(evidence.Items, i => i.Kind == "REPORT");
        var visit = Assert.Single(evidence.Items, i => i.Kind == "SCAN");
        Assert.Equal((EvidenceOrigins.Citizen, false), (report.Origin, report.Verified));
        Assert.Equal((EvidenceOrigins.Officer, true, "Cán bộ"), (visit.Origin, visit.Verified, visit.ByName));
        Assert.True(visit.DistanceMeters < 20);
        Assert.DoesNotContain(evidence.Warnings, w => w.Contains("xác minh"));
        // Recorded on the spot: a working week to decide, the limitation a year out.
        Assert.Equal(EvidenceRules.DecisionDueOn(TodayVn, explainedOrVerified: false), evidence.DecisionDueOn);
        Assert.Equal(TodayVn.AddYears(1).AddDays(-1), evidence.LimitationEndsOn);
    }

    [Theory]
    [InlineData(null, null, "GPS")]
    [InlineData(10.01, 106.0, "vượt dung sai")]
    public async Task A_scan_without_a_position_or_away_from_the_slot_does_not_count(double? lat, double? lng, string reason)
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);
        var (ownPayload, _) = await SeedPermitsInTwoWards(f);
        var scan = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest(ownPayload, lat, lng, null), default);

        var refused = await Assert.ThrowsAsync<WardException>(() => f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null,
                SourceReportId: reportId, InspectionScanId: scan.ScanId), default));

        Assert.Equal("inspection_invalid", refused.Code);
        Assert.Contains(reason, refused.Message);
    }

    [Fact]
    public async Task A_scan_made_before_the_report_came_in_does_not_count()
    {
        using var f = await Fixture.Create();
        var (ownPayload, _) = await SeedPermitsInTwoWards(f);
        var scan = await f.NewService().InspectPermitAsync(f.Actor, new InspectWardPermitRequest(ownPayload, 10.0, 106.0, null), default);
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);
        using (var seed = f.NewDb())
        {
            (await seed.VendorReports.SingleAsync()).created_at = DateTime.UtcNow.AddMinutes(1);
            await seed.SaveChangesAsync();
        }

        var refused = await Assert.ThrowsAsync<WardException>(() => f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null,
                SourceReportId: reportId, InspectionScanId: scan.ScanId), default));

        Assert.Contains("sau thời điểm", refused.Message);
    }

    [Fact]
    public async Task A_written_verification_takes_the_place_of_the_scan_and_gives_a_month_to_decide()
    {
        using var f = await Fixture.Create();
        var reportId = await SeedCitizenReport(f, vendorId: 10, slotId: 100);

        var detail = await f.NewService().RecordViolationAsync(f.Actor, new RecordWardViolationRequest(
            null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null,
            SourceReportId: reportId, VerificationNote: VerifiedInWriting), default);

        var verification = Assert.Single(detail.Evidence!.Items, i => i.Kind == "VERIFICATION");
        Assert.Equal((VerifiedInWriting, true), (verification.Note, verification.Verified));
        Assert.Equal(TodayVn.AddMonths(1), detail.Evidence.DecisionDueOn);
    }

    [Fact]
    public async Task A_violation_more_than_a_year_old_or_in_the_future_is_not_recorded()
    {
        using var f = await Fixture.Create();
        Task Record(DateTime occurredAt) => f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null, OccurredAt: occurredAt), default);

        var old = await Assert.ThrowsAsync<WardException>(() => Record(DateTime.UtcNow.AddDays(-400)));
        var ahead = await Assert.ThrowsAsync<WardException>(() => Record(DateTime.UtcNow.AddHours(2)));
        await Record(DateTime.UtcNow.AddDays(-3));

        Assert.Equal(("limitation_passed", "occurred_in_future"), (old.Code, ahead.Code));
        using var verify = f.NewDb();
        var kept = await verify.Violations.SingleAsync();
        Assert.True(kept.occurred_at < kept.recorded_at.AddDays(-2));
    }

    [Fact]
    public async Task A_photo_the_officer_took_with_the_app_camera_is_verified_and_its_hash_is_shown()
    {
        using var f = await Fixture.Create();
        var own = EvidenceFiles.BuildUrl(f.Actor.UserId, "0123456789abcdef0123456789abcdef.jpg");
        var browser = EvidenceFiles.BuildUrl(f.Actor.UserId, "fedcba9876543210fedcba9876543210.jpg");
        using (var seed = f.NewDb())
        {
            seed.EvidenceCaptures.AddRange(
                Capture(own, CaptureMethods.Camera, 10.0, 106.0),
                Capture(browser, CaptureMethods.Web, null, null));
            await seed.SaveChangesAsync();
        }

        var camera = await f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", own), default);
        var upload = await f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", browser), default);

        var taken = Assert.Single(camera.Evidence!.Items);
        Assert.Equal(("PHOTO", true, "ABCD-EF01-2345"), (taken.Kind, taken.Verified, taken.Capture!.ShortHash));
        Assert.Equal(0, taken.DistanceMeters);
        var uploaded = Assert.Single(upload.Evidence!.Items);
        Assert.False(uploaded.Verified);
        Assert.Contains("không chụp trực tiếp", uploaded.Note);
    }

    [Fact]
    public async Task No_decision_is_signed_once_the_limitation_has_run()
    {
        using var f = await Fixture.Create();
        var detail = await f.NewService().RecordViolationAsync(f.Actor,
            new RecordWardViolationRequest(null, 100, 10, "UNAUTHORIZED_BUSINESS_USE", "Lấn vỉa hè", null), default);
        using (var seed = f.NewDb())
        {
            var violation = await seed.Violations.SingleAsync();
            violation.occurred_at = DateTime.UtcNow.AddYears(-1).AddDays(-2);
            violation.recorded_at = DateTime.UtcNow.AddDays(-1);
            await seed.SaveChangesAsync();
        }

        var refused = await Assert.ThrowsAsync<WardException>(() => f.NewService().SanctionViolationAsync(
            f.Actor, detail.ViolationId, new SanctionWardViolationRequest(1, "QĐ-01", null), default));

        Assert.Equal("limitation_passed", refused.Code);
    }

    private static EvidenceCapture Capture(string url, string method, double? lat, double? lng) => new()
    {
        file_url = url,
        original_sha256 = new string('0', 64),
        sha256 = "abcdef0123456789" + new string('9', 48),
        uploaded_by = 1,
        uploader_role = RoleCodes.WardAuthority,
        capture_method = method,
        latitude = (decimal?)lat,
        longitude = (decimal?)lng,
        received_at = DateTime.UtcNow,
    };
}
