using RunbookMcp.Core;
using RunbookMcp.Core.Loading;
using RunbookMcp.Core.Search;

namespace RunbookMcp.Embeddings;

/// <summary>How many texts were embedded again and how many kept their stored vector.</summary>
public sealed record EmbeddingCacheUpdate(int Embedded, int Reused);

/// <summary>Brings a cache file up to date, embedding only texts that don't have a usable vector yet.</summary>
public static class EmbeddingCacheUpdater
{
    /// <param name="embed">Turns texts into vectors, in the same order.</param>
    /// <param name="force">Embeds everything again, even if nothing changed.</param>
    public static async Task<EmbeddingCacheUpdate> UpdateAsync(
        string path,
        EmbeddingCacheHeader header,
        IReadOnlyCollection<EmbeddingItem> items,
        Func<IReadOnlyList<string>, Task<IReadOnlyList<float[]>>> embed,
        bool force)
    {
        var stored = force ? null : ReadIfReusable(path, header);
        var texts = items.DistinctBy(item => item.Text).ToList();
        var toEmbed = texts.Where(item => stored?.FindVector(item) is null).ToList();

        var vectors = await embed(toEmbed.Select(item => item.Text).ToList());
        var embedded = toEmbed.Zip(vectors).ToDictionary(pair => pair.First.Text, pair => pair.Second);

        EmbeddingCache.Write(
            path, header, texts.Select(item => (item, embedded.GetValueOrDefault(item.Text) ?? stored!.VectorFor(item))));

        return new EmbeddingCacheUpdate(toEmbed.Count, texts.Count - toEmbed.Count);
    }

    // Vectors from another model, model version or prefix can't be mixed with new ones, so they don't count.
    private static EmbeddingCache? ReadIfReusable(string path, EmbeddingCacheHeader header)
    {
        try
        {
            var cache = EmbeddingCache.Read(path);
            return cache.Header == header ? cache : null;
        }
        catch (EmbeddingCacheException)
        {
            return null; // Missing or damaged: start over.
        }
    }
}
