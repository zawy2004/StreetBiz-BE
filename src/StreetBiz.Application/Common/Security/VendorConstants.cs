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

    /// <summary>
    /// Bước 4/5: the reception desk accepted the filing. It carries its receipt number
    /// ({ward}-{yyMMdd}-{0001}), when it was received and the day the result is due.
    /// </summary>
    public const string Received = "RECEIVED";
    public const string UnderReview = "UNDER_REVIEW";

    /// <summary>Bước 5: the specialist has given an opinion; the file waits for the approver's decision.</summary>
    public const string PendingApproval = "PENDING_APPROVAL";

    /// <summary>Bước 5/6: approved by the approver; the (simulated) tax registration is issuing the household business code.</summary>
    public const string AwaitingTaxCode = "AWAITING_TAX_CODE";

    /// <summary>Bước 9: the household business has suspended trading (Mẫu số 3) until a date.</summary>
    public const string Suspended = "SUSPENDED";

    public const string MoreInformationRequired = "MORE_INFORMATION_REQUIRED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Withdrawn = "WITHDRAWN";

    /// <summary>
    /// The household business has stopped (chấm dứt hoạt động). Terminal; no workflow leads here
    /// yet -- it exists so BR-06 already treats a terminated household as no longer holding anyone.
    /// </summary>
    public const string Terminated = "TERMINATED";

    public static readonly string[] All =
        [Draft, Submitted, Received, UnderReview, PendingApproval, AwaitingTaxCode, MoreInformationRequired,
            Approved, Suspended, Rejected, Withdrawn, Terminated];

    /// <summary>A registration in one of these no longer holds its vendor or its people (BR-06).</summary>
    public static readonly string[] Ended = [Rejected, Withdrawn, Terminated];

    /// <summary>
    /// BR-06: every status but <see cref="Ended"/>, drafts included. A vendor has at most one live
    /// registration, and an identification number stands in at most one live registration.
    /// </summary>
    public static readonly string[] Live =
        [Draft, Submitted, Received, UnderReview, PendingApproval, AwaitingTaxCode, MoreInformationRequired, Approved, Suspended];

    public static bool IsLive(string status) => Live.Contains(status);

    /// <summary>Statuses that count as an active, in-flight application (BR-09).</summary>
    public static readonly string[] ActivePending = [Submitted, Received, UnderReview, PendingApproval, AwaitingTaxCode];

    /// <summary>Filed and waiting on the ward (its clock runs): the same set as <see cref="ActivePending"/>.</summary>
    public static bool IsWithWard(string? status) =>
        status is Submitted or Received or UnderReview or PendingApproval or AwaitingTaxCode;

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
        // Bước 5: reception -> assignment -> review (specialist) -> decision (approver).
        [Draft] = [Submitted, Withdrawn],
        [Submitted] = [Received, MoreInformationRequired, Withdrawn],
        [Received] = [UnderReview, Withdrawn],
        [UnderReview] = [PendingApproval, Withdrawn],
        [PendingApproval] = [AwaitingTaxCode, Approved, MoreInformationRequired, Rejected, UnderReview, Withdrawn],
        // Bước 6: the code arrives (APPROVED) or the gateway refuses (back to the approver).
        [AwaitingTaxCode] = [Approved, PendingApproval],
        [MoreInformationRequired] = [Submitted, Withdrawn],
        [Approved] = [Withdrawn, Suspended, Terminated],
        [Suspended] = [Approved, Terminated],
        [Rejected] = [],
        [Withdrawn] = [],
        [Terminated] = [],
    };

    /// <summary>A same-status "move" is allowed only where re-saving is meaningful (a SUBMITTED edit).</summary>
    public static bool CanTransition(string from, string to) =>
        Transitions.TryGetValue(from, out var next) && (next.Contains(to) || (from == to && from == Submitted));

    /// <summary>Statuses from which <paramref name="to"/> is reachable.</summary>
    public static string[] SourcesOf(string to) =>
        Transitions.Keys.Where(from => CanTransition(from, to)).ToArray();
}

