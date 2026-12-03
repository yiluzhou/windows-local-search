using System.Globalization;
using System.Text;
using LocalSearch.Core.Model;
using LocalSearch.Core.Query;
using LocalSearch.Core.Text;
using Microsoft.Data.Sqlite;

namespace LocalSearch.Storage;

public readonly record struct LexicalHit(long ItemId, double Score, long? ChunkId = null, int MatchedTerms = 0);

public sealed record ItemDetails(
    ItemRow Item,
    string? Camera,
    string? Lens,
    double? Latitude,
    double? Longitude,
    string? Title,
    string? Author,
    int? Pages,
    string? BodyPreview,
    string? OcrText,
    string? Caption,
    bool Favorite);

public sealed record CatalogStats(
    long Items,
    long Folders,
    long TotalBytes,
    IReadOnlyDictionary<ItemKind, long> ByKind,
    IReadOnlyDictionary<string, (long Pending, long Done, long Failed)> Stages,
    long ImageVectors,
    long ChunkVectors);

public sealed partial class Catalog
{
    // ------------------------------------------------------------------ filters

    internal sealed class Filter
    {
        public string Where { get; init; } = "1=1";

        public List<(string Name, object Value)> Params { get; } = [];

        public void Apply(SqliteCommand cmd)
        {
            foreach (var (n, v) in Params)
            {
                cmd.P(n, v);
            }
        }
    }

    internal static Filter BuildFilter(QueryPlan plan, bool includeFolders = true)
    {
        var sb = new StringBuilder("i.root_id IN (SELECT id FROM roots WHERE enabled=1)");
        var f = new Filter();
        if (plan.Kinds.Count > 0)
        {
            sb.Append(" AND i.kind IN (").Append(string.Join(',', plan.Kinds.Select(k => ((int)k).ToString(CultureInfo.InvariantCulture)))).Append(')');
        }
        else if (!includeFolders)
        {
            sb.Append(" AND i.is_dir = 0");
        }

        if (plan.Extensions.Count > 0)
        {
            var names = new List<string>();
            var n = 0;
            foreach (var e in plan.Extensions)
            {
                var p = "@ext" + n++;
                names.Add(p);
                f.Params.Add((p, e));
            }

            sb.Append(" AND i.ext IN (").Append(string.Join(',', names)).Append(')');
        }

        if (plan.Date is { } d)
        {
            if (d.FromUnixMs is { } from)
            {
                sb.Append(" AND COALESCE(i.taken, i.mtime) >= @dfrom");
                f.Params.Add(("@dfrom", from));
            }

            if (d.ToUnixMsExclusive is { } to)
            {
                sb.Append(" AND COALESCE(i.taken, i.mtime) < @dto");
                f.Params.Add(("@dto", to));
            }
        }

        if (!string.IsNullOrWhiteSpace(plan.Folder))
        {
            sb.Append(" AND (i.dir LIKE @folder ESCAPE '\\')");
            f.Params.Add(("@folder", "%" + EscapeLike(plan.Folder.Trim()) + "%"));
        }

        if (plan.MinSize is { } min)
        {
            sb.Append(" AND i.size >= @minsize");
            f.Params.Add(("@minsize", min));
        }

        if (plan.MaxSize is { } max)
        {
            sb.Append(" AND i.size <= @maxsize");
            f.Params.Add(("@maxsize", max));
        }

        var x = 0;
        foreach (var ex in plan.Excluded)
        {
            var p = "@excl" + x++;
            sb.Append(" AND i.name NOT LIKE ").Append(p).Append(" ESCAPE '\\'");
            f.Params.Add((p, "%" + EscapeLike(ex) + "%"));
        }

        return new Filter { Where = sb.ToString() }.With(f.Params);
    }

    public bool HasFilters(QueryPlan plan) =>
        plan.Kinds.Count > 0 || plan.Extensions.Count > 0 || plan.Date is not null || plan.Folder is not null
        || plan.MinSize is not null || plan.MaxSize is not null || plan.Excluded.Count > 0;

