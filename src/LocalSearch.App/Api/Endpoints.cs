using System.Text.Json;
using LocalSearch.AI.Models;
using LocalSearch.App.Search;
using LocalSearch.App.Security;
using LocalSearch.App.Status;
using LocalSearch.Core;
using LocalSearch.Core.Imaging;
using LocalSearch.Core.Model;
using LocalSearch.Core.Text;
using LocalSearch.Indexing.Pipeline;
using LocalSearch.Platform.Windows.Imaging;
using LocalSearch.Platform.Windows.Shell;
using LocalSearch.Storage;
using Microsoft.AspNetCore.StaticFiles;

namespace LocalSearch.App.Api;

public static class Endpoints
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();
    private static readonly HashSet<string> BrowserImages = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "jpe", "jfif", "png", "gif", "webp", "bmp", "avif", "ico" };
    private static readonly HashSet<string> BrowserMedia = new(StringComparer.OrdinalIgnoreCase) { "mp4", "m4v", "webm", "mov", "mp3", "wav", "ogg", "m4a", "aac", "flac", "opus" };

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/health", (AppRuntime rt) => Results.Ok(new { status = "ok", version = rt.Version }));

        // Exchange a one-time token for a session cookie, then go to the app.
        app.MapGet("/auth", (string? t, string? next, SessionManager sessions, HttpContext ctx) =>
        {
            var session = sessions.Redeem(t);
            if (session is null)
            {
                return Results.Redirect("/?signin=expired");
            }

            ctx.Response.Cookies.Append(SessionManager.CookieName, session, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = false,
                Path = "/",
                IsEssential = true,
            });
            var target = next is { Length: > 0 and < 2048 } && next.StartsWith('/') && !next.StartsWith("//", StringComparison.Ordinal) && !next.StartsWith("/\\", StringComparison.Ordinal) ? next : "/";
            // Percent-encode non-ASCII (e.g. Chinese queries) for the Location header; stays same-origin.
            return Results.Redirect(new Uri(new Uri("http://localhost"), target).PathAndQuery);
        });

        var api = app.MapGroup("/api");
        api.MapGet("/session", (AppRuntime rt, SettingsStore settings) => Results.Ok(new { ok = true, version = rt.Version, dev = rt.IsDev, onboardingDone = settings.Current.OnboardingDone }));

        MapSearch(api);
        MapItems(api);
        MapRoots(api);
        MapIndex(api);
        MapModels(api);
        MapSettings(api);
        MapViews(api);
    }

    // ------------------------------------------------------------------ search

    private static void MapSearch(RouteGroupBuilder api)
    {
        api.MapGet("/search", async (HttpContext ctx, SearchService search, Catalog catalog, SettingsStore settings,
            string? q, string? kind, string? ext, string? date, string? folder, string? sort, string? drop, int? offset, int? limit, bool? refine) =>
        {
            var req = new SearchRequest(q, kind, ext, date, folder, sort, drop, offset ?? 0, limit ?? 60, refine ?? false);
            var result = await search.SearchAsync(req, ctx.RequestAborted).ConfigureAwait(false);
            if ((offset ?? 0) == 0 && settings.Current.SaveHistory && !string.IsNullOrWhiteSpace(q) && q.Trim().Length >= 2 && refine != true)
            {
                _ = catalog.AddHistoryAsync(q.Trim());
            }

            return Results.Ok(result);
        });

        api.MapGet("/interpret", (SearchService search, string? q) => Results.Ok(search.Interpret(new SearchRequest(q)).ToDto()));
        api.MapGet("/debug/timings", (SearchService search, AppRuntime rt) => rt.IsDev ? Results.Ok(search.LastTimings) : Results.NotFound());

        api.MapPost("/search/image", async (HttpRequest req, SearchService search, CancellationToken ct) =>
        {
            if (!req.HasFormContentType)
            {
                return Results.BadRequest();
            }

            var form = await req.ReadFormAsync(ct).ConfigureAwait(false);
            var file = form.Files.GetFile("image");
            if (file is null || file.Length is 0 or > 40 * 1024 * 1024)
            {
                return Results.BadRequest(new { error = "image_required" });
            }

            await using var s = file.OpenReadStream();
            return Results.Ok(await search.ByImageAsync(s, 120, ct).ConfigureAwait(false));
        }).DisableAntiforgery().WithMetadata(new RequestSizeLimitAttributeShim(41 * 1024 * 1024));
    }

    // ------------------------------------------------------------------ items

    private static void MapItems(RouteGroupBuilder api)
    {
        api.MapGet("/items/{id:long}", (long id, Catalog catalog) =>
        {
            var d = catalog.GetDetails(id);
            if (d is null)
            {
                return Results.NotFound();
            }

            var item = d.Item.ToDto(0, [], null);
            return Results.Ok(new
            {
                item,
                path = d.Item.Path,
                d.Camera,
                d.Lens,
                d.Latitude,
                d.Longitude,
                d.Title,
                d.Author,
                d.Pages,
                d.BodyPreview,
                d.OcrText,
                d.Caption,
                d.Favorite,
                copies = catalog.CopiesOf(id),
                exists = File.Exists(d.Item.Path) || Directory.Exists(d.Item.Path),
            });
        });

        api.MapGet("/items/{id:long}/thumb", (long id, ThumbStore thumbs, HttpContext ctx) =>
        {
            var data = thumbs.Get(id);
            if (data is null)
            {
                return Results.NotFound();
            }

            ctx.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.Bytes(data, "image/jpeg");
        });

        // Original file for in-app preview: only formats the browser renders safely.
        api.MapGet("/items/{id:long}/file", (long id, Catalog catalog, HttpContext ctx) =>
        {
            var row = catalog.GetItem(id);
            if (row is null || row.IsDir || !File.Exists(row.Path))
            {
                return Results.NotFound();
            }

            var isPdf = row.Ext == "pdf";
            if (!isPdf && !BrowserImages.Contains(row.Ext) && !BrowserMedia.Contains(row.Ext))
            {
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            }

            if (!ContentTypes.TryGetContentType(row.Name, out var type))
            {
                type = "application/octet-stream";
            }

            if (row.Ext == "mov")
            {
                type = "video/mp4"; // most .mov files are H.264 and play fine as mp4 in Chromium
            }

            ctx.Response.Headers.CacheControl = "private, max-age=300";
            ctx.Response.Headers.ContentSecurityPolicy = isPdf ? "sandbox allow-scripts" : "sandbox";
            ctx.Response.Headers.ContentDisposition = "inline";
            var stream = new FileStream(row.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous);
            return Results.Stream(stream, type, enableRangeProcessing: true);
        });

        // Large JPEG preview for formats the browser can't show (TIFF, HEIC, RAW...).
        api.MapGet("/items/{id:long}/preview", async (long id, int? size, Catalog catalog, IImageDecoder decoder, HttpContext ctx, CancellationToken ct) =>
        {
            var row = catalog.GetItem(id);
            if (row is null || row.Kind != ItemKind.Image || !File.Exists(row.Path) || row.Size > StagePolicy.MaxImageBytes)
            {
                return Results.NotFound();
            }

            await using var fs = new FileStream(row.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous);
            var img = await decoder.DecodeAsync(fs, new ImageDecodeRequest(ThumbnailMaxSide: Math.Clamp(size ?? 1920, 256, 4096), ModelInputSize: 0, JpegQuality: 0.9), ct).ConfigureAwait(false);
            ctx.Response.Headers.CacheControl = "private, max-age=300";
            return img.ThumbnailJpeg is null ? Results.NotFound() : Results.Bytes(img.ThumbnailJpeg, "image/jpeg");
        });

        // Extracted text for documents (with highlight spans for the current query terms).
        api.MapGet("/items/{id:long}/text", (long id, string? q, Catalog catalog, SearchService search) =>
        {
            var parts = catalog.GetAllText(id, 400_000);
            var plan = search.Interpret(new SearchRequest(q));
            var needles = plan.Terms.Concat(plan.Phrases).ToList();
            var blocks = parts.Select(p =>
            {
                var hl = needles.Count == 0 ? [] : FindAll(p.Text, needles);
                return new { source = p.Source switch { 1 => "ocr", 2 => "caption", 3 => "title", _ => "text" }, page = p.Page, text = p.Text, highlights = hl };
            }).ToList();
            return Results.Ok(new { blocks, truncated = parts.Sum(p => p.Text.Length) >= 400_000 });
        });

        api.MapGet("/items/{id:long}/similar", (long id, int? limit, SearchService search) => Results.Ok(search.Similar(id, Math.Clamp(limit ?? 80, 1, 200))));

        api.MapPost("/items/{id:long}/open", (long id, Catalog catalog) =>
            catalog.GetItem(id) is { } row && NativeActions.Open(row.Path) ? Results.Ok() : Results.NotFound());

        api.MapPost("/items/{id:long}/reveal", (long id, Catalog catalog) =>
            catalog.GetItem(id) is { } row && NativeActions.Reveal(row.Path) ? Results.Ok() : Results.NotFound());

        api.MapGet("/items/{id:long}/path", (long id, Catalog catalog) =>
            catalog.GetItem(id) is { } row ? Results.Ok(new { path = row.Path }) : Results.NotFound());

        api.MapPost("/items/{id:long}/favorite", async (long id, FavoriteBody body, Catalog catalog) =>
        {
            if (catalog.GetItem(id) is not { } row)
            {
                return Results.NotFound();
            }

            await catalog.SetFavoriteAsync(row.Path, body.On).ConfigureAwait(false);
            return Results.Ok(new { favorite = body.On });
        });
    }

    private static List<SpanDto> FindAll(string text, List<string> needles)
    {
        var folded = TextNormalizer.Fold(text);
        if (folded.Length != text.Length)
        {
            folded = text.ToLowerInvariant();
        }

        var spans = new List<SpanDto>();
        foreach (var n in needles.Select(TextNormalizer.Fold).Where(n => n.Length > 0))
        {
            var i = 0;
            while ((i = folded.IndexOf(n, i, StringComparison.Ordinal)) >= 0 && spans.Count < 500)
            {
                spans.Add(new SpanDto(i, n.Length));
                i += n.Length;
            }
        }

        return spans.OrderBy(s => s.Start).ToList();
    }

    // ------------------------------------------------------------------ roots

    private static void MapRoots(RouteGroupBuilder api)
    {
        api.MapGet("/roots", (StatusService status) => Results.Ok(status.Roots()));

        api.MapGet("/roots/suggestions", (Catalog catalog) =>
        {
            var existing = catalog.GetRoots().Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var list = KnownFolders.All().Select(k => new { k.Key, k.Label, path = k.Path, exists = Directory.Exists(k.Path), added = existing.Contains(k.Path) }).ToList();
            return Results.Ok(list);
        });

        api.MapPost("/roots/known", async (KnownBody body, Catalog catalog, Indexer indexer) =>
        {
            var k = KnownFolders.All().FirstOrDefault(x => x.Key == body.Key);
            if (k is null || !Directory.Exists(k.Path))
            {
                return Results.NotFound();
            }

            var id = await catalog.AddRootAsync(k.Path, k.Label).ConfigureAwait(false);
            indexer.RequestScan(id);
            return Results.Ok(new { id });
        });

        // Native folder picker: the path comes from the OS dialog, never from the browser.
        api.MapPost("/roots/pick", async (Catalog catalog, Indexer indexer, MainWindowHandle window) =>
        {
            var path = await NativeActions.PickFolderAsync("Choose a folder for Local Search", window.Handle).ConfigureAwait(false);
            if (path is null)
            {
                return Results.Ok(new { cancelled = true });
            }

            var id = await catalog.AddRootAsync(path, LabelFor(path)).ConfigureAwait(false);
            indexer.RequestScan(id);
            return Results.Ok(new { id, path });
        });

        // Dev/test only: add a root by path (used by automated tests; disabled in normal runs).
        api.MapPost("/roots", async (PathBody body, Catalog catalog, Indexer indexer, AppRuntime rt) =>
        {
            if (!rt.IsDev)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (string.IsNullOrWhiteSpace(body.Path) || !Directory.Exists(body.Path))
            {
                return Results.BadRequest(new { error = "folder_not_found" });
            }

            var full = Path.GetFullPath(body.Path);
            var id = await catalog.AddRootAsync(full, LabelFor(full)).ConfigureAwait(false);
            indexer.RequestScan(id);
            return Results.Ok(new { id });
        });

        api.MapDelete("/roots/{id:long}", async (long id, Catalog catalog, Indexer indexer, SearchService search) =>
        {
            await catalog.RemoveRootAsync(id).ConfigureAwait(false);
            indexer.RefreshWatchers();
            search.InvalidateCache();
            return Results.Ok();
        });

        api.MapPatch("/roots/{id:long}", async (long id, RootPatch body, Catalog catalog, Indexer indexer, SearchService search) =>
        {
            if (catalog.GetRoot(id) is null)
            {
                return Results.NotFound();
            }

            if (body.Enabled is { } enabled)
            {
                await catalog.SetRootEnabledAsync(id, enabled).ConfigureAwait(false);
            }

            if (body.Excludes is { } excludes)
            {
                await catalog.SetRootExcludesAsync(id, excludes.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Take(200).ToList()).ConfigureAwait(false);
            }

            search.InvalidateCache();
            indexer.RequestScan(id);
            return Results.Ok();
        });
    }

    private static string LabelFor(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    // ------------------------------------------------------------------ indexing control

    private static void MapIndex(RouteGroupBuilder api)
    {
        api.MapGet("/status", (StatusService status) => Results.Ok(status.Snapshot()));

        api.MapGet("/errors", (Catalog catalog) => Results.Ok(catalog.RecentErrors(100).Select(e => new { e.ItemId, e.Name, e.Stage, e.Message, at = e.AtMs })));

        api.MapPost("/index/pause", (Indexer indexer) =>
        {
            indexer.Pause();
            return Results.Ok();
        });

        api.MapPost("/index/resume", (Indexer indexer) =>
        {
            indexer.Resume();
            return Results.Ok();
        });

        api.MapPost("/index/rescan", (Indexer indexer) =>
        {
            indexer.RequestScan();
            return Results.Ok();
        });

        api.MapPost("/index/retry-failed", async (Catalog catalog, Indexer indexer) =>
        {
            foreach (var stage in Enum.GetValues<Stage>())
            {
                await catalog.ResetStageAsync(stage, CatalogSchema.Failed).ConfigureAwait(false);
            }

            indexer.Poke();
            return Results.Ok();
        });

        // Server-sent events: status snapshots whenever something changes (at most ~1/s).
        api.MapGet("/events", async (HttpContext ctx, StatusService status, Indexer indexer, ModelManager models, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-store";
            var changed = 1;
            void OnChange() => Interlocked.Exchange(ref changed, 1);
            void OnModel(string _) => Interlocked.Exchange(ref changed, 1);
            indexer.Changed += OnChange;
            models.Changed += OnModel;
            try
            {
                var lastSent = DateTimeOffset.MinValue;
                while (!ct.IsCancellationRequested)
                {
                    if (Interlocked.Exchange(ref changed, 0) == 1 || DateTimeOffset.UtcNow - lastSent > TimeSpan.FromSeconds(10))
                    {
                        var json = JsonSerializer.Serialize(status.Snapshot(), JsonOptions.Web);
                        await ctx.Response.WriteAsync($"event: status\ndata: {json}\n\n", ct).ConfigureAwait(false);
                        await ctx.Response.Body.FlushAsync(ct).ConfigureAwait(false);
                        lastSent = DateTimeOffset.UtcNow;
                    }

                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                indexer.Changed -= OnChange;
                models.Changed -= OnModel;
            }
        });
    }

    // ------------------------------------------------------------------ models

    private static void MapModels(RouteGroupBuilder api)
    {
        api.MapGet("/models", (ModelManager models) => Results.Ok(models.StatusAll().Select(StatusService.ToDto)));

        api.MapPost("/models/{id}/download", (string id, ModelManager models) =>
        {
            if (ModelCatalog.Find(id) is not { } pack)
            {
                return Results.NotFound();
            }

            models.StartDownload(pack);
            return Results.Ok();
        });

        api.MapPost("/models/{id}/cancel", (string id, ModelManager models) =>
        {
            models.Cancel(id);
            return Results.Ok();
        });

        api.MapDelete("/models/{id}", (string id, ModelManager models) =>
        {
            if (ModelCatalog.Find(id) is not { } pack)
            {
                return Results.NotFound();
            }

            models.Remove(pack);
            return Results.Ok();
        });
    }

    // ------------------------------------------------------------------ settings

    private static void MapSettings(RouteGroupBuilder api)
    {
        api.MapGet("/settings", (SettingsStore settings) => Results.Ok(settings.Current));

        api.MapPut("/settings", async (AppSettings body, SettingsStore settings) =>
        {
            var next = await settings.UpdateAsync(_ => body with
            {
                Hotkey = string.IsNullOrWhiteSpace(body.Hotkey) || body.Hotkey.Length > 40 ? "Ctrl+Alt+Space" : body.Hotkey,
                Language = body.Language is "auto" or "en" or "zh" ? body.Language : "auto",
            }).ConfigureAwait(false);
            return Results.Ok(next);
        });

        api.MapPost("/update/apply", (Hosting.Updater updater) =>
        {
            if (updater.ReadyVersion is null)
            {
                return Results.NotFound();
            }

            updater.ApplyAndRestart();
            return Results.Ok();
        });

        api.MapDelete("/history", async (Catalog catalog) =>
        {
            await catalog.ClearHistoryAsync().ConfigureAwait(false);
            return Results.Ok();
        });
    }

    // ------------------------------------------------------------------ views

    private static void MapViews(RouteGroupBuilder api)
    {
        api.MapGet("/home", (Catalog catalog, SettingsStore settings) =>
        {
            var recent = catalog.Recent(24).Select(r => r.ToDto(0, [], null));
            var onThisDay = catalog.OnThisDay(DateOnly.FromDateTime(DateTime.Now), 18).Select(r => r.ToDto(0, [], null));
            var history = settings.Current.SaveHistory ? catalog.GetHistory(12) : [];
            return Results.Ok(new { recent, onThisDay, history });
        });

        api.MapGet("/photos", (Catalog catalog, int? offset, int? limit, string? kind) =>
        {
            var plan = new Core.Query.QueryPlan
            {
                Raw = string.Empty,
                Kinds = kind == "video" ? new HashSet<ItemKind> { ItemKind.Video } : new HashSet<ItemKind> { ItemKind.Image },
            };
            var rows = catalog.Browse(plan, Core.Query.SortOrder.Newest, Math.Max(0, offset ?? 0), Math.Clamp(limit ?? 200, 1, 500), requireThumb: true)
                .Select(r => r.ToDto(0, [], null)).ToList();
            return Results.Ok(new { items = rows, total = catalog.CountFiltered(plan, requireThumb: true) });
        });

        api.MapGet("/photos/months", (Catalog catalog) =>
        {
            var plan = new Core.Query.QueryPlan { Raw = string.Empty };
            return Results.Ok(catalog.TimelineMonths(plan).Select(m => new { month = m.Month, count = m.Count }));
        });

        api.MapGet("/duplicates", (Catalog catalog) =>
        {
            var groups = catalog.DuplicateGroups(200);
            var rows = catalog.GetItems(groups.SelectMany(g => g.Ids));
            return Results.Ok(groups.Select(g => new
            {
                key = g.Key,
                size = g.Size,
                count = g.Count,
                wasted = g.Size * (g.Count - 1),
                items = g.Ids.Where(rows.ContainsKey).Select(id => rows[id].ToDto(0, [], null)),
            }));
        });
    }

    public sealed record FavoriteBody(bool On);

    public sealed record KnownBody(string Key);

    public sealed record PathBody(string Path);

    public sealed record RootPatch(bool? Enabled, IReadOnlyList<string>? Excludes);
}

public static class JsonOptions
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}

/// <summary>Native window handle (for parenting dialogs); zero when running headless.</summary>
public sealed class MainWindowHandle
{
    public IntPtr Handle { get; set; }
}

public sealed record KnownFolder(string Key, string Label, string Path);

public static class KnownFolders
{
    public static IReadOnlyList<KnownFolder> All()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return
        [
            new KnownFolder("pictures", "Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            new KnownFolder("documents", "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            new KnownFolder("desktop", "Desktop", Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
            new KnownFolder("downloads", "Downloads", Path.Combine(home, "Downloads")),
            new KnownFolder("videos", "Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            new KnownFolder("onedrive", "OneDrive", Environment.GetEnvironmentVariable("OneDrive") ?? Path.Combine(home, "OneDrive")),
        ];
    }
}

/// <summary>Per-endpoint body size limit (minimal APIs).</summary>
public sealed class RequestSizeLimitAttributeShim(long bytes) : Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata
{
    public long? MaxRequestBodySize { get; } = bytes;
}