/// <summary>
/// BusinessRegistrations.entry_route (DB CHECK): how the vendor comes to the register (Bước 2).
/// </summary>
public static class EntryRoutes
{
    /// <summary>
    /// The household already holds a Giấy chứng nhận đăng ký hộ kinh doanh: the vendor types its code,
    /// date and issuer and uploads a photo; the officer compares it with the original and confirms.
    /// No fee and no certificate of ours.
    /// </summary>
    public const string ExistingCertificate = "EXISTING_CERTIFICATE";

    /// <summary>The full Mẫu số 1 filing (Thông tư 68/2025/TT-BTC).</summary>
    public const string NewRegistration = "NEW_REGISTRATION";

    /// <summary>
    /// A low-income street or mobile vendor who need not register a household business (khoản 3
    /// Điều 82 Nghị định 168/2025/NĐ-CP), outside every conditional line. ITINERANT only. The result
    /// is a "Hồ sơ người bán", never a household business, and carries no household code.
    /// </summary>
    public const string ExemptItinerant = "EXEMPT_ITINERANT";

    public static readonly string[] All = [ExistingCertificate, NewRegistration, ExemptItinerant];

    /// <summary>Whether the registration is (or names) a household business, as opposed to a seller's file.</summary>
    public static bool IsHousehold(string? route) => route != ExemptItinerant;

    /// <summary>Whether the ward runs the issuing procedure (name, line, fee, certificate) for this route.</summary>
    public static bool IssuesCertificate(string? route) => route is null or NewRegistration;
}

/// <summary>BusinessLocations.location_status values (DB CHECK).</summary>
public static class LocationStatuses
{
    /// <summary>Added by the vendor; waits for the ward of the location.</summary>
    public const string Pending = "PENDING";
    public const string Active = "ACTIVE";
    public const string Closed = "CLOSED";
    public const string Rejected = "REJECTED";
    public static readonly string[] All = [Pending, Active, Closed, Rejected];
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

    /// <summary>Photo of the Giấy chứng nhận đăng ký hộ kinh doanh the household already holds (EXISTING_CERTIFICATE).</summary>
    public const string BusinessCertificate = "BUSINESS_CERTIFICATE";

    /// <summary>Bước 7: the household head's authorisation of the person filing for them (HKD-11).</summary>
    public const string FilerAuthorization = "FILER_AUTHORIZATION";

    /// <summary>Bước 7: Giấy chứng nhận cơ sở đủ điều kiện ATTP, for a food business that is not street food.</summary>
    public const string FoodSafetyCertificate = "FOOD_SAFETY_CERTIFICATE";

