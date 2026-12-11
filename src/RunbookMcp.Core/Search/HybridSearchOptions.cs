namespace RunbookMcp.Core.Search;

/// <summary>What hybrid search needs: something to embed queries with, and the model the vectors come from.</summary>
public sealed record HybridSearchOptions(IQueryEmbedder Embedder, EmbeddingModel Model)
{
    /// <summary>The RRF constant. Higher values flatten the difference between ranks; 60 is the usual choice.</summary>
    public int RrfK { get; init; } = 60;

    /// <summary>Ignores the keyword ranking. For comparing methods in the evaluation, not a server setting.</summary>
    public bool EmbeddingsOnly { get; init; }
}
