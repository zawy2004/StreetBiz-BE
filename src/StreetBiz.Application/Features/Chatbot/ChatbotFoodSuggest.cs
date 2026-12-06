using System.Text.Json;
using StreetBiz.Application.DTOs.Commerce;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>One reviewed dish group from dish-profiles.json.</summary>
public sealed record ChatbotDishProfile(string Id, IReadOnlyList<string> Names, IReadOnlyList<string> Traits, IReadOnlyList<string> Meals);

/// <summary>What a listed dish is like: its reviewed traits, the traits that matter for avoiding it, and its usual meals.</summary>
public sealed record ChatbotDishTraits(string Group, IReadOnlyList<string> Traits, IReadOnlyList<string> Flags, IReadOnlyList<string> Meals);

/// <summary>
/// Traits per dish come only from dish-profiles.json (reviewed by people) or from the dish's category,
/// never from a model, so "nóng hổi" on a card is as reliable as the list itself.
/// </summary>
public static class ChatbotDishProfiles
{
    private sealed record Data(string Version, ChatbotDishProfile[] Groups, (string Match, string[] Traits)[] Categories,
        (string Word, string When, string[] Add)[] Modifiers, (string Name, string Display)[] Searchable);

    private static readonly Lazy<Data> Profiles = new(() =>
    {
        using var stream = typeof(ChatbotDishProfiles).Assembly.GetManifestResourceStream("StreetBiz.Chatbot.DishProfiles.json")
            ?? throw new InvalidOperationException("Dish profiles are missing from the build.");
        var root = JsonDocument.Parse(stream).RootElement;
        string[] List(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToArray();
        var groups = root.GetProperty("groups").EnumerateArray().Select(g => new ChatbotDishProfile(g.GetProperty("id").GetString()!,
            List(g.GetProperty("names")), List(g.GetProperty("traits")), List(g.GetProperty("meals")))).ToArray();
        var categories = root.GetProperty("categories").EnumerateArray()
            .Select(c => (ChatbotNeeds.AccentedWords(c.GetProperty("match").GetString()!), List(c.GetProperty("traits")))).ToArray();
        var modifiers = root.GetProperty("modifiers").EnumerateArray()
            .Select(m => (ChatbotNeeds.AccentedWords(m.GetProperty("word").GetString()!), m.GetProperty("when").GetString()!, List(m.GetProperty("add")))).ToArray();
        // Names a question can mention: every profile name and every curated synonym, longest first.
        var searchable = groups.SelectMany(g => g.Names.Select(n => (Name: n, Display: g.Names[0])))
            .Concat(ChatbotFoodPhoto.SynonymGroups().SelectMany(g => g.Select(n => (Name: n, Display: g[0]))))
            .DistinctBy(x => ChatbotNeeds.AccentedWords(x.Name))
            .OrderByDescending(x => ChatbotNeeds.AccentedWords(x.Name).Length).ToArray();
        return new(root.GetProperty("version").GetString()!, groups, categories, modifiers, searchable);
    });

    public static string Version => Profiles.Value.Version;
    public static IReadOnlyList<ChatbotDishProfile> Groups => Profiles.Value.Groups;
    internal static IReadOnlyList<(string Name, string Display)> SearchableNames() => Profiles.Value.Searchable;

    /// <summary>
    /// The longest profile name inside the dish name sets its traits ("bún chả cá" is not "bún chả");
    /// every name it contains adds what matters for avoiding it ("mì Quảng tôm thịt" is seafood).
    /// </summary>
    public static ChatbotDishTraits Read(string itemName, string? categoryName)
    {
        var data = Profiles.Value;
        var accented = " " + ChatbotNeeds.AccentedWords(itemName) + " ";
        var folded = ChatbotScope.Pad(itemName);
        bool Contains(string name)
        {
            var exact = " " + ChatbotNeeds.AccentedWords(name) + " ";
            if (accented.Contains(exact, StringComparison.Ordinal)) return true;
            var plain = ChatbotScope.Pad(name);
            return (plain.Trim().Contains(' ') || plain.Trim().Length >= 6) && folded.Contains(plain, StringComparison.Ordinal);
        }
        var matches = data.Groups.SelectMany(g => g.Names.Where(Contains).Select(n => (Group: g, Length: ChatbotNeeds.AccentedWords(n).Length)))
            .OrderByDescending(x => x.Length).ToArray();
        var primary = matches.FirstOrDefault().Group;
        var category = " " + ChatbotNeeds.AccentedWords(categoryName ?? "") + " ";
        var categoryTraits = data.Categories.Where(c => category.Contains(" " + c.Match + " ", StringComparison.Ordinal)
                || category.Contains(" " + c.Match, StringComparison.Ordinal))
            .SelectMany(c => c.Traits).ToArray();
        var traits = new List<string>(primary?.Traits ?? categoryTraits);
        foreach (var (word, when, add) in data.Modifiers)
            if (accented.Contains(" " + word + " ", StringComparison.Ordinal) && (when.Length == 0 || traits.Contains(when)))
                traits.AddRange(add);
        if (traits.Contains("cool") && traits.Contains("hot")) traits.Remove(accented.Contains(" nóng ") ? "cool" : "hot");
        var flags = matches.SelectMany(m => m.Group.Traits).Concat(traits).Concat(categoryTraits)
            .Where(t => t is "seafood" or "spicy" or "sweet" or "vegetarian").Distinct().ToList();
        // Vegetarian only when this dish's own profile says so, not because a word inside it is.
        if (!traits.Contains("vegetarian")) flags.Remove("vegetarian");
        return new(primary?.Id ?? "name:" + folded.Trim(), traits.Distinct().ToArray(), flags, primary?.Meals ?? ChatbotNeeds.MealKeys);
    }
}

public sealed record ChatbotFoodRequest(IReadOnlyList<string> Traits, IReadOnlyList<string> Avoid, string? Meal, int? BudgetMax,
    bool Near, bool OpenNow, string? Dish, IReadOnlyList<long> Exclude, bool Cheapest = false);

public sealed record ChatbotFoodCandidate(MarketplaceMenuItemDto Dish, StorefrontSummaryDto? Store);

public sealed record ChatbotFoodPick(ChatbotFoodCandidate Candidate, ChatbotDishTraits Profile, IReadOnlyList<string> Reasons, int Score);

/// <summary>What a food lookup found, for the lead sentence: which conditions had to be dropped to find anything.</summary>
public sealed record ChatbotFoodOutcome(IReadOnlyList<string> Relaxed, int Count, int OpenCount, bool Located, ChatbotFoodRequest Request);

/// <summary>
/// Picks dishes for a need. Deterministic and explained: a dish is shown because its reviewed traits
/// match, it is open, near or within budget, and each card says which.
/// </summary>
public static class ChatbotFoodSuggest
{
    public const int Take = 6;
    public const int PerStall = 2;
    public const double NearMeters = 1_500;
    /// <summary>The one sort a food lookup accepts besides best fit: cheapest first.</summary>
    public const string PriceAsc = "price_asc";

