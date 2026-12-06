using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using StreetBiz.Application.Features.Chatbot;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Services.Chatbot;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>The RAG vector store: float vectors round-trip exactly, a passage is stored once per model, and removed passages are pruned.</summary>
public sealed class ChatbotVectorStoreTests : IAsyncLifetime
{
    private SqliteConnection connection = null!;
    private ServiceProvider provider = null!;
    private ChatbotVectorStore store = null!;

    public async Task InitializeAsync()
    {
        connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(connection).Options;
        var services = new ServiceCollection();
        services.AddScoped<StreetBizDbContext>(_ => new TestContext(options));
        provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<StreetBizDbContext>().Database.EnsureCreatedAsync();
        store = new ChatbotVectorStore(provider.GetRequiredService<IServiceScopeFactory>(), new FakeTimeProvider(DateTimeOffset.UtcNow));
    }

    public async Task DisposeAsync()
    {
        await provider.DisposeAsync();
        await connection.DisposeAsync();
    }

    private static ChatbotPassage Passage(string text) => new("doc:x#1", "Tài liệu", "Mục", ["VENDOR"], text, "v1");

    [Fact]
    public async Task Vectors_round_trip_and_are_stored_once_per_model()
    {
        var a = Passage("một");
        await store.SaveAsync("m1", [(a, [0.25f, -1.5f, 3f])], default);
        await store.SaveAsync("m1", [(a, [9f, 9f, 9f])], default); // already there: kept as first stored
        await store.SaveAsync("m2", [(a, [1f])], default);

        var m1 = (await store.LoadAsync("m1", default))[a.Hash];
        var m2 = (await store.LoadAsync("m2", default))[a.Hash];
        Assert.Equal(new[] { 0.25f, -1.5f, 3f }, m1);
        Assert.Equal(new[] { 1f }, m2);
    }

    [Fact]
    public async Task Passages_no_longer_in_the_corpus_are_pruned()
    {
        var keep = Passage("giữ");
        var gone = Passage("bỏ");
        await store.SaveAsync("m1", [(keep, [1f]), (gone, [2f])], default);

        Assert.Equal(1, await store.PruneAsync("m1", [keep.Hash], default));
        var left = (await store.LoadAsync("m1", default)).Keys.ToArray();
        Assert.Equal(new[] { keep.Hash }, left);
    }

    private sealed class TestContext(DbContextOptions<StreetBizDbContext> options) : StreetBizDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            foreach (var entity in builder.Model.GetEntityTypes())
                foreach (var p in entity.GetProperties())
                {
                    if (p.GetComputedColumnSql() != null)
                    {
                        p.SetComputedColumnSql(null);
                        p.ValueGenerated = ValueGenerated.Never;
                    }

                    p.SetDefaultValueSql(null);
                }
        }
    }
}
