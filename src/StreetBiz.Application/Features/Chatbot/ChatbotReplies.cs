namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// Reviewed lead sentences above results. Every figure in them (count, budget) is filled in by the
/// server from the lookup; the wording only says how the dishes were chosen, never that a stall still
/// has a dish or that a dish is good for health. Variants rotate per conversation so a regular does not
/// read the same sentence every time.
/// </summary>
public static class ChatbotReplies
{
    public const string ListingNote = "Giá theo bảng niêm yết lúc tra cứu; quầy có thể hết món trong ngày.";
    public const string ListingNoteEn = "Prices are as posted at lookup time; a stall may sell out during the day.";

    private static readonly Dictionary<string, string[]> Leads = new()
    {
        ["cold"] =
        [
            "Thời tiết thế này làm món gì nóng hổi là ấm bụng liền. Mình chọn **{n} món** {where}cho bạn nè:",
            "Lạnh lạnh thế này thì ăn gì nóng nóng là hợp nhất. Đây là **{n} món** {where}bạn có thể ghé:",
            "Muốn ấm người thì thử mấy món nóng hổi này nhé. Mình tìm được **{n} món** {where}:",
        ],
        ["hotweather"] =
        [
            "Nóng thế này thì món mát lạnh là hợp nhất. Mình chọn **{n} món** {where}cho bạn nè:",
            "Nóng nực thế này mà có ly gì mát lạnh thì dễ chịu hẳn. Đây là **{n} món** {where}:",
            "Giải nhiệt chút nhé! Mình tìm được **{n} món** mát {where}:",
        ],
        ["tired"] =
        [
            "Mệt thì ăn gì nhẹ bụng cho dễ chịu nhé. Đây là **{n} món** {where}:",
            "Mình chọn mấy món nhẹ nhàng, dễ ăn cho bạn: **{n} món** {where}:",
        ],
        ["hungry"] =
        [
            "Đói rồi thì phải món no bụng thôi! Mình chọn **{n} món** {where}cho bạn:",
            "Bụng đói thì làm món chắc bụng nhé. Đây là **{n} món** {where}:",
        ],
        ["rush"] =
        [
            "Đang vội thì chọn món nhanh gọn nhé. Đây là **{n} món** {where}:",
            "Mấy món này lấy nhanh, ăn gọn: **{n} món** {where}:",
        ],
        ["budget"] =
        [
            "Dưới **{budget}** vẫn ăn ngon được nhé, đây là **{n} lựa chọn** {where}:",
            "Ngân sách **{budget}** thì mình gợi ý **{n} món** {where}này:",
        ],
        ["dish"] =
        [
            "Mình tìm được **{n} món** khớp với **{dish}** {where}:",
            "Đây là **{n} món** khớp với **{dish}** {where}trên bảng giá:",
        ],
        ["meal"] =
        [
            "Cho {meal}, mình gợi ý **{n} món** {where}:",
            "{Meal} ăn gì? Đây là **{n} món** {where}bạn có thể thử:",
        ],
        ["plain"] =
        [
            "Mình chọn **{n} món** {what}{where}cho bạn nè:",
            "Đây là **{n} món** {what}{where}bạn có thể thử:",
            "Gợi ý cho bạn **{n} món** {what}{where}:",
        ],
    };

    private static readonly Dictionary<string, string[]> LeadsEn = new()
    {
        ["cold"] = ["Something hot will warm you up. Here are **{n} dishes** {where}:"],
        ["hotweather"] = ["Something cold sounds right. Here are **{n} picks** {where}:"],
        ["budget"] = ["Under **{budget}** you can still eat well. Here are **{n} picks** {where}:"],
        ["dish"] = ["Here are **{n} listings** matching **{dish}** {where}:"],
        ["plain"] = ["Here are **{n} dishes** {what}{where}you could try:"],
    };

