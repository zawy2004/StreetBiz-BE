namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// The "ask next" chips under an answer. Chosen on the server from what this turn actually found
/// (an overdue fee, a file needing revision, an order ready to collect), then from the guide the
/// question matched, then from the role. Every chip is plain question text the assistant can answer
/// for that role (a tool or a guide covers it); none is an action.
/// </summary>
public static class ChatbotSuggestions
{
    private const int Max = 3;

    /// <param name="memory">What the role's users found helpful: among the general chips (not the ones
    /// read from this turn's data) the questions answered well most often come first.</param>
    public static IReadOnlyList<string> For(string role, string question, IReadOnlyList<ChatbotEvidence> evidence, string? guideId = null,
        IReadOnlyList<ChatbotLearnedRoute>? memory = null)
    {
        var picks = new List<string>();
        // "Còn tháng trước thì sao?", "Còn ô nào rẻ hơn không?": the same lookup again with one detail
        // changed. ChatbotFollowUp carries the rest of the earlier question, so these go first and are
        // kept even though they would run the lookup just shown.
        var follow = evidence.Where(e => e.Source.Kind == "LIVE_DATA").SelectMany(e => FollowUps(question, e)).Distinct().Take(2).ToArray();
        foreach (var live in evidence.Where(e => e.Source.Kind == "LIVE_DATA"))
            picks.AddRange(FromData(role, live));
        var general = (guideId is null ? Enumerable.Empty<string>() : FromGuide(role, guideId)).Concat(Starters(role)).ToArray();
        if (memory is { Count: > 0 })
            general = general.Select((chip, order) => (chip, order))
                .OrderByDescending(x => ChatbotLearning.Popularity(role, x.chip, memory)).ThenBy(x => x.order)
                .Select(x => x.chip).ToArray();
        picks.AddRange(general);

        var asked = ChatbotScope.Pad(question).Trim();
        // A chip that would run the same lookup again is the same question in other words.
        var looked = evidence.Where(e => e.Source.Kind == "LIVE_DATA").Select(e => e.Tool).ToHashSet();
        var askedTool = ChatbotIntent.RoutedTool(role, question);
        return follow.Where(p => ChatbotScope.Pad(p).Trim() != asked)
            .Concat(picks.Where(p => ChatbotScope.Pad(p).Trim() != asked)
                .Where(p => ChatbotIntent.RoutedTool(role, p) is not { } tool || (!looked.Contains(tool) && tool != askedTool)))
            .Distinct().Take(Max).ToArray();
    }

    /// <summary>
    /// Follow-ups that change one detail of the answer just given: another period, a cheaper or another
    /// slot, the other approval queue. Each is a short turn ChatbotFollowUp completes from the conversation.
    /// </summary>
    private static IEnumerable<string> FollowUps(string question, ChatbotEvidence live)
    {
        var asked = ChatbotScope.Pad(question);
        var lastMonth = asked.Contains(" thang truoc ", StringComparison.Ordinal);
        switch (live.Tool)
        {
            case "ward.collection" or "customer.spending":
                yield return lastMonth ? "Còn tháng này thì sao?" : "Còn tháng trước thì sao?";
                break;
            case "vendor.available_slots":
                if (live.Cards.Count > 0) yield return "Còn ô nào rẻ hơn không?";
                if (live.Cards.Count > 0 || live.Source.Title.Contains("rẻ hơn", StringComparison.Ordinal)) yield return "Có ô nào khác nữa không?";
                break;
            case "ward.rentals" or "ward.renewals":
                yield return "Còn hồ sơ kinh doanh thì sao?";
                break;
            case "ward.registrations":
                yield return "Còn đơn thuê thì sao?";
                break;
            case "ward.debtors" when live.Cards.Count(c => c.Kind == "queue_item") > 1:
                yield return "Hộ nào nợ nhiều nhất?";
                break;
        }
    }

