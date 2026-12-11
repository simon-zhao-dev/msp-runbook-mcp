using RunbookMcp.Core.Loading;
using RunbookMcp.Core.Search;

namespace RunbookMcp.Tests;

/// <summary>Looks up the stored vector of a golden question instead of running a model. Any other query is an error.</summary>
public sealed class CachedQueryEmbedder(EmbeddingCache questions) : IQueryEmbedder
{
    public float[] EmbedQuery(string text) => questions.VectorFor(EmbeddingItem.ForQuery(text));
}
