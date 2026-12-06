using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// What a person wants to eat or drink, read from their own words: "lạnh quá ăn gì" is a hot dish with
/// broth, "dưới 30k" a budget, "gần đây" near them. Deterministic (need-lexicon.json); nothing here is a
/// fact about a stall, only the filters a lookup will use. <see cref="Context"/> ("cold", "hotweather"…)
/// is only what the person said about themselves or the weather, never a weather reading.
/// </summary>
public sealed record ChatbotNeed(
    bool IsFood,
    string? Dish,
    IReadOnlyList<string> Traits,
    IReadOnlyList<string> Avoid,
    string? Meal,
    bool MealExplicit,
    int? BudgetMax,
    int? PartySize,
    bool Near,
    bool OpenNow,
    string? Context,
    string Language,
    double Confidence,
    string? FollowUp = null,
    int? Ordinal = null,
    IReadOnlyList<long>? Exclude = null,
    bool Cheapest = false)
{
    public static readonly ChatbotNeed None = new(false, null, [], [], null, false, null, null, false, true, null, "vi", 0);

    /// <summary>Something to filter on beyond a bare dish name.</summary>
    public bool HasConstraints => Traits.Count > 0 || Avoid.Count > 0 || BudgetMax is not null || Near || MealExplicit || !OpenNow;
}

public static class ChatbotNeeds
{
    public static readonly string[] TraitKeys = ["hot", "soup", "cool", "light", "filling", "spicy", "vegetarian", "sweet", "snack", "drink", "local", "seafood", "grilled", "quick"];
    public static readonly string[] AvoidKeys = ["spicy", "seafood", "meat", "sweet"];
    public static readonly string[] MealKeys = ["breakfast", "lunch", "afternoon", "dinner", "late"];
    public const int MinBudget = 1_000;
    public const int MaxBudget = 5_000_000;

    private sealed record Lexicon(string Version, string[] Intent, Dictionary<string, string[]> Traits, Dictionary<string, string[]> Avoid,
        Dictionary<string, string[]> Contexts, Dictionary<string, string[]> Meals, string[] Near, string[] AnyTime,
        Dictionary<string, string[]> FollowUps, Dictionary<int, string[]> Ordinals, HashSet<string> English, string[] NotFood, string[] NotWeather);

    private static readonly Lazy<Lexicon> Words = new(() =>
    {
        using var stream = typeof(ChatbotNeeds).Assembly.GetManifestResourceStream("StreetBiz.Chatbot.NeedLexicon.json")
            ?? throw new InvalidOperationException("Need lexicon is missing from the build.");
        var root = JsonDocument.Parse(stream).RootElement;
        string[] List(JsonElement e) => e.EnumerateArray().Select(x => ChatbotScope.Pad(x.GetString()!).Trim()).Where(x => x.Length > 0).ToArray();
        Dictionary<string, string[]> Map(string name) => root.GetProperty(name).EnumerateObject().ToDictionary(p => p.Name, p => List(p.Value));
        return new(root.GetProperty("version").GetString()!, List(root.GetProperty("intent")), Map("traits"), Map("avoid"), Map("contexts"),
            Map("meals"), List(root.GetProperty("near")), List(root.GetProperty("anyTime")), Map("followups"),
            root.GetProperty("ordinals").EnumerateObject().ToDictionary(p => int.Parse(p.Name, CultureInfo.InvariantCulture), p => List(p.Value)),
            List(root.GetProperty("english")).ToHashSet(), List(root.GetProperty("notFood")), List(root.GetProperty("notWeather")));
    });

    public static string LexiconVersion => Words.Value.Version;

    /// <summary>One earlier turn: what the person asked, and the result refs ("menu:12") the answer showed.</summary>
    public sealed record Turn(string Question, IReadOnlyList<string> Refs, IReadOnlyList<long> Prices);

