using LocalSearch.Core.Model;
using LocalSearch.Core.Query;
using LocalSearch.Storage;

namespace LocalSearch.Tests.Storage;

public sealed class CatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ls-test-" + Guid.NewGuid().ToString("N"));
    private readonly Catalog _catalog;

    public CatalogTests()
    {
        _catalog = new Catalog(_dir);
    }

    private static DiscoveredEntry File(string path, long size = 100, long mtime = 1_000) =>
        new(path, Path.GetDirectoryName(path)!, Path.GetFileName(path), FileKinds.Normalize(Path.GetExtension(path)), false, size, mtime, mtime);

    private async Task<long> SeedAsync(params DiscoveredEntry[] entries)
    {
        var root = await _catalog.AddRootAsync(@"C:\Data", "Data");
        var gen = await _catalog.BeginScanAsync(root);
        await _catalog.UpsertEntriesAsync(root, gen, entries);
        return root;
    }

    [Fact]
    public async Task Stale_stage_results_are_ignored_after_the_file_changes()
    {
        var root = await SeedAsync(File(@"C:\Data\notes.txt"));
        var work = _catalog.NextWork(Stage.Text, 10).Single();

        // The file changes while the worker is busy.
        var gen = await _catalog.BeginScanAsync(root);
        await _catalog.UpsertEntriesAsync(root, gen, [File(@"C:\Data\notes.txt", size: 200, mtime: 2_000)]);

        var ids = await _catalog.SaveChunksAsync(work, Stage.Text, ChunkSource.Body, [new TextChunk(ChunkSource.Body, null, 0, "old text")], null, CatalogSchema.Done);
        Assert.Empty(ids);
        Assert.Single(_catalog.NextWork(Stage.Text, 10)); // still pending at the new revision
    }

    [Fact]
    public async Task Text_search_matches_chinese_inside_longer_runs_and_returns_chunk()
    {
        await SeedAsync(File(@"C:\Data\contract.txt"));
        var work = _catalog.NextWork(Stage.Text, 10).Single();
        await _catalog.SaveChunksAsync(work, Stage.Text, ChunkSource.Body, [new TextChunk(ChunkSource.Body, null, 0, "这是一份合同文件，请签字。")], null, CatalogSchema.Done);

        var plan = new QueryInterpreter().Interpret("合同");
        var hits = _catalog.SearchText(plan, 10, any: false);
        Assert.Single(hits);
        Assert.NotNull(hits[0].ChunkId);
    }

    [Fact]
    public async Task Name_search_finds_substrings_and_ranks_exact_names_first()
    {
        await SeedAsync(File(@"C:\Data\budget.xlsx"), File(@"C:\Data\old-budget-2018.xlsx"), File(@"C:\Data\Reports\summary.docx"));
        var hits = _catalog.SearchNames(new QueryInterpreter().Interpret("budget"), 10);
        Assert.Equal(2, hits.Count);
        Assert.Equal("budget.xlsx", _catalog.GetItem(hits[0].ItemId)!.Name);

        var byFolder = _catalog.SearchNames(new QueryInterpreter().Interpret("reports"), 10);
        Assert.Single(byFolder);
    }

    [Fact]
    public async Task Filters_restrict_by_kind_extension_and_date()
    {
        await SeedAsync(File(@"C:\Data\a.pdf", mtime: new DateTimeOffset(2018, 5, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()),
            File(@"C:\Data\b.pdf", mtime: new DateTimeOffset(2021, 5, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()),
            File(@"C:\Data\c.jpg"));
        var plan = new QueryInterpreter().Interpret("pdf files from 2018");
        var ids = _catalog.FilteredIds(plan);
        Assert.Single(ids);
        Assert.Equal("a.pdf", _catalog.GetItem(ids.Single())!.Name);
    }

    [Fact]
    public async Task Removing_unseen_entries_cleans_up()
    {
        var root = await SeedAsync(File(@"C:\Data\keep.txt"), File(@"C:\Data\gone.txt"));
        var gen = await _catalog.BeginScanAsync(root);
        await _catalog.UpsertEntriesAsync(root, gen, [File(@"C:\Data\keep.txt")]);
        Assert.Equal(1, await _catalog.RemoveUnseenAsync(root, gen));
    }

    [Fact]
    public void Int8_vector_index_ranks_like_float()
    {
        var rng = new Random(42);
        var f32 = new VectorIndex(64, int8: false);
        var i8 = new VectorIndex(64, int8: true);
        for (var k = 0; k < 500; k++)
        {
            var v = Enumerable.Range(0, 64).Select(_ => (float)(rng.NextDouble() - 0.5)).ToArray();
            var n = MathF.Sqrt(v.Sum(x => x * x));
            v = v.Select(x => x / n).ToArray();
            f32.Upsert(k, k, v);
            i8.Upsert(k, k, v);
        }

        var q = f32.Get(7)!;
        var a = f32.Search(q, 5).Select(h => h.ItemId).ToList();
        var b = i8.Search(q, 5).Select(h => h.ItemId).ToList();
        Assert.Equal(a.Take(3), b.Take(3));
        Assert.True(a.Intersect(b).Count() >= 4);
        Assert.Equal(7, i8.Search(q, 1, itemFilter: id => id != 3)[0].ItemId);
    }

    public void Dispose()
    {
        _catalog.Dispose();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }
}
