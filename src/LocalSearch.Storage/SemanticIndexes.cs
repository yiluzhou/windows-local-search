namespace LocalSearch.Storage;

/// <summary>Holds the live in-memory vector indexes, (re)loaded when a model becomes available.</summary>
public sealed class SemanticIndexes
{
    private readonly Catalog _catalog;
    private readonly Lock _gate = new();

    public SemanticIndexes(Catalog catalog)
    {
        _catalog = catalog;
    }

    public VectorIndex? Images { get; private set; }

    public string? ImageModel { get; private set; }

    public VectorIndex? Chunks { get; private set; }

    public string? ChunkModel { get; private set; }

    public void EnsureImages(string model, int dim)
    {
        lock (_gate)
        {
            if (Images is not null && ImageModel == model)
            {
                return;
            }

            Images = VectorIndex.Load(_catalog.Db, "vec_image", "item_id", "item_id", model, dim, int8: false);
            ImageModel = model;
        }
    }

    public void EnsureChunks(string model, int dim)
    {
        lock (_gate)
        {
            if (Chunks is not null && ChunkModel == model)
            {
                return;
            }

            Chunks = VectorIndex.Load(_catalog.Db, "vec_chunk", "chunk_id", "item_id", model, dim, int8: true);
            ChunkModel = model;
        }
    }

    public void RemoveItems(IEnumerable<long> itemIds)
    {
        foreach (var id in itemIds)
        {
            Images?.RemoveKey(id);
            Chunks?.RemoveItem(id);
        }
    }
}
