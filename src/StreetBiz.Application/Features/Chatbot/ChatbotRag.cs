using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>One retrievable passage: a "##" section of a reviewed document, or a whole reviewed guide.</summary>
/// <param name="Roles">Who may read it; empty means every role.</param>
public sealed record ChatbotPassage(string Id, string Document, string Section, string[] Roles, string Text, string Version)
{
    public bool AllowedFor(string role) => Roles.Length == 0 || Roles.Contains(role);

    /// <summary>Changes whenever the words change, so a stored vector is reused only for the same text.</summary>
    public string Hash { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Document + "\n" + Section + "\n" + Text)));

    /// <summary>What the embedding model reads: the heading gives a short section its context.</summary>
    public string EmbeddingText => $"{Document} — {Section}\n{Text}";
}

/// <summary>A passage found for a question, with how close it is.</summary>
public sealed record ChatbotPassageHit(ChatbotPassage Passage, double Score, double Semantic, double Keyword);

public sealed class ChatbotRagSettings
{
    /// <summary>Off: the assistant answers exactly as without RAG.</summary>
    public bool Enabled { get; set; } = true;
    public string EmbeddingModel { get; set; } = "gemini-embedding-001";
    public int Dimensions { get; set; } = 768;
    /// <summary>Passages handed to the model per question.</summary>
    public int TopK { get; set; } = 4;
    /// <summary>Cosine similarity a passage needs to count as being about the question.</summary>
    public double MinSemanticScore { get; set; } = 0.6;
    /// <summary>Share of the question's words a passage needs when there are no vectors (keyword-only).</summary>
    public double MinKeywordScore { get; set; } = 0.5;
    public int EmbeddingTimeoutSeconds { get; set; } = 4;
}

/// <summary>Turns text into vectors (Gemini embeddings in production).</summary>
public interface IChatbotEmbedder
{
    bool Available { get; }
    /// <param name="query">A question (RETRIEVAL_QUERY) rather than a document (RETRIEVAL_DOCUMENT).</param>
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct);
}

/// <summary>Where passage vectors are kept between restarts, keyed by passage hash and model.</summary>
public interface IChatbotVectorStore
{
    Task<IReadOnlyDictionary<string, float[]>> LoadAsync(string model, CancellationToken ct);
    Task SaveAsync(string model, IReadOnlyList<(ChatbotPassage Passage, float[] Vector)> vectors, CancellationToken ct);
    /// <summary>Removes vectors of passages that no longer exist; returns how many.</summary>
    Task<int> PruneAsync(string model, IReadOnlyCollection<string> keepHashes, CancellationToken ct);
}

/// <summary>
/// The reviewed text the assistant may retrieve: the guides of <see cref="ChatbotKnowledge"/> plus
/// every Markdown document embedded from Features/Chatbot/Knowledge (one passage per "##" section).
/// Only reviewed product documentation goes in: never conversations, user data or live records.
/// </summary>
public static class ChatbotCorpus
{
    private const string ResourcePrefix = "StreetBiz.Chatbot.Knowledge.";
    private static readonly string[] KnownRoles = ["GUEST", "CUSTOMER", "VENDOR", "WARD_AUTHORITY", "PLATFORM_ADMIN"];

    public static readonly Lazy<IReadOnlyList<ChatbotPassage>> Passages = new(Build);

    private static IReadOnlyList<ChatbotPassage> Build()
    {
        var passages = ChatbotKnowledge.Guides
            .Select(g => new ChatbotPassage("guide:" + g.Id, "Hướng dẫn StreetBiz", g.Title, g.Roles, g.Text, ChatbotKnowledge.Version))
            .ToList();
        var assembly = typeof(ChatbotCorpus).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            passages.AddRange(Parse(name[ResourcePrefix.Length..], reader.ReadToEnd()));
        }
        return passages;
    }

    /// <summary>Front matter (title, roles, version) then "##" sections; README and empty sections are skipped.</summary>
    public static IEnumerable<ChatbotPassage> Parse(string fileName, string markdown)
    {
        var slug = Path.GetFileNameWithoutExtension(fileName);
        if (slug.Equals("README", StringComparison.OrdinalIgnoreCase)) yield break;
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var start = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            for (start = 1; start < lines.Length && lines[start].Trim() != "---"; start++)
            {
                var colon = lines[start].IndexOf(':');
                if (colon > 0) meta[lines[start][..colon].Trim()] = lines[start][(colon + 1)..].Trim();
            }
            start++;
        }
        var title = meta.GetValueOrDefault("title") ?? slug;
        var version = meta.GetValueOrDefault("version") ?? "";
        var roles = (meta.GetValueOrDefault("roles") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(r => r.ToUpperInvariant()).Where(KnownRoles.Contains).ToArray();

        string? section = null;
        var body = new StringBuilder();
        var index = 0;
        foreach (var line in lines.Skip(start).Append("## "))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var text = body.ToString().Trim();
                if (section is not null && text.Length > 0)
                    yield return new ChatbotPassage($"doc:{slug}#{++index}", title, section, roles, text, version);
                section = line[3..].Trim();
                body.Clear();
            }
            else if (section is not null && !line.StartsWith("<!--", StringComparison.Ordinal)) body.AppendLine(line);
        }
    }
}

