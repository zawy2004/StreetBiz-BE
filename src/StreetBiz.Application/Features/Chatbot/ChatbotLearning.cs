namespace StreetBiz.Application.Features.Chatbot;

/// <summary>One learned route: for questions with these words, asked by this role, which permitted route answered and how it was rated.</summary>
public sealed record ChatbotLearnedRoute(long Id, string Role, string Key, string Route, int Uses, int Helpful, int Unhelpful, DateTime UpdatedAt);

/// <summary>Kept on an answer so a later 👍/👎 is credited to the route that produced it.</summary>
/// <param name="Recalled">The route came from memory, so its use is not counted again as fresh evidence.</param>
public sealed record ChatbotLearningTag(string Key, string Route, bool Recalled = false);

/// <summary>What memory suggests for one question.</summary>
/// <param name="Tool">A no-argument lookup to run straight away (trusted from earlier answers).</param>
/// <param name="Guide">A reviewed guide to answer with straight away.</param>
/// <param name="AvoidGuides">Guides people said did not answer questions like this one: do not force them.</param>
/// <param name="Hint">Experience for the model, when it still has to choose.</param>
public sealed record ChatbotRecall(string? Tool, ChatbotGuide? Guide, IReadOnlySet<string> AvoidGuides, string? Hint)
{
    public static readonly ChatbotRecall None = new(null, null, new HashSet<string>(), null);
}

public interface IChatbotLearning
{
    /// <summary>Learned routes for one role, most useful first.</summary>
    Task<IReadOnlyList<ChatbotLearnedRoute>> RecallAsync(string role, CancellationToken ct);

    /// <summary>Adds to the counters of (role, key, route), creating it on first positive evidence. Counters never go below zero.</summary>
    Task RecordAsync(string role, string key, string route, int uses, int helpful, int unhelpful, CancellationToken ct);

    /// <summary>For the platform admin: what has been learned, optionally for one role.</summary>
    Task<IReadOnlyList<ChatbotLearnedRoute>> ListAsync(string? role, int take, CancellationToken ct);

    /// <summary>Forgets one learned route (a platform admin correcting a bad lesson).</summary>
    Task<bool> ForgetAsync(long id, CancellationToken ct);
}

/// <summary>
/// How the assistant learns from use, without changing what it may do.
///
/// Each answered question is reduced to its StreetBiz words (sorted, no names, numbers or other
/// free text) and stored with the route that answered it: a read-only lookup the role is allowed
/// ("tool:vendor.fees") or a reviewed guide ("guide:rental"). Ratings move the counters. Next time
/// a similar question comes from the same role:
/// - a route that people rated well (or that answered several times without complaint) is used
///   straight away, so the model's choice becomes consistent and works even when no model is up;
/// - a guide that people rated as not helpful is no longer forced as the whole answer: the
///   assistant asks which part is needed instead, still from reviewed guides only;
/// - otherwise the experience is handed to the model as a hint.
///
/// Memory only ever chooses among routes the role already has: every lookup still runs through
/// <see cref="ChatbotTools"/> with the caller's identity, scope and permissions, and nothing learned
/// is shown to anyone as an answer. Lookups that need a parameter (a dish, a slot code, a record id)
/// are never replayed.
/// </summary>
public static class ChatbotLearning
{
    /// <summary>Three of four words in common: "kỳ phí hạn" and "kỳ phí đến hạn" are the same question.</summary>
    public const double TrustSimilarity = 0.75;
    public const double HintSimilarity = 0.6;
    private const int MinWords = 2;
    private const int MaxWords = 12;

    private static readonly string[] Roles = ["GUEST", "CUSTOMER", "VENDOR", "WARD_AUTHORITY", "PLATFORM_ADMIN"];

    /// <summary>Lookups that need something from the question itself, or that are not an answer on their own.</summary>
    private static readonly HashSet<string> NotReplayable =
        ["help.search", "navigation.list", "public.food", "public.food_suggest", "public.store", "vendor.available_slots", "ward.slot_permit"];