    public static readonly string[] All =
    [
        IdentityDocument, IdentityDocumentBack, PortraitSelfie, BusinessLicense, AddressProof, Other,
        HouseholdMemberId, HouseholdMeetingMinutes, HouseholdAuthorization, BusinessCertificate,
        FilerAuthorization, FoodSafetyCertificate,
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
    /// <remarks>
    /// By entry route: a household that already holds a certificate adds a photo of it and nothing
    /// about its members (they were checked when it was issued); an exempt street vendor needs only
    /// the CCCD.
    /// </remarks>
    public static string[] RequiredFor(int householdMemberCount, string? entryRoute = null) => entryRoute switch
    {
        EntryRoutes.ExistingCertificate => [IdentityDocument, IdentityDocumentBack, BusinessCertificate],
        EntryRoutes.ExemptItinerant => [IdentityDocument, IdentityDocumentBack],
        // Bước 7: the members' authorisation OR their meeting minutes -- either one (HKD-10, see
        // LacksHouseholdAuthorization) -- so neither is listed here.
        _ => householdMemberCount > 0
            ? [IdentityDocument, IdentityDocumentBack, HouseholdMemberId]
            : [IdentityDocument, IdentityDocumentBack],
    };

    /// <summary>
    /// Bước 7 (HKD-10): household members registering together must file the authorisation of one
    /// member as the household head (notarised or certified) or the minutes of the members' meeting.
    /// </summary>
    public static bool LacksHouseholdAuthorization(int householdMemberCount, IEnumerable<string> attached, string? entryRoute = null) =>
        householdMemberCount > 0
        && entryRoute is null or EntryRoutes.NewRegistration
        && !attached.Any(type => type is HouseholdAuthorization or HouseholdMeetingMinutes);

    /// <summary>
    /// Vietnamese names of the required documents not yet on file; empty when complete.
    /// <paramref name="attached"/> lists one entry per file, so a household of three members
    /// needs three member-ID files.
    /// </summary>
    public static IReadOnlyList<string> Missing(
        int householdMemberCount, IEnumerable<string> attached, string? entryRoute = null)
    {
        var files = attached.ToList();
        var required = RequiredFor(householdMemberCount, entryRoute);
        var missing = required
            .Where(type => !files.Contains(type))
            .Select(Label)
            .ToList();

        var memberIds = files.Count(type => type == HouseholdMemberId);
        if (required.Contains(HouseholdMemberId) && memberIds > 0 && memberIds < householdMemberCount)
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
        BusinessCertificate => "Giấy chứng nhận đăng ký hộ kinh doanh đã được cấp",
        FilerAuthorization => "Văn bản ủy quyền nộp hồ sơ thay",
        FoodSafetyCertificate => "Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm",
        _ => "Giấy tờ khác",
    };
}

/// <summary>BusinessRegistrations.owner_gender values (Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC).</summary>
public static class OwnerGenders
{
    public const string Male = "MALE";
    public const string Female = "FEMALE";

    /// <summary>Kept only so registrations saved before the card-only rule still read; never valid on a new filing.</summary>
    public const string Other = "OTHER";
    public static readonly string[] All = [Male, Female, Other];

    /// <summary>What a citizen identity card prints: the only values a filing accepts (HKD-02).</summary>
    public static readonly string[] OnCard = [Male, Female];
}

/// <summary>BusinessRegistrations.id_type values -- the legal document type backing owner identity.</summary>
public static class OwnerIdTypes
{
    /// <summary>Căn cước công dân gắn chip / Căn cước (Luật Căn cước 2023).</summary>
    public const string CitizenId = "CCCD";

    /// <summary>
    /// Not accepted on a new filing: only a Vietnamese citizen may register a household business
    /// (HKD-02). Kept so registrations saved before the rule still read.
    /// </summary>
    public const string Passport = "PASSPORT";
    public static readonly string[] All = [CitizenId, Passport];

    /// <summary>The identity documents a new filing may rest on.</summary>
    public static readonly string[] ForNewFilings = [CitizenId];
}

/// <summary>BusinessRegistrations.registration_form values (Mẫu số 1 mục 6, DB CHECK).</summary>
public static class RegistrationForms
{
    /// <summary>One individual registers the household business.</summary>
    public const string Individual = "INDIVIDUAL";

    /// <summary>Household members register it together; the members table lists the head too.</summary>
    public const string Household = "HOUSEHOLD";
    public static readonly string[] All = [Individual, Household];
}

/// <summary>BusinessRegistrations.vat_method values (Mẫu số 1 mục 5.4, DB CHECK).</summary>
public static class VatMethods
{
    /// <summary>Kê khai.</summary>
    public const string Declaration = "DECLARATION";