    /// <summary>All item ids that pass the plan's hard filters (used to restrict vector search).</summary>
    public HashSet<long> FilteredIds(QueryPlan plan, ItemKind? onlyKind = null) => Db.Read(c =>
    {
        var f = BuildFilter(plan);
        using var cmd = c.Cmd($"SELECT i.id FROM items i WHERE {f.Where}{(onlyKind is null ? "" : " AND i.kind = " + (int)onlyKind.Value)}");
        f.Apply(cmd);
        using var r = cmd.ExecuteReader();
        var set = new HashSet<long>();
        while (r.Read())
        {
            set.Add(r.GetInt64(0));
        }

        return set;
    });

    // ------------------------------------------------------------------ name channel

    public List<LexicalHit> SearchNames(QueryPlan plan, int limit)
    {
        var terms = plan.Terms.Concat(plan.Phrases).Where(t => t.Length > 0).Distinct().Take(8).ToList();
        if (terms.Count == 0)
        {
            return [];
        }

        return Db.Read(c =>
        {
            var f = BuildFilter(plan);
            var any = plan.IsNatural && terms.Count > 1;
            var longTerms = terms.Where(t => t.Length >= 3).ToList();
            var shortTerms = terms.Where(t => t.Length < 3).ToList();
            var sql = new StringBuilder();
            using var cmd = c.CreateCommand();
            f.Apply(cmd);

            if (longTerms.Count > 0)
            {
                var match = string.Join(any ? " OR " : " AND ", longTerms.Select(t => "\"" + t.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""));
                sql.Append($"""
                    SELECT i.id, bm25(names_fts, 10.0, 1.0) AS rank, i.name, i.dir
                    FROM names_fts JOIN items i ON i.id = names_fts.rowid
                    WHERE names_fts MATCH @m AND {f.Where}
                    """);
                cmd.P("@m", match);
                for (var s = 0; s < shortTerms.Count && !any; s++)
                {
                    sql.Append($" AND (i.name LIKE @s{s} ESCAPE '\\' OR i.dir LIKE @s{s} ESCAPE '\\')");
                    cmd.P("@s" + s, "%" + EscapeLike(shortTerms[s]) + "%");
                }

                sql.Append(" ORDER BY rank LIMIT @lim");
            }
            else
            {
                // 1–2 character terms (common in Chinese): plain scan, still fast for ~1M names.
                sql.Append($"SELECT i.id, 0.0, i.name, i.dir FROM items i WHERE {f.Where}");
                for (var s = 0; s < shortTerms.Count; s++)
                {
                    sql.Append($" AND i.name LIKE @s{s} ESCAPE '\\'");
                    cmd.P("@s" + s, "%" + EscapeLike(shortTerms[s]) + "%");
                }

                sql.Append(" ORDER BY i.mtime DESC LIMIT @lim");
            }

            cmd.CommandText = sql.ToString();
            cmd.P("@lim", limit * 3);
            using var r = cmd.ExecuteReader();
            var hits = new List<LexicalHit>();
            while (r.Read())
            {
                var name = r.GetString(2).ToLowerInvariant();
                var stem = Path.GetFileNameWithoutExtension(name);
                var matched = terms.Count(t => name.Contains(t, StringComparison.OrdinalIgnoreCase));
                // Ranking: exact name > name prefix > all terms in name > some in name > path-only.
                var score = -r.GetDouble(1);
                if (terms.Count == 1 && (stem == terms[0] || name == terms[0]))
                {
                    score += 100;
                }
                else if (name.StartsWith(terms[0], StringComparison.Ordinal))
                {
                    score += 30;
                }

                score += matched * 10;
                if (matched == 0)
                {
                    score -= 20;
                }

                hits.Add(new LexicalHit(r.GetInt64(0), score, null, matched));
            }

            return hits.OrderByDescending(h => h.Score).Take(limit).ToList();
        });
    }

    // ------------------------------------------------------------------ content channel

    public List<LexicalHit> SearchText(QueryPlan plan, int limit, bool any)
    {
        var match = TextNormalizer.BuildMatchExpression(plan.Terms, plan.Phrases, any);
        if (match is null)
        {
            return [];
        }

        return Db.Read(c =>
        {
            var f = BuildFilter(plan);
            using var cmd = c.Cmd($"""
                SELECT ch.item_id, MIN(t.rank) AS best, ch.id
                FROM (SELECT rowid, rank FROM text_fts WHERE text_fts MATCH @m ORDER BY rank LIMIT @inner) t
                JOIN chunks ch ON ch.id = t.rowid
                JOIN items i ON i.id = ch.item_id
                WHERE {f.Where}
                GROUP BY ch.item_id
                ORDER BY best
                LIMIT @lim
                """).P("@m", match).P("@inner", limit * 20).P("@lim", limit);
            f.Apply(cmd);
            using var r = cmd.ExecuteReader();
            var hits = new List<LexicalHit>();
            while (r.Read())
            {
                hits.Add(new LexicalHit(r.GetInt64(0), -r.GetDouble(1), r.GetInt64(2)));
            }

            return hits;
        });
    }

