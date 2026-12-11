using Microsoft.Extensions.Configuration;
using RunbookMcp.Core;
using RunbookMcp.Core.Search;
using RunbookMcp.Embeddings;

namespace RunbookMcp.Server;

/// <summary>
/// Loads the knowledge base in the configured search mode. Settings come from the command line
/// (--SearchMode hybrid) or environment variables (SearchMode=hybrid).
/// </summary>
public static class SearchSetup
{
    /// <param name="handler">Replaces the network in tests.</param>
    public static async Task<KnowledgeBase> LoadAsync(
        string dataPath, IConfiguration configuration, HttpMessageHandler? handler = null) =>
        GetMode(configuration) switch
        {
            "keyword" => KnowledgeBase.Load(dataPath),
            "hybrid" => await LoadHybridAsync(dataPath, configuration, handler),
            var other => throw new ArgumentException($"Unknown SearchMode '{other}'. Use 'keyword' or 'hybrid'.")
        };

    public static string GetMode(IConfiguration configuration) =>
        (configuration["SearchMode"] ?? "keyword").ToLowerInvariant();

    private static async Task<KnowledgeBase> LoadHybridAsync(
        string dataPath, IConfiguration configuration, HttpMessageHandler? handler)
    {
        var model = EmbeddingModel.NomicEmbedText;
        var endpoint = configuration["Embeddings:Endpoint"];
        var rrfK = configuration.GetValue("RrfK", defaultValue: 60);
        if (rrfK <= 0)
        {
            throw new ArgumentException($"RrfK must be greater than 0, but is {rrfK}.");
        }

        // Connecting first means a service that isn't running is the first thing reported.
        // The connection stays open for as long as the server runs.
        var service = await EmbeddingService.ConnectAsync(
            configuration["Embeddings:Provider"] ?? "ollama",
            endpoint is null ? EmbeddingService.DefaultOllamaEndpoint : new Uri(endpoint),
            model,
            handler);

        var knowledgeBase = KnowledgeBase.Load(dataPath, new HybridSearchOptions(service, model)
        {
            ModelDigest = service.ModelDigest,
            RrfK = rrfK
        });

        // Loads the model into memory, so the first real search isn't slow, and proves that embedding works.
        service.EmbedQuery("warm-up");
        return knowledgeBase;
    }
}
