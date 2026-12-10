namespace RunbookMcp.Core.Search;

/// <summary>
/// A search index over one client's items. <see cref="Bm25Index{T}"/> is the v1 keyword implementation;
/// v2 hybrid search (keywords plus embeddings) plugs in here without changing the tools.
/// </summary>
public interface ISearchIndex<T>
{
    int Count { get; }

    void Add(T item, string text);

    /// <summary>Best matches first. Only items with a positive score are returned.</summary>
    IReadOnlyList<(T Item, double Score)> Search(string query, int maxResults);
}
