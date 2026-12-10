using System.Text.Json;
using StreetBiz.Application.Common.Exceptions;

namespace StreetBiz.Application.Features.VendorLevels;

// Bước 8: the vendor ladder, levels 0-5. Each level lists the checks it needs (VendorLevelDefinitions
// .required_checks); a vendor holds the highest level whose checks -- and every lower level's -- are
// all met. What a vendor may do (sell, apply for a slot, a prime slot) depends on that level.

/// <summary>The check codes a level may require. An unknown code is never met (fail closed).</summary>
public static class LevelChecks
{
    public const string AccountActive = "ACCOUNT_ACTIVE";
    public const string IdentityVerified = "IDENTITY_VERIFIED";
    public const string IdNotExpired = "ID_NOT_EXPIRED";
    public const string RegistrationApproved = "REGISTRATION_APPROVED";
    public const string FoodSafetyOk = "FOOD_SAFETY_OK";
    public const string NoOverduePenalty = "NO_OVERDUE_PENALTY";
    public const string ViolationsBelowThreshold = "VIOLATIONS_BELOW_THRESHOLD";
    public const string SiteInspectionPassed = "SITE_INSPECTION_PASSED";
    public const string PublicNoticeCleared = "PUBLIC_NOTICE_CLEARED";
    public const string OperatingDays = "OPERATING_DAYS";
    public const string NoRecentViolations = "NO_RECENT_VIOLATIONS";

    /// <summary>What the vendor reads, and where the clients send them to fix it ("registration", "penalties", or none).</summary>
    public static (string Label, string? Action) Describe(string code, VendorLevelOptions options) => code switch
    {
        AccountActive => ("Tài khoản đang hoạt động", null),
        IdentityVerified => ("Danh tính đã được xác minh (CCCD đối chiếu)", "registration"),
        IdNotExpired => ("CCCD còn hạn", "registration"),
        RegistrationApproved => ("Hồ sơ hộ kinh doanh đã được duyệt và đang hoạt động", "registration"),
        FoodSafetyOk => ("Đủ điều kiện an toàn thực phẩm (cam kết hoặc giấy chứng nhận còn hạn)", "registration"),
        NoOverduePenalty => ("Không có khoản phạt quá hạn chưa nộp", "penalties"),
        ViolationsBelowThreshold => ($"Dưới {options.ViolationDemotionThreshold} vi phạm trong {options.ViolationWindowDays} ngày", "penalties"),
        SiteInspectionPassed => ("Phường đã kiểm tra thực địa: đạt", null),
        PublicNoticeCleared => ($"Đã niêm yết công khai {options.PublicNoticeDays} ngày, không có ý kiến phản đối", null),
        OperatingDays => ($"Hoạt động ổn định ít nhất {options.ReputationMinDays} ngày", null),
        NoRecentViolations => ($"Không vi phạm trong {options.ReputationViolationWindowDays} ngày gần nhất", null),
        _ => ("Điều kiện không xác định", null),
    };

    /// <summary>Why a level was lost, by the first check that failed (LevelEvents.reason_code).</summary>
    public static string DemotionReason(string failedCheck) => failedCheck switch
    {
        IdNotExpired => "ID_EXPIRED",
        FoodSafetyOk => "FOOD_SAFETY_LAPSED",
        RegistrationApproved => "REGISTRATION_NOT_ACTIVE",
        ViolationsBelowThreshold => "VIOLATIONS_OVER_THRESHOLD",
        NoOverduePenalty => "PENALTY_OVERDUE",
        _ => "CHECK_FAILED:" + failedCheck,
    };
}

/// <summary>Features gated by level; the thresholds are configuration (<see cref="VendorLevelOptions.FeatureLevels"/>).</summary>
public static class VendorFeatures
{
    public const string MenuPublish = "MenuPublish";
    public const string OpenSales = "OpenSales";
    public const string RentalApplication = "RentalApplication";
    public const string PrimeSlot = "PrimeSlot";

    public static string Label(string feature) => feature switch
    {
        MenuPublish => "đăng món",
        OpenSales => "mở gian hàng bán",
        RentalApplication => "nộp đơn thuê ô vỉa hè",
        PrimeSlot => "thuê ô ưu tiên / vị trí đẹp",
        _ => feature,
    };
}

