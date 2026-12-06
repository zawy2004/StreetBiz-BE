namespace StreetBiz.Application.Common.Security;

/// <summary>BusinessRegistrations.vendor_type values (DB CHECK).</summary>
public static class VendorTypes
{
    public const string FixedStorefront = "FIXED_STOREFRONT";
    public const string Itinerant = "ITINERANT";
    public static readonly string[] All = [FixedStorefront, Itinerant];
}

/// <summary>BusinessRegistrations.registration_status values (DB CHECK).</summary>
public static class RegistrationStatuses
{
    public const string Draft = "DRAFT";
    public const string Submitted = "SUBMITTED";
    public const string UnderReview = "UNDER_REVIEW";
    public const string MoreInformationRequired = "MORE_INFORMATION_REQUIRED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";

    /// <summary>Statuses that count as an active, in-flight application (BR-09).</summary>
    public static readonly string[] ActivePending = [Submitted, UnderReview];

    /// <summary>Statuses a vendor may still edit (REG-04, BR-62).</summary>
    public static readonly string[] Editable = [Draft, Submitted, MoreInformationRequired];

    /// <summary>
    /// The only legal moves. Vendor edits, withdrawals and ward decisions all go through this
    /// table, so an officer cannot approve a withdrawn or rejected file, flip a decision after
    /// the fact, or review something still being drafted. REJECTED and WITHDRAWN are terminal:
    /// the vendor files a new registration instead.
    /// </summary>
    private static readonly Dictionary<string, string[]> Transitions = new()
    {
        [Draft] = [Submitted, Withdrawn],
        [Submitted] = [UnderReview, MoreInformationRequired, Approved, Rejected, Withdrawn],
        [UnderReview] = [MoreInformationRequired, Approved, Rejected, Withdrawn],
        [MoreInformationRequired] = [Submitted, Withdrawn],
        [Approved] = [Withdrawn],
        [Rejected] = [],
        [Withdrawn] = [],
    };

    /// <summary>A same-status "move" is allowed only where re-saving is meaningful (a SUBMITTED edit).</summary>
    public static bool CanTransition(string from, string to) =>
        Transitions.TryGetValue(from, out var next) && (next.Contains(to) || (from == to && from == Submitted));

    /// <summary>Statuses from which <paramref name="to"/> is reachable.</summary>
    public static string[] SourcesOf(string to) =>
        Transitions.Keys.Where(from => CanTransition(from, to)).ToArray();
}

/// <summary>RegistrationEvidence.evidence_type values (DB CHECK).</summary>
public static class EvidenceTypes
{
    /// <summary>CCCD mặt trước — id, họ tên, ngày sinh, giới tính, quốc tịch, địa chỉ thường trú.</summary>
    public const string IdentityDocument = "IDENTITY_DOCUMENT";

    /// <summary>CCCD mặt sau — dân tộc, ngày cấp, nơi cấp (không có ở mặt trước).</summary>
    public const string IdentityDocumentBack = "IDENTITY_DOCUMENT_BACK";

    /// <summary>Ảnh chân dung chụp trực tiếp, dùng kiểm tra người thật (VNPT eKYC liveness); cán bộ phường so với ảnh CCCD bằng mắt.</summary>
    public const string PortraitSelfie = "PORTRAIT_SELFIE";

    /// <summary>
    /// A sub-licence for a conditional business line, offered but never required: the household
    /// business certificate is what this procedure issues, so it cannot be an input to it.
    /// </summary>
    public const string BusinessLicense = "BUSINESS_LICENSE";
    public const string AddressProof = "ADDRESS_PROOF";
    public const string Other = "OTHER";

    // ---- When household members register the business together (hồ sơ đăng ký hộ kinh doanh, items ii-iv) ----

    /// <summary>Copy of a household member's legal ID (CCCD/passport): one file per member.</summary>
    public const string HouseholdMemberId = "HOUSEHOLD_MEMBER_ID";

    /// <summary>Copy of the household members' meeting minutes on founding the business.</summary>
    public const string HouseholdMeetingMinutes = "HOUSEHOLD_MEETING_MINUTES";

    /// <summary>Copy of the members' authorisation of one member as the household head.</summary>
    public const string HouseholdAuthorization = "HOUSEHOLD_AUTHORIZATION";

    public static readonly string[] All =
    [
        IdentityDocument, IdentityDocumentBack, PortraitSelfie, BusinessLicense, AddressProof, Other,
        HouseholdMemberId, HouseholdMeetingMinutes, HouseholdAuthorization,
    ];

    /// <summary>Types that hold several files; every other type keeps one file (a new upload replaces it).</summary>
    public static bool AllowsSeveral(string evidenceType) =>
        evidenceType is Other or HouseholdMemberId;

