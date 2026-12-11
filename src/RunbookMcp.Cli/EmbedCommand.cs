using RunbookMcp.Core;
using RunbookMcp.Core.Loading;
using RunbookMcp.Core.Search;
using RunbookMcp.Embeddings;

namespace RunbookMcp.Cli;

/// <summary>Updates the stored embeddings: one file per client, plus the golden questions so CI doesn't need Ollama.</summary>
public static class EmbedCommand
{
    public static async Task RunAsync(string dataRoot, bool force)
    {
        var model = EmbeddingModel.NomicEmbedText;
        using var service = await EmbeddingService.ConnectAsync("ollama", EmbeddingService.DefaultOllamaEndpoint, model);
        Console.WriteLine($"Model {model.Name}, version {service.ModelDigest}");

        // Keyword mode needs no embeddings, so this also works when the stored ones are out of date.
        var knowledgeBase = KnowledgeBase.Load(dataRoot);
        foreach (var client in knowledgeBase.Clients)
        {
            var update = await EmbeddingCacheUpdater.UpdateAsync(
                Path.Combine(dataRoot, "clients", client.Id, ClientPartition.EmbeddingsFileName),
                EmbeddingCacheHeader.ForDocuments(model, service.ModelDigest),
                knowledgeBase.GetClient(client.Id).EmbeddingItems,
                service.EmbedDocumentsAsync,
                force);
            Report(client.Id, update);
        }

        foreach (var questionsFile in GoldenQuestionsFile.AllPathsFor(dataRoot))
        {
            var update = await EmbeddingCacheUpdater.UpdateAsync(
                GoldenQuestionsFile.EmbeddingsPathFor(questionsFile),
                EmbeddingCacheHeader.ForQueries(model, service.ModelDigest),
                GoldenQuestionsFile.Read(questionsFile).Select(q => EmbeddingItem.ForQuery(q.Question)).ToList(),
                // Embedded one at a time, exactly as the server embeds a live query.
                texts => Task.FromResult<IReadOnlyList<float[]>>(texts.Select(service.EmbedQuery).ToList()),
                force);
            Report(Path.GetFileName(questionsFile), update);
        }
    }

    private static void Report(string name, EmbeddingCacheUpdate update) =>
        Console.WriteLine($"{name,-28} {update.Embedded,3} embedded, {update.Reused,3} reused");
}
