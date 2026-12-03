namespace LocalSearch.Storage;

/// <summary>JPEG thumbnails in a separate SQLite file (fast small-blob storage, trivially deletable).</summary>
public sealed class ThumbStore : IDisposable
{
    private readonly Database _db;

    public ThumbStore(string dataDir)
    {
        _db = new Database(Path.Combine(dataDir, "thumbs.db"), CatalogSchema.Thumbs);
    }

    public Task PutAsync(long itemId, int w, int h, byte[] jpeg) => _db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("INSERT OR REPLACE INTO thumbs(item_id, w, h, data) VALUES(@i, @w, @h, @d)", tx)
            .P("@i", itemId).P("@w", w).P("@h", h).P("@d", jpeg);
        cmd.ExecuteNonQuery();
    });

    public byte[]? Get(long itemId) => _db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT data FROM thumbs WHERE item_id=@i").P("@i", itemId);
        return cmd.ExecuteScalar() as byte[];
    });

    public Task DeleteAsync(IEnumerable<long> itemIds) => _db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("DELETE FROM thumbs WHERE item_id=@i", tx);
        var p = cmd.Parameters.Add("@i", Microsoft.Data.Sqlite.SqliteType.Integer);
        foreach (var id in itemIds)
        {
            p.Value = id;
            cmd.ExecuteNonQuery();
        }
    });

    public void Dispose() => _db.Dispose();
}
