namespace LocalSearch.Storage;

/// <summary>
/// Versioned schema for catalog.db. Migrations are append-only once released.
/// Stage status columns (st_*): 0 = pending, 1 = done, 2 = not applicable, 3 = failed, 4 = skipped (limits).
/// </summary>
public static class CatalogSchema
{
    public const int Pending = 0;
    public const int Done = 1;
    public const int NotApplicable = 2;
    public const int Failed = 3;
    public const int Skipped = 4;

    public static readonly IReadOnlyList<Migration> All =
    [
        new Migration(1, "initial", """
            CREATE TABLE settings(
                key   TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE TABLE roots(
                id            INTEGER PRIMARY KEY,
                path          TEXT NOT NULL COLLATE NOCASE UNIQUE,
                label         TEXT NOT NULL,
                enabled       INTEGER NOT NULL DEFAULT 1,
                added_ms      INTEGER NOT NULL,
                last_scan_ms  INTEGER,
                scan_gen      INTEGER NOT NULL DEFAULT 0,
                excludes      TEXT NOT NULL DEFAULT '[]'
            );

            CREATE TABLE items(
                id          INTEGER PRIMARY KEY,
                root_id     INTEGER NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
                path        TEXT NOT NULL COLLATE NOCASE UNIQUE,
                dir         TEXT NOT NULL COLLATE NOCASE,
                name        TEXT NOT NULL,
                ext         TEXT NOT NULL,
                kind        INTEGER NOT NULL,
                is_dir      INTEGER NOT NULL DEFAULT 0,
                size        INTEGER NOT NULL DEFAULT 0,
                mtime       INTEGER NOT NULL DEFAULT 0,
                ctime       INTEGER NOT NULL DEFAULT 0,
                taken       INTEGER,
                width       INTEGER,
                height      INTEGER,
                content_key TEXT,
                revision    INTEGER NOT NULL DEFAULT 1,
                seen_gen    INTEGER NOT NULL DEFAULT 0,
                st_thumb    INTEGER NOT NULL DEFAULT 2,
                st_embed    INTEGER NOT NULL DEFAULT 2,
                st_ocr      INTEGER NOT NULL DEFAULT 2,
                st_text     INTEGER NOT NULL DEFAULT 2,
                st_tvec     INTEGER NOT NULL DEFAULT 2,
                st_caption  INTEGER NOT NULL DEFAULT 2
            );
            CREATE INDEX ix_items_dir ON items(dir);
            CREATE INDEX ix_items_root ON items(root_id, seen_gen);
            CREATE INDEX ix_items_kind_mtime ON items(kind, mtime DESC);
            CREATE INDEX ix_items_kind_taken ON items(kind, taken DESC);
            CREATE INDEX ix_items_content_key ON items(content_key) WHERE content_key IS NOT NULL;
            CREATE INDEX ix_items_st_thumb ON items(st_thumb) WHERE st_thumb = 0;
            CREATE INDEX ix_items_st_embed ON items(st_embed) WHERE st_embed = 0;
            CREATE INDEX ix_items_st_ocr ON items(st_ocr) WHERE st_ocr = 0;
            CREATE INDEX ix_items_st_text ON items(st_text) WHERE st_text = 0;
            CREATE INDEX ix_items_st_tvec ON items(st_tvec) WHERE st_tvec = 0;
            CREATE INDEX ix_items_st_caption ON items(st_caption) WHERE st_caption = 0;

            -- Name/path search: trigram gives substring matching in any language.
            CREATE VIRTUAL TABLE names_fts USING fts5(name, dir, content='items', content_rowid='id', tokenize='trigram remove_diacritics 1');
            CREATE TRIGGER items_ai AFTER INSERT ON items BEGIN
                INSERT INTO names_fts(rowid, name, dir) VALUES (new.id, new.name, new.dir);
            END;
            CREATE TRIGGER items_ad AFTER DELETE ON items BEGIN
                INSERT INTO names_fts(names_fts, rowid, name, dir) VALUES('delete', old.id, old.name, old.dir);
                DELETE FROM chunks WHERE item_id = old.id;
                DELETE FROM image_meta WHERE item_id = old.id;
                DELETE FROM doc_meta WHERE item_id = old.id;
                DELETE FROM vec_image WHERE item_id = old.id;
            END;
            CREATE TRIGGER items_au AFTER UPDATE OF name, dir ON items BEGIN
                INSERT INTO names_fts(names_fts, rowid, name, dir) VALUES('delete', old.id, old.name, old.dir);
                INSERT INTO names_fts(rowid, name, dir) VALUES (new.id, new.name, new.dir);
            END;

            CREATE TABLE image_meta(
                item_id     INTEGER PRIMARY KEY,
                camera      TEXT,
                lens        TEXT,
                lat         REAL,
                lon         REAL,
                orientation INTEGER,
                text_score  REAL
            );

            CREATE TABLE doc_meta(
                item_id INTEGER PRIMARY KEY,
                title   TEXT,
                author  TEXT,
                pages   INTEGER
            );

            -- Extracted text, OCR and captions; source: 0 body, 1 ocr, 2 caption, 3 title/metadata.
            CREATE TABLE chunks(
                id      INTEGER PRIMARY KEY,
                item_id INTEGER NOT NULL,
                source  INTEGER NOT NULL,
                page    INTEGER,
                ord     INTEGER NOT NULL,
                text    TEXT NOT NULL
            );
            CREATE INDEX ix_chunks_item ON chunks(item_id, source, ord);
            CREATE VIRTUAL TABLE text_fts USING fts5(body, content='', contentless_delete=1, tokenize='unicode61 remove_diacritics 2');
            CREATE TRIGGER chunks_ad AFTER DELETE ON chunks BEGIN
                DELETE FROM text_fts WHERE rowid = old.id;
                DELETE FROM vec_chunk WHERE chunk_id = old.id;
            END;

            -- Embeddings (format: little-endian float32[] for images, int8[] + float32 scale for chunks).
            CREATE TABLE vec_image(
                item_id INTEGER PRIMARY KEY,
                model   TEXT NOT NULL,
                vec     BLOB NOT NULL
            );
            CREATE TABLE vec_chunk(
                chunk_id INTEGER PRIMARY KEY,
                item_id  INTEGER NOT NULL,
                model    TEXT NOT NULL,
                vec      BLOB NOT NULL
            );
            CREATE INDEX ix_vec_chunk_item ON vec_chunk(item_id);

            CREATE TABLE errors(
                item_id INTEGER NOT NULL,
                stage   TEXT NOT NULL,
                message TEXT NOT NULL,
                at_ms   INTEGER NOT NULL,
                PRIMARY KEY(item_id, stage)
            );

            -- User-authored data (kept across index rebuilds).
            CREATE TABLE user_favorites(
                path     TEXT PRIMARY KEY COLLATE NOCASE,
                added_ms INTEGER NOT NULL
            );
            CREATE TABLE user_history(
                id    INTEGER PRIMARY KEY,
                query TEXT NOT NULL,
                at_ms INTEGER NOT NULL
            );
            """),
    ];

    public static readonly IReadOnlyList<Migration> Thumbs =
    [
        new Migration(1, "thumbs", """
            CREATE TABLE thumbs(
                item_id INTEGER PRIMARY KEY,
                w       INTEGER NOT NULL,
                h       INTEGER NOT NULL,
                data    BLOB NOT NULL
            );
            """),
    ];
}