public sealed class VendorLevelOptions
{
    public const string SectionName = "VendorLevels";

    /// <summary>Feature gates: off only for tests that exercise unrelated flows.</summary>
    public bool Enforce { get; set; } = true;

    public Dictionary<string, int> FeatureLevels { get; set; } = new()
    {
        [VendorFeatures.MenuPublish] = 2,
        [VendorFeatures.OpenSales] = 2,
        [VendorFeatures.RentalApplication] = 3,
        [VendorFeatures.PrimeSlot] = 4,
    };

    public int PublicNoticeDays { get; set; } = 7;
    public int ViolationDemotionThreshold { get; set; } = 3;
    public int ViolationWindowDays { get; set; } = 90;
    public int ReputationMinDays { get; set; } = 90;
    public int ReputationViolationWindowDays { get; set; } = 180;

    /// <summary>The demotion/notice job; daily by default.</summary>
    public bool JobEnabled { get; set; } = true;
    public int JobIntervalMinutes { get; set; } = 1440;

    public int LevelFor(string feature) =>
        FeatureLevels.TryGetValue(feature, out var level) ? level : VendorLevelRules.MaxLevel;
}

/// <summary>What the evaluator reads about one vendor (loaded by the infrastructure, judged here).</summary>
public sealed record VendorLevelFacts(
    bool AccountActive,
    bool IdentityVerified,
    DateOnly? IdExpiry,
    string? RegistrationStatus,
    bool FoodSafetyOk,
    int OverduePenalties,
    int ViolationsInWindow,
    int ViolationsInReputationWindow,
    bool SiteInspectionPassed,
    DateTime? NoticeEndsAt,
    int? NoticeObjections,
    DateTime? ApprovedAt);

public sealed record VendorLevelDefinition(int Level, string Name, string Description, IReadOnlyList<string> RequiredChecks)
{
    public static IReadOnlyList<string> ParseChecks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            // A malformed definition must not open the gate: one unknown check keeps the level shut.
            return ["INVALID_DEFINITION"];
        }
    }
}

public sealed record LevelCheckDto(string Code, string Label, bool Met, string? Action);

public sealed record VendorLevelStepDto(int Level, string Name, string Description, bool Reached, IReadOnlyList<LevelCheckDto> Checks);

public sealed record VendorLevelDto(
    long VendorId,
    int CurrentLevel,
    string CurrentName,
    int? StoredLevel,
    IReadOnlyList<VendorLevelStepDto> Levels,
    IReadOnlyList<LevelCheckDto> NextMissing);

public static class VendorLevelRules
{
    public const int MaxLevel = 5;

    /// <summary>Default ladder (also what the seed writes into VendorLevelDefinitions).</summary>
    public static readonly IReadOnlyList<VendorLevelDefinition> Defaults =
    [
        new(0, "Tài khoản", "Có tài khoản người bán đang hoạt động.", [LevelChecks.AccountActive]),
        new(1, "Xác minh danh tính", "CCCD đã được cán bộ đối chiếu và còn hạn.", [LevelChecks.IdentityVerified, LevelChecks.IdNotExpired]),
        new(2, "Hồ sơ hộ kinh doanh đã duyệt", "Được cấp Giấy chứng nhận đăng ký hộ kinh doanh; đủ điều kiện an toàn thực phẩm nếu bán đồ ăn.", [LevelChecks.RegistrationApproved, LevelChecks.FoodSafetyOk]),
        new(3, "Đủ điều kiện thuê ô", "Không nợ phạt quá hạn, vi phạm dưới ngưỡng.", [LevelChecks.NoOverduePenalty, LevelChecks.ViolationsBelowThreshold]),
        new(4, "Đã kiểm tra thực địa", "Phường kiểm tra thực địa đạt và đã niêm yết công khai không có phản đối.", [LevelChecks.SiteInspectionPassed, LevelChecks.PublicNoticeCleared]),
        new(5, "Uy tín", "Vận hành ổn định theo ngưỡng cấu hình, không vi phạm gần đây.", [LevelChecks.OperatingDays, LevelChecks.NoRecentViolations]),
    ];

