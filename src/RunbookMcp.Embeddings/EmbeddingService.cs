using Microsoft.Extensions.AI;
using OllamaSharp;
using RunbookMcp.Core;
using RunbookMcp.Core.Search;

namespace RunbookMcp.Embeddings;

/// <summary>
/// Turns text into vectors with a running model. Everything after <see cref="ConnectAsync"/> goes through
/// <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/>, so adding a provider (Azure OpenAI, for example)
/// means adding a case there.
/// </summary>
public sealed class EmbeddingService : IQueryEmbedder, IDisposable
{
    public static readonly Uri DefaultOllamaEndpoint = new("http://localhost:11434");

    private const int BatchSize = 32;

    // Listing the installed models doesn't load anything, so a slow answer means something is wrong.
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    // For one batch of documents. Nobody is waiting for a search result here.
    private static readonly TimeSpan BatchTimeout = TimeSpan.FromSeconds(60);

    private readonly IEmbeddingGenerator<string, Embedding<float>> _generator;
    private readonly EmbeddingModel _model;

    private EmbeddingService(
        IEmbeddingGenerator<string, Embedding<float>> generator, EmbeddingModel model, string? modelDigest)
    {
        _generator = generator;
        _model = model;
        ModelDigest = modelDigest;
    }

    /// <summary>
    /// How long a search waits for its query to be embedded. Long enough for Ollama to load the model into memory,
    /// short enough that the error arrives before the MCP client gives up.
    /// </summary>
    public TimeSpan QueryTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The exact version of the model, or null if the provider doesn't report one.</summary>
    public string? ModelDigest { get; }

    /// <summary>
    /// Connects and checks that the model is there, so a missing service is reported at startup and not on the
    /// first search. <paramref name="handler"/> replaces the network in tests.
    /// </summary>
    public static Task<EmbeddingService> ConnectAsync(
        string provider, Uri endpoint, EmbeddingModel model, HttpMessageHandler? handler = null) =>
        provider.ToLowerInvariant() switch
        {
            "ollama" => ConnectToOllamaAsync(endpoint, model, handler),
            _ => throw new ArgumentException($"Unknown embeddings provider '{provider}'. Supported: ollama.")
        };

    /// <summary>
    /// Embeds a search query. Waits for the result, because searching is synchronous: that keeps Core and the
    /// MCP tools simple, and costs nothing with one local user.
    /// </summary>
    public float[] EmbedQuery(string text)
    {
        GeneratedEmbeddings<Embedding<float>> result;
        try
        {
            using var timeout = new CancellationTokenSource(QueryTimeout);

            // Task.Run avoids a deadlock if the caller has a synchronization context.
            result = Task.Run(() => _generator.GenerateAsync(
                [_model.QueryPrefix + text], cancellationToken: timeout.Token)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // Each provider throws its own exception types, and all of them mean the same thing here.
            throw new SearchUnavailableException(
                "Embedding service unavailable; hybrid search can't run. Start Ollama or switch to keyword mode.", ex);
        }

        return ToVectors(result, expectedCount: 1)[0];
    }

    /// <summary>Embeds documents, in the order given.</summary>
    public async Task<IReadOnlyList<float[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts)
    {
        var vectors = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(BatchSize))
        {
            GeneratedEmbeddings<Embedding<float>> result;
            try
            {
                result = await _generator.GenerateAsync(batch.Select(text => _model.DocumentPrefix + text).ToList());
            }
            catch (Exception ex)
            {
                throw new SearchUnavailableException($"Embedding failed: {ex.Message} Check that Ollama is running.", ex);
            }

            vectors.AddRange(ToVectors(result, batch.Length));
        }

        return vectors;
    }

    public void Dispose() => _generator.Dispose();

    private List<float[]> ToVectors(GeneratedEmbeddings<Embedding<float>> result, int expectedCount)
    {
        if (result.Count != expectedCount)
        {
            throw new InvalidOperationException(
                $"Model '{_model.Name}' returned {result.Count} vectors for {expectedCount} texts.");
        }

        return result.Select(embedding =>
            embedding.Vector.Length == _model.Dimensions
                ? embedding.Vector.ToArray()
                : throw new InvalidOperationException(
                    $"Model '{_model.Name}' returned a vector with {embedding.Vector.Length} dimensions, expected {_model.Dimensions}."))
            .ToList();
    }

    private static async Task<EmbeddingService> ConnectToOllamaAsync(
        Uri endpoint, EmbeddingModel model, HttpMessageHandler? handler)
    {
        var http = new HttpClient(handler ?? new HttpClientHandler()) { BaseAddress = endpoint, Timeout = BatchTimeout };
        var ollama = new OllamaApiClient(http, model.Name);

        IEnumerable<OllamaSharp.Models.Model> installed;
        try
        {
            using var timeout = new CancellationTokenSource(ConnectTimeout);
            installed = await ollama.ListLocalModelsAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            throw new SearchUnavailableException(
                $"Can't reach Ollama at {endpoint}. Start Ollama or switch to keyword mode.", ex);
        }

        var match = installed.FirstOrDefault(m => m.Name == model.Name)
            ?? throw new SearchUnavailableException(
                $"Ollama doesn't have the model '{model.Name}'. Run: ollama pull {model.Name}");

        return new EmbeddingService(ollama, model, match.Digest);
    }
}