    /// <summary>The lead, any conditions that had to be dropped, and the listing note.</summary>
    /// <param name="seed">Conversation id (or any stable text) choosing the variant.</param>
    /// <param name="aiLead">An AI-written first sentence that already passed <see cref="ChatbotLeadGuard"/>; it replaces
    /// only the template lead, never the server-written notes or the listing note.</param>
    public static string Food(ChatbotFoodOutcome outcome, string? context, string language, string seed, string? style = null, string? aiLead = null)
    {
        var en = language == "en";
        var request = outcome.Request;
        var n = outcome.Count;
        if (n == 0) return NoResults(outcome, language);

        var where = Where(outcome, en);
        var key = request.Dish is not null ? "dish"
            : context is "cold" or "hotweather" or "tired" or "hungry" or "rush" ? context
            : request.BudgetMax is not null && !outcome.Relaxed.Contains("budget") ? "budget"
            : "plain";
        var table = en ? LeadsEn : Leads;
        if (!table.TryGetValue(key, out var variants)) variants = table["plain"];
        var what = request.Traits.Count > 0 && key == "plain"
            ? string.Join(en ? " and " : " và ", request.Traits.Take(2).Select(t => StripMon(ChatbotNeeds.TraitPhrase(t, language)))) + " "
            : "";
        var meal = request.Meal is { } m ? ChatbotNeeds.MealPhrase(m, language) : "";
        var lead = Pick(variants, seed)
            .Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("{where}", where.Length == 0 ? "" : where + " ")
            .Replace("{what}", what)
            .Replace("{dish}", request.Dish ?? "")
            .Replace("{budget}", request.BudgetMax is { } b ? ChatbotNeeds.Money(b) : "")
            .Replace("{Meal}", meal.Length == 0 ? meal : char.ToUpperInvariant(meal[0]) + meal[1..])
            .Replace("{meal}", meal);
        lead = aiLead ?? Tidy(lead);
        if (en && n == 1) lead = lead.Replace("**1 dishes**", "**1 dish**").Replace("**1 picks**", "**1 pick**").Replace("**1 listings**", "**1 listing**").Replace("Here are **1 ", "Here is **1 ");

        var extra = new List<string>();
        if (key != "budget" && request.BudgetMax is { } limit && !outcome.Relaxed.Contains("budget"))
            extra.Add(en ? $"All under **{ChatbotNeeds.Money(limit)}**." : $"Tất cả đều dưới **{ChatbotNeeds.Money(limit)}**.");
        if (request.OpenNow && where.Length == 0 && outcome.OpenCount > 0 && outcome.OpenCount < n)
            extra.Add(en ? $"**{outcome.OpenCount}** of them are at stalls open right now." : $"Có **{outcome.OpenCount} món** ở quầy đang trong giờ mở cửa.");
        var relaxedNotes = Relaxed(outcome, en);
        if (relaxedNotes.Length > 0) extra.Add(relaxedNotes);
        var notes = string.Join(" ", extra);
        // The lead points at the cards (":"); with notes between them it ends as a sentence instead.
        if (notes.Length > 0 && lead.EndsWith(':')) lead = lead[..^1].TrimEnd() + (en ? "." : ".");
        var detail = style == "detailed"
            ? en ? "\n\nRanked by how well each dish fits, whether the stall is open, distance, price and community rating."
                 : "\n\nMình xếp theo mức khớp đặc tính món, quầy đang mở, khoảng cách, giá và đánh giá cộng đồng."
            : "";
        return lead + (notes.Length > 0 ? "\n\n" + notes : "") + detail + "\n\n" + (en ? ListingNoteEn : ListingNote);
    }

    /// <summary>Nothing even after relaxing: say so plainly and point at what to change.</summary>
    private static string NoResults(ChatbotFoodOutcome outcome, string language)
    {
        var request = outcome.Request;
        if (language == "en")
            return request.Dish is { } d
                ? $"I couldn't find a listed **{d}** right now. That doesn't mean nobody sells it; try another name or the vendor map."
                : "I couldn't find a listed dish that fits all of that right now. Try removing a filter below, or ask for a specific dish.";
        return request.Dish is { } dish
            ? $"Mình chưa tìm thấy quầy nào niêm yết **{dish}** lúc này. Điều đó không có nghĩa là không ai bán; bạn thử tên gọi khác hoặc mở Bản đồ người bán nhé."
            : "Mình chưa tìm thấy món nào đang niêm yết khớp hết các điều kiện này. Bạn thử bỏ bớt một điều kiện ở hàng chip bên trên, hoặc hỏi tên một món cụ thể nhé.";
    }

    private static string Where(ChatbotFoodOutcome outcome, bool en)
    {
        var request = outcome.Request;
        var near = request.Near && outcome.Located && !outcome.Relaxed.Contains("near");
        var open = request.OpenNow && !outcome.Relaxed.Contains("open") && outcome.OpenCount == outcome.Count;
        return (near, open) switch
        {
            (true, true) => en ? "open now near you" : "đang mở gần bạn",
            (true, false) => en ? "near you" : "gần bạn",
            (false, true) => en ? "open now" : "đang mở",
            _ => "",
        };
    }

    private static string Relaxed(ChatbotFoodOutcome outcome, bool en)
    {
        var request = outcome.Request;
        var notes = new List<string>();
        foreach (var step in outcome.Relaxed)
            notes.Add(step switch
            {
                "near" => en ? "Few matches are close to you, so some are a little further away." : "Gần bạn ít món phù hợp, nên mình thêm vài quán xa hơn một chút.",
                "open" => en ? "Few matching stalls are open right now, so some cards are outside opening hours; check each card." : "Lúc này ít quầy phù hợp đang mở, nên có cả quầy ngoài giờ; bạn xem nhãn giờ mở cửa trên thẻ nhé.",
                "budget" => en ? $"Nothing was listed under {ChatbotNeeds.Money(request.BudgetMax ?? 0)}, so the price limit is off; each card shows its price."
                               : $"Chưa có món nào dưới {ChatbotNeeds.Money(request.BudgetMax ?? 0)}, nên mình bỏ điều kiện giá; giá từng món ghi trên thẻ.",
                "traits" => en ? $"I kept only the main wish: {ChatbotNeeds.TraitPhrase(request.Traits[0], "en")}."
                               : $"Mình chỉ giữ tiêu chí chính là {ChatbotNeeds.TraitPhrase(request.Traits[0])}.",
                _ => "",
            });
        if (request.Near && !outcome.Located)
            notes.Add(en ? "Share your location to see places near you." : "Bật chia sẻ vị trí để mình lọc quán gần bạn nhé.");
        return string.Join(" ", notes.Where(x => x.Length > 0));
    }