    /// <summary>Khoán: offered only where the ward's policy allows it (WardRegistrationPolicies).</summary>
    public const string Presumptive = "PRESUMPTIVE";
    public static readonly string[] All = [Declaration, Presumptive];
}

/// <summary>
/// The deficiency notices of a household registration filing (Mẫu số 1 Phụ lục II, Thông tư
/// 68/2025/TT-BTC), each carrying its code. Wording drafted in the code base; to be checked against
/// the "Mẫu giấy tờ &amp; trường dữ liệu" sheet, Thông báo thiếu sót.
/// </summary>
public static class RegistrationMessages
{
    public const string HKD01 = "HKD-01";
    public const string HKD02 = "HKD-02";
    public const string HKD03 = "HKD-03";
    public const string HKD04 = "HKD-04";
    public const string HKD05 = "HKD-05";
    public const string HKD06 = "HKD-06";
    public const string HKD07 = "HKD-07";
    public const string HKD08 = "HKD-08";
    public const string HKD09 = "HKD-09";
    public const string HKD10 = "HKD-10";
    public const string HKD11 = "HKD-11";
    public const string HKD13 = "HKD-13";
    public const string ATTP01 = "ATTP-01";
    public const string ATTP02 = "ATTP-02";
    /// <summary>Bước 9: termination refused while a slot is still rented or slot fees are owed.</summary>
    public const string HKD14 = "HKD-14";
    public const string HKD15 = "HKD-15";
    // TODO(HKD-12): defined in the sheet, not yet known here -- add it once the wording is
    // confirmed, instead of guessing. The entry-route and location notices below therefore start at
    // HKD-16 rather than borrow that number.
    public const string HKD16 = "HKD-16";
    public const string HKD17 = "HKD-17";
    public const string HKD18 = "HKD-18";
    public const string HKD19 = "HKD-19";
    public const string HKD20 = "HKD-20";

    public const string OcrNotConfirmed =
        "HKD-01: Vui lòng soát lại và xác nhận các thông tin đã điền sẵn từ ảnh căn cước trước khi nộp hồ sơ.";

    public const string OwnerUnderAge = "HKD-02: Chủ hộ kinh doanh phải đủ 18 tuổi tại ngày nộp hồ sơ.";
    public const string IdNumberInvalid = "HKD-02: Số định danh cá nhân phải gồm đúng 12 chữ số.";
    public const string CitizenIdOnly =
        "HKD-02: Chỉ công dân Việt Nam được đăng ký hộ kinh doanh; vui lòng dùng căn cước (không dùng hộ chiếu).";
    public const string GenderNotOnCard = "HKD-02: Giới tính chỉ nhận Nam hoặc Nữ, đúng như trên thẻ căn cước.";

    // HKD-03 (BR-06): one live registration per account, and one identification number in only one
    // live registration nationwide -- the owner's or a member's. The vendor never learns whose file
    // holds the number: that is another person's data.
    public const string IdentityTaken =
        "HKD-03: Số định danh của chủ hộ hoặc của một thành viên hộ gia đình đã có trong một hồ sơ hộ kinh doanh khác còn hiệu lực. " +
        "Mỗi cá nhân, kể cả thành viên hộ gia đình, chỉ được đăng ký 01 hộ kinh doanh trên phạm vi toàn quốc; muốn bán thêm điểm, hãy thêm địa điểm kinh doanh cho hộ đã có. " +
        "Nếu số định danh bị sử dụng sai, vui lòng liên hệ UBND phường.";
    public const string VendorHasLiveRegistration =
        "HKD-03: Tài khoản đã có một hồ sơ còn hiệu lực (hồ sơ #{0}). Muốn bán thêm điểm, hãy thêm địa điểm kinh doanh cho hồ sơ đó; " +
        "muốn lập hồ sơ khác, hãy rút hồ sơ đang có trước.";
    // The account-level form, when only the database caught the second file (no file number at hand).
    public const string VendorHasLiveRegistrationRace =
        "HKD-03: Tài khoản đã có một hồ sơ còn hiệu lực. Muốn bán thêm điểm, hãy thêm địa điểm kinh doanh cho hồ sơ đó; " +
        "muốn lập hồ sơ khác, hãy rút hồ sơ đang có trước.";
    public const string IdentityTakenApproval =
        "HKD-03: Không thể duyệt: số định danh của chủ hộ hoặc thành viên hộ gia đình trong hồ sơ này đã có trong hồ sơ còn hiệu lực {0}. " +
        "Mỗi cá nhân chỉ được đăng ký 01 hộ kinh doanh trên phạm vi toàn quốc. Vui lòng từ chối hoặc yêu cầu bổ sung thông tin.";

