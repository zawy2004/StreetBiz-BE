using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreetBiz.Application.Features.Chatbot;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services.Chatbot;

/// <summary>
/// Gemini embeddings (batchEmbedContents) with the shared Gemini key pool. Only reviewed passages and
/// the (already redacted) question are sent; nothing is stored at Google by this call.
/// </summary>
public sealed class GeminiChatbotEmbedder(IHttpClientFactory httpClients, AiKeyPools keys, ChatbotRagSettings settings) : IChatbotEmbedder
{
    public const string HttpClientName = "ChatbotEmbeddings";
    private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta/models/";

    public bool Available => settings.Enabled && keys.Gemini.HasKeys;

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool query, CancellationToken ct)
    {
        if (texts.Count == 0) return [];
        var model = settings.EmbeddingModel;
        var payload = new JsonObject
        {
            ["requests"] = new JsonArray(texts.Select(text => (JsonNode)new JsonObject
            {
                ["model"] = "models/" + model,
                ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) },
                ["taskType"] = query ? "RETRIEVAL_QUERY" : "RETRIEVAL_DOCUMENT",
                ["outputDimensionality"] = settings.Dimensions,
            }).ToArray()),
        }.ToJsonString();

        var http = httpClients.CreateClient(HttpClientName);
        HttpStatusCode? last = null;
        foreach (var key in keys.Gemini.GetAllKeysInOrder().Take(4))
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}{Uri.EscapeDataString(model)}:batchEmbedContents");
            message.Headers.Add("x-goog-api-key", key);
            message.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(message, ct);
            if (!response.IsSuccessStatusCode)
            {
                last = response.StatusCode;
                // Another key may have quota or access; a bad request will not get better.
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound) break;
                continue;
            }
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return document.RootElement.GetProperty("embeddings").EnumerateArray()
                .Select(e => e.GetProperty("values").EnumerateArray().Select(v => v.GetSingle()).ToArray()).ToArray();
        }
        throw new HttpRequestException($"Embedding request failed ({(int?)last})", null, last);
    }
}

/// <summary>Passage vectors in SQL Server (ChatbotKnowledgeChunks): a cache of embeddings keyed by passage hash and model.</summary>
public sealed class ChatbotVectorStore(IServiceScopeFactory scopes, TimeProvider clock) : IChatbotVectorStore
{
    public async Task<IReadOnlyDictionary<string, float[]>> LoadAsync(string model, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StreetBizDbContext>();
        var rows = await db.ChatbotKnowledgeChunks.AsNoTracking().Where(c => c.embedding_model == model)
            .Select(c => new { c.content_hash, c.embedding }).ToListAsync(ct);
        return rows.ToDictionary(r => r.content_hash, r => FromBytes(r.embedding), StringComparer.Ordinal);
    }

    public async Task SaveAsync(string model, IReadOnlyList<(ChatbotPassage Passage, float[] Vector)> vectors, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StreetBizDbContext>();
        var hashes = vectors.Select(v => v.Passage.Hash).ToArray();
        var existing = (await db.ChatbotKnowledgeChunks.Where(c => c.embedding_model == model && hashes.Contains(c.content_hash))
            .Select(c => c.content_hash).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var (passage, vector) in vectors.Where(v => !existing.Contains(v.Passage.Hash)).DistinctBy(v => v.Passage.Hash))
            db.ChatbotKnowledgeChunks.Add(new ChatbotKnowledgeChunkRecord
            {
                content_hash = passage.Hash, embedding_model = model, passage_id = Cut(passage.Id, 120),
                section = Cut(passage.Section, 200), dimensions = vector.Length, embedding = ToBytes(vector), created_at = now,
            });
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> PruneAsync(string model, IReadOnlyCollection<string> keepHashes, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StreetBizDbContext>();
        var stale = (await db.ChatbotKnowledgeChunks.Where(c => c.embedding_model == model).Select(c => new { c.chunk_id, c.content_hash }).ToListAsync(ct))
            .Where(c => !keepHashes.Contains(c.content_hash)).Select(c => c.chunk_id).ToArray();
        return stale.Length == 0 ? 0 : await db.ChatbotKnowledgeChunks.Where(c => stale.Contains(c.chunk_id)).ExecuteDeleteAsync(ct);
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    public static byte[] ToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static float[] FromBytes(byte[] bytes)
    {
        var vector = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, vector, 0, vector.Length * sizeof(float));
        return vector;
    }
}

/// <summary>
/// Builds the RAG index in the background shortly after start-up, so the API starts as fast as
/// before; retries every 30 minutes until it succeeds (no key, quota or an older database without
/// the table). Until then retrieval uses word overlap.
/// </summary>
public sealed class ChatbotKnowledgeIndexer(ChatbotRetriever retriever, IChatbotEmbedder embedder, ILogger<ChatbotKnowledgeIndexer> logger) : BackgroundService
{
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!retriever.Enabled || !embedder.Available)
        {
            logger.LogInformation("Chatbot RAG: semantic index off (RAG disabled or no Gemini key); keyword retrieval only.");
            return;
        }
        try { await Task.Delay(StartupDelay, stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var embedded = await retriever.RebuildAsync(stoppingToken);
                logger.LogInformation("Chatbot RAG: {Vectors}/{Passages} passages indexed ({New} newly embedded).",
                    retriever.VectorCount, retriever.PassageCount, embedded);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning("Chatbot RAG index deferred ({ErrorType}); keyword retrieval until the next try.", ex.GetType().Name);
            }
            try { await Task.Delay(RetryInterval, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
