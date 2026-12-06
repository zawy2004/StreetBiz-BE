namespace StreetBiz.Application.Features.Chatbot;

public static class ChatbotNavigation
{
    public static IReadOnlyList<ChatbotAction> ForRole(string role) => role switch
    {
        "VENDOR" => [A("registrations", "Hồ sơ kinh doanh", "/vendor/registrations"), A("slots", "Bản đồ ô thuê", "/vendor/slots"), A("contracts", "Hợp đồng", "/vendor/slots/contracts"), A("finance", "Tài chính", "/vendor/finance"), A("food-safety", "An toàn thực phẩm", "/vendor/store/food-safety")],
        "WARD_AUTHORITY" => [A("dashboard", "Tổng quan phường", "/ward/dashboard"), A("inbox", "Hồ sơ chờ xử lý", "/ward/inbox"), A("reports", "Báo cáo thu", "/ward/reports"), A("scan", "Kiểm tra giấy phép", "/ward/patrol"), A("penalties", "Biểu mức phạt", "/ward/settings/penalties")],
        "PLATFORM_ADMIN" => [A("moderation", "Kiểm duyệt nội dung", "/platform/moderation"), A("categories", "Danh mục", "/platform/categories"), A("accounts", "Quản lý tài khoản", "/platform/accounts")],
        "CUSTOMER" => [A("explore", "Bản đồ người bán", "/customer/explore"), A("scan", "Quét giấy phép", "/customer/scan"), A("account", "Tài khoản", "/account")],
        _ => [A("register", "Đăng ký tài khoản", "/auth/register"), A("signin", "Đăng nhập", "/auth/sign-in"), A("explore", "Bản đồ người bán", "/customer/explore"), A("scan", "Quét giấy phép", "/customer/scan")],
    };

    public static ChatbotAction A(string id, string label, string route) => new(id, label, "NAVIGATE", route);

    /// <summary>Words that name each screen, accents off ("hóa đơn" lives in Tài chính).</summary>
    private static readonly Dictionary<string, string[]> ScreenWords = new()
    {
        ["registrations"] = ["ho so", "dang ky"], ["slots"] = ["o thue", "ban do o", "o trong", "thue o"], ["contracts"] = ["hop dong", "gia han"],
        ["finance"] = ["tai chinh", "hoa don", "phi", "thanh toan", "cong no", "tien phat"], ["food-safety"] = ["an toan thuc pham", "attp"],
        ["dashboard"] = ["tong quan", "bang dieu khien"], ["inbox"] = ["ho so", "cho duyet", "cho xu ly", "hop duyet", "don thue", "gia han"],
        ["reports"] = ["bao cao thu", "thu phi", "bao cao"], ["scan"] = ["giay phep", "quet", "tuan tra", "qr"], ["penalties"] = ["muc phat", "bieu muc"],
        ["moderation"] = ["kiem duyet", "noi dung", "bi bao cao"], ["categories"] = ["danh muc"], ["accounts"] = ["tai khoan"],
        ["explore"] = ["ban do", "nguoi ban", "quan", "quay"], ["account"] = ["tai khoan", "mat khau"], ["register"] = ["dang ky"], ["signin"] = ["dang nhap"],
    };

    /// <summary>
    /// The screen a "mở màn hình…" question names, from the role's own screens; null when none fits.
    /// The words of the label count as well as each screen's own words.
    /// </summary>
    public static ChatbotAction? Pick(IReadOnlyList<ChatbotAction> screens, string question)
    {
        var q = ChatbotScope.Pad(question);
        int Score(ChatbotAction a) =>
            (ScreenWords.TryGetValue(a.Id, out var words) ? words.Count(w => q.Contains(" " + w + " ", StringComparison.Ordinal)) * 2 : 0)
            + ChatbotScope.Pad(a.Label).Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(w => w.Length > 1 && q.Contains(" " + w + " ", StringComparison.Ordinal));
        var best = screens.Select(a => (Action: a, Score: Score(a))).OrderByDescending(x => x.Score).FirstOrDefault();
        return best.Score > 0 ? best.Action : null;
    }

    /// <summary>
    /// A page summary rather than one open record. On such a page a question that names another lookup
    /// ("ai đang nợ phí quá hạn" on the ward dashboard) asks about that, not about the page.
    /// </summary>
    public static bool IsPageWide(string tool) => tool is "vendor.finance" or "ward.dashboard";

    public static (string Tool, string Arguments)? ContextTool(string role, ChatbotPageContext? page)
    {
        if (page is null) return null;
        var map = (role, page.PageKey) switch
        {
            ("VENDOR", "vendor.registration") => "vendor.registration",
            ("VENDOR", "vendor.slot") => "vendor.slot",
            ("VENDOR", "vendor.contract") => "vendor.contract",
            ("VENDOR", "vendor.permit") => "vendor.permit",
            ("VENDOR", "vendor.finance") => "vendor.finance",
            ("WARD_AUTHORITY", "ward.registration") => "ward.registration",
            ("WARD_AUTHORITY", "ward.rental") => "ward.rental",
            ("WARD_AUTHORITY", "ward.dashboard") => "ward.dashboard",
            ("PLATFORM_ADMIN", "admin.report") => "admin.report",
            ("CUSTOMER", "public.vendor") => "public.vendor",
            _ => null,
        };
        if (map is null) return null;
        var needsId = !IsPageWide(map);
        if (needsId && (!long.TryParse(page.EntityId, out var id) || id <= 0))
            throw new ChatbotException(400, "invalid_context", "Hãy mở một hồ sơ cụ thể để hỏi về trang này.");
        return (map, needsId ? ChatbotJson.Serialize(new { id = page.EntityId }) : "{}");
    }
}