    // A forbidden word shares HKD-04 with a taken name: both are "choose another name" (assumed).
    public const string NameHasForbiddenWord =
        "HKD-04: Tên hộ kinh doanh không được chứa cụm từ \"{0}\" (dành cho doanh nghiệp hoặc bị cấm theo quy định của phường).";
    public const string NameTaken =
        "HKD-04: Tên hộ kinh doanh đã được dùng cho một hồ sơ khác trong phường (không phân biệt dấu, chữ hoa/thường). Vui lòng chọn tên khác.";

    public const string AddressHasOldLevel =
        "HKD-05: Địa chỉ phải ghi theo đơn vị hành chính hiện hành (số nhà, đường/thôn, phường/xã, tỉnh/thành phố), không ghi cấp quận, huyện, thị xã.";
    public const string WardNotInEffect = "HKD-05: Phường/xã đăng ký không hợp lệ hoặc không còn hiệu lực.";

    public const string MainLineRequired =
        "HKD-06: Phải kê khai ít nhất một ngành, nghề kinh doanh và đúng một ngành chính có mã ngành cấp 4.";
    public const string LineCodeInvalid =
        "HKD-06: Mã ngành \"{0}\" không có trong Hệ thống ngành kinh tế Việt Nam (mã cấp 4 gồm 4 chữ số).";
    public const string LineNameRequired = "HKD-06: Vui lòng nhập tên ngành, nghề kinh doanh.";

    public const string ConditionalLine =
        "HKD-07: Ngành \"{0}\" là ngành, nghề kinh doanh có điều kiện; hộ kinh doanh phải đáp ứng đủ điều kiện theo quy định trong suốt quá trình hoạt động.";

    public const string ScaleOrVatInvalid =
        "HKD-08: Vốn kinh doanh và số lao động không được âm; phương pháp tính thuế chỉ nhận kê khai hoặc khoán.";
    public const string PresumptiveNotOffered =
        "HKD-08: Phường chưa áp dụng phương pháp khoán thuế; vui lòng chọn phương pháp kê khai.";

    public const string RegistrationFormInvalid = "HKD-09: Hình thức đăng ký chỉ nhận cá nhân hoặc các thành viên hộ gia đình.";
    public const string HouseholdMembersInvalid =
        "HKD-09: Khi các thành viên hộ gia đình cùng đăng ký, danh sách thành viên phải có ít nhất 2 người, gồm cả chủ hộ, và đúng một người là chủ hộ.";

    // ---- Bước 7: authorisation within the household, and filing for someone else ----
    public const string HouseholdAuthorizationMissing =
        "HKD-10: Hộ gia đình cùng đăng ký phải nộp văn bản ủy quyền của các thành viên cho một thành viên làm chủ hộ " +
        "(có công chứng hoặc chứng thực) hoặc biên bản họp thành viên hộ gia đình.";
    public const string OwnerNotConfirmed =
        "HKD-11: Hồ sơ được nộp thay; chủ hộ phải xác nhận đồng ý trong tài khoản StreetBiz của chính mình trước khi hồ sơ được gửi tới phường.";
    public const string FilerAuthorizationMissing =
        "HKD-11: Hồ sơ được nộp thay; vui lòng tải lên văn bản ủy quyền nộp hồ sơ của chủ hộ.";
    public const string OwnerAccountNotFound =
        "HKD-11: Không tìm thấy tài khoản người bán của chủ hộ với số điện thoại này. Chủ hộ cần có tài khoản StreetBiz để xác nhận.";
    public const string OwnerIsFiler = "HKD-11: Chủ hộ tự nộp hồ sơ thì không cần khai người nộp thay.";

