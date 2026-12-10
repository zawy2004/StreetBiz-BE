namespace StreetBiz.Application.Features.RegistrationChanges;

// Bước 9: procedures after the certificate (Phụ lục II Thông tư 68/2025), through the ward's
// Bước 5 steps. SUSPEND, RESUME and TERMINATE are notices: recorded when the ward receives them.
// CHANGE and REISSUE are decided (reception -> specialist opinion -> approver). WITHDRAW_PROCEDURE
// stops a procedure still undecided as soon as it is filed.

public static class ChangeKinds
{
    public const string Change = "CHANGE";
    public const string Suspend = "SUSPEND";
    public const string Resume = "RESUME";
    public const string Terminate = "TERMINATE";
    public const string WithdrawProcedure = "WITHDRAW_PROCEDURE";
    public const string Reissue = "REISSUE";

    public static readonly IReadOnlyList<string> All = [Change, Suspend, Resume, Terminate, WithdrawProcedure, Reissue];

    /// <summary>Notices take effect when received; the others wait for a decision.</summary>
    public static bool IsNotice(string kind) => kind is Suspend or Resume or Terminate;

    public static bool IsDecided(string kind) => kind is Change or Reissue;

    public static string Form(string kind) => kind switch
    {
        Change => "Mẫu số 2",
        Suspend or Resume => "Mẫu số 3",
        Terminate => "Mẫu số 4",
        Reissue => "Mẫu số 5",
        WithdrawProcedure => "Mẫu số 6",
        _ => "",
    };

    public static string Label(string kind) => kind switch
    {
        Change => "Thông báo thay đổi nội dung đăng ký hộ kinh doanh",
        Suspend => "Thông báo tạm ngừng kinh doanh",
        Resume => "Thông báo tiếp tục kinh doanh trước thời hạn đã thông báo",
        Terminate => "Thông báo chấm dứt hoạt động hộ kinh doanh",
        Reissue => "Đề nghị cấp lại Giấy chứng nhận đăng ký hộ kinh doanh",
        WithdrawProcedure => "Đề nghị dừng thực hiện thủ tục đăng ký hộ kinh doanh",
        _ => kind,
    };

    /// <summary>Working days the ward has, from reception.</summary>
    public static int ProcessingDays(string kind) => kind is Change or Reissue ? 3 : 0;
}

public static class ChangeStatuses
{
    public const string Submitted = "SUBMITTED";
    public const string Received = "RECEIVED";
    public const string PendingApproval = "PENDING_APPROVAL";
    public const string Approved = "APPROVED";
    /// <summary>A notice the ward received and applied (suspension, resumption, termination, withdrawal).</summary>
    public const string Recorded = "RECORDED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";

    public static bool IsOpen(string status) => status is Submitted or Received or PendingApproval;

    public static string Label(string status) => status switch
    {
        Submitted => "Chờ tiếp nhận",
        Received => "Đang thẩm định",
        PendingApproval => "Chờ phê duyệt",
        Approved => "Đã duyệt",
        Recorded => "Đã ghi nhận",
        Rejected => "Từ chối",
        Withdrawn => "Đã dừng thủ tục",
        _ => status,
    };
}

/// <summary>The fields a Mẫu số 2 may change.</summary>
public static class ChangeFields
{
    public const string Name = "name";
    public const string Address = "address";
    public const string Ward = "ward";
    public const string BusinessLine = "businessLine";
    public const string Capital = "capital";
    public const string Owner = "owner";
    public const string Members = "members";

    public static string Label(string field) => field switch
    {
        Name => "Tên hộ kinh doanh",
        Address => "Địa chỉ trụ sở",
        Ward => "Phường",
        BusinessLine => "Ngành, nghề kinh doanh",
        Capital => "Vốn kinh doanh",
        Owner => "Chủ hộ kinh doanh",
        Members => "Thành viên hộ gia đình",
        _ => field,
    };
}

