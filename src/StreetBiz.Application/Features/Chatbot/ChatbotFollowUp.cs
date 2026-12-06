namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// Keeps a conversation going from one turn to the next. "Còn ô nào rẻ hơn không" after "ô rẻ có điện nước ở
/// Hải Châu", or "còn tháng trước thì sao" after "doanh thu tháng này", is the same lookup again: the kind of
/// lookup comes from the conversation, the new detail from this turn, and nothing is asked twice.
/// Only lookups the role may run again with no record id are followed; the lookup still runs with the
/// caller's own scope, so following a thread never reaches data the question alone could not.
/// </summary>
public static class ChatbotFollowUp
{
    /// <summary>The lookup the conversation is on, and the question (with what it carried) that led to it.</summary>
    public sealed record Thread(string Tool, string Question, bool Asked = false);

    /// <summary>Lookups that need a name, a code or a photo from the question itself, or that are not an answer.</summary>
    private static readonly HashSet<string> NotFollowed =
        ["help.search", "navigation.list", "public.food", "public.food_suggest", "public.store", "ward.slot_permit"];

    /// <summary>Words that open a follow-up: "còn…", "thế…", "vậy…", "thì sao", "rẻ hơn", "khác", "nữa".</summary>
    private static readonly string[] Openers = [" con ", " the ", " vay ", " thi ", " nhung ", " neu ", " the con ", " vay con ", " con nua "];
    private static readonly string[] Markers =
    [
        " thi sao ", " the nao ", " ra sao ", " re hon ", " dat hon ", " gia thap hon ", " thap hon ", " cao hon ",
        " khac khong ", " khac ", " nua ", " them ", " cai do ", " o do ", " cai nay ", " ky truoc ", " thang truoc ",
        " tuan truoc ", " nam truoc ", " hom qua ", " lon hon ", " nho hon ", " gan hon ", " rong hon ",
    ];

    /// <summary>A short turn that leans on the one before it rather than standing on its own.</summary>
    public static bool Leans(string question)
    {
        var q = ChatbotScope.Pad(question);
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (words is 0 or > 14) return false;
        return Openers.Any(o => q.StartsWith(o, StringComparison.Ordinal)) || Markers.Any(q.Contains);
    }

    /// <summary>
    /// "Còn hồ sơ kinh doanh thì sao" in a conversation is the same question about something else, not a
    /// what-if: it is answered from the lookup like the question before it, not reasoned over by the model.
    /// A real what-if ("nếu…", "giả sử…") keeps its kind.
    /// </summary>
    public static string? Kind(string? specific, string question, Thread? thread)
    {
        if (specific != "hypothetical" || thread is null || !Leans(question)) return specific;
        var q = ChatbotScope.Pad(question);
        var supposes = new[] { " neu ", " gia su ", " gia nhu ", " truong hop ", " lo nhu ", " phong khi " }.Any(q.Contains);
        return supposes ? specific : null;
    }

    /// <summary>
    /// A follow-up that asks about one detail of what was just shown ("cái nào quá hạn lâu nhất", "khoản nào
    /// lớn nhất", "hạn khi nào") rather than for the lookup again with other details: it needs the data read,
    /// not repeated.
    /// </summary>
    public static bool Pointed(string question)
    {
        var q = ChatbotScope.Pad(question);
        return new[]
        {
            " cai nao ", " khoan nao ", " ky nao ", " hop dong nao ", " don nao ", " ho nao ", " o nao ", " quay nao ", " mon nao ",
            " lau nhat ", " nhieu nhat ", " it nhat ", " lon nhat ", " nho nhat ", " cao nhat ", " thap nhat ", " gan nhat ",
            " som nhat ", " muon nhat ", " dau tien ", " cuoi cung ", " khi nao ", " bao gio ", " ngay nao ", " han nao ",
            " cho nao ", " noi nao ", " vi tri nao ", " khu nao ", " duong nao ",
        }.Any(q.Contains);
    }

    /// <summary>
    /// The thread the conversation is on: the last answered lookup that can be followed, with the question
    /// that led to it. A question that itself followed a thread carries that thread's words, so a chain of
    /// short follow-ups ("còn rẻ hơn không" → "có ô nào gần chợ không") keeps the ward named three turns ago.
    /// </summary>
    public static Thread? Last(string role, IReadOnlyList<ChatbotMessage> items)
    {
        Thread? thread = null;
        string? asked = null;
        foreach (var m in items)
        {
            if (m.Sender == "USER")
            {
                // The same rule as the live turn: a follow-up, or "còn … thì sao" about another lookup, keeps the earlier words.
                asked = For(role, m.Content, thread) is { } followed ? Join(followed.Question, m.Content)
                    : thread is not null && Leans(m.Content) ? Join(thread.Question, m.Content) : m.Content;
                continue;
            }
            if (m.Sender != "ASSISTANT" || m.Status != "COMPLETED" || asked is null) continue;
            var tool = m.Sources.Where(s => s.Kind == "LIVE_DATA").Select(s => ToolOf(s.Id)).FirstOrDefault(Followable);
            // An answer that looked nothing up (a guide, small talk) leaves the thread where it was, but a
            // question the assistant asked is only answered by the very next turn.
            if (tool is not null) thread = new(tool, asked, m.Content.Contains('?'));
            else if (thread is not null) thread = thread with { Asked = false };
        }
        return thread;
    }

    /// <summary>
    /// The thread this turn continues, or null when it starts something new: the same lookup asked again
    /// with some details left out, or a short follow-up that names no other lookup.
    /// </summary>
    public static Thread? For(string role, string question, Thread? last)
    {
        if (last is null) return null;
        var own = ChatbotIntent.Route(role, question);
        if (own == last.Tool) return last;
        if (last.Tool == "vendor.available_slots" && ChatbotIntent.WantsAvailableSlot(role, question)) return last;
        // The assistant just asked for something ("phường nào?") and this short turn answers it ("Hải Châu").
        if (own is null && last.Asked && ChatbotScope.Pad(question).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 6) return last;
        // "Đơn nào gửi sớm nhất" right after a list asks about that list.
        return own is null && (Leans(question) || Pointed(question)) ? last : null;
    }

    /// <summary>The earlier question and this turn, kept short enough for a lookup argument.</summary>
    public static string Join(string earlier, string question)
    {
        var joined = earlier.Trim() + " " + question.Trim();
        return joined.Length <= 1000 ? joined : joined[^1000..];
    }

    /// <summary>"live:vendor.fees:2" → "vendor.fees".</summary>
    private static string? ToolOf(string sourceId)
    {
        var parts = sourceId.Split(':');
        return parts.Length >= 2 && parts[0] == "live" ? parts[1] : null;
    }

    private static bool Followable(string? tool) =>
        tool is not null && !NotFollowed.Contains(tool)
        && ChatbotTools.Catalog.Any(t => t.Name == tool && !t.Id);
}