    /// <summary>"Quán thứ hai": the dish at that position in the list just shown, looked up again live.</summary>
    public static string Ordinal(int position, ChatbotCard? card, string language)
    {
        if (language == "en")
            return card is null
                ? $"I couldn't find item {position} from the last list any more. Tap a card directly instead."
                : $"Item {position} from the last list: **{card.Title}** at **{card.Subtitle}**. Tap **Xem quầy** for the price board and directions.\n\n{ListingNoteEn}";
        return card is null
            ? $"Mình không còn thấy món thứ {position} trong danh sách vừa rồi đang niêm yết. Bạn chạm trực tiếp vào thẻ món nhé."
            : $"Món thứ {position} trong danh sách vừa rồi là **{card.Title}** ở quầy **{card.Subtitle}**. Chạm **Xem quầy** để xem bảng giá và chỉ đường.\n\n{ListingNote}";
    }

    /// <summary>"Trời lạnh quá" on its own: a warm word and an offer, never a weather claim.</summary>
    public static string WeatherSmallTalk(string context, string role, string language)
    {
        var buyer = role is "GUEST" or "CUSTOMER";
        if (language == "en")
            return context == "cold"
                ? "Stay warm! " + (buyer ? "Want me to find something hot to eat nearby?" : "Anything on StreetBiz I can help with?")
                : "Stay cool! " + (buyer ? "Want me to find something cold to drink nearby?" : "Anything on StreetBiz I can help with?");
        return context == "cold"
            ? "Nhớ giữ ấm nha! " + (buyer ? "Bạn muốn mình gợi ý vài món nóng hổi đang bán gần đây không?" : "Bạn cần mình hỗ trợ việc gì trên StreetBiz không?")
            : "Nóng thế này nhớ tìm chỗ mát nghỉ chân nha! " + (buyer ? "Bạn muốn mình tìm vài món mát lạnh đang bán gần đây không?" : "Bạn cần mình hỗ trợ việc gì trên StreetBiz không?");
    }

    /// <summary>One line for a greeting, thanks, goodbye or "what can you do", in the role's terms (§5.5).</summary>
    public static string Social(string kind, string role, string language)
    {
        if (language == "en")
            return kind switch
            {
                "thanks" => "You're welcome! Anything else on StreetBiz I can help with?",
                "bye" => "Goodbye, see you soon on StreetBiz!",
                "about" => "I'm the StreetBiz assistant [AI]. I look things up and explain; I never approve, pay or record anything for you. Try one of the questions below.",
                _ => "Hi! I'm the StreetBiz assistant [AI]. Try one of the questions below.",
            };
        return kind switch
        {
            "thanks" => "Không có gì! Bạn cần mình tra cứu thêm gì trên StreetBiz không?",
            "bye" => "Tạm biệt, hẹn gặp lại bạn trên StreetBiz!",
            "about" => "Mình là Trợ lý StreetBiz [AI]: mình tra cứu và giải thích về " + ChatbotScope.Help(role)
                + " Mình không tự duyệt, thanh toán hay ghi nhận điều gì thay bạn.",
            _ => "Chào bạn! Mình là Trợ lý StreetBiz [AI], hỗ trợ " + ChatbotScope.Help(role),
        };
    }

    public static IReadOnlyList<string> WeatherSuggestions(string context, string role, string language)
    {
        // Greetings and thanks (and any role but a buyer's) get the role's openers.
        if (role is not ("GUEST" or "CUSTOMER") || context is not ("cold" or "hotweather")) return ChatbotSuggestions.Starters(role);
        if (language == "en")
            return context == "cold" ? ["Something hot near me", "Noodle soup under 40k", "What to eat for dinner?"]
                                     : ["Cold drinks near me", "Something sweet and cold", "Light food near me"];
        return context == "cold" ? ["Gợi ý món nóng gần tôi", "Món nước dưới 40.000đ", "Tối nay ăn gì?"]
                                 : ["Gợi ý đồ uống mát gần tôi", "Chè hoặc kem mát lạnh", "Món nhẹ bụng gần tôi"];
    }

    private static string StripMon(string phrase) => phrase.StartsWith("món ", StringComparison.Ordinal) ? phrase[4..] : phrase;

    private static string Pick(string[] variants, string seed)
    {
        var hash = 0;
        foreach (var ch in seed) hash = unchecked(hash * 31 + ch);
        return variants[(hash & int.MaxValue) % variants.Length];
    }

    private static string Tidy(string text)
    {
        while (text.Contains("  ", StringComparison.Ordinal)) text = text.Replace("  ", " ", StringComparison.Ordinal);
        return text.Replace(" :", ":", StringComparison.Ordinal).Replace(" ,", ",", StringComparison.Ordinal).Trim();
    }
}
