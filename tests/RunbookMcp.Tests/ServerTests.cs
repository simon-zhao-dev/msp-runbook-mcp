using System.Text.Json;
using Microsoft.Extensions.Configuration;
using RunbookMcp.Core;
using RunbookMcp.Core.Loading;
using RunbookMcp.Core.Search;
using RunbookMcp.Server;
using RunbookMcp.Server.Tools;

namespace RunbookMcp.Tests;

/// <summary>How the server chooses a search mode, and what the tools return when embedding fails.</summary>
public class ServerTests
{
    private static readonly string DataRoot = DataFolder.Resolve(null);

    // The version the committed vectors were made with.
    private static readonly string CommittedDigest = EmbeddingCache
        .Read(Path.Combine(DataRoot, "clients", "dental-clinic", ClientPartition.EmbeddingsFileName)).Header.Digest!;

    private static FakeOllama Ollama(string digest) => new()
    {
        InstalledModel = EmbeddingModel.NomicEmbedText.Name,
        Dimensions = EmbeddingModel.NomicEmbedText.Dimensions,
        Digest = digest
    };

    private static Task<KnowledgeBase> Load(FakeOllama ollama, params (string Key, string Value)[] settings) =>
        SearchSetup.LoadAsync(
            DataRoot,
            new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value)))
                .Build(),
            ollama);

    [Fact]
    public async Task Keyword_search_is_the_default_and_never_contacts_the_service()
    {
        var ollama = Ollama(CommittedDigest);

        var kb = await Load(ollama);

        Assert.NotEmpty(kb.FindSimilarTickets("dental-clinic", "outlook"));
        Assert.Equal(0, ollama.Requests);
    }

    [Fact]
    public async Task Hybrid_mode_embeds_queries_with_the_live_model()
    {
        var ollama = Ollama(CommittedDigest);

        var kb = await Load(ollama, ("SearchMode", "hybrid"));
        kb.FindSimilarTickets("dental-clinic", "outlook");

        Assert.Equal(new[] { "search_query: outlook" }, ollama.EmbedRequests[^1]);
    }

    [Fact]
    public async Task Hybrid_mode_rejects_a_different_live_model_version()
    {
        var ex = await Assert.ThrowsAsync<EmbeddingCacheException>(
            () => Load(Ollama("another-version"), ("SearchMode", "hybrid")));

        Assert.Contains("another-version", ex.Message);
    }

    [Theory]
    [InlineData("SearchMode", "vector")]
    [InlineData("RrfK", "0")]
    [InlineData("Embeddings:Provider", "azure")]
    public async Task Bad_settings_are_rejected_by_name_or_value(string key, string value)
    {
        (string, string)[] settings = key == "SearchMode" ? [(key, value)] : [("SearchMode", "hybrid"), (key, value)];

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => Load(Ollama(CommittedDigest), settings));

        Assert.Contains(value, ex.Message);
    }

    [Fact]
    public async Task Tools_return_an_error_when_the_service_is_lost_and_never_keyword_results()
    {
        var ollama = Ollama(CommittedDigest);
        var kb = await Load(ollama, ("SearchMode", "hybrid"));
        ollama.Stopped = true;

        foreach (var json in new[]
                 {
                     RunbookTools.FindSimilarTickets(kb, "dental-clinic", "outlook"),
                     RunbookTools.SearchRunbooks(kb, "dental-clinic", "outlook")
                 })
        {
            var error = Assert.Single(JsonDocument.Parse(json).RootElement.EnumerateObject());
            Assert.Equal("error", error.Name);
            Assert.Equal(
                "Embedding service unavailable; hybrid search can't run. Start Ollama or switch to keyword mode.",
                error.Value.GetString());
        }
    }
}
