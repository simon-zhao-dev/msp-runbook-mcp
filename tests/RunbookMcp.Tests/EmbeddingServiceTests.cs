using System.Net;
using System.Text.Json;
using RunbookMcp.Core;
using RunbookMcp.Core.Search;
using RunbookMcp.Embeddings;

namespace RunbookMcp.Tests;

/// <summary>The connection to the embedding service, tested against a stand-in for Ollama's HTTP API.</summary>
public class EmbeddingServiceTests
{
    private static readonly Uri Endpoint = new("http://localhost:11434");
    private static readonly EmbeddingModel Model = new("test-model:v1", 2, "document: ", "query: ");

    /// <summary>Answers like Ollama: lists one model, and embeds each text as [length of the text, 1].</summary>
    private sealed class FakeOllama : HttpMessageHandler
    {
        public string InstalledModel { get; init; } = "test-model:v1";
        public bool Stopped { get; set; }
        public HttpStatusCode EmbedStatus { get; set; } = HttpStatusCode.OK;
        public List<string[]> EmbedRequests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Stopped)
            {
                throw new HttpRequestException("Connection refused");
            }

            if (request.RequestUri!.AbsolutePath == "/api/tags")
            {
                return Json(new { models = new[] { new { name = InstalledModel, model = InstalledModel, digest = "abc123" } } });
            }

            Assert.Equal("/api/embed", request.RequestUri.AbsolutePath);
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
            Assert.Equal("test-model:v1", body.GetProperty("model").GetString());
            var texts = body.GetProperty("input").EnumerateArray().Select(t => t.GetString()!).ToArray();
            EmbedRequests.Add(texts);
            return EmbedStatus == HttpStatusCode.OK
                ? Json(new { model = "test-model:v1", embeddings = texts.Select(t => new float[] { t.Length, 1 }) })
                : new HttpResponseMessage(EmbedStatus) { Content = new StringContent("""{"error":"model crashed"}""") };
        }

        private static HttpResponseMessage Json(object body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };
    }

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