    /// <param name="question">This turn's words.</param>
    /// <param name="now">Vietnam time; picks the meal when the question names none.</param>
    /// <param name="earlier">Earlier turns, oldest first, so "rẻ hơn" or "quán thứ hai" can build on them.</param>
    public static ChatbotNeed Parse(string question, DateTimeOffset now, IReadOnlyList<Turn>? earlier = null)
    {
        var current = ParseOne(question, now);
        if (earlier is not { Count: > 0 }) return current;

        // The food need the conversation was last about, refined turn by turn.
        ChatbotNeed? context = null;
        Turn? last = null;
        foreach (var turn in earlier.TakeLast(4))
        {
            var step = ParseOne(turn.Question, now);
            if (step.IsFood && step.Confidence >= 0.9 && step.FollowUp is null && step.Ordinal is null) context = step;
            else if (context is not null && (step.IsFood || step.HasConstraints || step.FollowUp is not null)) context = Merge(context, step, turn, last);
            last = turn;
        }
        if (context is null) return current;
        if (current.IsFood && current.Confidence >= 0.9 && current.FollowUp is null && current.Ordinal is null) return current;

        var words = ChatbotScope.Pad(question).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        // "Đơn hàng thứ 2 của tôi" is about an order, not the dish list above it.
        var refines = !About(question, Words.Value.NotFood)
            && (current.FollowUp is not null || current.Ordinal is not null || (words <= 8 && (current.HasConstraints || current.IsFood)));
        return refines ? Merge(context, current, last!, last) with { IsFood = true, Confidence = 0.9 } : current;
    }

    private static ChatbotNeed Merge(ChatbotNeed base_, ChatbotNeed next, Turn turn, Turn? previous)
    {
        var avoid = base_.Avoid.Union(next.Avoid).ToArray();
        var traits = base_.Traits.Union(next.Traits).Where(t => !Clashes(t, avoid)).ToArray();
        var budget = next.BudgetMax ?? base_.BudgetMax;
        IReadOnlyList<long> exclude = base_.Exclude ?? [];
        if (next.FollowUp == "cheaper")
        {
            var shown = (previous ?? turn).Prices.Where(p => p > 0).ToArray();
            var ceiling = shown.Length > 0 ? shown.Min() - 1_000 : (budget ?? 40_000) * 3 / 4;
            budget = (int)Math.Clamp(Math.Floor(ceiling / 1_000d) * 1_000, 10_000, MaxBudget);
        }
        if (next.FollowUp == "other")
            exclude = exclude.Concat((previous ?? turn).Refs.Select(RefId).Where(id => id > 0)).Distinct().ToArray();
        return base_ with
        {
            Dish = next.Dish ?? base_.Dish,
            Traits = traits,
            Avoid = avoid,
            Meal = next.MealExplicit ? next.Meal : base_.Meal,
            MealExplicit = base_.MealExplicit || next.MealExplicit,
            BudgetMax = budget,
            PartySize = next.PartySize ?? base_.PartySize,
            Near = base_.Near || next.Near || next.FollowUp == "nearer",
            OpenNow = base_.OpenNow && next.OpenNow,
            Context = next.Context ?? base_.Context,
            Language = next.Language == "en" ? "en" : base_.Language,
            FollowUp = next.FollowUp,
            Ordinal = next.Ordinal,
            Exclude = exclude,
            Cheapest = base_.Cheapest || next.Cheapest,
        };
    }

    private static bool About(string question, IEnumerable<string> phrases)
    {
        var padded = ChatbotScope.Pad(question);
        return phrases.Any(p => padded.Contains(" " + p + " ", StringComparison.Ordinal));
    }

    public static long RefId(string reference) =>
        reference.StartsWith("menu:", StringComparison.Ordinal) && long.TryParse(reference.AsSpan(5), out var id) ? id : 0;

    /// <summary>A trait the person asked to avoid cannot also be wanted ("món chay" removes nothing; "không cay" removes "cay").</summary>
    private static bool Clashes(string trait, IReadOnlyCollection<string> avoid) =>
        (trait == "spicy" && avoid.Contains("spicy")) || (trait == "seafood" && avoid.Contains("seafood")) || (trait == "sweet" && avoid.Contains("sweet"));