    /// <summary>
    /// BR-07: documents that must be on file before a registration is filed or approved.
    /// Both sides of the owner's CCCD, for every vendor type -- dân tộc/ngày cấp/nơi cấp only
    /// exist on the back (see VnptEkycService). When household members register the business
    /// together, also each member's ID, the members' meeting minutes and the authorisation of
    /// the household head. Mirrors `requiredEvidence()` in the web and app wizards so the rule
    /// is enforced server-side too (CR-04). The portrait is offered but never required: failing
    /// a third-party liveness call must never be what blocks a citizen from filing.
    /// </summary>
    public static string[] RequiredFor(int householdMemberCount) =>
        householdMemberCount > 0
            ? [IdentityDocument, IdentityDocumentBack, HouseholdMemberId, HouseholdMeetingMinutes, HouseholdAuthorization]
            : [IdentityDocument, IdentityDocumentBack];

    /// <summary>
    /// Vietnamese names of the required documents not yet on file; empty when complete.
    /// <paramref name="attached"/> lists one entry per file, so a household of three members
    /// needs three member-ID files.
    /// </summary>
    public static IReadOnlyList<string> Missing(int householdMemberCount, IEnumerable<string> attached)
    {
        var files = attached.ToList();
        var missing = RequiredFor(householdMemberCount)
            .Where(type => !files.Contains(type))
            .Select(Label)
            .ToList();

        var memberIds = files.Count(type => type == HouseholdMemberId);
        if (memberIds > 0 && memberIds < householdMemberCount)
        {
            missing.Add($"{Label(HouseholdMemberId)} (mới có {memberIds}/{householdMemberCount} thành viên)");
        }

        return missing;
    }

    /// <summary>Vietnamese labels, matching EVIDENCE_LABELS in the SPA.</summary>
    public static string Label(string evidenceType) => evidenceType switch
    {
        IdentityDocument => "CCCD mặt trước",
        IdentityDocumentBack => "CCCD mặt sau",
        PortraitSelfie => "Ảnh chân dung",
        BusinessLicense => "Giấy phép kinh doanh (ngành có điều kiện)",
        AddressProof => "Giấy tờ địa chỉ",
        HouseholdMemberId => "Giấy tờ pháp lý của thành viên hộ gia đình",
        HouseholdMeetingMinutes => "Biên bản họp thành viên hộ gia đình",
        HouseholdAuthorization => "Văn bản ủy quyền làm chủ hộ kinh doanh",
        _ => "Giấy tờ khác",
    };
}

/// <summary>BusinessRegistrations.owner_gender values (Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC).</summary>
public static class OwnerGenders
{
    public const string Male = "MALE";
    public const string Female = "FEMALE";
    public const string Other = "OTHER";
    public static readonly string[] All = [Male, Female, Other];
}

/// <summary>BusinessRegistrations.id_type values -- the legal document type backing owner identity.</summary>
public static class OwnerIdTypes
{
    /// <summary>Căn cước công dân gắn chip / Căn cước (Luật Căn cước 2023).</summary>
    public const string CitizenId = "CCCD";
    public const string Passport = "PASSPORT";
    public static readonly string[] All = [CitizenId, Passport];
}

/// <summary>Messages for the Vendor Business Registration workflow (REG), in Vietnamese.</summary>
public static class RegMessages
{
    public const string Submitted = "Đã nộp hồ sơ đăng ký kinh doanh.";                                // MSG09
    public const string DraftSaved = "Đã lưu bản nháp hồ sơ đăng ký.";
    public const string SelectVendorType = "Vui lòng chọn loại hình kinh doanh.";                      // MSG10
    public const string DuplicatePending = "Bạn đang có một hồ sơ chờ xét duyệt. Vui lòng chờ kết quả hoặc rút hồ sơ đó trước."; // BR-09