    /// <summary>
    /// After a food answer: change one condition the person has not set yet (a budget, no chilli,
    /// near me) or see other dishes. Each chip is a short follow-up that <see cref="ChatbotNeeds.Parse"/>
    /// merges with the need just answered.
    /// </summary>
    public static IReadOnlyList<string> ForFood(ChatbotNeed need, ChatbotFoodOutcome outcome, IReadOnlyList<ChatbotCard> cards)
    {
        var en = need.Language == "en";
        var picks = new List<string>();
        var request = outcome.Request;
        if (request.BudgetMax is null) picks.Add(en ? "Under 30k" : "Món dưới 30.000đ");
        else if (outcome.Count > 0 && request.BudgetMax > 15_000) picks.Add(en ? "Cheaper" : "Rẻ hơn");
        if (!request.Avoid.Contains("spicy") && cards.Any(c => c.Kind == "dish" && ChatbotDishProfiles.Read(c.Title, null).Flags.Contains("spicy")))
            picks.Add(en ? "Not spicy" : "Món không cay");
        if (!outcome.Located || !request.Near) picks.Add(en ? "Only places near me" : "Chỉ quán gần tôi");
        if (outcome.Count > 0) picks.Add(en ? "Other dishes" : "Món khác");
        if (outcome.Count == 0) picks.Add(en ? "What can I eat now?" : "Gợi ý món đang bán lúc này");
        return picks.Distinct().Take(Max).ToArray();
    }