/// <summary>
/// Retrieval-augmented generation for the assistant: finds the reviewed passages closest to a
/// question by meaning (embeddings, cosine similarity) blended with word overlap, filtered by role.
///
/// The vectors are built once in the background (<see cref="RebuildAsync"/>) and kept in memory;
/// the vector store only spares re-embedding unchanged passages after a restart. Without an
/// embedder, before the index is ready or when a call fails, retrieval falls back to word overlap,
/// and with RAG disabled it returns nothing: the assistant then behaves exactly as before.
/// </summary>
public sealed class ChatbotRetriever(ChatbotRagSettings settings, IChatbotEmbedder? embedder = null, IChatbotVectorStore? store = null,
    IReadOnlyList<ChatbotPassage>? corpus = null)
{
    private const int QueryCacheLimit = 500;
    private const int EmbedBatch = 50;

    private readonly IReadOnlyList<ChatbotPassage> passages = corpus ?? ChatbotCorpus.Passages.Value;
    private readonly ConcurrentDictionary<string, float[]> queryCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim rebuilding = new(1, 1);
    private volatile IReadOnlyDictionary<string, float[]> vectors = new Dictionary<string, float[]>();
    private (Dictionary<string, double> Idf, Dictionary<string, HashSet<string>> Words)? keywordIndex;

    public bool Enabled => settings.Enabled;
    public int PassageCount => passages.Count;
    public int VectorCount => vectors.Count;
    public bool SemanticReady => vectors.Count > 0 && embedder?.Available == true;
    public DateTimeOffset? IndexedAt { get; private set; }
    public string? LastError { get; private set; }
    public IReadOnlyList<ChatbotPassage> Corpus => passages;
    public string Model => settings.EmbeddingModel;

    /// <summary>Embeds passages that have no stored vector, saves them, drops vectors of removed passages, and swaps the in-memory index.</summary>
    public async Task<int> RebuildAsync(CancellationToken ct)
    {
        if (!settings.Enabled || embedder is not { Available: true }) return 0;
        await rebuilding.WaitAsync(ct);
        try
        {
            var known = store is null ? new Dictionary<string, float[]>() : new Dictionary<string, float[]>(await store.LoadAsync(Model, ct));
            var missing = passages.Where(p => !known.ContainsKey(p.Hash)).DistinctBy(p => p.Hash).ToArray();
            foreach (var batch in missing.Chunk(EmbedBatch))
            {
                var embedded = await embedder.EmbedAsync(batch.Select(p => p.EmbeddingText).ToArray(), false, ct);
                if (embedded.Count != batch.Length) throw new InvalidOperationException("Embedding count mismatch.");
                var pairs = batch.Zip(embedded, (p, v) => (Passage: p, Vector: Normalize(v))).ToArray();
                foreach (var (p, v) in pairs) known[p.Hash] = v;
                if (store is not null) await store.SaveAsync(Model, pairs, ct);
            }
            var keep = passages.Select(p => p.Hash).ToHashSet(StringComparer.Ordinal);
            if (store is not null) await store.PruneAsync(Model, keep, ct);
            vectors = known.Where(k => keep.Contains(k.Key)).ToDictionary(k => k.Key, k => k.Value, StringComparer.Ordinal);
            IndexedAt = DateTimeOffset.UtcNow;
            LastError = null;
            return missing.Length;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LastError = ex.GetType().Name;
            throw;
        }
        finally { rebuilding.Release(); }
    }

    /// <summary>The passages most relevant to the question that this role may read, best first. Never throws.</summary>
    public async Task<IReadOnlyList<ChatbotPassageHit>> SearchAsync(string role, string question, int? take = null, CancellationToken ct = default)
    {
        if (!settings.Enabled || string.IsNullOrWhiteSpace(question)) return [];
        var allowed = passages.Where(p => p.AllowedFor(role)).ToArray();
        var keyword = KeywordScores(question, allowed);
        var query = SemanticReady ? await QueryVector(question, ct) : null;
        var hits = allowed.Select(p =>
            {
                var semantic = query is not null && vectors.TryGetValue(p.Hash, out var v) ? Dot(query, v) : 0;
                var words = keyword.GetValueOrDefault(p.Id);
                // Meaning leads; shared words break ties and rescue exact names (a slot code, a screen).
                var score = query is null ? words : semantic + 0.15 * words;
                var relevant = query is null ? words >= settings.MinKeywordScore : semantic >= settings.MinSemanticScore;
                return (Hit: new ChatbotPassageHit(p, score, semantic, words), relevant);
            })
            .Where(x => x.relevant).Select(x => x.Hit)
            .OrderByDescending(h => h.Score).ThenBy(h => h.Passage.Id, StringComparer.Ordinal)
            .Take(take ?? settings.TopK).ToArray();
        return hits;
    }

    private async Task<float[]?> QueryVector(string question, CancellationToken ct)
    {
        var key = ChatbotScope.Pad(question).Trim();
        if (queryCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(settings.EmbeddingTimeoutSeconds));
            var vector = Normalize((await embedder!.EmbedAsync([question], true, timeout.Token))[0]);
            if (queryCache.Count >= QueryCacheLimit) queryCache.Clear();
            queryCache[key] = vector;
            return vector;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A slow or failed embedding call must not hold up the answer: use word overlap this time.
            LastError = ex.GetType().Name;
            return null;
        }
    }

    /// <summary>Share of the question's meaningful words a passage contains, weighted by how rare each word is (0..1).</summary>
    private Dictionary<string, double> KeywordScores(string question, IReadOnlyList<ChatbotPassage> allowed)
    {
        // Built on first use; a race only builds the same index twice.
        var (idfs, bags) = keywordIndex ??= BuildKeywordIndex();
        var asked = Words(question).Distinct(StringComparer.Ordinal).Where(idfs.ContainsKey).ToArray();
        var total = asked.Sum(w => idfs[w]);
        if (total <= 0) return [];
        return allowed.ToDictionary(p => p.Id, p => asked.Where(bags[p.Id].Contains).Sum(w => idfs[w]) / total);
    }

    private (Dictionary<string, double> Idf, Dictionary<string, HashSet<string>> Words) BuildKeywordIndex()
    {
        var words = passages.ToDictionary(p => p.Id, p => Words(p.Section + " " + p.Text).ToHashSet(StringComparer.Ordinal));
        var idf = words.Values.SelectMany(w => w).GroupBy(w => w, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Math.Log(1 + (double)passages.Count / g.Count()), StringComparer.Ordinal);
        return (idf, words);
    }

    private static readonly HashSet<string> Filler =
    [
        "toi", "minh", "cua", "la", "va", "voi", "a", "nhe", "oi", "vay", "roi", "xin", "giup", "hay", "duoc", "nhung", "cac",
        "mot", "nay", "thi", "ma", "nhi", "co", "khong", "the", "nao", "gi", "khi", "de", "trong", "cho", "tu", "den", "da", "se",
    ];

    private static IEnumerable<string> Words(string text) =>
        ChatbotScope.Pad(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2 && !Filler.Contains(w));

    private static float[] Normalize(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(x => (double)x * x));
        return length == 0 ? vector : vector.Select(x => (float)(x / length)).ToArray();
    }

    private static double Dot(float[] a, float[] b)
    {
        var n = Math.Min(a.Length, b.Length);
        double sum = 0;
        for (var i = 0; i < n; i++) sum += a[i] * b[i];
        return sum;
    }

    /// <summary>
    /// The passages as evidence for the model: numbered, each with its document and section, so the
    /// answer can cite them. Not authoritative live data, and never shown as an answer on its own.
    /// Plain Vietnamese text rather than JSON: escaped (\uXXXX) passages were misread by the model
    /// (it moved a fine from the State Treasury to "the ward's account").
    /// </summary>
    public static ChatbotEvidence Evidence(IReadOnlyList<ChatbotPassageHit> hits)
    {
        var documents = hits.Select(h => h.Passage.Document).Distinct().ToArray();
        var text = "TÀI LIỆU STREETBIZ ĐÃ DUYỆT (trích đoạn liên quan nhất, giữ nguyên từng chi tiết khi trả lời):\n\n"
            + string.Join("\n\n", hits.Select((h, i) => $"[{i + 1}] Nguồn: {h.Passage.Document} › {h.Passage.Section}\n{h.Passage.Text}"));
        return new("knowledge.search", text,
            new("knowledge:" + string.Join(",", hits.Select(h => h.Passage.Id)), "Tài liệu StreetBiz: " + string.Join("; ", documents),
                "PRODUCT_GUIDE", null, hits.Select(h => h.Passage.Version).Where(v => v.Length > 0).DefaultIfEmpty(ChatbotKnowledge.Version).Max(), null),
            [], [], false);
    }

    /// <summary>The rule that goes with retrieved passages in the system prompt.</summary>
    public const string PromptRule =
        "Có \"TÀI LIỆU STREETBIZ ĐÃ DUYỆT\" trong dữ liệu tra cứu: trả lời phần hướng dẫn chỉ dựa trên các trích đoạn đó và hướng dẫn đã duyệt. "
        + "Giữ đúng từng chi tiết như trong trích đoạn: nộp tiền vào đâu, ai nhận tiền, bao nhiêu ngày/phút, ai duyệt; không đổi, không gộp, không thêm. "
        + "Chỉ nêu tên màn hình hay mục có trong trích đoạn hoặc danh sách màn hình của vai trò, không tự đặt đường dẫn kiểu \"A → B\". "
        + "Cuối câu trả lời ghi nguồn dạng (Nguồn: tên tài liệu › tên mục), chép đúng dòng \"Nguồn:\" của trích đoạn đã dùng. "
        + "Nếu trích đoạn không nói tới điều được hỏi thì nói rõ là tài liệu chưa có thông tin này.";
}