    // ---- Bước 7: food safety. A condition for vendor level 2 and above, never for the certificate. ----
    public const string FoodSafetyCommitmentNeeded =
        "ATTP-01: Hộ kinh doanh thức ăn đường phố cần ký Bản cam kết bảo đảm an toàn thực phẩm trong ứng dụng " +
        "(điều kiện để mở bán, không phải điều kiện cấp Giấy chứng nhận đăng ký hộ kinh doanh).";
    public const string FoodSafetyCertificateNeeded =
        "ATTP-02: Cơ sở kinh doanh thực phẩm cần Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm còn hiệu lực " +
        "(điều kiện để mở bán, không phải điều kiện cấp Giấy chứng nhận đăng ký hộ kinh doanh).";
    public const string FoodSafetyCertificateExpired =
        "ATTP-02: Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm đã hết hạn ngày {0}; vui lòng cập nhật giấy mới.";

    public const string CommitmentsMissing =
        "HKD-13: Vui lòng xác nhận đủ các cam kết trong Giấy đề nghị đăng ký hộ kinh doanh: {0}.";
    public const string CommitDataSharing = "đồng ý chia sẻ thông tin đăng ký";
    public const string CommitEligibility = "đủ điều kiện đăng ký hộ kinh doanh";
    public const string CommitPremises = "quyền sử dụng hợp pháp địa điểm kinh doanh";
    public const string CommitTruthful = "tính trung thực, chính xác của hồ sơ";

    public const string IdExpired =
        "HKD-15: Căn cước phải còn hạn: vui lòng nhập ngày hết hạn, và ngày đó phải sau ngày nộp hồ sơ.";

    // ---- Entry routes (Bước 2) ----
    public const string CertificateDetailsMissing =
        "HKD-16: Vui lòng nhập mã số hộ kinh doanh, ngày cấp và cơ quan cấp đúng như trên Giấy chứng nhận đăng ký hộ kinh doanh đã có.";
    public const string CertificateIssuedInFuture = "HKD-16: Ngày cấp Giấy chứng nhận đăng ký hộ kinh doanh không được sau ngày nộp hồ sơ.";
    public const string HouseholdCodeInvalid =
        "HKD-16: Mã số hộ kinh doanh chỉ gồm chữ số, chữ cái và dấu gạch ngang (tối đa 30 ký tự).";

    public const string EntryRouteInvalid =
        "HKD-17: Vui lòng chọn một trong ba lối vào: đã có Giấy chứng nhận, đăng ký hộ kinh doanh mới, hoặc bán hàng rong không phải đăng ký.";
    public const string ExemptOnlyItinerant =
        "HKD-17: Chỉ người bán hàng rong, kinh doanh lưu động mới chọn được \"Bán hàng rong, không phải đăng ký\".";

    public const string ExemptConditionalLine =
        "HKD-18: Ngành \"{0}\" là ngành, nghề kinh doanh có điều kiện nên không thuộc diện không phải đăng ký (khoản 3 Điều 82 Nghị định 168/2025/NĐ-CP). " +
        "Vui lòng chọn \"Đăng ký hộ kinh doanh mới\".";

    public const string ExemptDeclarationMissing =
        "HKD-19: Vui lòng tự khai thuộc diện người bán hàng rong, kinh doanh lưu động có thu nhập thấp không phải đăng ký hộ kinh doanh (khoản 3 Điều 82 Nghị định 168/2025/NĐ-CP).";
    public const string FoodSafetyCommitmentMissing =
        "HKD-19: Vui lòng xác nhận bản cam kết bảo đảm an toàn thực phẩm (thức ăn đường phố, Điều 17 Nghị định 46/2026/NĐ-CP).";
    public const string ExemptLineRequired = "HKD-06: Vui lòng kê khai ít nhất một ngành hàng kinh doanh.";

