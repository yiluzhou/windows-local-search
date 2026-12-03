using LocalSearch.Core.Model;
using LocalSearch.Core.Text;
using Microsoft.Data.Sqlite;

namespace LocalSearch.Storage;

public enum Stage
{
    Thumb,
    Embed,
    Ocr,
    Text,
    TextVec,
    Caption,
}

public sealed partial class Catalog
{
    public static string Column(Stage s) => s switch
    {
        Stage.Thumb => "st_thumb",
        Stage.Embed => "st_embed",
        Stage.Ocr => "st_ocr",
        Stage.Text => "st_text",
        Stage.TextVec => "st_tvec",
        Stage.Caption => "st_caption",
        _ => throw new ArgumentOutOfRangeException(nameof(s)),
    };

    // ------------------------------------------------------------------ crawl

    public Task<long> BeginScanAsync(long rootId) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE roots SET scan_gen = scan_gen + 1 WHERE id=@id RETURNING scan_gen", tx).P("@id", rootId);
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    });

    private const string UpsertSql = """
        INSERT INTO items(root_id, path, dir, name, ext, kind, is_dir, size, mtime, ctime, seen_gen,
                          st_thumb, st_embed, st_ocr, st_text, st_tvec, st_caption)
        VALUES(@root, @path, @dir, @name, @ext, @kind, @isdir, @size, @mtime, @ctime, @gen,
               @s0, @s1, @s2, @s3, @s4, @s5)
        ON CONFLICT(path) DO UPDATE SET
            seen_gen = excluded.seen_gen,
            root_id  = excluded.root_id,
            name     = CASE WHEN items.name <> excluded.name THEN excluded.name ELSE items.name END,
            revision   = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN items.revision + 1 ELSE items.revision END,
            st_thumb   = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN excluded.st_thumb ELSE items.st_thumb END,
            st_embed   = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN excluded.st_embed ELSE items.st_embed END,
            st_ocr     = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN excluded.st_ocr ELSE items.st_ocr END,
            st_text    = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN excluded.st_text ELSE items.st_text END,
            st_tvec    = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN excluded.st_tvec ELSE items.st_tvec END,
            st_caption = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN excluded.st_caption ELSE items.st_caption END,
            content_key = CASE WHEN items.size <> excluded.size OR items.mtime <> excluded.mtime THEN NULL ELSE items.content_key END,
            size     = excluded.size,
            mtime    = excluded.mtime,
            ctime    = excluded.ctime
        """;

    /// <summary>Upserts a batch of discovered entries. Changed files get a new revision and pending stages.</summary>
    public Task UpsertEntriesAsync(long rootId, long gen, IReadOnlyList<DiscoveredEntry> entries, CancellationToken ct = default) =>
        Db.WriteAsync((c, tx) =>
        {
            using var cmd = c.Cmd(UpsertSql, tx);
            var ps = new[] { "@root", "@path", "@dir", "@name", "@ext", "@kind", "@isdir", "@size", "@mtime", "@ctime", "@gen", "@s0", "@s1", "@s2", "@s3", "@s4", "@s5" }
                .Select(n => cmd.Parameters.Add(n, SqliteType.Text)).ToArray();
            cmd.Prepare();
            foreach (var e in entries)
            {
                var kind = e.IsDir ? ItemKind.Folder : FileKinds.KindOf(e.Ext);
                var st = StagePolicy.Initial(kind, e.Ext, e.Size, e.IsDir);
                ps[0].Value = rootId;
                ps[1].Value = e.Path;
                ps[2].Value = e.Dir;
                ps[3].Value = e.Name;
                ps[4].Value = e.Ext;
                ps[5].Value = (int)kind;
                ps[6].Value = e.IsDir ? 1 : 0;
                ps[7].Value = e.Size;
                ps[8].Value = e.MtimeMs;
                ps[9].Value = e.CtimeMs;
                ps[10].Value = gen;
                ps[11].Value = st.Thumb;
                ps[12].Value = st.Embed;
                ps[13].Value = st.Ocr;
                ps[14].Value = st.Text;
                ps[15].Value = st.TextVec;
                ps[16].Value = st.Caption;
                cmd.ExecuteNonQuery();
            }
        }, ct);

    /// <summary>Removes items of a root not seen in the given scan generation. Returns the number removed.</summary>
    public Task<int> RemoveUnseenAsync(long rootId, long gen) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("DELETE FROM items WHERE root_id=@r AND seen_gen < @g", tx).P("@r", rootId).P("@g", gen);
        var n = cmd.ExecuteNonQuery();
        using var u = c.Cmd("UPDATE roots SET last_scan_ms=@t WHERE id=@r", tx).P("@t", NowMs).P("@r", rootId);
        u.ExecuteNonQuery();
        return n;
    });

    /// <summary>Removes a path and (if a folder) everything below it.</summary>
    public Task<int> RemovePathAsync(string path) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("DELETE FROM items WHERE path=@p OR path LIKE @prefix ESCAPE '\\'", tx)
            .P("@p", path).P("@prefix", EscapeLike(path.TrimEnd('\\') + "\\") + "%");
        return cmd.ExecuteNonQuery();
    });

    internal static string EscapeLike(string s) =>
        s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    // ------------------------------------------------------------------ stage work

    /// <summary>Next pending items for a stage in discovery order (≈ directory order, good for HDDs).</summary>
    public IReadOnlyList<StageWork> NextWork(Stage stage, int limit, long afterId = 0, ItemKind? kind = null) => Db.Read(c =>
    {
        var col = Column(stage);
        using var cmd = c.Cmd($"""
            SELECT id, path, ext, kind, size, revision, content_key FROM items
            WHERE {col} = 0 AND id > @after {(kind is null ? "" : "AND kind = @kind")}
              {(stage == Stage.TextVec ? "AND st_text <> 0 AND st_ocr <> 0 AND st_caption <> 0" : "")}
            ORDER BY id LIMIT @n
            """).P("@after", afterId).P("@n", limit);
        if (kind is not null)
        {
            cmd.P("@kind", (int)kind.Value);
        }

        using var r = cmd.ExecuteReader();
        var list = new List<StageWork>();
        while (r.Read())
        {
            list.Add(new StageWork(r.GetInt64(0), r.GetString(1), r.GetString(2), (ItemKind)r.GetInt32(3), r.GetInt64(4), r.GetInt64(5), r.GetNullableString(6)));
        }

        return list;
    });

    /// <summary>Images that still need a thumbnail, or an embedding when an embedder is available.</summary>
    public IReadOnlyList<StageWork> NextMediaWork(int limit, long afterId, bool includeEmbed) => Db.Read(c =>
    {
        using var cmd = c.Cmd($"""
            SELECT id, path, ext, kind, size, revision, content_key FROM items
            WHERE id > @after AND kind = {(int)ItemKind.Image} AND (st_thumb = 0 {(includeEmbed ? "OR st_embed = 0" : "")})
              AND st_embed <> 4 AND ext IN ({ImageExtList})
            ORDER BY id LIMIT @n
            """).P("@after", afterId).P("@n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<StageWork>();
        while (r.Read())
        {
            list.Add(new StageWork(r.GetInt64(0), r.GetString(1), r.GetString(2), (ItemKind)r.GetInt32(3), r.GetInt64(4), r.GetInt64(5), r.GetNullableString(6)));
        }

        return list;
    });

    private static readonly string ImageExtList = string.Join(',', FileKinds.ExtensionsWithHandler(ContentHandler.Image).Select(e => $"'{e}'"));

    /// <summary>Non-photo items needing an OS/PDF thumbnail (videos, documents, PSD...).</summary>
    public IReadOnlyList<StageWork> NextPreviewThumbWork(int limit, long afterId) => Db.Read(c =>
    {
        using var cmd = c.Cmd($"""
            SELECT id, path, ext, kind, size, revision, content_key FROM items
            WHERE id > @after AND st_thumb = 0 AND NOT (kind = {(int)ItemKind.Image} AND ext IN ({ImageExtList}))
            ORDER BY id LIMIT @n
            """).P("@after", afterId).P("@n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<StageWork>();
        while (r.Read())
        {
            list.Add(new StageWork(r.GetInt64(0), r.GetString(1), r.GetString(2), (ItemKind)r.GetInt32(3), r.GetInt64(4), r.GetInt64(5), r.GetNullableString(6)));
        }

        return list;
    });

    public Task<bool> SaveThumbStatusAsync(StageWork w, bool ok, int? width, int? height) => Db.WriteAsync((c, tx) =>
    {
        if (!RevisionMatches(c, tx, w.Id, w.Revision))
        {
            return false;
        }

        using var cmd = c.Cmd("UPDATE items SET st_thumb=@s, width=COALESCE(width, @w), height=COALESCE(height, @h) WHERE id=@id", tx)
            .P("@s", ok ? CatalogSchema.Done : CatalogSchema.NotApplicable).P("@w", width).P("@h", height).P("@id", w.Id);
        cmd.ExecuteNonQuery();
        return true;
    });

    public Task SetOcrPendingAsync(StageWork w) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE items SET st_ocr = 0 WHERE id=@id AND revision=@r", tx).P("@id", w.Id).P("@r", w.Revision);
        cmd.ExecuteNonQuery();
    });

    public Task SetContentKeyAsync(StageWork w, string key) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE items SET content_key=@k WHERE id=@id AND revision=@r", tx).P("@k", key).P("@id", w.Id).P("@r", w.Revision);
        cmd.ExecuteNonQuery();
    });

    public long CountPending(Stage stage) => Db.Read(c =>
    {
        using var cmd = c.Cmd($"SELECT COUNT(*) FROM items WHERE {Column(stage)} = 0");
        return (long)cmd.ExecuteScalar()!;
    });

    private static bool RevisionMatches(SqliteConnection c, SqliteTransaction tx, long id, long revision)
    {
        using var cmd = c.Cmd("SELECT revision FROM items WHERE id=@id", tx).P("@id", id);
        return cmd.ExecuteScalar() is long rev && rev == revision;
    }

    private static void SetStatus(SqliteConnection c, SqliteTransaction tx, long id, Stage stage, int status)
    {
        using var cmd = c.Cmd($"UPDATE items SET {Column(stage)} = @s WHERE id=@id", tx).P("@s", status).P("@id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Marks a stage result. Ignored if the item changed since the work was read.</summary>
    public Task<bool> CompleteAsync(StageWork w, Stage stage, int status, string? error = null) => Db.WriteAsync((c, tx) =>
    {
        if (!RevisionMatches(c, tx, w.Id, w.Revision))
        {
            return false;
        }

        SetStatus(c, tx, w.Id, stage, status);
        if (error is not null)
        {
            using var e = c.Cmd("INSERT OR REPLACE INTO errors(item_id, stage, message, at_ms) VALUES(@i, @s, @m, @t)", tx)
                .P("@i", w.Id).P("@s", stage.ToString()).P("@m", error.Length > 500 ? error[..500] : error).P("@t", NowMs);
            e.ExecuteNonQuery();
        }

        return true;
    });

    /// <summary>Stores everything the image (media) stage produced in one transaction.</summary>
    public Task<bool> SaveMediaAsync(StageWork w, ImageFacts facts, string? contentKey, bool thumbDone, float[]? embedding, string? model, bool wantsOcr, float? textScore) =>
        Db.WriteAsync((c, tx) =>
        {
            if (!RevisionMatches(c, tx, w.Id, w.Revision))
            {
                return false;
            }

            using (var u = c.Cmd("""
                UPDATE items SET width=@w, height=@h, taken=@taken, content_key=COALESCE(@ck, content_key),
                    st_thumb=@st, st_embed=CASE WHEN @emb THEN 1 ELSE st_embed END,
                    st_ocr=CASE WHEN @ocr THEN 0 ELSE st_ocr END
                WHERE id=@id
                """, tx).P("@w", facts.Width).P("@h", facts.Height).P("@taken", facts.TakenMs).P("@ck", contentKey)
                .P("@st", thumbDone ? CatalogSchema.Done : CatalogSchema.Failed).P("@emb", embedding is not null).P("@ocr", wantsOcr).P("@id", w.Id))
            {
                u.ExecuteNonQuery();
            }

            using (var m = c.Cmd("""
                INSERT INTO image_meta(item_id, camera, lens, lat, lon, orientation, text_score) VALUES(@i, @c, @l, @la, @lo, @o, @ts)
                ON CONFLICT(item_id) DO UPDATE SET camera=excluded.camera, lens=excluded.lens, lat=excluded.lat, lon=excluded.lon,
                    orientation=excluded.orientation, text_score=COALESCE(excluded.text_score, image_meta.text_score)
                """, tx).P("@i", w.Id).P("@c", facts.Camera).P("@l", facts.Lens).P("@la", facts.Latitude).P("@lo", facts.Longitude)
                .P("@o", facts.Orientation).P("@ts", textScore))
            {
                m.ExecuteNonQuery();
            }

            if (embedding is not null)
            {
                using var v = c.Cmd("INSERT OR REPLACE INTO vec_image(item_id, model, vec) VALUES(@i, @m, @v)", tx)
                    .P("@i", w.Id).P("@m", model).P("@v", VectorCodec.EncodeF32(embedding));
                v.ExecuteNonQuery();
            }

            return true;
        });

    /// <summary>Replaces an item's chunks for one source and indexes them for full-text search.</summary>
    public Task<IReadOnlyList<long>> SaveChunksAsync(StageWork w, Stage stage, ChunkSource source, IReadOnlyList<TextChunk> chunks, DocFacts? doc, int status) =>
        Db.WriteAsync<IReadOnlyList<long>>((c, tx) =>
        {
            if (!RevisionMatches(c, tx, w.Id, w.Revision))
            {
                return [];
            }

            using (var del = c.Cmd("DELETE FROM chunks WHERE item_id=@i AND source=@s", tx).P("@i", w.Id).P("@s", (int)source))
            {
                del.ExecuteNonQuery();
            }

            var ids = new List<long>(chunks.Count);
            using var ins = c.Cmd("INSERT INTO chunks(item_id, source, page, ord, text) VALUES(@i, @s, @p, @o, @t) RETURNING id", tx);
            var pi = ins.Parameters.Add("@i", SqliteType.Integer);
            var ps = ins.Parameters.Add("@s", SqliteType.Integer);
            var pp = ins.Parameters.Add("@p", SqliteType.Integer);
            var po = ins.Parameters.Add("@o", SqliteType.Integer);
            var pt = ins.Parameters.Add("@t", SqliteType.Text);
            using var fts = c.Cmd("INSERT INTO text_fts(rowid, body) VALUES(@id, @b)", tx);
            var fi = fts.Parameters.Add("@id", SqliteType.Integer);
            var fb = fts.Parameters.Add("@b", SqliteType.Text);
            foreach (var ch in chunks)
            {
                pi.Value = w.Id;
                ps.Value = (int)ch.Source;
                pp.Value = (object?)ch.Page ?? DBNull.Value;
                po.Value = ch.Ord;
                pt.Value = ch.Text;
                var id = (long)ins.ExecuteScalar()!;
                ids.Add(id);
                fi.Value = id;
                fb.Value = TextNormalizer.ForIndex(ch.Text);
                fts.ExecuteNonQuery();
            }

            if (doc is not null)
            {
                using var d = c.Cmd("""
                    INSERT INTO doc_meta(item_id, title, author, pages) VALUES(@i, @t, @a, @p)
                    ON CONFLICT(item_id) DO UPDATE SET title=excluded.title, author=excluded.author, pages=excluded.pages
                    """, tx).P("@i", w.Id).P("@t", doc.Title).P("@a", doc.Author).P("@p", doc.Pages);
                d.ExecuteNonQuery();
            }

            SetStatus(c, tx, w.Id, stage, status);
            // New text means the semantic vectors must be (re)computed.
            if (chunks.Count > 0 && source is ChunkSource.Body or ChunkSource.Ocr or ChunkSource.Caption)
            {
                using var t = c.Cmd("UPDATE items SET st_tvec = 0 WHERE id=@i AND st_tvec <> 2", tx).P("@i", w.Id);
                t.ExecuteNonQuery();
                if (source is ChunkSource.Ocr or ChunkSource.Caption)
                {
                    using var t2 = c.Cmd("UPDATE items SET st_tvec = 0 WHERE id=@i", tx).P("@i", w.Id);
                    t2.ExecuteNonQuery();
                }
            }

            return ids;
        });

    public IReadOnlyList<(long ChunkId, int Source, string Text)> GetChunksForVectors(long itemId, int maxChunks) => Db.Read(c =>
    {
        using var cmd = c.Cmd("""
            SELECT ch.id, ch.source, ch.text FROM chunks ch
            WHERE ch.item_id=@i AND NOT EXISTS (SELECT 1 FROM vec_chunk v WHERE v.chunk_id = ch.id)
            ORDER BY ch.source, ch.ord LIMIT @n
            """).P("@i", itemId).P("@n", maxChunks);
        using var r = cmd.ExecuteReader();
        var list = new List<(long, int, string)>();
        while (r.Read())
        {
            list.Add((r.GetInt64(0), r.GetInt32(1), r.GetString(2)));
        }

        return list;
    });

    public Task<bool> SaveChunkVectorsAsync(StageWork w, string model, IReadOnlyList<(long ChunkId, float[] Vec)> vectors) =>
        Db.WriteAsync((c, tx) =>
        {
            if (!RevisionMatches(c, tx, w.Id, w.Revision))
            {
                return false;
            }

            using var cmd = c.Cmd("INSERT OR REPLACE INTO vec_chunk(chunk_id, item_id, model, vec) VALUES(@c, @i, @m, @v)", tx);
            var pc = cmd.Parameters.Add("@c", SqliteType.Integer);
            var pi = cmd.Parameters.Add("@i", SqliteType.Integer);
            var pm = cmd.Parameters.Add("@m", SqliteType.Text);
            var pv = cmd.Parameters.Add("@v", SqliteType.Blob);
            foreach (var (chunkId, vec) in vectors)
            {
                pc.Value = chunkId;
                pi.Value = w.Id;
                pm.Value = model;
                pv.Value = VectorCodec.EncodeI8(vec);
                cmd.ExecuteNonQuery();
            }

            SetStatus(c, tx, w.Id, Stage.TextVec, CatalogSchema.Done);
            return true;
        });

    /// <summary>Copies vectors from an already-embedded duplicate (same content key) to avoid re-decoding.</summary>
    public float[]? FindEmbeddingByContentKey(string contentKey, string model) => Db.Read(c =>
    {
        using var cmd = c.Cmd("""
            SELECT v.vec FROM items i JOIN vec_image v ON v.item_id = i.id
            WHERE i.content_key = @k AND v.model = @m LIMIT 1
            """).P("@k", contentKey).P("@m", model);
        return cmd.ExecuteScalar() is byte[] blob ? VectorCodec.DecodeF32(blob) : null;
    });

    /// <summary>Resets a stage to pending for all eligible items (e.g. after a model was installed).</summary>
    public Task<int> ResetStageAsync(Stage stage, int fromStatus, int toStatus = CatalogSchema.Pending) => Db.WriteAsync((c, tx) =>
    {
        using var cmd = c.Cmd($"UPDATE items SET {Column(stage)} = @to WHERE {Column(stage)} = @from", tx).P("@to", toStatus).P("@from", fromStatus);
        return cmd.ExecuteNonQuery();
    });
}
