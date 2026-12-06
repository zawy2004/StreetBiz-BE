using System.Text.Json;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>One curated way of asking for a role function, from question-bank.json.</summary>
public sealed record ChatbotBankEntry(string Role, string Intent, string Function, string Question);

/// <summary>The bank's nearest intent for a question and how close it is (cosine, 0..1).</summary>
public sealed record ChatbotBankMatch(string Intent, double Score, string Question, double Margin);

/// <summary>
/// The per-role bank of common questions (question-bank.json): each role function with the many ways
/// people ask for it. A question is matched to its nearest curated question by TF-IDF cosine over
/// word unigrams and bigrams (accents folded; weights learnt from the bank itself, so "tôi", "của",
/// "không" count for little and "quá hạn", "hóa đơn" for a lot). Words the bank has never seen weigh
/// as much as its rarest ones, so a long, specific question drifts away from every curated one and is
/// left to the analysis path. Pure and deterministic: no model call.
/// </summary>
public static class ChatbotQuestionBank
{
    /// <summary>Close enough to a curated question to win over the keyword router.</summary>
    public const double Strong = 0.8;

    /// <summary>Close enough to answer from the bank when the keyword router found nothing.</summary>
    public const double Weak = 0.45;

    /// <summary>The best intent must beat the next one by this much, or the question is ambiguous.</summary>
    public const double MinMargin = 0.04;

    private static readonly HashSet<string> TaxIntents = ["vendor.tax", "ward.tax", "admin.tax_policy"];

    private sealed record Doc(ChatbotBankEntry Entry, Dictionary<string, double> Vector);
    private sealed record Index(string Version, IReadOnlyList<ChatbotBankEntry> Entries, Dictionary<string, (Dictionary<string, double> Idf, double MaxIdf, Doc[] Docs)> Roles);

    private static readonly Lazy<Index> Bank = new(Load);

    public static string Version => Bank.Value.Version;
    public static IReadOnlyList<ChatbotBankEntry> Entries => Bank.Value.Entries;

    /// <summary>The nearest curated intent for this role, or null when nothing is close or two intents tie.</summary>
    public static ChatbotBankMatch? Match(string role, string question)
    {
        if (!Bank.Value.Roles.TryGetValue(role, out var index) || string.IsNullOrWhiteSpace(question)) return null;
        var terms = Terms(question);
        if (terms.Count == 0) return null;
        var query = Weigh(terms, index.Idf, index.MaxIdf);
        var tax = ChatbotIntent.AsksTax(question);
        var best = index.Docs
            // "Thuế" and "thuê" fold to the same word: the accented word decides which side may match.
            .Where(d => TaxIntents.Contains(d.Entry.Intent) == tax)
            .Select(d => (d.Entry, Score: Cosine(query, d.Vector)))
            .GroupBy(x => x.Entry.Intent)
            .Select(g => g.MaxBy(x => x.Score))
            .OrderByDescending(x => x.Score)
            .Take(2).ToArray();
        if (best.Length == 0 || best[0].Score <= 0) return null;
        var margin = best[0].Score - (best.Length > 1 ? best[1].Score : 0);
        return new(best[0].Entry.Intent, Math.Round(best[0].Score, 4), best[0].Entry.Question, Math.Round(margin, 4));
    }

    /// <summary>The bank's answer when it is confident: close enough and not tied with another intent.</summary>
    public static string? Confident(string role, string question, double threshold) =>
        Match(role, question) is { } match && match.Score >= threshold && match.Margin >= MinMargin ? match.Intent : null;

    /// <summary>"Mình", "em", "tui" ask the same thing as "tôi".</summary>
    private static readonly HashSet<string> Self = ["minh", "em", "tui", "tao"];

    /// <summary>Folded words plus adjacent pairs: "khoan nao", "qua han" carry what single words do not.</summary>
    internal static List<string> Terms(string text)
    {
        var words = ChatbotScope.Pad(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => Self.Contains(w) ? "toi" : w).ToArray();
        var terms = new List<string>(words.Length * 2);
        terms.AddRange(words);
        for (var i = 0; i + 1 < words.Length; i++) terms.Add(words[i] + "_" + words[i + 1]);
        return terms;
    }

    private static Dictionary<string, double> Weigh(List<string> terms, Dictionary<string, double> idf, double maxIdf)
    {
        var vector = new Dictionary<string, double>();
        foreach (var term in terms)
            vector[term] = vector.GetValueOrDefault(term) + 1.0;
        foreach (var key in vector.Keys.ToArray())
            vector[key] = (1 + Math.Log(vector[key])) * idf.GetValueOrDefault(key, maxIdf);
        return vector;
    }

    private static double Cosine(Dictionary<string, double> a, Dictionary<string, double> b)
    {
        double dot = 0, na = 0, nb = 0;
        foreach (var (key, value) in a)
        {
            na += value * value;
            if (b.TryGetValue(key, out var other)) dot += value * other;
        }
        foreach (var value in b.Values) nb += value * value;
        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    private static Index Load()
    {
        using var stream = typeof(ChatbotQuestionBank).Assembly.GetManifestResourceStream("StreetBiz.Chatbot.QuestionBank.json")
            ?? throw new InvalidOperationException("Question bank is missing from the build.");
        var root = JsonDocument.Parse(stream).RootElement;
        var entries = new List<ChatbotBankEntry>();
        foreach (var role in root.GetProperty("roles").EnumerateObject())
            foreach (var intent in role.Value.EnumerateArray())
            {
                var name = intent.GetProperty("intent").GetString()!;
                var function = intent.GetProperty("function").GetString()!;
                foreach (var question in intent.GetProperty("questions").EnumerateArray())
                    entries.Add(new(role.Name, name, function, question.GetString()!));
            }
        var roles = new Dictionary<string, (Dictionary<string, double>, double, Doc[])>();
        foreach (var group in entries.GroupBy(e => e.Role))
        {
            var docs = group.Select(e => (Entry: e, Terms: Terms(e.Question))).ToArray();
            // Document frequency over the role's curated questions, smoothed so no weight is zero.
            var df = new Dictionary<string, int>();
            foreach (var doc in docs)
                foreach (var term in doc.Terms.Distinct())
                    df[term] = df.GetValueOrDefault(term) + 1;
            var n = docs.Length;
            var idf = df.ToDictionary(p => p.Key, p => Math.Log((1.0 + n) / (1.0 + p.Value)) + 1.0);
            var maxIdf = Math.Log(1.0 + n) + 1.0;
            roles[group.Key] = (idf, maxIdf, docs.Select(d => new Doc(d.Entry, Weigh(d.Terms, idf, maxIdf))).ToArray());
        }
        return new(root.GetProperty("version").GetString()!, entries, roles);
    }
}
