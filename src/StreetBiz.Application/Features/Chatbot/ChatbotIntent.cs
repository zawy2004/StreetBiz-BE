namespace StreetBiz.Application.Features.Chatbot;

/// <summary>Cheap, deterministic shortcuts. Ambiguous/detail questions still go through scoped model tools.</summary>
public static class ChatbotIntent
{
    public static bool WantsAvailableSlot(string role, string question)
    {
        if (role != "VENDOR") return false;
        var q = ChatbotScope.Pad(question);
        if (new[] { " don thue ", " ho so thue ", " hop dong ", " thu tuc ", " huong dan " }.Any(q.Contains))
            return false;
        var slot = new[] { " o thue ", " thue o ", " o trong ", " o via he ", " o nao ", " mot o ", " o chua " }.Any(q.Contains);
        return slot && new[] { " goi y ", " tim ", " phu hop ", " con trong ", " chua co ai thue ", " co o ", " muon thue " }.Any(q.Contains);
    }

    /// <summary>Only simple explicit dish requests; questions with constraints still use scoped model tools.</summary>
    public static string? FoodQuery(string role, string question)
    {
        if (role != "CUSTOMER") return null;
        var original = question.Normalize(System.Text.NormalizationForm.FormC).Trim();
        var normalized = ChatbotKnowledge.Normalize(original);
        var prefix = new[] { "toi muon an ", "minh muon an ", "em muon an ", "tim quay ban ", "tim quan ban " }
            .FirstOrDefault(normalized.StartsWith);
        if (prefix is null) return null;
        var dish = original[prefix.Length..].Trim().TrimEnd('.', '!', '?').Trim();
        if (dish.Length is < 2 or > 80) return null;
        var words = " " + ChatbotKnowledge.Normalize(dish) + " ";
        if (new[] { " o ", " gan ", " duoi ", " tren ", " khong ", " nao ", " gi ", " hay ", " va ", " hom nay " }.Any(words.Contains)) return null;
        return dish;
    }

