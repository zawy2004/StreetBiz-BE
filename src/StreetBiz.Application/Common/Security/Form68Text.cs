namespace StreetBiz.Application.Common.Security;

/// <summary>
/// The printed wording of Mẫu số 1, Phụ lục II, Thông tư 68/2025/TT-BTC (Giấy đề nghị đăng ký hộ
/// kinh doanh) that the wizard shows and the exported form prints: the section titles, the members
/// table's 10 columns and the four commitments.
///
/// The structure follows the form as published (LuatVietnam, Mẫu số 1 Phụ lục II). The commitment
/// sentences are written from the form's content, in the form's order, with its two variants (one
/// person, or the members of a household); compare them with the official .docx before relying on
/// them word for word. The web and app wizards hold the same text (form68.ts).
/// </summary>
public static class Form68Text
{
    public const string Title = "GIẤY ĐỀ NGHỊ ĐĂNG KÝ HỘ KINH DOANH";
    public const string Intro = "Đăng ký hộ kinh doanh do tôi là chủ hộ với các nội dung sau:";

    public const string Section1 = "1. Tên hộ kinh doanh";
    public const string Section2 = "2. Trụ sở của hộ kinh doanh";
    public const string Section3 = "3. Ngành, nghề kinh doanh";
    public const string Section4 = "4. Vốn kinh doanh";
    public const string Section5 = "5. Thông tin đăng ký thuế";
    public const string Section6 = "6. Chủ thể thành lập hộ kinh doanh";
    public const string Section7 = "7. Thông tin về các thành viên hộ gia đình đăng ký hộ kinh doanh";

    /// <summary>Mục 3: STT | Tên ngành | Mã ngành | Ngành, nghề kinh doanh chính.</summary>
    public static readonly string[] BusinessLineColumns = ["STT", "Tên ngành", "Mã ngành", "Ngành, nghề kinh doanh chính"];

    /// <summary>Mục 7: the 10 columns, the owner included as the first row.</summary>
    public static readonly string[] MemberColumns =
    [
        "STT", "Họ tên", "Ngày, tháng, năm sinh", "Số định danh cá nhân", "Giới tính",
        "Quốc tịch", "Dân tộc", "Nơi thường trú", "Nơi ở hiện tại", "Chữ ký",
    ];

    public const string CommitmentsIntro = "Tôi xin cam kết:";

    /// <summary>Who the first two commitments speak for: the owner alone, or the owner and the members.</summary>
    public static string Subject(bool household) => household ? "Bản thân và các thành viên hộ gia đình" : "Bản thân";

    /// <summary>(a) Sharing the personal data held in the national population database for registration.</summary>
    public static string CommitDataSharing(bool household) =>
        $"{Subject(household)} đồng ý chia sẻ thông tin cá nhân trong Cơ sở dữ liệu quốc gia về dân cư với cơ quan đăng ký kinh doanh cấp xã "
        + "và cơ quan quản lý nhà nước về đăng ký kinh doanh để phục vụ công tác quản lý nhà nước về đăng ký hộ kinh doanh;";

    /// <summary>(b) Eligibility: no banned line; not already the owner or a member of another household business; not the owner of a private enterprise.</summary>
    public static string CommitEligibility(bool household) =>
        $"{Subject(household)} không kinh doanh ngành, nghề bị cấm theo quy định của pháp luật; không đồng thời là chủ hộ kinh doanh "
        + "hoặc thành viên hộ gia đình đăng ký hộ kinh doanh khác; không là chủ doanh nghiệp tư nhân;";

    /// <summary>(c) The premises, only when the household trades at them.</summary>
    public const string CommitPremises =
        "Trụ sở hộ kinh doanh thuộc quyền sử dụng hợp pháp của hộ kinh doanh và được sử dụng đúng mục đích theo quy định của pháp luật;";

    /// <summary>(d) Responsibility for what is declared.</summary>
    public const string CommitTruthful =
        "Chịu trách nhiệm trước pháp luật về tính hợp pháp, chính xác và trung thực của nội dung đăng ký trên.";

    public const string SignatureTitle = "CHỦ HỘ KINH DOANH";
    public const string SignatureInstruction = "(Ký và ghi họ tên)";

    /// <summary>Every printed copy of a StreetBiz form says what it is.</summary>
    public const string SimulationNotice = "Bản mô phỏng phục vụ đồ án – không có giá trị pháp lý.";
}