    // ---- Business locations (Bước 2) ----
    public const string LocationNeedsApprovedHousehold =
        "HKD-20: Chỉ hộ kinh doanh đã được phường xác nhận mới thêm được địa điểm kinh doanh.";
    public const string LocationNotForSeller =
        "HKD-20: Hồ sơ người bán hàng rong không phải hộ kinh doanh nên không thêm được địa điểm; muốn bán tại nhiều điểm, vui lòng đăng ký hộ kinh doanh.";
    public const string LocationNotActive =
        "HKD-20: Địa điểm kinh doanh này chưa được phường duyệt hoặc đã đóng.";
    public const string LocationAlreadyListed = "HKD-20: Hộ kinh doanh đã có địa điểm này.";
    public const string LocationNotFound = "Không tìm thấy địa điểm kinh doanh.";
    public const string LocationNotPending = "Địa điểm đã được xử lý trước đó. Vui lòng tải lại.";
}

/// <summary>Messages for the Vendor Business Registration workflow (REG), in Vietnamese.</summary>
public static class RegMessages
{
    public const string Submitted = "Đã nộp hồ sơ đăng ký kinh doanh.";                                // MSG09
    public const string FeeDue = "Hồ sơ đã sẵn sàng. Nộp lệ phí đăng ký để gửi hồ sơ tới phường.";
    public const string Received = "Đã tiếp nhận hồ sơ.";
    public const string DraftSaved = "Đã lưu bản nháp hồ sơ đăng ký.";
    public const string SelectVendorType = "Vui lòng chọn loại hình kinh doanh.";                      // MSG10
    public const string DuplicatePending = "Bạn đang có một hồ sơ chờ xét duyệt. Vui lòng chờ kết quả hoặc rút hồ sơ đó trước."; // BR-09

    // Mỗi cá nhân / thành viên hộ gia đình chỉ được đăng ký 01 hộ kinh doanh trên phạm vi toàn quốc.
    // The vendor never learns whose registration holds the number: that is another person's data.
    // BR-06 now carries a code (Bước 2): kept as aliases so every caller reads the HKD-03 wording.
    public const string OneHouseholdPerPerson = RegistrationMessages.IdentityTaken;
    public const string OneHouseholdPerPersonApprovalBlocked = RegistrationMessages.IdentityTakenApproval;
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
    public const string HqPhoneInvalid = "Số điện thoại trụ sở không hợp lệ (8–20 chữ số).";

    /// <summary>Vietnamese wording for the status inserted into <see cref="NotEditable"/>.</summary>
    public static string StatusWord(string status) => status switch
    {
        RegistrationStatuses.Approved => "đã được duyệt",
        RegistrationStatuses.Rejected => "đã bị từ chối",
        RegistrationStatuses.Withdrawn => "đã được rút",
        RegistrationStatuses.Terminated => "hộ kinh doanh đã chấm dứt hoạt động",
        RegistrationStatuses.Received => "đã được phường tiếp nhận",
        RegistrationStatuses.UnderReview => "đang được thẩm định",
        RegistrationStatuses.PendingApproval => "đang chờ lãnh đạo phường phê duyệt",
        RegistrationStatuses.AwaitingTaxCode => "đã được phê duyệt, đang cấp mã số hộ kinh doanh",
        RegistrationStatuses.Suspended => "hộ kinh doanh đang tạm ngừng kinh doanh",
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
    public const string OfficerIdNumberFormat = "Số định danh cá nhân trên CCCD gồm đúng 12 chữ số.";
    public const string OfficerIdNumberDiffers =
        "Số định danh trên CCCD gốc khác số trong hồ sơ. Yêu cầu hộ kinh doanh bổ sung thông tin chủ hộ (HKD-01) thay vì sửa trực tiếp.";
    public const string IdentityVerificationNoteRequired = "Vui lòng ghi chú ngắn gọn cách đối chiếu CCCD (ví dụ: đối chiếu trực tiếp tại UBND phường, ngày ...).";
}

/// <summary>
/// Bước 5: what a ward officer (role WARD_AUTHORITY) does in the registration procedure
/// (WardStaffFunctions). One officer may hold several. An officer with no row at all is an
/// officer from before the functions existed and holds all three.
/// </summary>
public static class WardFunctions
{
    /// <summary>Bộ phận tiếp nhận: checks the documents are all there and receives the file.</summary>
    public const string Reception = "RECEPTION";

