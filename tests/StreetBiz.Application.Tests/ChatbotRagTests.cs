using StreetBiz.Application.Features.Chatbot;

namespace StreetBiz.Application.Tests;

/// <summary>
/// RAG: reviewed passages found by meaning, filtered by role, cited, and never in the way. Without
/// vectors it falls back to word overlap; disabled, the assistant behaves exactly as before.
/// </summary>
public sealed class ChatbotRagTests
{
    /// <summary>A stand-in for an embedding model: one dimension per concept, so paraphrases land together.</summary>
    internal sealed class ConceptEmbedder : IChatbotEmbedder
    {
        private static readonly string[][] Concepts =
        [
            ["phat", "kho bac", "bien lai"],
            ["hoan tien", "tra lai tien", "hoan lai"],
            ["giu cho", "giu o", "giu truoc"],
            ["thue", "doanh thu", "nguong"],
            ["qr", "giay phep", "hieu luc"],
        ];
        public int DocumentCalls, QueryCalls;
        public bool Fail;
        public bool Available => true;

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct)
        {
            if (Fail) throw new HttpRequestException("down");
            if (query) QueryCalls++; else DocumentCalls++;
            IReadOnlyList<float[]> vectors = texts.Select(t =>
            {
                var letters = new string(ChatbotKnowledge.Normalize(t).Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
                var padded = " " + string.Join(" ", letters.Split(' ', StringSplitOptions.RemoveEmptyEntries)) + " ";
                var v = Concepts.Select(c => c.Count(w => padded.Contains(" " + w + " ")) > 0 ? 1f : 0f).Append(0.05f).ToArray();
                return v;
            }).ToArray();
            return Task.FromResult(vectors);
        }
    }

    internal sealed class MemoryStore : IChatbotVectorStore
    {
        public readonly Dictionary<string, float[]> Saved = new();
        public Task<IReadOnlyDictionary<string, float[]>> LoadAsync(string model, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, float[]>>(new Dictionary<string, float[]>(Saved));
        public Task SaveAsync(string model, IReadOnlyList<(ChatbotPassage Passage, float[] Vector)> vectors, CancellationToken ct)
        {
            foreach (var (p, v) in vectors) Saved[p.Hash] = v;
            return Task.CompletedTask;
        }
        public Task<int> PruneAsync(string model, IReadOnlyCollection<string> keep, CancellationToken ct)
        {
            var stale = Saved.Keys.Where(k => !keep.Contains(k)).ToArray();
            foreach (var k in stale) Saved.Remove(k);
            return Task.FromResult(stale.Length);
        }
    }

    private static ChatbotRagSettings Settings() => new() { MinSemanticScore = 0.6 };

    // ---- the corpus ----------------------------------------------------------------------------