    public (string Text, int Source, int? Page)? GetChunk(long chunkId) => Db.Read<(string, int, int?)?>(c =>
    {
        using var cmd = c.Cmd("SELECT text, source, page FROM chunks WHERE id=@id").P("@id", chunkId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetInt32(2)) : null;
    });

    // ------------------------------------------------------------------ browse / rows

    public List<ItemRow> Browse(QueryPlan plan, SortOrder sort, int offset, int limit, bool requireThumb = false) => Db.Read(c =>
    {
        var f = BuildFilter(plan, includeFolders: false);
        var order = sort switch
        {
            SortOrder.Oldest => "COALESCE(i.taken, i.mtime) ASC",
            SortOrder.Largest => "i.size DESC",
            SortOrder.Name => "i.name COLLATE NOCASE ASC",
            _ => "COALESCE(i.taken, i.mtime) DESC",
        };
        using var cmd = c.Cmd($"SELECT {ItemColumns} FROM items i WHERE {f.Where} AND i.kind <> {(int)ItemKind.Executable}{(requireThumb ? " AND i.st_thumb = 1" : "")} ORDER BY {order} LIMIT @lim OFFSET @off")
            .P("@lim", limit).P("@off", offset);
        f.Apply(cmd);
        using var r = cmd.ExecuteReader();
        var list = new List<ItemRow>();
        while (r.Read())
        {
            list.Add(ReadItemRow(r));
        }

        return list;
    });

    public long CountFiltered(QueryPlan plan, bool requireThumb = false) => Db.Read(c =>
    {
        var f = BuildFilter(plan, includeFolders: false);
        using var cmd = c.Cmd($"SELECT COUNT(*) FROM items i WHERE {f.Where} AND i.kind <> {(int)ItemKind.Executable}{(requireThumb ? " AND i.st_thumb = 1" : "")}");
        f.Apply(cmd);
        return (long)cmd.ExecuteScalar()!;
    });