    private static IEnumerable<string> FromData(string role, ChatbotEvidence live)
    {
        var cards = live.Cards;
        bool Any(string label, string value) => cards.Any(c => c.Fields.Any(f => f.Label == label && f.Value == value));
        string? Value(string label) => cards.SelectMany(c => c.Fields).FirstOrDefault(f => f.Label == label)?.Value;

        switch (live.Tool)
        {
            case "vendor.finance":
                // The answer already ranks what is overdue first; offer what it does not cover.
                yield return "Tôi có những khoản phạt nào?";
                yield return "Xem lịch sử giao dịch của tôi";
                yield return "Mức thuế của tôi như thế nào?";
                break;
            case "vendor.fees" or "vendor.invoices" or "vendor.payments":
                yield return "Tổng số tiền tôi còn phải trả là bao nhiêu?";
                yield return "Xem hóa đơn của tôi";
                break;
            case "vendor.penalties" or "vendor.violations":
                yield return "Vi phạm và giải trình được xử lý thế nào?";
                yield return "Tổng số tiền tôi còn phải trả là bao nhiêu?";
                break;
            case "vendor.contracts" or "vendor.contract":
                yield return "Giấy phép của tôi còn hiệu lực không?";
                yield return "Làm sao gia hạn hợp đồng?";
                yield return "Tôi cần đóng khoản phí nào?";
                break;
            case "vendor.registrations" or "vendor.registration":
                if (Any("Trạng thái ghi nhận", "Cần bổ sung") || Any("Trạng thái", "Cần bổ sung")) yield return "Hồ sơ cần bổ sung thì tôi làm thế nào?";
                if (Any("Trạng thái ghi nhận", "Đã duyệt") || Any("Trạng thái", "Đã duyệt"))
                {
                    yield return "Gợi ý ô trống để thuê";
                    yield return "Hồ sơ đã duyệt thì thuê ô thế nào?";
                }
                break;
            case "vendor.available_slots":
                if (cards.Count > 0)
                {
                    // Only offer power and water when some slot shown lacks one, and only with a ward to name.
                    var dry = !(Any("Có điện", "Có") && Any("Có nước", "Có")) || cards.Any(c => c.Fields.Any(f => f.Label is "Có điện" or "Có nước" && f.Value == "Không"));
                    if (dry && Value("Phường") is { Length: > 0 } ward) yield return $"Tìm ô có điện và nước ở {ward}";
                    yield return "Thủ tục thuê ô vỉa hè như thế nào?";
                }
                yield return "Hồ sơ kinh doanh của tôi đang ở bước nào?";
                break;
            case "vendor.orders":
                yield return "Doanh số hôm nay của tôi";
                yield return "Cách quét mã nhận món khi giao đơn";
                break;
            case "vendor.sales":
                yield return "Đơn nào đang chờ tôi xử lý?";
                yield return "Doanh thu năm của tôi đã gần ngưỡng thuế chưa?";
                break;
            case "customer.orders":
                if (Any("Trạng thái", "Sẵn sàng để lấy")) yield return "Lấy mã nhận món ở đâu?";
                if (Any("Trạng thái", "Chờ thanh toán")) yield return "Thanh toán đơn hàng bằng cách nào?";
                yield return "Khiếu nại đơn hàng như thế nào?";
                yield return "Tôi muốn ăn bánh mì";
                break;
            case "public.food":
                yield return cards.Count > 0 ? "Đặt món và thanh toán như thế nào?" : "Tìm người bán trên bản đồ";
                yield return "Làm sao kiểm tra giấy phép của quầy?";
                yield return "Đơn hàng của tôi đang thế nào?";
                break;
            case "public.vendors" or "public.vendor":
                yield return "Tôi muốn ăn bún chả";
                yield return "Làm sao kiểm tra giấy phép của quầy?";
                break;
            case "ward.dashboard":
                if (ChatbotSummaries.Amount(Value("Công nợ")) > 0) yield return "Ai đang nợ phí quá hạn?";
                yield return "Hồ sơ nào đang chờ xử lý?";
                yield return "Đơn thuê nào đang chờ xử lý?";
                yield return "Giải thích báo cáo thu của phường";
                break;
            case "ward.registrations" or "ward.registration":
                yield return "Đơn thuê nào đang chờ xử lý?";
                yield return "Đề nghị gia hạn nào đang chờ xử lý?";
                yield return "Tóm tắt tình hình phường";
                break;
            case "ward.rentals" or "ward.rental" or "ward.renewals":
                yield return "Hồ sơ nào đang chờ xử lý?";
                yield return "Tóm tắt tình hình phường";
                break;
            case "ward.collection":
                if (ChatbotSummaries.Amount(Value("Phí quá hạn")) > 0) yield return "Ai đang nợ phí quá hạn?";
                yield return "Tóm tắt tình hình phường";
                yield return "Hồ sơ nào đang chờ xử lý?";
                yield return "Đơn thuê nào đang chờ xử lý?";
                break;
            case "ward.slot_permit":
                yield return "Cách ghi nhận vi phạm khi tuần tra";
                yield return "Kiểm tra giấy phép bằng QR tại quầy thế nào?";
                break;
            case "admin.reports" or "admin.report":
                yield return "Các danh mục hiện có";
                yield return "Quản trị viên xử lý nội dung bị báo cáo thế nào?";
                yield return "Quyền của quản trị nền tảng gồm những gì?";
                break;
            case "admin.categories":
                yield return "Nội dung nào đang chờ kiểm duyệt?";
                yield return "Quyền của quản trị nền tảng gồm những gì?";
                break;
            case "account.next_steps":
                yield return role == "VENDOR" ? "Tôi cần đóng khoản phí nào?" : "Hồ sơ nào đang chờ xử lý?";
                yield return role == "VENDOR" ? "Hồ sơ kinh doanh của tôi đang ở bước nào?" : "Giải thích báo cáo thu của phường";
                yield return role == "VENDOR" ? "Đơn nào đang chờ tôi xử lý?" : "Đơn thuê nào đang chờ xử lý?";
                break;
            case "customer.reports":
                yield return "Tôi muốn gửi phản ánh về một quầy";
                yield return "Đơn hàng của tôi đang thế nào?";
                break;
            case "vendor.menu":
                if (cards.Any(c => c.Badges?.Contains("Chưa có ảnh") == true)) yield return "Cách thêm ảnh cho món";
                if (cards.Any(c => c.Badges?.Any(b => b.Contains("ATTP")) == true)) yield return "Cách nộp hồ sơ an toàn thực phẩm cho món";
                yield return "Đơn nào đang chờ tôi xử lý?";
                yield return "Doanh số hôm nay của tôi";
                break;
            case "ward.debtors":
                yield return "Giải thích báo cáo thu của phường";
                yield return "Khu nào hay vi phạm?";
                yield return "Tóm tắt tình hình phường";
                break;
            case "ward.reports":
                yield return "Ai đang nợ phí quá hạn?";
                yield return "Hồ sơ nào đang chờ xử lý?";
                yield return "Khu nào hay vi phạm?";
                break;
            case "ward.hotspots":
                yield return "Vi phạm gần đây trong phường";
                yield return "Có phản ánh mới không?";
                yield return "Hồ sơ nào cần xem kỹ?";
                break;
            case "ward.violations":
                yield return "Khu nào hay vi phạm?";
                yield return "Có phản ánh mới không?";
                break;
            case "ward.risk_queue":
                yield return "Hồ sơ nào đang chờ xử lý?";
                yield return "Khu nào hay vi phạm?";
                break;
            case "admin.accounts":
                yield return "Có khiếu nại nào chờ xử lý?";
                yield return "Nội dung nào đang chờ kiểm duyệt?";
                break;
            case "admin.complaints":
                yield return "Bao nhiêu tài khoản đang bị tạm khóa?";
                yield return "Nội dung nào đang chờ kiểm duyệt?";
                break;
            case "account.notifications":
                foreach (var s in Starters(role)) yield return s;
                break;
        }
    }