    [Fact]
    public void The_corpus_holds_the_guides_and_every_section_of_the_reviewed_documents()
    {
        var passages = ChatbotCorpus.Passages.Value;
        Assert.Contains(passages, p => p.Id == "guide:rental");
        Assert.Contains(passages, p => p.Document == "Phí thuê ô, thanh toán, hóa đơn và tiền phạt" && p.Section == "Nộp tiền phạt vào Kho bạc");
        Assert.Contains(passages, p => p.Document == "Thuế và doanh thu của hộ kinh doanh");
        Assert.DoesNotContain(passages, p => p.Id.Contains("README", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(passages.Count, passages.Select(p => p.Id).Distinct().Count());
        Assert.All(passages.Where(p => p.Id.StartsWith("doc:")), p =>
        {
            Assert.NotEmpty(p.Roles);
            Assert.InRange(p.Text.Split(' ').Length, 20, 500);
        });
    }

    [Fact]
    public void A_document_is_split_by_section_with_its_roles_and_version()
    {
        const string md = "---\ntitle: Tài liệu thử\nroles: vendor, NOBODY\nversion: 2026-12-06\n---\nMở đầu bị bỏ qua.\n## Mục một\nNội dung một.\n## Mục trống\n\n## Mục hai\nNội dung hai.\n";
        var passages = ChatbotCorpus.Parse("thu.md", md).ToArray();
        Assert.Equal(["Mục một", "Mục hai"], passages.Select(p => p.Section));
        Assert.All(passages, p => Assert.Equal(["VENDOR"], p.Roles));
        Assert.Equal("doc:thu#2", passages[1].Id);
        Assert.Empty(ChatbotCorpus.Parse("README.md", md));
    }

    // ---- finding by meaning --------------------------------------------------------------------

    [Fact]
    public async Task A_paraphrase_finds_the_passage_by_meaning()
    {
        var retriever = new ChatbotRetriever(Settings(), new ConceptEmbedder(), new MemoryStore());
        await retriever.RebuildAsync(default);

        var hits = await retriever.SearchAsync("VENDOR", "Bị phạt thì đóng tiền ở đâu, có cần gửi biên lai không?");

        Assert.Contains(hits, h => h.Passage.Section == "Nộp tiền phạt vào Kho bạc");
        Assert.All(hits, h => Assert.True(h.Semantic >= 0.6));
    }

    [Fact]
    public async Task A_role_never_receives_passages_written_for_another_role()
    {
        var retriever = new ChatbotRetriever(Settings(), new ConceptEmbedder(), new MemoryStore());
        await retriever.RebuildAsync(default);

        var hits = await retriever.SearchAsync("CUSTOMER", "Nộp tiền phạt vào kho bạc và gửi biên lai thế nào?");

        Assert.All(hits, h => Assert.True(h.Passage.AllowedFor("CUSTOMER")));
        Assert.DoesNotContain(hits, h => h.Passage.Document == "Phí thuê ô, thanh toán, hóa đơn và tiền phạt");
    }

    [Fact]
    public async Task Unchanged_passages_are_not_embedded_again_after_a_restart()
    {
        var store = new MemoryStore();
        var first = new ConceptEmbedder();
        Assert.Equal(ChatbotCorpus.Passages.Value.Select(p => p.Hash).Distinct().Count(),
            await new ChatbotRetriever(Settings(), first, store).RebuildAsync(default));

        var second = new ConceptEmbedder();
        var restarted = new ChatbotRetriever(Settings(), second, store);
        Assert.Equal(0, await restarted.RebuildAsync(default));
        Assert.Equal(0, second.DocumentCalls);
        Assert.True(restarted.SemanticReady);
    }

    [Fact]
    public async Task Vectors_of_removed_passages_are_pruned()
    {
        var store = new MemoryStore();
        store.Saved["OLD"] = [1f];
        await new ChatbotRetriever(Settings(), new ConceptEmbedder(), store).RebuildAsync(default);
        Assert.DoesNotContain("OLD", store.Saved.Keys);
    }

    // ---- never in the way ----------------------------------------------------------------------

    [Fact]
    public async Task Without_vectors_retrieval_falls_back_to_shared_words()
    {
        var retriever = new ChatbotRetriever(Settings()); // no embedder at all
        var hits = await retriever.SearchAsync("VENDOR", "nộp tiền phạt vào kho bạc biên lai");
        Assert.Contains(hits, h => h.Passage.Section == "Nộp tiền phạt vào Kho bạc");
        Assert.All(hits, h => Assert.Equal(0, h.Semantic));
    }

    [Fact]
    public async Task A_failing_embedding_call_falls_back_instead_of_failing()
    {
        var embedder = new ConceptEmbedder();
        var retriever = new ChatbotRetriever(Settings(), embedder, new MemoryStore());
        await retriever.RebuildAsync(default);
        embedder.Fail = true;

        var hits = await retriever.SearchAsync("VENDOR", "nộp tiền phạt vào kho bạc biên lai");

        Assert.NotEmpty(hits);
        Assert.Equal("HttpRequestException", retriever.LastError);
    }

    [Fact]
    public async Task Disabled_rag_finds_nothing() =>
        Assert.Empty(await new ChatbotRetriever(new ChatbotRagSettings { Enabled = false }).SearchAsync("VENDOR", "nộp tiền phạt vào kho bạc"));

    [Fact]
    public async Task Passages_reach_the_model_numbered_and_with_their_source()
    {
        var hits = await new ChatbotRetriever(Settings()).SearchAsync("VENDOR", "nộp tiền phạt vào kho bạc biên lai");
        var evidence = ChatbotRetriever.Evidence(hits);

        Assert.Equal("knowledge.search", evidence.Tool);
        Assert.Equal("PRODUCT_GUIDE", evidence.Source.Kind);
        Assert.False(evidence.Authoritative);
        Assert.Contains("[1] Nguồn: ", evidence.Json);
        Assert.Contains("Nộp tiền phạt vào Kho bạc", evidence.Json);
        Assert.StartsWith("Tài liệu StreetBiz:", evidence.Source.Title);
    }

    // ---- in the running assistant --------------------------------------------------------------

    [Fact]
    public async Task A_question_for_the_model_carries_the_passages_and_the_citation_rule()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Retriever = new ChatbotRetriever(Settings());
        var model = new EvidenceModel();

        await f.Service(model).SendAsync("conversation", f.Request with { Content = "Quầy phải hoàn tiền cho khách trong mấy ngày, khách có phải xác nhận đã nhận tiền không" }, default);

        Assert.Contains(ChatbotRetriever.PromptRule, model.Prompt);
        Assert.Contains(model.Evidence, e => e.Tool == "knowledge.search" && e.Json.Contains("3 ngày"));
        Assert.Contains(f.Saved.Sources, s => s.Id.StartsWith("knowledge:"));
    }

    [Fact]
    public async Task A_question_answered_from_a_guide_does_not_retrieve()
    {
        using var f = new ChatbotServiceTests.Fixture();
        var embedder = new ConceptEmbedder();
        f.Retriever = new ChatbotRetriever(Settings(), embedder, new MemoryStore());
        await f.Retriever.RebuildAsync(default);
        var model = new EvidenceModel();

        await f.Service(model).SendAsync("conversation", f.Request with { Content = "Khiếu nại đơn hàng như thế nào?" }, default);

        Assert.Equal(0, model.Calls);
        Assert.Equal(0, embedder.QueryCalls);
        Assert.DoesNotContain(f.Saved.Sources, s => s.Id.StartsWith("knowledge:"));
    }

    [Fact]
    public async Task Without_a_retriever_the_model_gets_what_it_got_before()
    {
        using var f = new ChatbotServiceTests.Fixture();
        var model = new EvidenceModel();

        await f.Service(model).SendAsync("conversation", f.Request with { Content = "Quầy phải hoàn tiền cho khách trong mấy ngày, khách có phải xác nhận đã nhận tiền không" }, default);

        Assert.DoesNotContain(ChatbotRetriever.PromptRule, model.Prompt);
        Assert.DoesNotContain(model.Evidence, e => e.Tool == "knowledge.search");
    }

    private sealed class EvidenceModel : IChatbotModel
    {
        public int Calls;
        public string Prompt = "";
        public IReadOnlyList<ChatbotEvidence> Evidence = [];
        public string Name => "GROQ";
        public bool Available => true;

        public async Task<ChatbotProviderResult> GenerateAsync(
            ChatbotProviderRequest request, Func<string, CancellationToken, Task> delta, CancellationToken ct)
        {
            Calls++;
            Prompt = request.SystemPrompt;
            Evidence = request.Evidence;
            if (request.FinalAnswer) await delta("Theo tài liệu, quầy hoàn tiền trong 3 ngày.", ct);
            return new(Name, "test", request.FinalAnswer ? "" : "Theo tài liệu, quầy hoàn tiền trong 3 ngày.", [], null, new(40, 5));
        }
    }
}