    /// <summary>"Ô HC-08 còn hiệu lực không?" from an officer: a live permit lookup by slot code, typed or spoken.</summary>
    public static string? SlotPermit(string role, string question)
    {
        if (role != "WARD_AUTHORITY") return null;
        var q = ChatbotKnowledge.Normalize(question);
        if (!new[] { "giay phep", "hieu luc", "con han", "hop le", "het han" }.Any(q.Contains)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(question, @"(?<![\p{L}\d-])([A-Za-z]{1,4}-?\d{1,4})(?![\p{L}\d-])");
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// "Duyệt giúp tôi…", "hủy đơn giúp…": the assistant never acts, so it says so plainly, names
    /// the screen where the user can do it and, where it helps, shows the records involved.
    /// </summary>
    public static (string Notice, string? Tool)? ActionRequest(string role, string question)
    {
        var q = ChatbotScope.Pad(question);
        bool Has(params string[] terms) => terms.Any(t => q.Contains(" " + t + " ", StringComparison.Ordinal));
        var asksToAct = Has("duyet giup", "hay duyet", "duyet ho", "phe duyet giup", "tu choi giup", "hay tu choi", "xoa giup", "hay xoa",
            "thanh toan giup", "thanh toan ho", "tra tien giup", "huy don giup", "huy giup", "hay huy", "hoan tien giup", "phat giup",
            "ghi vi pham giup", "lap bien ban giup", "khoa tai khoan giup", "hay khoa", "gia han giup", "nop ho so giup", "nop giup");
        if (!asksToAct) return null;
        return role switch
        {
            "WARD_AUTHORITY" when Has("don thue") => ("Mình không tự duyệt hay từ chối đơn thuê được; quyết định do bạn thực hiện ở **Hộp duyệt**. Đây là các đơn thuê đang chờ để bạn đối chiếu:", "ward.rentals"),
            "WARD_AUTHORITY" when Has("gia han") => ("Mình không tự duyệt đề nghị gia hạn được; bạn quyết định ở **Hộp duyệt**. Đây là các đề nghị đang chờ:", "ward.renewals"),
            "WARD_AUTHORITY" when Has("ho so", "dang ky") || Has("duyet giup", "hay duyet") => ("Mình không tự duyệt hay từ chối hồ sơ được; quyết định do bạn thực hiện ở **Hộp duyệt**. Đây là các hồ sơ đang chờ để bạn đối chiếu:", "ward.registrations"),
            "WARD_AUTHORITY" => ("Mình không ghi vi phạm hay xử phạt thay cán bộ được; việc này làm ở màn hình **Tuần tra**.", null),
            "VENDOR" when Has("thanh toan", "tra tien") => ("Mình không thanh toán hộ được; bạn thanh toán ở mục **Tài chính** qua cổng thanh toán. Đây là các khoản bạn đang cần trả:", "vendor.finance"),
            "VENDOR" when Has("gia han") => ("Mình không tự gia hạn được; bạn gửi đề nghị gia hạn trên màn hình **Hợp đồng**. Đây là các hợp đồng của bạn:", "vendor.contracts"),
            "VENDOR" when Has("huy don", "huy giup", "hay huy") => ("Mình không thao tác đơn hàng thay bạn được; hãy nhận hoặc từ chối đơn ở **Bảng đơn hàng**. Đây là các đơn đang cần xử lý:", "vendor.orders"),
            "VENDOR" => ("Mình không nộp hay duyệt hồ sơ thay bạn được; bạn thao tác ở mục **Hồ sơ kinh doanh**, còn việc duyệt do cán bộ phường quyết định. Đây là hồ sơ của bạn:", "vendor.registrations"),
            "CUSTOMER" => ("Mình không hủy đơn, thanh toán hay hoàn tiền thay bạn được; hãy mở đơn trong mục **Đơn hàng** để thao tác. Đây là các đơn gần đây của bạn:", "customer.orders"),
            "PLATFORM_ADMIN" => ("Mình chỉ tra cứu, không xóa, khóa hay xử lý nội dung thay bạn; bạn thao tác ở **Kiểm duyệt nội dung** hoặc **Quản lý tài khoản**.", null),
            _ => ("Mình chỉ hướng dẫn và tra cứu, không thực hiện thao tác thay bạn.", null),
        };
    }

    /// <summary>"Tôi nên làm gì tiếp theo?", "Hôm nay có việc gì?": the same digest as the daily briefing.</summary>
    public static bool WantsNextSteps(string question)
    {
        var q = ChatbotScope.Pad(question);
        return new[] { " lam gi tiep ", " nen lam gi ", " can lam gi ", " viec can lam ", " viec gi ", " co gi can ", " uu tien gi ",
            " hom nay co gi ", " can chu y ", " viec tiep theo ", " buoc tiep theo " }.Any(q.Contains);
    }

    public static string? Tool(string role, string question)
    {
        var q = ChatbotKnowledge.Normalize(question);
        // Never mistake requests for instructions or business mutations for a live lookup.
        if (new[] { "lam sao", "huong dan", "cach ", "la gi", "hay duyet", "tu dong", "xoa ", "thanh toan giup" }.Any(q.Contains)) return null;
        if (role != "GUEST" && q.Contains("thong bao")) return "account.notifications";
        if (role is "VENDOR" or "WARD_AUTHORITY" && WantsNextSteps(question)) return "account.next_steps";
        var tax = Has("thue", "nguong", "ke khai");
        return role switch
        {
            "CUSTOMER" when Has("khieu nai", "danh gia", "hoan tien") => null,
            "CUSTOMER" when Has("don hang", "don cua toi", "don toi dat", "mon toi dat", "da dat") => "customer.orders",
            "VENDOR" when !tax && Has("doanh so", "ban duoc", "doanh thu hom nay", "doanh thu tuan", "doanh thu thang", "tong ket ban") => "vendor.sales",
            "VENDOR" when Has("don hang", "don moi", "don khach", "don ban", "khach dat", "don nao dang cho", "don dang cho", "don can xu ly") && !Has("don thue") => "vendor.orders",
            "VENDOR" when Has("can dong", "phai tra", "con no", "tai chinh", "khoan nao") => "vendor.finance",
            "VENDOR" when Has("hoa don") => "vendor.invoices",
            "VENDOR" when Has("tien phat", "khoan phat") => "vendor.penalties",
            "VENDOR" when Has("giao dich", "thanh toan cua toi") => "vendor.payments",
            "VENDOR" when Has("hop dong", "sap het han") => "vendor.contracts",
            "VENDOR" when Has("don thue", "ho so thue") => "vendor.rentals",
            "VENDOR" when Has("ho so cua toi", "ho so kinh doanh cua toi", "dang ky cua toi") => "vendor.registrations",
            "VENDOR" when Has("vi pham cua toi") => "vendor.violations",
            "WARD_AUTHORITY" when Has("bao cao thu", "cong no", "doanh thu") && !q.Any(char.IsDigit) => "ward.collection",
            "WARD_AUTHORITY" when Has("tong quan", "tinh hinh phuong", "bao nhieu", "thong ke") => "ward.dashboard",
            "WARD_AUTHORITY" when Has("don thue") && !Has("gia han") => "ward.rentals",
            "WARD_AUTHORITY" when Has("gia han") => "ward.renewals",
            "WARD_AUTHORITY" when Has("ho so", "dang ky") => "ward.registrations",
            "PLATFORM_ADMIN" when Has("kiem duyet", "bi bao cao") => "admin.reports",
            "PLATFORM_ADMIN" when Has("danh muc") => "admin.categories",
            "CUSTOMER" when q.Trim(' ', '?', '.', '!') is "tim nguoi ban tren ban do" or "xem ban do nguoi ban" or "mo ban do" => "public.vendors",
            _ => null,
        };
        bool Has(params string[] terms) => terms.Any(q.Contains);
    }
}