    private static ChatbotNeed ParseOne(string question, DateTimeOffset now)
    {
        var lex = Words.Value;
        var padded = ChatbotScope.Pad(question);
        bool Has(string phrase) => padded.Contains(" " + phrase + " ", StringComparison.Ordinal);
        string Blank(string text, IEnumerable<string> phrases) =>
            phrases.OrderByDescending(p => p.Length).Aggregate(text, (t, p) => t.Replace(" " + p + " ", "  ", StringComparison.Ordinal));

        // Avoidances first, then blank them out: "không ăn cay" must not also read as "ăn cay".
        var avoid = lex.Avoid.Where(a => a.Value.Any(Has)).Select(a => a.Key).ToList();
        var rest = Blank(padded, lex.Avoid.Values.SelectMany(v => v));
        bool Rest(string phrase) => rest.Contains(" " + phrase + " ", StringComparison.Ordinal);

        var contexts = lex.Contexts.Where(c => c.Value.Any(Rest)).Select(c => c.Key).ToList();
        var traits = lex.Traits.Where(t => t.Value.Any(Rest)).Select(t => t.Key).ToList();
        var drinkish = traits.Contains("drink") || traits.Contains("sweet") || Rest("kem") || Rest("che") || Rest("nuoc");
        // A bare "lạnh"/"nóng" is about the weather unless it describes a drink or a dish. Without accents
        // they are also "lành"/"lãnh"/"nông", so they count only typed with accents or in an unaccented
        // message, and never inside "tủ lạnh", "nóng ruột" and the like.
        var accented = " " + AccentedWords(question) + " ";
        var unaccented = !question.Any(c => c > 127 && char.IsLetter(c));
        var weatherWords = Blank(rest, lex.NotWeather);
        bool Bare(string word, string plain) => weatherWords.Contains(" " + plain + " ", StringComparison.Ordinal)
            && (unaccented || accented.Contains(" " + word + " ", StringComparison.Ordinal));
        // "mưa"/"nắng" without accents are also "mua" (buy) and "nặng" (heavy).
        // Those two count only typed with accents.
        if (accented.Contains(" mưa ", StringComparison.Ordinal) && !contexts.Contains("cold")) contexts.Add("cold");
        if (accented.Contains(" nắng ", StringComparison.Ordinal) && !contexts.Contains("hotweather")) contexts.Add("hotweather");
        if (Bare("lạnh", "lanh") && !Rest("lanh manh") && !contexts.Contains("cold"))
        {
            if (drinkish) traits.Add("cool");
            else contexts.Add("cold");
        }
        if (Bare("nóng", "nong") && !traits.Contains("hot") && !contexts.Contains("hotweather"))
        {
            if (drinkish || Rest("uong nong") || Rest("do an nong")) traits.Add("hot");
            else contexts.Add("hotweather");
        }
        var context = new[] { "cold", "hotweather", "tired", "hungry", "rush", "broke" }.FirstOrDefault(contexts.Contains);
        foreach (var c in contexts)
        {
            switch (c)
            {
                case "cold": traits.Add("hot"); if (!traits.Contains("drink")) traits.Add("soup"); break;
                case "hotweather": traits.Add("cool"); break;
                case "tired": traits.Add("light"); break;
                case "hungry": traits.Add("filling"); break;
                case "rush": traits.Add("quick"); break;
            }
        }
        if (avoid.Contains("meat")) traits.Add("vegetarian");
        traits = traits.Distinct().Where(t => !Clashes(t, avoid)).ToList();
        // "Cold" weather and a "cool" drink cannot both be the point; the explicit dish words win.
        if (traits.Contains("hot") && traits.Contains("cool"))
            traits.Remove(contexts.Contains("cold") ? "cool" : "hot");

        var mealKey = lex.Meals.FirstOrDefault(m => m.Value.Any(Rest)).Key;
        var budget = Budget(question, out var party);
        // "Món nào rẻ nhất": cheapest first with no assumed ceiling; a plain "rẻ" means about 30k.
        var cheapest = Rest("re nhat") || Rest("gia thap nhat") || Rest("it tien nhat") || Rest("cheapest");
        if (budget is null && !cheapest && (contexts.Contains("broke") || Rest("re") || Rest("gia re"))) budget = 30_000;
        var near = lex.Near.Any(Rest);
        // "Sáng nay ăn gì" asked in the evening is about another time of day: what is open now does not matter.
        var openNow = !lex.AnyTime.Any(Rest) && (mealKey is null || mealKey == MealAt(now));
        var followUp = lex.FollowUps.FirstOrDefault(f => f.Value.Any(Rest)).Key;
        int? ordinal = lex.Ordinals.Where(o => o.Value.Any(Rest)).Select(o => (int?)o.Key).FirstOrDefault();
        var dish = DishName(question);
        // On the whole question: "món chay" is both an avoidance (meat) and a food question.
        var intent = lex.Intent.Any(Has);
        var eats = new[] { "an", "uong", "mon", "quan", "eat", "drink", "food", "dish" }.Any(Has);
        var english = IsEnglish(question, padded);

        // "Đơn hàng bánh mì của tôi", "khiếu nại quán bún bò": about an order or a stall, not what to eat.
        var account = lex.NotFood.Any(Has);
        var isFood = !account && (intent || dish is not null
            || ((traits.Count > 0 || avoid.Count > 0 || mealKey is not null || budget is not null || cheapest) && eats));
        var confidence = intent || dish is not null ? 1.0 : isFood ? 0.7 : 0;
        return new(isFood, dish, traits, avoid, mealKey ?? MealAt(now), mealKey is not null, budget, party, near, openNow, context,
            english ? "en" : "vi", confidence, followUp, ordinal, [], cheapest);
    }