    public Dictionary<long, ItemRow> GetItems(IEnumerable<long> ids)
    {
        var list = ids.Distinct().ToList();
        var result = new Dictionary<long, ItemRow>(list.Count);
        if (list.Count == 0)
        {
            return result;
        }

        Db.Read(c =>
        {
            foreach (var batch in list.Chunk(500))
            {
                using var cmd = c.Cmd($"SELECT {ItemColumns} FROM items i WHERE i.id IN ({string.Join(',', batch)})");
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var row = ReadItemRow(r);
                    result[row.Id] = row;
                }
            }

            return 0;
        });
        return result;
    }

    public ItemRow? GetItem(long id) => GetItems([id]).GetValueOrDefault(id);

    public ItemDetails? GetDetails(long id) => Db.Read(c =>
    {
        ItemRow? item;
        using (var cmd = c.Cmd($"SELECT {ItemColumns} FROM items i WHERE i.id=@id").P("@id", id))
        using (var r = cmd.ExecuteReader())
        {
            item = r.Read() ? ReadItemRow(r) : null;
        }

        if (item is null)
        {
            return null;
        }

        string? camera = null, lens = null, title = null, author = null;
        double? lat = null, lon = null;
        int? pages = null;
        using (var cmd = c.Cmd("SELECT camera, lens, lat, lon FROM image_meta WHERE item_id=@id").P("@id", id))
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                camera = r.GetNullableString(0);
                lens = r.GetNullableString(1);
                lat = r.GetNullableDouble(2);
                lon = r.GetNullableDouble(3);
            }
        }

        using (var cmd = c.Cmd("SELECT title, author, pages FROM doc_meta WHERE item_id=@id").P("@id", id))
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                title = r.GetNullableString(0);
                author = r.GetNullableString(1);
                pages = r.IsDBNull(2) ? null : r.GetInt32(2);
            }
        }

        string Text(int source, int max)
        {
            using var cmd = c.Cmd("SELECT text FROM chunks WHERE item_id=@id AND source=@s ORDER BY ord LIMIT 8").P("@id", id).P("@s", source);
            using var r = cmd.ExecuteReader();
            var sb = new StringBuilder();
            while (r.Read() && sb.Length < max)
            {
                sb.Append(r.GetString(0)).Append('\n');
            }

            return sb.Length > max ? sb.ToString(0, max) : sb.ToString().TrimEnd();
        }

        var body = Text((int)ChunkSource.Body, 1500);
        var ocr = Text((int)ChunkSource.Ocr, 1500);
        var caption = Text((int)ChunkSource.Caption, 600);
        using var fav = c.Cmd("SELECT 1 FROM user_favorites WHERE path=@p").P("@p", item.Path);
        return new ItemDetails(item, camera, lens, lat, lon, title, author, pages,
            body.Length > 0 ? body : null, ocr.Length > 0 ? ocr : null, caption.Length > 0 ? caption : null, fav.ExecuteScalar() is not null);
    });

    /// <summary>Full extracted text of an item (for the preview pane), capped.</summary>
    public IReadOnlyList<(int Source, int? Page, string Text)> GetAllText(long id, int maxChars) => Db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT source, page, text FROM chunks WHERE item_id=@id ORDER BY source, ord").P("@id", id);
        using var r = cmd.ExecuteReader();
        var list = new List<(int, int?, string)>();
        var total = 0;
        while (r.Read() && total < maxChars)
        {
            var t = r.GetString(2);
            total += t.Length;
            list.Add((r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), t));
        }

        return list;
    });

    // ------------------------------------------------------------------ views

    public IReadOnlyList<(string Month, long Count)> TimelineMonths(QueryPlan plan) => Db.Read(c =>
    {
        var f = BuildFilter(plan with { Kinds = new HashSet<ItemKind> { ItemKind.Image, ItemKind.Video } }, includeFolders: false);
        using var cmd = c.Cmd($"""
            SELECT strftime('%Y-%m', COALESCE(i.taken, i.mtime) / 1000, 'unixepoch', 'localtime') AS m, COUNT(*)
            FROM items i WHERE {f.Where} AND i.st_thumb = 1
            GROUP BY m ORDER BY m DESC
            """);
        f.Apply(cmd);
        using var r = cmd.ExecuteReader();
        var list = new List<(string, long)>();
        while (r.Read())
        {
            list.Add((r.IsDBNull(0) ? "unknown" : r.GetString(0), r.GetInt64(1)));
        }

        return list;
    });

    public List<ItemRow> Recent(int limit, IReadOnlySet<ItemKind>? kinds = null) => Db.Read(c =>
    {
        var kindSql = kinds is { Count: > 0 }
            ? "i.kind IN (" + string.Join(',', kinds.Select(k => (int)k)) + ")"
            : $"i.kind IN ({(int)ItemKind.Document},{(int)ItemKind.Spreadsheet},{(int)ItemKind.Presentation},{(int)ItemKind.Image},{(int)ItemKind.Video})";
        using var cmd = c.Cmd($"SELECT {ItemColumns} FROM items i WHERE {kindSql} AND i.ext NOT IN ('log','tmp','ini','dat','nfo') AND i.root_id IN (SELECT id FROM roots WHERE enabled=1) ORDER BY i.mtime DESC LIMIT @n").P("@n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<ItemRow>();
        while (r.Read())
        {
            list.Add(ReadItemRow(r));
        }

        return list;
    });

    /// <summary>Photos taken on this month/day in earlier years.</summary>
    public List<ItemRow> OnThisDay(DateOnly today, int limit) => Db.Read(c =>
    {
        using var cmd = c.Cmd($"""
            SELECT {ItemColumns} FROM items i
            WHERE i.kind = {(int)ItemKind.Image} AND i.taken IS NOT NULL AND i.st_thumb = 1
              AND strftime('%m-%d', i.taken / 1000, 'unixepoch', 'localtime') = @md
              AND strftime('%Y', i.taken / 1000, 'unixepoch', 'localtime') <> @y
            ORDER BY i.taken DESC LIMIT @n
            """).P("@md", today.ToString("MM-dd", CultureInfo.InvariantCulture)).P("@y", today.Year.ToString(CultureInfo.InvariantCulture)).P("@n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<ItemRow>();
        while (r.Read())
        {
            list.Add(ReadItemRow(r));
        }

        return list;
    });

    public IReadOnlyList<(string Key, long Size, int Count, IReadOnlyList<long> Ids)> DuplicateGroups(int limit) => Db.Read(c =>
    {
        using var cmd = c.Cmd("""
            SELECT content_key, MAX(size), COUNT(*), group_concat(id) FROM items
            WHERE content_key IS NOT NULL AND is_dir = 0
            GROUP BY content_key HAVING COUNT(*) > 1
            ORDER BY MAX(size) * (COUNT(*) - 1) DESC LIMIT @n
            """).P("@n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<(string, long, int, IReadOnlyList<long>)>();
        while (r.Read())
        {
            var ids = r.GetString(3).Split(',').Select(s => long.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            list.Add((r.GetString(0), r.GetInt64(1), r.GetInt32(2), ids));
        }

        return list;
    });

    /// <summary>Images among <paramref name="ids"/> that mostly show text (screenshots, scans).</summary>
    public HashSet<long> TextHeavyImages(IEnumerable<long> ids, double threshold = 0.5) => Db.Read(c =>
    {
        var set = new HashSet<long>();
        foreach (var batch in ids.Chunk(500))
        {
            using var cmd = c.Cmd($"SELECT item_id FROM image_meta WHERE text_score > @t AND item_id IN ({string.Join(',', batch)})").P("@t", threshold);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                set.Add(r.GetInt64(0));
            }
        }

        return set;
    });

    public int CopiesOf(long itemId) => Db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT COUNT(*) FROM items WHERE content_key = (SELECT content_key FROM items WHERE id=@id) AND content_key IS NOT NULL").P("@id", itemId);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    });

    public CatalogStats Stats() => Db.Read(c =>
    {
        var byKind = new Dictionary<ItemKind, long>();
        long items = 0, folders = 0, bytes = 0;
        using (var cmd = c.Cmd("SELECT kind, COUNT(*), SUM(size) FROM items i WHERE i.root_id IN (SELECT id FROM roots WHERE enabled=1) GROUP BY kind"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var k = (ItemKind)r.GetInt32(0);
                var n = r.GetInt64(1);
                byKind[k] = n;
                if (k == ItemKind.Folder)
                {
                    folders += n;
                }
                else
                {
                    items += n;
                    bytes += r.IsDBNull(2) ? 0 : r.GetInt64(2);
                }
            }
        }

        var stages = new Dictionary<string, (long, long, long)>();
        foreach (var s in Enum.GetValues<Stage>())
        {
            var col = Column(s);
            using var cmd = c.Cmd($"SELECT SUM({col}=0), SUM({col}=1), SUM({col}=3) FROM items");
            using var r = cmd.ExecuteReader();
            r.Read();
            stages[s.ToString().ToLowerInvariant()] = (r.IsDBNull(0) ? 0 : r.GetInt64(0), r.IsDBNull(1) ? 0 : r.GetInt64(1), r.IsDBNull(2) ? 0 : r.GetInt64(2));
        }

        using var vi = c.Cmd("SELECT COUNT(*) FROM vec_image");
        using var vc = c.Cmd("SELECT COUNT(*) FROM vec_chunk");
        return new CatalogStats(items, folders, bytes, byKind, stages, (long)vi.ExecuteScalar()!, (long)vc.ExecuteScalar()!);
    });

    public IReadOnlyList<(long ItemId, string Name, string Stage, string Message, long AtMs)> RecentErrors(int limit) => Db.Read(c =>
    {
        using var cmd = c.Cmd("SELECT e.item_id, COALESCE(i.name, '?'), e.stage, e.message, e.at_ms FROM errors e LEFT JOIN items i ON i.id = e.item_id ORDER BY e.at_ms DESC LIMIT @n").P("@n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<(long, string, string, string, long)>();
        while (r.Read())
        {
            list.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4)));
        }

        return list;
    });
}

internal static class FilterExtensions
{
    public static Catalog.Filter With(this Catalog.Filter f, IEnumerable<(string, object)> ps)
    {
        f.Params.AddRange(ps);
        return f;
    }
}