    public static bool IsMet(string code, VendorLevelFacts f, VendorLevelOptions o, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(nowUtc.AddHours(7));
        return code switch
        {
            LevelChecks.AccountActive => f.AccountActive,
            LevelChecks.IdentityVerified => f.IdentityVerified,
            LevelChecks.IdNotExpired => f.IdExpiry is null || f.IdExpiry.Value >= today,
            LevelChecks.RegistrationApproved => f.RegistrationStatus == "APPROVED",
            LevelChecks.FoodSafetyOk => f.FoodSafetyOk,
            LevelChecks.NoOverduePenalty => f.OverduePenalties == 0,
            LevelChecks.ViolationsBelowThreshold => f.ViolationsInWindow < o.ViolationDemotionThreshold,
            LevelChecks.SiteInspectionPassed => f.SiteInspectionPassed,
            LevelChecks.PublicNoticeCleared => f.NoticeEndsAt is { } ends && ends <= nowUtc && f.NoticeObjections == 0,
            LevelChecks.OperatingDays => f.ApprovedAt is { } approved && approved.AddDays(o.ReputationMinDays) <= nowUtc,
            LevelChecks.NoRecentViolations => f.ViolationsInReputationWindow == 0,
            _ => false,
        };
    }

    /// <summary>The ladder judged against the facts: the level reached and what each level still needs.</summary>
    public static VendorLevelDto Evaluate(
        long vendorId,
        VendorLevelFacts facts,
        IReadOnlyList<VendorLevelDefinition> definitions,
        VendorLevelOptions options,
        DateTime nowUtc,
        int? storedLevel = null)
    {
        var ordered = (definitions.Count > 0 ? definitions : Defaults).OrderBy(d => d.Level).ToList();
        var steps = new List<VendorLevelStepDto>();
        var level = 0;
        var chain = true;
        foreach (var d in ordered)
        {
            var checks = d.RequiredChecks
                .Select(c =>
                {
                    var (label, action) = LevelChecks.Describe(c, options);
                    return new LevelCheckDto(c, label, IsMet(c, facts, options, nowUtc), action);
                })
                .ToList();
            chain = chain && checks.All(c => c.Met);
            if (chain)
            {
                level = d.Level;
            }
            steps.Add(new VendorLevelStepDto(d.Level, d.Name, d.Description, chain, checks));
        }

        var next = steps.FirstOrDefault(s => s.Level == level + 1);
        return new VendorLevelDto(
            vendorId,
            level,
            steps.FirstOrDefault(s => s.Level == level)?.Name ?? string.Empty,
            storedLevel,
            steps,
            next?.Checks.Where(c => !c.Met).ToList() ?? []);
    }

    /// <summary>Every unmet check between the vendor's level and <paramref name="required"/> (the 403's to-do list).</summary>
    public static IReadOnlyList<LevelCheckDto> MissingFor(VendorLevelDto evaluation, int required) =>
        evaluation.Levels
            .Where(s => s.Level > evaluation.CurrentLevel && s.Level <= required)
            .SelectMany(s => s.Checks.Where(c => !c.Met))
            .ToList();

    /// <summary>The first failed check of the lowest level lost (for a demotion's reason code).</summary>
    public static string? FirstFailedBelow(VendorLevelDto evaluation, int previousLevel) =>
        evaluation.Levels
            .Where(s => s.Level > evaluation.CurrentLevel && s.Level <= previousLevel)
            .SelectMany(s => s.Checks.Where(c => !c.Met))
            .Select(c => c.Code)
            .FirstOrDefault();
}

/// <summary>403: the vendor's level is below what the feature needs; carries the to-do list.</summary>
public sealed class VendorLevelRequiredException(string feature, int requiredLevel, int currentLevel, IReadOnlyList<LevelCheckDto> missing)
    : AppException($"Cần đạt cấp {requiredLevel} để {VendorFeatures.Label(feature)} (hiện tại: cấp {currentLevel}).")
{
    public string Feature { get; } = feature;
    public int RequiredLevel { get; } = requiredLevel;
    public int CurrentLevel { get; } = currentLevel;
    public IReadOnlyList<LevelCheckDto> Missing { get; } = missing;
    public override int StatusCode => 403;
    public override string ErrorCode => "LEVEL-REQUIRED";
}

// ---- Site inspections and public notices (ward side) ----

public sealed record ScheduleInspectionRequest(long VendorId, long? LocationId, DateTime ScheduledAt, string? Note);