    /// <summary>The meal Vietnam time suggests: before 10 breakfast, before 14 lunch, before 17 afternoon, before 21 dinner, else late.</summary>
    public static string MealAt(DateTimeOffset now)
    {
        var hour = now.ToOffset(TimeSpan.FromHours(7)).Hour;
        return hour switch { >= 5 and < 10 => "breakfast", >= 10 and < 14 => "lunch", >= 14 and < 17 => "afternoon", >= 17 and < 21 => "dinner", _ => "late" };
    }

    private static readonly Regex Amount = new(@"(?<![\p{L}\d])(\d{1,3}(?:[.,]\d{3})+|\d+)\s*(k|nghin|ngan|ngàn|nghìn|tr|trieu|triệu|d|đ|dong|đồng|vnd)?(?![\p{L}\d])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex People = new(@"(?<![\p{L}\d])(\d{1,2})\s*(nguoi|người|dua|đứa|ban|bạn|people|persons?)(?![\p{L}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>"dưới 30k", "50 nghìn", "200k cho 4 người" (a total for a group is read per person).</summary>
    private static int? Budget(string question, out int? party)
    {
        var text = question.ToLowerInvariant();
        party = People.Match(text) is { Success: true } p && int.TryParse(p.Groups[1].Value, out var n) && n is >= 1 and <= 30 ? n : null;
        foreach (Match m in Amount.Matches(text))
        {
            var unit = ChatbotKnowledge.Normalize(m.Groups[2].Value);
            var digits = m.Groups[1].Value.Replace(".", "").Replace(",", "");
            if (!long.TryParse(digits, out var value)) continue;
            // A bare small number is a count ("4 người", "món thứ 2"), not money.
            if (unit.Length == 0 && value < 1_000)
            {
                var after = text[(m.Index + m.Length)..].TrimStart();
                var before = ChatbotKnowledge.Normalize(text[..m.Index]).TrimEnd();
                var moneyWord = before.EndsWith("duoi") || before.EndsWith("khong qua") || before.EndsWith("toi da") || before.EndsWith("tam")
                    || before.EndsWith("under") || before.EndsWith("below");
                if (!moneyWord || after.StartsWith("người") || after.StartsWith("nguoi")) continue;
                value *= 1_000;
            }
            // A bare large number that is not a round price ("năm 2026", a phone number) is not a budget.
            else if (unit.Length == 0 && (value % 500 != 0 || value > MaxBudget)) continue;
            else value *= unit switch { "k" or "nghin" or "ngan" => 1_000, "tr" or "trieu" => 1_000_000, _ => 1 };
            if (value < MinBudget) continue;
            if (party is > 1 && value >= party * 10_000L) value /= party.Value;
            return (int)Math.Clamp(value, MinBudget, MaxBudget);
        }
        return null;
    }

    private static bool IsEnglish(string question, string padded)
    {
        if (question.Any(c => c > 127 && char.IsLetter(c))) return false;
        var words = padded.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Count(Words.Value.English.Contains) >= 2;
    }

    /// <summary>
    /// A dish the question names. Short names collide once accents go ("phở"/"phố", "cua"/"của",
    /// "lẩu"/"lâu"), so they must be typed with their accents; names of two words or six letters
    /// also match without.
    /// </summary>
    public static string? DishName(string question)
    {
        // "Mở cửa"/"đóng cửa" typed without accents is about opening hours, never crab ("cua").
        var accented = (" " + AccentedWords(question) + " ").Replace(" mo cua ", " mo _ ").Replace(" dong cua ", " dong _ ");
        var folded = ChatbotScope.Pad(question).Replace(" mo cua ", " mo _ ").Replace(" dong cua ", " dong _ ");
        foreach (var (name, display) in ChatbotDishProfiles.SearchableNames())
        {
            var exact = " " + AccentedWords(name) + " ";
            if (accented.Contains(exact, StringComparison.Ordinal)) return name;
            var plain = ChatbotScope.Pad(name);
            // The name as listed (with accents) when typed without: the lookup then also tries its curated other names.
            if ((plain.Trim().Contains(' ') || plain.Trim().Length >= 6) && folded.Contains(plain, StringComparison.Ordinal)) return name;
        }
        return null;
    }

    /// <summary>Lower case, accents kept, letters and digits only, single spaces.</summary>
    internal static string AccentedWords(string text)
    {
        var builder = new StringBuilder(text.Length);
        var gap = true;
        foreach (var ch in text.Normalize(NormalizationForm.FormC).ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) { builder.Append(ch); gap = false; }
            else if (!gap) { builder.Append(' '); gap = true; }
        }
        return builder.ToString().Trim();
    }

    // ---------------------------------------------------------------- wording

    private static readonly Dictionary<string, (string Vi, string En)> TraitWords = new()
    {
        ["hot"] = ("món nóng", "something hot"), ["soup"] = ("món nước", "noodle soup"), ["cool"] = ("đồ mát lạnh", "something cold"),
        ["light"] = ("ăn nhẹ bụng", "light food"), ["filling"] = ("ăn no lâu", "filling food"), ["spicy"] = ("món cay", "spicy food"),
        ["vegetarian"] = ("món chay", "vegetarian"), ["sweet"] = ("đồ ngọt", "dessert"), ["snack"] = ("ăn vặt", "snack"),
        ["drink"] = ("đồ uống", "drink"), ["local"] = ("đặc sản Đà Nẵng", "local specialty"), ["seafood"] = ("hải sản", "seafood"),
        ["grilled"] = ("đồ nướng", "grilled"), ["quick"] = ("ăn nhanh", "quick bite"),
    };
    private static readonly Dictionary<string, (string Vi, string En)> AvoidWords = new()
    {
        ["spicy"] = ("không cay", "not spicy"), ["seafood"] = ("không hải sản", "no seafood"),
        ["meat"] = ("không ăn thịt", "no meat"), ["sweet"] = ("không ngọt", "not sweet"),
    };
    private static readonly Dictionary<string, (string Vi, string En)> MealWords = new()
    {
        ["breakfast"] = ("bữa sáng", "breakfast"), ["lunch"] = ("bữa trưa", "lunch"), ["afternoon"] = ("buổi chiều", "afternoon"),
        ["dinner"] = ("bữa tối", "dinner"), ["late"] = ("ăn khuya", "late night"),
    };

    /// <summary>Card reason chips ("Nóng hổi", "Món nước"): what a dish's reviewed profile says, never a guess.</summary>
    public static string TraitLabel(string trait) => trait switch
    {
        "hot" => "Nóng hổi", "soup" => "Món nước", "cool" => "Mát lạnh", "light" => "Nhẹ bụng", "filling" => "No lâu", "spicy" => "Cay",
        "vegetarian" => "Món chay", "sweet" => "Ngọt", "snack" => "Ăn vặt", "drink" => "Đồ uống", "local" => "Đặc sản Đà Nẵng",
        "seafood" => "Hải sản", "grilled" => "Đồ nướng", "quick" => "Ăn nhanh", _ => trait,
    };

    public static string TraitPhrase(string trait, string language = "vi") =>
        TraitWords.TryGetValue(trait, out var w) ? language == "en" ? w.En : w.Vi : trait;

    public static string MealPhrase(string meal, string language = "vi") =>
        MealWords.TryGetValue(meal, out var w) ? language == "en" ? w.En : w.Vi : meal;

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string Money(long amount) => amount.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + "đ";

    /// <summary>
    /// The need as a plain question that <see cref="Parse"/> reads back to the same filters. A chip's
    /// "×" sends this with one filter left out.
    /// </summary>
    public static string Describe(ChatbotNeed need)
    {
        var en = need.Language == "en";
        var parts = new List<string>();
        if (need.Dish is { } dish) parts.Add(dish);
        parts.AddRange(need.Traits.Where(t => !(t == "vegetarian" && need.Avoid.Contains("meat"))).Select(t => TraitPhrase(t, need.Language)));
        parts.AddRange(need.Avoid.Select(a => en ? AvoidWords[a].En : AvoidWords[a].Vi));
        if (need.BudgetMax is { } budget) parts.Add(en ? $"under {budget / 1000}k" : $"dưới {Money(budget)}");
        if (need.MealExplicit && need.Meal is { } meal) parts.Add(MealPhrase(meal, need.Language));
        if (need.Near) parts.Add(en ? "near me" : "gần tôi");
        if (!need.OpenNow) parts.Add(en ? "any time" : "kể cả quán chưa mở");
        var lead = en ? "Recommend food" : "Gợi ý món";
        return parts.Count == 0 ? (en ? "What should I eat?" : "Gợi ý món ăn cho tôi") : $"{lead}: {string.Join(", ", parts)}";
    }

    /// <summary>The filters as chips; each chip's ask is the question without that filter.</summary>
    public static ChatbotUnderstood? Chips(ChatbotNeed need, bool hasLocation)
    {
        var en = need.Language == "en";
        var chips = new List<ChatbotChip>();
        if (need.Dish is { } dish) chips.Add(new("dish", dish, Describe(need with { Dish = null })));
        foreach (var trait in need.Traits.Where(t => !(t == "vegetarian" && need.Avoid.Contains("meat"))))
            chips.Add(new("trait:" + trait, en ? Capital(TraitPhrase(trait, "en")) : TraitLabel(trait), Describe(need with { Traits = need.Traits.Where(t => t != trait).ToArray() })));
        foreach (var a in need.Avoid)
        {
            var label = en ? AvoidWords[a].En : char.ToUpper(AvoidWords[a].Vi[0], CultureInfo.GetCultureInfo("vi-VN")) + AvoidWords[a].Vi[1..];
            var without = need with { Avoid = need.Avoid.Where(x => x != a).ToArray(), Traits = a == "meat" ? need.Traits.Where(t => t != "vegetarian").ToArray() : need.Traits };
            chips.Add(new("avoid:" + a, label, Describe(without)));
        }
        if (need.BudgetMax is { } budget) chips.Add(new("budget", en ? $"Under {budget / 1000}k" : $"Dưới {Money(budget)}", Describe(need with { BudgetMax = null })));
        if (need.MealExplicit && need.Meal is { } meal)
            chips.Add(new("meal", en ? MealPhrase(meal, "en") : char.ToUpper(MealPhrase(meal)[0], CultureInfo.GetCultureInfo("vi-VN")) + MealPhrase(meal)[1..],
                Describe(need with { MealExplicit = false })));
        if (need.Near && hasLocation) chips.Add(new("near", en ? "Near you" : "Gần bạn", Describe(need with { Near = false })));
        if (need.OpenNow) chips.Add(new("open", en ? "Open now" : "Đang mở", Describe(need with { OpenNow = false })));
        return chips.Count == 0 ? null : new(chips.Take(8).ToArray());
    }

    /// <summary>Arguments for public.food_suggest.</summary>
    public static string Arguments(ChatbotNeed need) => ChatbotJson.Serialize(new
    {
        traits = need.Traits.Where(TraitKeys.Contains).Distinct().ToArray(),
        avoid = need.Avoid.Where(AvoidKeys.Contains).Distinct().ToArray(),
        meal = need.Meal,
        budgetMax = need.BudgetMax,
        near = need.Near,
        openNow = need.OpenNow,
        dish = need.Dish,
        exclude = (need.Exclude ?? []).Take(30).ToArray(),
        sort = need.Cheapest ? ChatbotFoodSuggest.PriceAsc : null,
    });
}
