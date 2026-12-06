using StreetBiz.Application.DTOs.Commerce;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// Finds the one listed stall a question names ("quầy Bánh mì Cô Lan có giấy phép không?"). The stall's
/// own words must appear in the question in order, all of them or all but one, so "quán nào có cơm gà"
/// never matches a stall called "Cơm gà Cô Ba": a near miss returns nothing rather than a wrong stall.
/// </summary>
public static class ChatbotStores
{
    /// <summary>Words that say "a stall" rather than which one.</summary>
    private static readonly HashSet<string> Generic = ["quan", "quay", "tiem", "cua", "hang", "gian", "xe", "va", "and", "shop", "store"];

    public static StorefrontSummaryDto? Match(string question, IEnumerable<StorefrontSummaryDto> stores)
    {
        var words = Words(question);
        return stores
            .Select(store => (Store: store, Name: Words(store.StorefrontName).Where(w => !Generic.Contains(w)).ToArray()))
            .Where(x => x.Name.Length > 0)
            .Select(x => (x.Store, x.Name.Length, Hit: InOrder(x.Name, words)))
            .Where(x => x.Hit >= (x.Length <= 2 ? x.Length : Math.Max(2, x.Length - 1)))
            .OrderByDescending(x => x.Hit).ThenByDescending(x => (double)x.Hit / x.Length).ThenBy(x => x.Store.StorefrontId)
            .Select(x => x.Store)
            .FirstOrDefault();
    }

    private static string[] Words(string text) =>
        ChatbotScope.Pad(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Longest run of the name's words found in the question in the same order (longest common subsequence).</summary>
    private static int InOrder(string[] name, string[] question)
    {
        var table = new int[name.Length + 1, question.Length + 1];
        for (var i = 1; i <= name.Length; i++)
            for (var j = 1; j <= question.Length; j++)
                table[i, j] = name[i - 1] == question[j - 1] ? table[i - 1, j - 1] + 1 : Math.Max(table[i - 1, j], table[i, j - 1]);
        return table[name.Length, question.Length];
    }
}