/// <summary>The four points the officer checks on site.</summary>
public sealed record InspectionChecklist(bool CorrectLocation, bool CorrectBusinessLine, bool Hygiene, bool WalkwayClear)
{
    public bool AllPassed => CorrectLocation && CorrectBusinessLine && Hygiene && WalkwayClear;
}

public sealed record InspectionResultRequest(string Result, InspectionChecklist Checklist, IReadOnlyList<string>? Photos, string? Note);

public sealed record SiteInspectionDto(
    long Id,
    long VendorId,
    string VendorName,
    long? LocationId,
    string? Address,
    DateTime ScheduledAt,
    DateTime? DoneAt,
    string? Result,
    InspectionChecklist? Checklist,
    IReadOnlyList<string> Photos,
    string? InspectorName,
    string? Note);

public sealed record PublicNoticeDto(
    long Id,
    long VendorId,
    string VendorName,
    string Content,
    DateTime StartsAt,
    DateTime EndsAt,
    int ObjectionsCount,
    bool Running);

public sealed record RecordObjectionRequest(string Note);

/// <summary>A vendor at level 3 the ward has not yet scheduled to inspect.</summary>
public sealed record InspectionCandidateDto(long VendorId, string VendorName, long? LocationId, string? Address, int CurrentLevel);

public static class InspectionResults
{
    public const string Pass = "PASS";
    public const string Fail = "FAIL";
}

public static class VendorLevelMessages
{
    public const string PassNeedsAllChecks = "Kết quả 'Đạt' cần đủ cả 4 tiêu chí: đúng vị trí, đúng ngành, vệ sinh, không lấn lối đi.";
    public const string AlreadyDone = "Lịch kiểm tra này đã có kết quả.";
    public const string InspectionNotFound = "Không tìm thấy lịch kiểm tra thực địa tại phường của bạn.";
    public const string NoticeNotFound = "Không tìm thấy niêm yết tại phường của bạn.";
    public const string NoticeEnded = "Niêm yết đã kết thúc; không ghi nhận thêm ý kiến.";
    public const string VendorNotInWard = "Người bán không có hồ sơ hộ kinh doanh tại phường của bạn.";
    public const string NotVendor = "Tài khoản hiện tại không phải người bán.";
}

public interface IVendorLevelService
{
    /// <summary>The caller's ladder, evaluated now.</summary>
    Task<VendorLevelDto> GetMineAsync(CancellationToken ct);

    Task<VendorLevelDto> EvaluateAsync(long vendorId, CancellationToken ct);

    /// <summary>Evaluates and, when the level moved, stores it with a LevelEvent and a notification.</summary>
    Task<VendorLevelDto> RecalculateAsync(long vendorId, string reasonCode, long? actorId, CancellationToken ct);

    /// <summary>Throws <see cref="VendorLevelRequiredException"/> when the caller is below the feature's level.</summary>
    Task RequireAsync(string feature, CancellationToken ct);

    /// <summary>Same, for a vendor already known (e.g. inside a handler).</summary>
    Task RequireAsync(long vendorId, string feature, CancellationToken ct);

    /// <summary>For a rental application: a prime slot (SidewalkSlots.is_prime) needs <see cref="VendorFeatures.PrimeSlot"/>.</summary>
    Task RequireForSlotAsync(long slotId, CancellationToken ct);
}

public interface IWardVendorLevelService
{
    Task<VendorLevelDto> GetVendorLevelAsync(long vendorId, CancellationToken ct);
    Task<IReadOnlyList<InspectionCandidateDto>> CandidatesAsync(CancellationToken ct);
    Task<IReadOnlyList<SiteInspectionDto>> InspectionsAsync(bool open, CancellationToken ct);
    Task<SiteInspectionDto> ScheduleAsync(ScheduleInspectionRequest request, CancellationToken ct);
    Task<SiteInspectionDto> RecordResultAsync(long inspectionId, InspectionResultRequest request, CancellationToken ct);
    Task<IReadOnlyList<PublicNoticeDto>> NoticesAsync(bool runningOnly, CancellationToken ct);
    Task<PublicNoticeDto> RecordObjectionAsync(long noticeId, RecordObjectionRequest request, CancellationToken ct);

    /// <summary>Anyone: the notices running in a ward (business name and content only).</summary>
    Task<IReadOnlyList<PublicNoticeDto>> PublicRunningAsync(int wardUnitId, CancellationToken ct);
}
