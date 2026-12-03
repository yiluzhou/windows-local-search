using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace LocalSearch.AI.Models;

public enum ModelState
{
    NotInstalled,
    Downloading,
    Installed,
    Failed,
}

public sealed record ModelStatus(ModelPack Pack, ModelState State, long DownloadedBytes, string? Error);

/// <summary>
/// Installs model packs into <c>{dataDir}/models/{id}</c>: downloads only on explicit request,
/// streams to a temp file while hashing, verifies SHA-256, then moves into place atomically.
/// A folder containing the right files can also be imported for offline installs.
/// </summary>
public sealed class ModelManager : IDisposable
{
    private readonly string _root;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (ModelState State, long Bytes, string? Error, CancellationTokenSource? Cts)> _live = new();

    public ModelManager(string modelsDir, HttpClient? http = null)
    {
        _root = modelsDir;
        Directory.CreateDirectory(_root);
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WindowsLocalSearch/0.1");
    }

    public event Action<string>? Changed;

    public string DirectoryFor(string id) => Path.Combine(_root, id);

    public bool IsInstalled(ModelPack pack) =>
        pack.Files.All(f => new FileInfo(Path.Combine(DirectoryFor(pack.Id), f.Name)) is { Exists: true } fi && fi.Length == f.Size);

    public ModelStatus Status(ModelPack pack)
    {
        if (_live.TryGetValue(pack.Id, out var live) && live.State is ModelState.Downloading or ModelState.Failed)
        {
            return new ModelStatus(pack, live.State, live.Bytes, live.Error);
        }

        return new ModelStatus(pack, IsInstalled(pack) ? ModelState.Installed : ModelState.NotInstalled, IsInstalled(pack) ? pack.TotalBytes : 0, null);
    }

    public IReadOnlyList<ModelStatus> StatusAll() => ModelCatalog.All.Select(Status).ToList();

    /// <summary>Starts a background download (no-op if installed or already downloading).</summary>
    public void StartDownload(ModelPack pack)
    {
        if (IsInstalled(pack) || (_live.TryGetValue(pack.Id, out var s) && s.State == ModelState.Downloading))
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _live[pack.Id] = (ModelState.Downloading, 0, null, cts);
        Changed?.Invoke(pack.Id);
        _ = Task.Run(async () =>
        {
            try
            {
                await DownloadAsync(pack, cts.Token).ConfigureAwait(false);
                _live.TryRemove(pack.Id, out _);
            }
            catch (Exception ex)
            {
                _live[pack.Id] = (ModelState.Failed, 0, ex is OperationCanceledException ? "Cancelled" : ex.Message, null);
            }
            finally
            {
                cts.Dispose();
                Changed?.Invoke(pack.Id);
            }
        });
    }

    public void Cancel(string id)
    {
        if (_live.TryGetValue(id, out var s))
        {
            s.Cts?.Cancel();
        }
    }

    public void Remove(ModelPack pack)
    {
        Cancel(pack.Id);
        var dir = DirectoryFor(pack.Id);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }

        _live.TryRemove(pack.Id, out _);
        Changed?.Invoke(pack.Id);
    }

    private async Task DownloadAsync(ModelPack pack, CancellationToken ct)
    {
        var dir = DirectoryFor(pack.Id);
        Directory.CreateDirectory(dir);
        long doneBytes = 0;
        foreach (var file in pack.Files)
        {
            var target = Path.Combine(dir, file.Name);
            if (new FileInfo(target) is { Exists: true } existing && existing.Length == file.Size)
            {
                doneBytes += file.Size;
                continue;
            }

            var temp = target + ".partial";
            using (var response = await _http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 20];
                int read;
                var lastReport = DateTime.UtcNow;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    doneBytes += read;
                    if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(500))
                    {
                        lastReport = DateTime.UtcNow;
                        _live[pack.Id] = (ModelState.Downloading, doneBytes, null, _live.TryGetValue(pack.Id, out var cur) ? cur.Cts : null);
                        Changed?.Invoke(pack.Id);
                    }
                }

                var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{file.Name}: checksum mismatch.");
                }
            }

            File.Move(temp, target, overwrite: true);
        }
    }

    /// <summary>Imports a pack from a local folder (offline install). Verifies every file's SHA-256.</summary>
    public async Task ImportAsync(ModelPack pack, string sourceDir, CancellationToken ct)
    {
        var dir = DirectoryFor(pack.Id);
        Directory.CreateDirectory(dir);
        foreach (var file in pack.Files)
        {
            var src = Path.Combine(sourceDir, file.Name);
            if (!File.Exists(src))
            {
                src = Directory.EnumerateFiles(sourceDir, file.Name, SearchOption.AllDirectories).FirstOrDefault()
                    ?? throw new FileNotFoundException($"{file.Name} not found in {sourceDir}.");
            }

            await using (var fs = File.OpenRead(src))
            {
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{file.Name}: checksum mismatch.");
                }
            }

            File.Copy(src, Path.Combine(dir, file.Name), overwrite: true);
        }

        Changed?.Invoke(pack.Id);
    }

    public void Dispose() => _http.Dispose();
}