    /// <summary>
    /// The order conditions are dropped. "Near" and "open" are preferences: they give way when fewer
    /// than <see cref="MinShown"/> dishes pass (the ones that pass still rank first). Budget and
    /// traits are what was asked for: they give way only when nothing passes.
    /// </summary>
    public static readonly string[] RelaxOrder = ["near", "open", "budget", "traits"];
    public const int MinShown = 3;

    public static (IReadOnlyList<ChatbotFoodPick> Picks, IReadOnlyList<string> Relaxed) Pick(
        IReadOnlyList<ChatbotFoodCandidate> all, ChatbotFoodRequest request, bool located, int take = Take)
    {
        var avoid = request.Avoid.ToHashSet();
        var wanted = request.Dish is null ? null : DishNames(request.Dish);
        var pool = all
            .Where(c => c.Dish.AvailabilityStatus == "AVAILABLE" && !request.Exclude.Contains(c.Dish.MenuItemId))
            .DistinctBy(c => c.Dish.MenuItemId)
            .Select(c => (Candidate: c, Profile: ChatbotDishProfiles.Read(c.Dish.ItemName, c.Dish.CategoryName)))
            .Where(x => !x.Profile.Flags.Any(f => avoid.Contains(f)) && (!avoid.Contains("meat") || x.Profile.Traits.Contains("vegetarian")))
            .Where(x => wanted is null || wanted.Any(n => ChatbotScope.Pad(x.Candidate.Dish.ItemName).Contains(" " + n + " ", StringComparison.Ordinal)))
            .ToArray();

        var relaxed = new List<string>();
        var traits = request.Traits;
        bool Fits((ChatbotFoodCandidate Candidate, ChatbotDishTraits Profile) x)
        {
            var store = x.Candidate.Store;
            if (traits.Count > 0 && !traits.Any(x.Profile.Traits.Contains)) return false;
            if (request.Near && located && !relaxed.Contains("near") && (store?.DistanceMeters is not { } d || d > NearMeters)) return false;
            if (request.OpenNow && !relaxed.Contains("open") && store?.IsOpenNow != true) return false;
            if (request.BudgetMax is { } budget && !relaxed.Contains("budget") && x.Candidate.Dish.UnitPrice > budget) return false;
            return true;
        }
        var fits = pool.Where(Fits).ToArray();
        foreach (var step in RelaxOrder)
        {
            var enough = step is "near" or "open" ? fits.Length >= Math.Min(MinShown, take) : fits.Length > 0;
            if (enough) continue;
            var applies = step switch
            {
                "near" => request.Near && located,
                "open" => request.OpenNow,
                "budget" => request.BudgetMax is not null,
                _ => request.Traits.Count > 1,
            };
            if (!applies) continue;
            relaxed.Add(step);
            if (step == "traits") traits = [request.Traits[0]];
            var wider = pool.Where(Fits).ToArray();
            // Topping up a short list: a condition that let nothing new in was not really dropped, so it
            // stays and is not reported. With nothing found yet, steps add up as the master prompt orders.
            if (fits.Length > 0 && wider.Length == fits.Length) { relaxed.Remove(step); continue; }
            fits = wider;
        }

        var scored = fits.Select(x =>
        {
            var store = x.Candidate.Store;
            var matched = request.Traits.Where(x.Profile.Traits.Contains).ToArray();
            var score = 3 * matched.Length
                + (request.OpenNow && store?.IsOpenNow == true ? 2 : 0)
                + (store?.DistanceMeters is { } d ? d <= 500 ? 2 : d <= NearMeters ? 1 : 0 : 0)
                + (request.BudgetMax is { } b && x.Candidate.Dish.UnitPrice <= b ? 1 : 0)
                + (request.Meal is { } meal && x.Profile.Meals.Contains(meal) ? 1 : 0)
                + (store is { CommunityRating: >= 4, CommunityCount: >= 5 } ? 1 : 0)
                // With no wish beyond "ăn gì", a dish that suits the meal leads and a drink is not a meal.
                + (request.Traits.Count == 0 && request.Meal is { } plainMeal && x.Profile.Meals.Contains(plainMeal) ? 1 : 0)
                - (request.Traits.Count == 0 && request.Dish is null && x.Profile.Traits.Contains("drink") ? 3 : 0)
                - (request.Traits.Count == 0 && request.Dish is null && x.Profile.Traits.Contains("sweet") ? 1 : 0);
            var reasons = (matched.Length > 0 ? matched : x.Profile.Traits.Where(t => t is not "seafood" and not "spicy").Take(2).ToArray())
                .Take(2).Select(ChatbotNeeds.TraitLabel).ToList();
            if (request.BudgetMax is { } limit && x.Candidate.Dish.UnitPrice <= limit && !relaxed.Contains("budget")) reasons.Add("Trong ngân sách");
            return new ChatbotFoodPick(x.Candidate, x.Profile, reasons.Take(3).ToArray(), score);
        })
        .OrderByDescending(p => p.Score)
        .ThenBy(p => p.Candidate.Store?.DistanceMeters ?? double.MaxValue)
        .ThenBy(p => p.Candidate.Dish.UnitPrice)
        .ThenBy(p => p.Candidate.Dish.MenuItemId)
        .ToArray();

        var picks = new List<ChatbotFoodPick>();
        bool Room(ChatbotFoodPick p) => picks.Count(x => x.Candidate.Dish.StorefrontId == p.Candidate.Dish.StorefrontId) < PerStall;
        if (request.Cheapest)
        {
            // "Rẻ nhất": the cheapest dishes that pass, price first (at most two per stall); fit only breaks ties.
            foreach (var p in scored.OrderBy(p => p.Candidate.Dish.UnitPrice).ThenByDescending(p => p.Score).ThenBy(p => p.Candidate.Dish.MenuItemId))
                if (picks.Count < take && Room(p)) picks.Add(p);
            return (picks, relaxed);
        }
        // Variety: one dish per kind first (at most two per stall), then fill up with the next best.
        foreach (var p in scored)
            if (picks.Count < take && Room(p) && picks.All(x => x.Profile.Group != p.Profile.Group)) picks.Add(p);
        foreach (var p in scored)
            if (picks.Count < take && Room(p) && !picks.Contains(p)) picks.Add(p);
        return (picks.OrderByDescending(p => p.Score).ThenBy(p => p.Candidate.Store?.DistanceMeters ?? double.MaxValue).ToArray(), relaxed);
    }

    /// <summary>The asked dish and its curated other names, folded for matching.</summary>
    public static IReadOnlyList<string> DishNames(string dish) =>
        new[] { dish }.Concat(ChatbotFoodPhoto.OtherNames(dish)).Select(n => ChatbotScope.Pad(n).Trim()).Where(n => n.Length >= 2).Distinct().ToArray();

    /// <summary>Category names worth a dedicated query for these traits, so a wide menu cannot crowd them out.</summary>
    public static IReadOnlyList<string> CategoryHints(IReadOnlyList<string> traits) => traits.Select(t => t switch
    {
        "soup" or "hot" => "món nước", "drink" or "cool" => "đồ uống", "sweet" => "chè", "snack" => "ăn vặt",
        "seafood" => "hải sản", "vegetarian" => "chay", "filling" => "cơm", "quick" => "bánh mì", _ => null,
    }).OfType<string>().Distinct().Take(3).ToArray();
}