    // Mỗi cá nhân / thành viên hộ gia đình chỉ được đăng ký 01 hộ kinh doanh trên phạm vi toàn quốc.
    // The vendor never learns whose registration holds the number: that is another person's data.
    public const string OneHouseholdPerPerson =
        "Số CCCD của chủ hộ hoặc của một thành viên hộ gia đình trong hồ sơ này đã đứng tên trong hồ sơ hộ kinh doanh của một tài khoản khác. " +
        "Mỗi cá nhân hoặc thành viên hộ gia đình chỉ được đăng ký 01 hộ kinh doanh trên phạm vi toàn quốc; vi phạm có thể bị xử phạt hành chính và buộc khắc phục hậu quả. " +
        "Vui lòng kiểm tra lại thông tin, hoặc liên hệ UBND phường nếu số CCCD bị sử dụng sai.";
    public const string OneHouseholdPerPersonApprovalBlocked =
        "Không thể duyệt: số CCCD của chủ hộ hoặc thành viên hộ gia đình trong hồ sơ này đã đứng tên hộ kinh doanh đã được duyệt của một tài khoản khác (hồ sơ {0}). " +
        "Mỗi cá nhân hoặc thành viên hộ gia đình chỉ được đăng ký 01 hộ kinh doanh trên phạm vi toàn quốc. Vui lòng từ chối hoặc yêu cầu bổ sung thông tin.";
    public const string FixedNeedsAddress = "Cửa hàng cố định cần nhập địa chỉ kinh doanh.";           // BR-07
    public const string UploadValidDocument = "Vui lòng tải lên giấy tờ tuỳ thân hoặc giấy phép kinh doanh hợp lệ."; // MSG14
    public const string NotEditable = "Hồ sơ không thể chỉnh sửa vì {0}.";                             // MSG62
    public const string Withdrawn = "Đã rút hồ sơ đăng ký.";
    public const string IllegalTransition = "Không thể chuyển hồ sơ từ trạng thái \"{0}\" sang \"{1}\".";
    public const string ConcurrentChange = "Hồ sơ vừa được cập nhật bởi một thao tác khác. Vui lòng tải lại.";
    public const string MissingRequiredEvidence = "Hồ sơ còn thiếu giấy tờ bắt buộc: {0}.";
    public const string EvidenceAlreadyUsed = "Tệp này đã được đính kèm vào một hồ sơ khác.";
    public const string EvidenceNotFound = "Không tìm thấy giấy tờ đã đính kèm.";
    public const string OwnerTooYoung = "Chủ hộ kinh doanh phải đủ 18 tuổi.";
    public const string DateMustBePast = "Ngày không được ở tương lai.";
    public const string CoordinatesInvalid = "Toạ độ vị trí không hợp lệ.";
    public const string FieldTooLong = "Nội dung quá dài.";
    public const string WithdrawBlockedActiveContract = "Không thể rút hồ sơ khi đang có hợp đồng thuê ô vỉa hè hiệu lực.";
    public const string NotAVendor = "Chỉ tài khoản Hộ kinh doanh mới quản lý được hồ sơ đăng ký.";
    public const string NotFound = "Không tìm thấy hồ sơ đăng ký.";
    public const string DisplayNameRequired = "Vui lòng nhập tên hộ kinh doanh.";
    public const string DisplayNameTooLong = "Tên hộ kinh doanh tối đa 180 ký tự.";

    /// <summary>Vietnamese wording for the status inserted into <see cref="NotEditable"/>.</summary>
    public static string StatusWord(string status) => status switch
    {
        RegistrationStatuses.Approved => "đã được duyệt",
        RegistrationStatuses.Rejected => "đã bị từ chối",
        RegistrationStatuses.Withdrawn => "đã được rút",
        RegistrationStatuses.UnderReview => "đang được xét duyệt",
        _ => status,
    };

    // ---- Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC: chủ hộ kinh doanh ----
    public const string OwnerDateOfBirthRequired = "Vui lòng nhập ngày sinh của chủ hộ kinh doanh.";
    public const string OwnerGenderRequired = "Vui lòng chọn giới tính của chủ hộ kinh doanh.";
    public const string OwnerNationalityRequired = "Vui lòng nhập quốc tịch của chủ hộ kinh doanh.";
    public const string IdTypeRequired = "Vui lòng chọn loại giấy tờ pháp lý (CCCD hoặc hộ chiếu).";
    public const string IdIssuedDateRequired = "Vui lòng nhập ngày cấp giấy tờ pháp lý.";
    public const string IdIssuedPlaceRequired = "Vui lòng nhập nơi cấp giấy tờ pháp lý.";
    public const string PermanentAddressRequired = "Vui lòng nhập địa chỉ thường trú theo CCCD.";

    // ---- Ngành nghề, quy mô hộ kinh doanh ----
    public const string BusinessLineRequired = "Vui lòng nhập ngành, nghề kinh doanh.";
    public const string CapitalAmountRequired = "Vui lòng nhập vốn kinh doanh (VNĐ).";
    public const string LaborCountRequired = "Vui lòng nhập số lao động.";
    public const string PlannedStartDateRequired = "Vui lòng nhập ngày dự kiến bắt đầu hoạt động.";

    // ---- Cam kết ATTP / thành viên hộ gia đình ----
    public const string FoodSafetyCommitmentRequired = "Vui lòng xác nhận cam kết bảo đảm an toàn thực phẩm.";
    public const string HouseholdMemberNameRequired = "Vui lòng nhập họ tên đầy đủ của thành viên hộ gia đình.";

    // ---- Xác minh danh tính thủ công (KYC gate, BR-41) ----
    public const string IdentityVerificationRequiredForApproval =
        "Cán bộ phải xác nhận đã đối chiếu CCCD của chủ hộ kinh doanh trước khi duyệt hồ sơ. AI chỉ hỗ trợ trích xuất/đối chiếu, không thay thế xác minh của cán bộ.";
    public const string IdentityVerificationNoteRequired = "Vui lòng ghi chú ngắn gọn cách đối chiếu CCCD (ví dụ: đối chiếu trực tiếp tại UBND phường, ngày ...).";
}
