using System.Net;
using RunbookMcp.Core;
using RunbookMcp.Core.Search;
using RunbookMcp.Embeddings;

namespace RunbookMcp.Tests;

/// <summary>The connection to the embedding service, tested against a stand-in for Ollama's HTTP API.</summary>
public class EmbeddingServiceTests
{
    private static readonly Uri Endpoint = new("http://localhost:11434");
    private static readonly EmbeddingModel Model = new("test-model:v1", 2, "document: ", "query: ");

    private static Task<EmbeddingService> Connect(FakeOllama ollama, EmbeddingModel? model = null) =>
        EmbeddingService.ConnectAsync("ollama", Endpoint, model ?? Model, ollama);

    [Fact]
    public async Task Connecting_reads_the_exact_model_version()
    {
        using var service = await Connect(new FakeOllama());

        Assert.Equal("abc123", service.ModelDigest);
    }

    [Fact]
    public async Task Queries_and_documents_get_their_own_prefix()
    {
        var ollama = new FakeOllama();
        using var service = await Connect(ollama);

        var query = service.EmbedQuery("printer");
        var documents = await service.EmbedDocumentsAsync(["one", "three"]);

        Assert.Equal(new[] { "query: printer" }, ollama.EmbedRequests[0]);
        Assert.Equal(new[] { "document: one", "document: three" }, ollama.EmbedRequests[1]);
        Assert.Equal(new float[] { "query: printer".Length, 1 }, query);
        Assert.Equal(new float[] { "document: one".Length, "document: three".Length }, documents.Select(v => v[0]));
    }

    [Fact]
    public async Task Documents_are_sent_in_batches_and_come_back_in_order()
    {
        var ollama = new FakeOllama();
        using var service = await Connect(ollama);
        var texts = Enumerable.Range(1, 70).Select(n => new string('x', n)).ToList();

        var vectors = await service.EmbedDocumentsAsync(texts);

        Assert.Equal(new[] { 32, 32, 6 }, ollama.EmbedRequests.Select(r => r.Length));
        Assert.Equal(texts.Select(t => (float)("document: ".Length + t.Length)), vectors.Select(v => v[0]));
    }

    [Fact]
    public async Task A_service_that_is_not_running_fails_at_startup()
    {
        var ex = await Assert.ThrowsAsync<SearchUnavailableException>(() => Connect(new FakeOllama { Stopped = true }));

        Assert.Contains("Can't reach Ollama at http://localhost:11434", ex.Message);
        Assert.Contains("keyword mode", ex.Message);
    }

    [Fact]
    public async Task A_missing_model_fails_at_startup_with_the_command_to_run()
    {
        var ex = await Assert.ThrowsAsync<SearchUnavailableException>(
            () => Connect(new FakeOllama { InstalledModel = "test-model:v2" }));

        Assert.Contains("ollama pull test-model:v1", ex.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_service_that_fails_later_gives_a_clear_error(bool stopped)
    {
        var ollama = new FakeOllama();
        using var service = await Connect(ollama);
        ollama.Stopped = stopped;
        ollama.EmbedStatus = HttpStatusCode.InternalServerError;

        var ex = Assert.Throws<SearchUnavailableException>(() => service.EmbedQuery("printer"));

        Assert.Equal(
            "Embedding service unavailable; hybrid search can't run. Start Ollama or switch to keyword mode.",
            ex.Message);
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public async Task A_service_that_hangs_gives_the_same_error_after_the_timeout()
    {
        var ollama = new FakeOllama();
        using var service = await Connect(ollama);
        service.QueryTimeout = TimeSpan.FromMilliseconds(50);
        ollama.Hangs = true;

        var search = Task.Run(() => service.EmbedQuery("printer"));

        Assert.Same(search, await Task.WhenAny(search, Task.Delay(TimeSpan.FromSeconds(5))));
        await Assert.ThrowsAsync<SearchUnavailableException>(() => search);
    }

    [Fact]
    public async Task Failing_while_embedding_documents_gives_a_clear_error()
    {
        var ollama = new FakeOllama();
        using var service = await Connect(ollama);
        ollama.Stopped = true;

        var ex = await Assert.ThrowsAsync<SearchUnavailableException>(() => service.EmbedDocumentsAsync(["one"]));

        Assert.Contains("Connection refused", ex.Message);
    }

    [Fact]
    public async Task Vectors_of_the_wrong_length_are_rejected()
    {
        using var service = await Connect(new FakeOllama(), Model with { Dimensions = 3 });

        var ex = Assert.Throws<InvalidOperationException>(() => service.EmbedQuery("printer"));

        Assert.Contains("2 dimensions", ex.Message);
        Assert.Contains("expected 3", ex.Message);
    }

    [Fact]
    public async Task An_unknown_provider_is_rejected()
    {
        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => EmbeddingService.ConnectAsync("azure", Endpoint, Model));

        Assert.Contains("'azure'", ex.Message);
        Assert.Contains("ollama", ex.Message);
    }
}
