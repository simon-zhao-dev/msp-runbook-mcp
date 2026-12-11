using RunbookMcp.Core.Loading;
using RunbookMcp.Core.Search;
using RunbookMcp.Embeddings;

namespace RunbookMcp.Tests;

/// <summary>Updating a cache file: only what changed is embedded again, unless the old vectors can't be reused.</summary>
public sealed class EmbeddingCacheUpdaterTests : IDisposable
{
    private static readonly EmbeddingCacheHeader Header = new("test-model", "digest-1", 2, "document: ");
    private static readonly EmbeddingItem A = new("ticket:A", "Printer offline");
    private static readonly EmbeddingItem B = new("ticket:B", "Tablet cracked");
    private static readonly EmbeddingItem C = new("ticket:C", "Phones down");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("embedding-updater-tests");
    private readonly List<string> _embedded = [];

    private string CachePath => Path.Combine(_folder.FullName, "embeddings.jsonl");

    public void Dispose() => _folder.Delete(recursive: true);

    private Task<EmbeddingCacheUpdate> Update(EmbeddingCacheHeader header, bool force, params EmbeddingItem[] items)
    {
        _embedded.Clear();
        return EmbeddingCacheUpdater.UpdateAsync(CachePath, header, items, Embed, force);
    }

    private Task<IReadOnlyList<float[]>> Embed(IReadOnlyList<string> texts)
    {
        _embedded.AddRange(texts);
        return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(t => new float[] { t.Length, 1 }).ToList());
    }

    [Fact]
    public async Task A_new_file_holds_every_item()
    {
        var update = await Update(Header, force: false, A, B);

        Assert.Equal(new EmbeddingCacheUpdate(Embedded: 2, Reused: 0), update);
        var cache = EmbeddingCache.Load(CachePath, Header, [A, B]);
        Assert.Equal(new float[] { A.Text.Length, 1 }, cache.VectorFor(A));
        Assert.Equal(new float[] { B.Text.Length, 1 }, cache.VectorFor(B));
    }

    [Fact]
    public async Task Updating_unchanged_data_embeds_nothing_and_keeps_the_file_identical()
    {
        await Update(Header, force: false, A, B);
        var before = File.ReadAllBytes(CachePath);

        var update = await Update(Header, force: false, A, B);

        Assert.Equal(new EmbeddingCacheUpdate(Embedded: 0, Reused: 2), update);
        Assert.Empty(_embedded);
        Assert.Equal(before, File.ReadAllBytes(CachePath));
    }

    [Fact]
    public async Task Only_changed_and_new_items_are_embedded_and_deleted_ones_are_removed()
    {
        await Update(Header, force: false, A, B);
        var changedB = B with { Text = "Tablet stolen" };

        var update = await Update(Header, force: false, changedB, C);

        Assert.Equal(new EmbeddingCacheUpdate(Embedded: 2, Reused: 0), update);
        Assert.Equal(new[] { "Tablet stolen", "Phones down" }, _embedded);
        EmbeddingCache.Load(CachePath, Header, [changedB, C]); // fails if A or the old B were left behind
    }

    [Fact]
    public async Task Old_vectors_are_not_mixed_with_a_new_model_version()
    {
        await Update(Header, force: false, A, B);
        var newVersion = Header with { Digest = "digest-2" };

        var update = await Update(newVersion, force: false, A, B);

        Assert.Equal(new EmbeddingCacheUpdate(Embedded: 2, Reused: 0), update);
        Assert.Equal(newVersion, EmbeddingCache.Read(CachePath).Header);
    }

    [Fact]
    public async Task Force_and_damaged_files_embed_everything_again()
    {
        await Update(Header, force: false, A, B);
        Assert.Equal(2, (await Update(Header, force: true, A, B)).Embedded);

        File.WriteAllText(CachePath, "<<<<<<< HEAD\n");
        Assert.Equal(2, (await Update(Header, force: false, A, B)).Embedded);
    }

    [Fact]
    public async Task Identical_texts_are_embedded_once()
    {
        await Update(Header, force: false, A, A with { Id = "ticket:Copy" }, B);

        Assert.Equal(new[] { A.Text, B.Text }, _embedded);
    }
}