    /// <summary>Chuyên viên thẩm định: reviews the content and gives an opinion.</summary>
    public const string Specialist = "SPECIALIST";

    /// <summary>Lãnh đạo phê duyệt: assigns files and makes the final decision.</summary>
    public const string Approver = "APPROVER";

    public static readonly string[] All = [Reception, Specialist, Approver];

    public static bool IsValid(string? value) => value is Reception or Specialist or Approver;

    public static string Label(string value) => value switch
    {
        Reception => "Tiếp nhận",
        Specialist => "Chuyên viên thẩm định",
        Approver => "Lãnh đạo phê duyệt",
        _ => value,
    };
}

/// <summary>Bước 5: RegistrationReviews.step -- one row per step taken, never edited or deleted.</summary>
public static class ReviewSteps
{
    public const string Reception = "RECEPTION";
    public const string Assign = "ASSIGN";
    public const string Review = "REVIEW";
    public const string Decision = "DECISION";
    public const string Identity = "IDENTITY";
    public const string Tax = "TAX";
    /// <summary>Bước 7: the officer's checklist on the household authorisation / meeting minutes.</summary>
    public const string Authorization = "AUTHORIZATION";
    public static readonly string[] All = [Reception, Assign, Review, Decision, Identity, Tax, Authorization];
}

/// <summary>Bước 5: RegistrationReviews.outcome values.</summary>
public static class ReviewOutcomes
{
    public const string Complete = "COMPLETE";
    public const string Incomplete = "INCOMPLETE";
    public const string Assigned = "ASSIGNED";
    public const string Approve = "APPROVE";
    public const string Reject = "REJECT";
    public const string MoreInfo = "MORE_INFO";
    public const string Returned = "RETURNED";
    public const string IdentityConfirmed = "IDENTITY_CONFIRMED";
    public const string TaxCodeIssued = "TAX_CODE_ISSUED";
    public const string TaxCodeFailed = "TAX_CODE_FAILED";
    public const string AuthorizationChecked = "AUTHORIZATION_CHECKED";
    public const string AuthorizationDeficient = "AUTHORIZATION_DEFICIENT";
    public static readonly string[] Opinions = [Approve, Reject, MoreInfo];
}

/// <summary>
/// Bước 7: BusinessRegistrations.food_safety_mode. Street food (an itinerant seller, or a small
/// storefront) signs the commitment (Điều 17 Nghị định 46/2026/NĐ-CP); any other food business holds
/// a food safety certificate; the rest has nothing to show. Worked out on every save.
/// </summary>
public static class FoodSafetyModes
{
    public const string Commitment = "COMMITMENT";
    public const string Certificate = "CERTIFICATE";
    public const string NotApplicable = "NOT_APPLICABLE";
    public static readonly string[] All = [Commitment, Certificate, NotApplicable];

    /// <summary>A storefront with at most this many workers still counts as street food (configurable).</summary>
    public const int DefaultStreetFoodMaxLabor = 3;

    public static string Resolve(bool mainLineIsFood, string vendorType, int? laborCount, int streetFoodMaxLabor = DefaultStreetFoodMaxLabor)
    {
        if (!mainLineIsFood)
        {
            return NotApplicable;
        }

        var streetFood = vendorType == VendorTypes.Itinerant
            || (vendorType == VendorTypes.FixedStorefront && (laborCount ?? 1) <= streetFoodMaxLabor);
        return streetFood ? Commitment : Certificate;
    }

    public static string Label(string? mode) => mode switch
    {
        Commitment => "Cam kết bảo đảm an toàn thực phẩm (thức ăn đường phố)",
        Certificate => "Giấy chứng nhận cơ sở đủ điều kiện an toàn thực phẩm",
        _ => "Không thuộc diện kinh doanh thực phẩm",
    };
}
