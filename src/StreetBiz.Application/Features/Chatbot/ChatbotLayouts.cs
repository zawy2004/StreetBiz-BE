namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// How clients should draw an answer's results. Optional: a client that does not know the value (or
/// gets none) falls back to its plain card list, so older web and app builds keep working.
/// </summary>
public static class ChatbotLayouts
{
    public const string DishCarousel = "dish_carousel";
    public const string StallList = "stall_list";
    public const string StatGrid = "stat_grid";
    public const string QueueList = "queue_list";
    /// <summary>A queue whose order is the advice itself (pay this first, then that): clients number the rows.</summary>
    public const string PriorityList = "priority_list";
    public const string Steps = "steps";
    public const string Plain = "plain";

    /// <summary>Figures to read at a glance (master prompt §6).</summary>
    private static readonly HashSet<string> Stats =
    [
        "vendor.finance", "vendor.sales", "vendor.permit", "ward.dashboard", "ward.collection", "ward.slot_permit",
        "ward.hotspots", "admin.accounts", "admin.categories", "vendor.tax", "ward.tax", "admin.tax_policy", "customer.spending",
    ];

    /// <summary>Lookups whose rows are already ranked by what to do first.</summary>
    private static readonly HashSet<string> Ranked = ["vendor.finance", "account.next_steps"];

    /// <summary>Places on a map: stalls, vendors, free slots.</summary>
    private static readonly HashSet<string> Places = ["public.vendors", "public.vendor", "vendor.available_slots"];

    public static string? For(IReadOnlyList<ChatbotEvidence> evidence)
    {
        var live = evidence.Where(e => e.Source.Kind == "LIVE_DATA" && e.Cards.Count > 0).ToArray();
        var cards = live.SelectMany(e => e.Cards).ToArray();
        if (cards.Length == 0) return null;
        if (cards.Any(c => c.Kind == "dish")) return DishCarousel;
        if (cards.All(c => c.Kind == "stall")) return StallList;
        var tool = live[0].Tool;
        if (Ranked.Contains(tool) && cards.Count(c => c.Kind is "queue_item" or "status") > 1) return PriorityList;
        return Stats.Contains(tool) ? StatGrid : Places.Contains(tool) ? StallList : QueueList;
    }

    /// <summary>
    /// Gives the older plain "status" cards of a tool their typed kind, a tone and (for figures) one
    /// headline metric, all copied from the card's own server-written fields. Fields are kept as they
    /// are, so the summaries that read them and older clients see exactly the same data.
    /// </summary>
    public static IReadOnlyList<ChatbotCard> Decorate(string tool, IReadOnlyList<ChatbotCard> cards)
    {
        if (tool is "help.search" or "navigation.list") return cards;
        return cards.Select(card => card.Kind != "status" ? card : Stats.Contains(tool) ? Stat(tool, card) : Queue(card)).ToArray();
    }

    private static string? V(ChatbotCard card, string label) =>
        card.Fields.FirstOrDefault(f => f.Label == label && f.Value != "Chưa ghi nhận")?.Value;

    private static ChatbotCard Stat(string tool, ChatbotCard card)
    {
        static (string, string?) Money(string? text) => text is null ? ("", null) : (text.Replace(" VND", ""), "VND");
        switch (tool)
        {
            case "vendor.finance":
                var (due, unit) = Money(V(card, "Tổng phải trả"));
                var overdue = int.TryParse(V(card, "Số khoản quá hạn"), out var o) ? o : 0;
                return card with
                {
                    Kind = "stat", Metric = due.Length == 0 ? null : new(due, unit, "Tổng phải trả"),
                    Tone = overdue > 0 ? "danger" : ChatbotSummaries.Amount(V(card, "Tổng phải trả")) > 0 ? "warn" : "good",
                    Badges = overdue > 0 ? [$"{overdue} khoản quá hạn"] : null,
                };
            case "vendor.permit" or "ward.slot_permit":
                var status = V(card, "Hiệu lực lúc tra cứu");
                return card with
                {
                    Kind = "stat", Metric = status is null ? null : new(status, null, "Hiệu lực lúc tra cứu"),
                    Tone = status switch { "Hợp lệ" => "good", "Chưa đến ngày hiệu lực" => "warn", null => "info", _ => "danger" },
                    Subtitle = V(card, "Người bán") ?? V(card, "Trạng thái hợp đồng"),
                };
            case "vendor.sales":
                var (net, salesUnit) = Money(V(card, "Thực nhận"));
                return card with { Kind = "stat", Metric = new(net, salesUnit, $"{V(card, "Đơn hoàn tất") ?? "0"} đơn hoàn tất"), Tone = "info" };
            case "ward.dashboard":
                return card with
                {
                    Kind = "stat", Tone = "info",
                    Metric = new($"{V(card, "Ô đang thuê") ?? "0"}/{V(card, "Tổng ô") ?? "0"}", "ô", "đang cho thuê"),
                };
            case "ward.collection":
                var (collected, collectedUnit) = Money(V(card, "Phí đã thu"));
                return card with
                {
                    Kind = "stat", Metric = new(collected, collectedUnit, "Phí đã thu"),
                    Tone = ChatbotSummaries.Amount(V(card, "Phí quá hạn")) > 0 ? "warn" : "good",
                    Subtitle = $"{V(card, "Từ ngày")} – {V(card, "Đến ngày")}",
                };
            default:
                return card with { Kind = "stat", Tone = "info" };
        }
    }

    private static ChatbotCard Queue(ChatbotCard card)
    {
        var status = V(card, "Trạng thái ghi nhận") ?? V(card, "Trạng thái") ?? V(card, "Mức độ");
        var tone = status switch
        {
            "Quá hạn" or "Cần bổ sung" or "Cần làm sớm" or "Đã từ chối" or "Tạm đình chỉ" or "Không thành công" or "Chờ thanh toán"
                or "Chờ quyết định xử phạt" => "warn",
            "Đã duyệt" or "Đã thanh toán" or "Đang hiệu lực" or "Hoàn tất" or "Thành công" or "Sẵn sàng để lấy" => "good",
            null => null,
            _ => "info",
        };
        return card with { Kind = "queue_item", Tone = tone, Badges = status is null ? null : [status] };
    }
}