public static class ChangeMessages
{
    public const string NotFound = "Không tìm thấy yêu cầu tại phường của bạn.";
    public const string NeedsCertificate = "Thủ tục này chỉ thực hiện được khi hộ kinh doanh đã có Giấy chứng nhận và đang hoạt động.";
    public const string NeedsSuspended = "Hộ kinh doanh không ở trạng thái tạm ngừng.";
    public const string NothingChanged = "Chưa có nội dung thay đổi nào khác với Giấy chứng nhận hiện tại.";
    public const string OpenAlready = "Đã có một yêu cầu cùng loại đang được xử lý.";
    public const string SuspendDates = "Ngày tiếp tục kinh doanh phải sau ngày bắt đầu tạm ngừng, và ngày bắt đầu không trước hôm nay.";
    public const string ReasonRequired = "Cần ghi lý do.";
    public const string OwnerNeedsAuthorization = "Đổi chủ hộ hoặc thành viên cần biên bản họp hoặc văn bản ủy quyền mới (tải lên sau khi được cấp Giấy chứng nhận).";
    public const string WardNotFound = "Không tìm thấy phường mới.";
    public const string HasActiveRental = "HKD-14: Hộ kinh doanh còn hợp đồng thuê ô vỉa hè đang hiệu lực; chấm dứt hoặc trả ô trước khi chấm dứt hoạt động.";
    public const string HasFeeDebt = "HKD-14: Hộ kinh doanh còn nợ phí thuê ô; nộp đủ trước khi chấm dứt hoạt động.";
    public const string NothingToWithdraw = "Không có thủ tục nào đang chờ quyết định để dừng.";
    public const string StatusChanged = "Yêu cầu đã được xử lý bởi cán bộ khác. Tải lại để xem trạng thái mới.";
    public const string SelfApproval = "Bạn đã ghi ý kiến thẩm định yêu cầu này nên không tự quyết định; lãnh đạo khác của phường sẽ phê duyệt.";
    public const string NotDecided = "Loại yêu cầu này được ghi nhận khi tiếp nhận, không qua bước thẩm định và quyết định.";
}

public sealed record MemberChange(string FullName, string? IdNumber, string? RelationshipToOwner, DateOnly? DateOfBirth);

/// <summary>Mẫu số 2: only the fields given are changed.</summary>
public sealed record ChangeInput(
    string? Name = null,
    string? Address = null,
    int? WardUnitId = null,
    string? BusinessLine = null,
    string? BusinessLineCode = null,
    decimal? CapitalAmount = null,
    string? OwnerName = null,
    string? OwnerIdNumber = null,
    IReadOnlyList<MemberChange>? Members = null,
    long? AuthorizationEvidenceId = null);

public sealed record FileChangeRequest(
    string Kind,
    ChangeInput? Change = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    string? Reason = null,
    long? TargetChangeRequestId = null);

public sealed record FieldChangeDto(string Field, string Label, string? OldValue, string? NewValue);

public sealed record ChangeRequestDto(
    long Id,
    long RegistrationId,
    string RegistrationName,
    string Kind,
    string KindLabel,
    string Form,
    string Status,
    string StatusLabel,
    int WardUnitId,
    string? ReceiptNumber,
    DateOnly? DueDate,
    DateTime CreatedAt,
    DateTime? DecidedAt,
    string? DecisionReason,
    IReadOnlyList<FieldChangeDto> Changes,
    DateOnly? FromDate,
    DateOnly? ToDate,
    string? Reason,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<ChangeStepDto> Timeline);

public sealed record ChangeStepDto(string Step, string Outcome, string OfficerName, string? Opinion, DateTime CreatedAt);

public sealed record RegistrationHistoryDto(long Id, int Version, long? ChangeRequestId, string Snapshot, DateTime CreatedAt);

public sealed record ReceiveChangeRequest(bool Complete, string? Reason);

public sealed record ChangeOpinionRequest(string Opinion, string Reason);

public sealed record ChangeDecisionRequest(string Decision, string Reason);

public sealed record GeneratedForm(byte[] Content, string ContentType, string FileName);

public interface IRegistrationChangeService
{
    Task<IReadOnlyList<ChangeRequestDto>> ListMineAsync(long registrationId, CancellationToken ct);
    Task<ChangeRequestDto> FileAsync(long registrationId, FileChangeRequest request, CancellationToken ct);
    Task<GeneratedForm> VendorFormAsync(long registrationId, long requestId, CancellationToken ct);
    Task<IReadOnlyList<RegistrationHistoryDto>> VendorHistoryAsync(long registrationId, CancellationToken ct);

    Task<IReadOnlyList<ChangeRequestDto>> WardListAsync(bool open, CancellationToken ct);
    Task<ChangeRequestDto> WardGetAsync(long requestId, CancellationToken ct);
    Task<ChangeRequestDto> ReceiveAsync(long requestId, ReceiveChangeRequest request, CancellationToken ct);
    Task<ChangeRequestDto> OpinionAsync(long requestId, ChangeOpinionRequest request, CancellationToken ct);
    Task<ChangeRequestDto> DecideAsync(long requestId, ChangeDecisionRequest request, CancellationToken ct);
    Task<GeneratedForm> WardFormAsync(long requestId, CancellationToken ct);
    Task<IReadOnlyList<RegistrationHistoryDto>> WardHistoryAsync(long registrationId, CancellationToken ct);
}
