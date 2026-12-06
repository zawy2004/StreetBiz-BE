using System.Text.RegularExpressions;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>What the AI lead may draw on: the understood need and the top dishes, never coordinates or personal data.</summary>
public sealed record ChatbotLeadFacts(IReadOnlyList<string> Names, IReadOnlyList<string> Words, string Json);

/// <summary>
/// The grounding check for an AI-written lead (master prompt §5.3). One failed rule and the lead is
/// thrown away for the reviewed template, so a model can only ever add warmth, never facts.
/// </summary>
public static class ChatbotLeadGuard
{
    public const int MaxLength = 220;

    private static readonly string[] Banned =
    [
        "còn hàng", "còn món", "chắc chắn", "đảm bảo", "bảo đảm", "giải cảm", "chữa", "sức khỏe", "sức khoẻ", "giảm cân", "bệnh", "thuốc",
        "dự báo", "nhiệt độ", "in stock", "guarantee", "certainly", "definitely", "cure", "heal", "health", "forecast", "temperature",
    ];

    /// <summary>"ba món", "một món" (not "một vài món"), "two dishes".</summary>
    private static readonly Regex CountWords = new(
        @"\b(một|hai|ba|bốn|tư|năm|sáu|bảy|tám|chín|mười)\s+(món|quán|quầy|lựa chọn|gợi ý|địa điểm)\b"
        + @"|\b(one|two|three|four|five|six|seven|eight|nine|ten)\s+(dish|dishes|places|stalls|options|picks|spots)\b",
        RegexOptions.CultureInvariant);

    private static readonly Lazy<string[]> KnownDishes = new(() => ChatbotDishProfiles.Groups.SelectMany(g => g.Names)
        .Concat(ChatbotFoodPhoto.SynonymGroups().SelectMany(g => g))
        .Select(n => ChatbotNeeds.AccentedWords(n).Trim()).Where(n => n.Length >= 2).Distinct().ToArray());

    /// <summary>The facts for the prompt: the top three dishes (name, stall, reasons) and the need in words.</summary>
    public static ChatbotLeadFacts Facts(IEnumerable<ChatbotCard> dishes, ChatbotNeed need)
    {
        var top = dishes.Where(c => c.Kind == "dish").Take(3).ToArray();
        var language = need.Language;
        var wanted = need.Traits.Select(t => ChatbotNeeds.TraitPhrase(t, language))
            .Concat(need.Meal is { } meal ? [ChatbotNeeds.MealPhrase(meal, language)] : [])
            .Concat(need.Avoid.Select(a => (language == "en" ? "no " : "không ") + a)).ToArray();
        var names = top.Select(c => c.Title).Concat(top.Select(c => c.Subtitle).OfType<string>()).Distinct().ToArray();
        var words = names.Concat(top.SelectMany(c => c.Reasons ?? [])).Concat(wanted).ToArray();
        var json = ChatbotJson.Serialize(new
        {
            // No count: the model sees three dishes, the card list may show six, so any number it states is wrong.
            feeling = need.Context,
            wanted,
            dishes =top.Select(c => new { name = c.Title, stall = c.Subtitle, reasons = c.Reasons ?? [] }),
        });
        return new(names, words, json);
    }

    public static string Prompt(string role, string language) => language == "en"
        ? "Write ONE friendly lead (at most 2 sentences, under 200 characters) that introduces a list of dishes already chosen. "
          + "Use only the data given. No digits, prices, times or distances, and do not say how many dishes there are. You may bold at most one dish name exactly as written in the data. "
          + "Do not promise availability, health effects or weather. Do not repeat the list. End with a colon. Reply with the lead only."
        : "Viết MỘT câu dẫn thân thiện (tối đa 2 câu, dưới 200 ký tự) mở đầu danh sách món đã được chọn sẵn. "
          + (role == "GUEST" || role == "CUSTOMER" ? "Xưng \"mình\", gọi \"bạn\". " : "Giọng lịch sự, gọn. ")
          + "Chỉ dựa vào dữ liệu được cung cấp. Không viết chữ số, giá tiền, giờ hay khoảng cách, không nói có bao nhiêu món. "
          + "Có thể in đậm tối đa một tên món, đúng như trong dữ liệu. Không hứa còn hàng, không nói về sức khỏe hay chữa bệnh, không nói về dự báo thời tiết. "
          + "Không liệt kê lại danh sách. Kết thúc bằng dấu hai chấm. Chỉ trả về câu dẫn.";

    /// <summary>The lead, tidied, when every rule holds; otherwise null (use the template).</summary>
    public static string? Check(string? text, ChatbotLeadFacts facts)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lead = text.Trim().Trim('"', '“', '”', '\'').Trim();
        if (lead.Length == 0 || lead.Length > MaxLength || lead.Contains('\n') || lead.Contains('\r')) return null;
        // No links, markup, headings, code or lists.
        if (Regex.IsMatch(lead, @"https?:|www\.|<|>|\]\(|`|^#|^[-*+] ", RegexOptions.IgnoreCase)) return null;
        if (Regex.Matches(lead, @"[.!?…]+(?=\s|$)").Count > 2) return null;
        var lower = lead.ToLowerInvariant();
        if (Banned.Any(lower.Contains)) return null;
        // Digits and money only when copied from the evidence; none are ever offered, so in practice none.
        var evidence = string.Join(" | ", facts.Words);
        if (Regex.Matches(lead, @"\d[\d.,:/hH]*").Any(m => !evidence.Contains(m.Value, StringComparison.Ordinal))) return null;
        if (Regex.IsMatch(lead, @"[₫$€]|\bvnđ?\b|\bvnd\b|\bđồng\b", RegexOptions.IgnoreCase)) return null;
        // A count in words is a number too: the lead sees three dishes, the cards may show six.
        if (CountWords.IsMatch(lower)) return null;
        // Bold text must be a name or reason from the evidence; unbalanced bold is malformed.
        if ((lead.Length - lead.Replace("**", "").Length) / 2 % 2 != 0) return null;
        // Compared with accents: "Nem cua bé" is not the listed "Nem cua bể".
        var accentedFacts = facts.Words.Select(w => ChatbotNeeds.AccentedWords(w).Trim()).ToArray();
        foreach (Match bold in Regex.Matches(lead, @"\*\*(.+?)\*\*"))
        {
            var value = ChatbotNeeds.AccentedWords(bold.Groups[1].Value).Trim();
            if (value.Length == 0 || !accentedFacts.Any(f => f.Contains(value, StringComparison.Ordinal))) return null;
        }
        // A dish the evidence does not hold is an invented recommendation. Matched with accents, so
        // "tra cứu" is not "trà" and "chưa" is not "chè".
        var padded = " " + ChatbotNeeds.AccentedWords(lead) + " ";
        var names = facts.Names.Select(n => ChatbotNeeds.AccentedWords(n).Trim()).ToArray();
        if (KnownDishes.Value.Any(d => padded.Contains(" " + d + " ", StringComparison.Ordinal) && !names.Any(n => n.Contains(d, StringComparison.Ordinal))))
            return null;
        return lead[^1] is '.' or ':' or '!' or '…' ? lead : lead + ":";
    }
}