    private static IEnumerable<string> FromGuide(string role, string guideId) => (guideId, role) switch
    {
        ("start", "GUEST") => ["Tôi muốn đăng ký bán hàng", "Làm sao tìm món gần tôi?", "Làm sao kiểm tra giấy phép quầy?"],
        ("registration", "VENDOR") => ["Hồ sơ kinh doanh của tôi đang ở bước nào?", "Hồ sơ đã duyệt thì thuê ô thế nào?"],
        ("registration", _) => ["Đăng ký kinh doanh cần chuẩn bị gì?", "Cửa hàng cố định khác người bán lưu động thế nào?"],
        ("rental", "VENDOR") => ["Gợi ý ô trống để thuê", "Hợp đồng của tôi khi nào hết hạn?"],
        ("rental", "WARD_AUTHORITY") => ["Đơn thuê nào đang chờ xử lý?", "Đề nghị gia hạn nào đang chờ xử lý?"],
        ("rental", _) => ["Tôi muốn đăng ký bán hàng", "Làm sao kiểm tra giấy phép quầy?"],
        ("permit", "VENDOR") => ["Giấy phép của tôi còn hiệu lực không?", "Hợp đồng của tôi khi nào hết hạn?"],
        ("permit", "WARD_AUTHORITY") => ["Ô BD-01 còn hiệu lực giấy phép không?", "Cách ghi nhận vi phạm khi tuần tra"],
        ("permit", _) => ["Tôi muốn gửi phản ánh về một quầy", "Tìm người bán trên bản đồ"],
        ("payment", "VENDOR") => ["Tôi cần đóng khoản phí nào?", "Xem hóa đơn của tôi"],
        ("payment", "WARD_AUTHORITY") => ["Giải thích báo cáo thu của phường", "Tóm tắt tình hình phường"],
        ("find-food", _) => ["Tôi muốn ăn bánh mì", "Đặt món và thanh toán như thế nào?"],
        ("order", "CUSTOMER") => ["Đơn hàng của tôi đang thế nào?", "Khiếu nại đơn hàng như thế nào?"],
        ("order", _) => ["Làm sao tìm món gần tôi?", "Tôi muốn đăng ký tài khoản"],
        ("review-complaint", _) => ["Đơn hàng của tôi đang thế nào?", "Tôi muốn gửi phản ánh về một quầy"],
        ("report", _) => ["Làm sao kiểm tra giấy phép quầy?", "Phản ánh của tôi được xử lý thế nào?"],
        ("storefront", _) => ["Đơn nào đang chờ tôi xử lý?", "Doanh số hôm nay của tôi"],
        ("violation", "VENDOR") => ["Tôi có những khoản phạt nào?", "Vi phạm của tôi"],
        ("violation", _) => ["Cách ghi nhận vi phạm khi tuần tra", "Tóm tắt tình hình phường"],
        ("patrol", _) => ["Ô BD-01 còn hiệu lực giấy phép không?", "Tóm tắt tình hình phường"],
        ("household-tax", "VENDOR") => ["Doanh số tháng này của tôi", "Tôi cần đóng khoản phí nào?"],
        ("food-safety", "VENDOR") => ["Món nào cần hồ sơ an toàn thực phẩm?", "Thêm món vào thực đơn thế nào?"],
        ("account", _) => ["Làm sao đăng xuất thiết bị lạ?", "Quên mật khẩu thì làm sao?"],
        ("admin", _) => ["Nội dung nào đang chờ kiểm duyệt?", "Các danh mục hiện có"],
        _ => [],
    };

    /// <summary>Openers for a role: also what an out-of-scope refusal offers instead.</summary>
    public static IReadOnlyList<string> Starters(string role) => role switch
    {
        "VENDOR" => ["Tôi cần đóng khoản phí nào?", "Hợp đồng của tôi khi nào hết hạn?", "Đơn nào đang chờ tôi xử lý?"],
        "WARD_AUTHORITY" => ["Tóm tắt tình hình phường", "Hồ sơ nào đang chờ xử lý?", "Giải thích báo cáo thu của phường"],
        "PLATFORM_ADMIN" => ["Nội dung nào đang chờ kiểm duyệt?", "Các danh mục hiện có", "Quyền của quản trị nền tảng gồm những gì?"],
        "CUSTOMER" => ["Tôi muốn ăn bánh mì", "Đơn hàng của tôi đang thế nào?", "Làm sao kiểm tra giấy phép quầy?"],
        _ => ["StreetBiz giúp tôi làm gì?", "Tôi muốn đăng ký bán hàng", "Làm sao kiểm tra giấy phép quầy?"],
    };
}
