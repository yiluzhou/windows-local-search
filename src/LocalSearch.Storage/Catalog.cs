using System.Text.Json;
using LocalSearch.Core.Model;
using Microsoft.Data.Sqlite;

namespace LocalSearch.Storage;

/// <summary>Data access for catalog.db (roots, items, text, metadata, vectors, user data).</summary>
public sealed partial class Catalog : IDisposable
{
    public Catalog(string dataDir)
    {
        Db = new Database(System.IO.Path.Combine(dataDir, "catalog.db"), CatalogSchema.All);
    }

    public Database Db { get; }

    public static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------ settings

    public string? GetSetting(string key) => Db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT value FROM settings WHERE key=@k").P("@k", key);
        return cmd.ExecuteScalar() as string;
    });

    public Task SetSettingAsync(string key, string value) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("INSERT INTO settings(key,value) VALUES(@k,@v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", tx)
            .P("@k", key).P("@v", value);
        cmd.ExecuteNonQuery();
    });

    // ------------------------------------------------------------------ roots

    public IReadOnlyList<RootInfo> GetRoots() => Db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT id, path, label, enabled, added_ms, last_scan_ms, excludes FROM roots ORDER BY id");
        using var r = cmd.ExecuteReader();
        var list = new List<RootInfo>();
        while (r.Read())
        {
            list.Add(new RootInfo(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3) != 0, r.GetInt64(4),
                r.GetNullableInt64(5), JsonSerializer.Deserialize<string[]>(r.GetString(6)) ?? []));
        }

        return list;
    });

    public RootInfo? GetRoot(long id) => GetRoots().FirstOrDefault(r => r.Id == id);

    public Task<long> AddRootAsync(string path, string label) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("""
            INSERT INTO roots(path, label, added_ms) VALUES(@p, @l, @t)
            ON CONFLICT(path) DO UPDATE SET enabled = 1
            RETURNING id
            """, tx).P("@p", path).P("@l", label).P("@t", NowMs);
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    });

    public Task RemoveRootAsync(long id) => Db.WriteAsync((c, tx) =>
    {
        // Deleting items row-by-row fires the cleanup triggers (FTS, chunks, vectors).
        using (var d = c.Cmd("DELETE FROM items WHERE root_id=@id", tx).P("@id", id))
        {
            d.ExecuteNonQuery();
        }

        using var cmd = c.Cmd("DELETE FROM roots WHERE id=@id", tx).P("@id", id);
        cmd.ExecuteNonQuery();
    });

    public Task SetRootExcludesAsync(long id, IReadOnlyList<string> excludes) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE roots SET excludes=@e WHERE id=@id", tx)
            .P("@e", JsonSerializer.Serialize(excludes)).P("@id", id);
        cmd.ExecuteNonQuery();
    });

    public Task SetRootEnabledAsync(long id, bool enabled) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE roots SET enabled=@e WHERE id=@id", tx).P("@e", enabled ? 1 : 0).P("@id", id);
        cmd.ExecuteNonQuery();
    });

    // ------------------------------------------------------------------ user data

    public Task AddHistoryAsync(string query) => Db.WriteAsync((c, tx) =>
    {
        using var del = c.Cmd("DELETE FROM user_history WHERE query=@q", tx).P("@q", query);
        del.ExecuteNonQuery();
        using var cmd = c.Cmd("INSERT INTO user_history(query, at_ms) VALUES(@q, @t)", tx).P("@q", query).P("@t", NowMs);
        cmd.ExecuteNonQuery();
        using var trim = c.Cmd("DELETE FROM user_history WHERE id NOT IN (SELECT id FROM user_history ORDER BY at_ms DESC LIMIT 200)", tx);
        trim.ExecuteNonQuery();
    });

    public IReadOnlyList<string> GetHistory(int limit) => Db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT query FROM user_history ORDER BY at_ms DESC LIMIT @n").P("@n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
        {
            list.Add(r.GetString(0));
        }

        return list;
    });

    public Task ClearHistoryAsync() => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("DELETE FROM user_history", tx);
        cmd.ExecuteNonQuery();
    });

    public Task SetFavoriteAsync(string path, bool favorite) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = favorite
            ? c.Cmd("INSERT OR IGNORE INTO user_favorites(path, added_ms) VALUES(@p, @t)", tx).P("@p", path).P("@t", NowMs)
            : c.Cmd("DELETE FROM user_favorites WHERE path=@p", tx).P("@p", path);
        cmd.ExecuteNonQuery();
    });

    public bool IsFavorite(string path) => Db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT 1 FROM user_favorites WHERE path=@p").P("@p", path);
        return cmd.ExecuteScalar() is not null;
    });

    public void Dispose() => Db.Dispose();

    internal static ItemRow ReadItemRow(SqliteDataReader r, int o = 0) => new(
        r.GetInt64(o), r.GetInt64(o + 1), r.GetString(o + 2), r.GetString(o + 3), r.GetString(o + 4), r.GetString(o + 5),
        (ItemKind)r.GetInt32(o + 6), r.GetInt64(o + 7) != 0, r.GetInt64(o + 8), r.GetInt64(o + 9), r.GetNullableInt64(o + 10),
        r.IsDBNull(o + 11) ? null : r.GetInt32(o + 11), r.IsDBNull(o + 12) ? null : r.GetInt32(o + 12), r.GetInt32(o + 13) == CatalogSchema.Done);

    internal const string ItemColumns = "i.id, i.root_id, i.path, i.dir, i.name, i.ext, i.kind, i.is_dir, i.size, i.mtime, i.taken, i.width, i.height, i.st_thumb";
}