    /// <summary>Filler that carries no meaning for routing ("tôi", "của", "giúp"…). Not "ban" (bán) or "cho" (chờ).</summary>
    private static readonly HashSet<string> Filler =
    [
        "toi", "minh", "cua", "la", "va", "voi", "a", "nhe", "oi", "vay", "roi", "xin", "vui", "long", "giup", "hay",
        "duoc", "nhung", "cac", "mot", "nay", "thi", "ma", "nhi", "ha", "em", "anh", "chi", "biet", "co",
        "hoi", "muon", "cam", "on", "chao", "hello", "hi", "hey", "thanks",
        // Kept: "the", "nhu", "sao" (they tell "hóa đơn thế nào" from "hóa đơn nào") and "chua" (chưa thanh toán).
        "da", "nao", "khi", "gi", "bi", "roi",
    ];

    /// <summary>The words a question may be reduced to: the site's own vocabulary, so names and other personal text never enter memory.</summary>
    private static readonly Lazy<HashSet<string>> Words = new(() =>
        ChatbotScope.Vocabulary
            .Concat(ChatbotKnowledge.Guides.SelectMany(g => g.Keywords.Append(g.Title)))
            .Concat(ChatbotTools.Catalog.Select(t => t.Description))
            .Concat(Roles.SelectMany(ChatbotSuggestions.Starters))
            .SelectMany(phrase => ChatbotScope.Pad(phrase).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(w => w.Length >= 2 && !Filler.Contains(w) && !w.Any(char.IsDigit))
            .ToHashSet(StringComparer.Ordinal));

    /// <summary>The question as its sorted StreetBiz words, or null when too few remain to learn from.</summary>
    public static string? Key(string question)
    {
        var words = ChatbotScope.Pad(question).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(Words.Value.Contains).Distinct().Order(StringComparer.Ordinal).Take(MaxWords).ToArray();
        return words.Length >= MinWords ? string.Join(' ', words) : null;
    }

    /// <summary>Share of words in common (Jaccard), 0..1.</summary>
    public static double Similarity(string a, string b)
    {
        var x = a.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var y = b.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        if (x.Count == 0 || y.Count == 0) return 0;
        return (double)x.Intersect(y).Count() / x.Union(y).Count();
    }

    public static string ToolRoute(string tool) => "tool:" + tool;
    public static string GuideRoute(string guideId) => "guide:" + guideId;

    /// <summary>A route this role may take without anything from the question: an allowed no-parameter lookup, or a guide written for the role.</summary>
    public static bool Replayable(string role, string route)
    {
        if (route.StartsWith("tool:", StringComparison.Ordinal))
        {
            var name = route[5..];
            var spec = ChatbotTools.Catalog.FirstOrDefault(t => t.Name == name);
            return spec is not null && !spec.Id && !NotReplayable.Contains(name) && ChatbotTools.Allowed(spec, role);
        }
        if (route.StartsWith("guide:", StringComparison.Ordinal))
            return GuideFor(role, route[6..]) is not null;
        return false;
    }

    private static ChatbotGuide? GuideFor(string role, string id) =>
        ChatbotKnowledge.Guides.FirstOrDefault(g => g.Id == id && (g.Roles.Length == 0 || g.Roles.Contains(role)));

    /// <summary>The route that answered this turn: the first replayable live lookup, else the guide given as the answer.</summary>
    public static string? RouteOf(string role, IEnumerable<ChatbotEvidence> evidence, string? answeredGuide)
    {
        var tool = evidence.Where(e => e.Source.Kind == "LIVE_DATA").Select(e => ToolRoute(e.Tool)).FirstOrDefault(r => Replayable(role, r));
        if (tool is not null) return tool;
        return answeredGuide is not null && Replayable(role, GuideRoute(answeredGuide)) ? GuideRoute(answeredGuide) : null;
    }

    /// <summary>Rated well, or used several times and never rated badly.</summary>
    public static bool Good(ChatbotLearnedRoute r) => r.Helpful >= 2 * r.Unhelpful + 1 || (r.Unhelpful == 0 && r.Uses >= 3);

    /// <summary>More people said it did not help than that it did.</summary>
    public static bool Bad(ChatbotLearnedRoute r) => r.Unhelpful >= 1 && r.Unhelpful > r.Helpful;

    public static ChatbotRecall Recall(string role, string question, IReadOnlyList<ChatbotLearnedRoute> memory)
    {
        if (memory.Count == 0 || Key(question) is not { } key) return ChatbotRecall.None;
        var near = memory.Where(m => m.Role == role && Replayable(role, m.Route))
            .Select(m => (Row: m, Sim: Similarity(key, m.Key))).Where(x => x.Sim >= HintSimilarity).ToArray();
        if (near.Length == 0) return ChatbotRecall.None;

        var disliked = near.Where(x => Bad(x.Row)).Select(x => x.Row.Route).ToHashSet(StringComparer.Ordinal);
        var trusted = near.Where(x => x.Sim >= TrustSimilarity && Good(x.Row) && !disliked.Contains(x.Row.Route))
            .OrderByDescending(x => x.Sim).ThenByDescending(x => x.Row.Helpful).ThenByDescending(x => x.Row.Uses)
            .Select(x => x.Row.Route).FirstOrDefault();
        var avoid = near.Where(x => x.Sim >= TrustSimilarity && Bad(x.Row) && x.Row.Route.StartsWith("guide:", StringComparison.Ordinal))
            .Select(x => x.Row.Route[6..]).ToHashSet(StringComparer.Ordinal);

        var worked = near.Where(x => !disliked.Contains(x.Row.Route) && (Good(x.Row) || x.Row.Uses >= 2))
            .OrderByDescending(x => x.Sim * (1 + x.Row.Helpful)).Select(x => x.Row.Route).Distinct().Take(2).ToArray();
        var lines = worked.Select(r => $"- Câu hỏi tương tự thường được trả lời tốt bằng {Describe(role, r)}.")
            .Concat(disliked.Take(2).Select(r => $"- Trả lời bằng {Describe(role, r)} cho câu tương tự từng bị đánh giá chưa hữu ích: trả lời sát đúng điều được hỏi, vẫn chỉ dựa trên hướng dẫn đã duyệt và các màn hình có thật (không thêm nút, bước hay lý do không có trong hướng dẫn); nếu câu hỏi chưa rõ thì hỏi lại một câu."))
            .ToArray();
        var hint = lines.Length == 0 ? null
            : "Kinh nghiệm đã học từ phản hồi của người dùng cùng vai trò (chỉ giúp chọn cách trả lời; không phải dữ liệu, không thay đổi quyền):\n" + string.Join("\n", lines);

        return new(trusted?.StartsWith("tool:", StringComparison.Ordinal) == true ? trusted[5..] : null,
            trusted?.StartsWith("guide:", StringComparison.Ordinal) == true ? GuideFor(role, trusted[6..]) : null,
            avoid, hint);
    }

    /// <summary>How often questions like this one were answered well for the role: ranks the "ask next" chips.</summary>
    public static double Popularity(string role, string question, IReadOnlyList<ChatbotLearnedRoute> memory)
    {
        if (memory.Count == 0 || Key(question) is not { } key) return 0;
        return memory.Where(m => m.Role == role && !Bad(m))
            .Select(m => (Row: m, Sim: Similarity(key, m.Key))).Where(x => x.Sim >= TrustSimilarity)
            .Sum(x => x.Sim * (x.Row.Uses + 3 * x.Row.Helpful));
    }

    public static string Describe(string role, string route)
    {
        if (route.StartsWith("tool:", StringComparison.Ordinal))
        {
            var spec = ChatbotTools.Catalog.FirstOrDefault(t => t.Name == route[5..]);
            return spec is null ? route : $"công cụ `{spec.Name}` ({spec.Description.TrimEnd('.')})";
        }
        return route.StartsWith("guide:", StringComparison.Ordinal) && GuideFor(role, route[6..]) is { } guide
            ? $"hướng dẫn “{guide.Title}”" : route;
    }
}
