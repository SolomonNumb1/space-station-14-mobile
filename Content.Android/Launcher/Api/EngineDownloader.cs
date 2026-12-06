using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Content.Android.Launcher.Storage;
using Content.Android.Launcher.Utility;

namespace Content.Android.Launcher.Api;

public enum EngineResolveStatus
{
    Available,
    NotFound,
    NetworkError
}

public sealed record EngineResolveResult(
    EngineResolveStatus Status,
    string RequestedVersion,
    string? PackageId = null,
    string? ErrorMessage = null);

public sealed class EngineDownloader
{
    private sealed record RemoteEngineEntry(string FileName, string? Sha256, long Size, string? Url);

    private readonly HttpClient _http;
    private Dictionary<string, RemoteEngineEntry>? _manifestCache;
    private string? _manifestCacheUrl;
    private DateTimeOffset _manifestCacheTime;

    public EngineDownloader()
    {
        var handler = new global::Xamarin.Android.Net.AndroidMessageHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SS14.Android/1.5.1");
    }

    public static string GetEngineCacheDir(string? filesDir)
    {
        var dir = DownloadCacheStorage.EngineDirectory(global::Android.App.Application.Context, filesDir);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public async Task<EngineResolveResult> ResolveOrDownloadAsync(
        string? filesDir,
        string? engineVersion,
        string? forkId,
        string? releaseBaseUrl,
        Action<int, int, string>? progress,
        CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(engineVersion))
            return new EngineResolveResult(EngineResolveStatus.Available, "", null);

        if (MainActivity.IsBundledEngineCompatible(engineVersion))
            return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, engineVersion);

        var candidates = BuildCandidates(engineVersion, forkId);
        if (candidates.Count == 0)
            return new EngineResolveResult(EngineResolveStatus.NotFound, engineVersion);

        var baseUrl = (string.IsNullOrWhiteSpace(releaseBaseUrl)
            ? LauncherData.DefaultEngineReleaseBaseUrl
            : releaseBaseUrl).TrimEnd('/');

        try
        {
            progress?.Invoke(0, 0, $"Checking engine {engineVersion}...");
            var manifest = await TryFetchManifestAsync(baseUrl, cancel).ConfigureAwait(false);
            if (manifest != null)
            {
                foreach (var candidate in candidates)
                {
                    if (!manifest.TryGetValue(candidate, out var entry))
                        continue;

                    if (await IsCachedZipMatchingShaAsync(filesDir, candidate, entry.Sha256, cancel).ConfigureAwait(false))
                        return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, candidate);

                    var downloadUrl = string.IsNullOrWhiteSpace(entry.Url)
                        ? $"{baseUrl}/{entry.FileName}"
                        : entry.Url;
                    await DownloadPackageAsync(filesDir, candidate, downloadUrl, entry.Sha256, progress, cancel).ConfigureAwait(false);
                    return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, candidate);
                }

                if (MainActivity.IsEngineAvailableLocally(filesDir, engineVersion, forkId, out var localFallbackId))
                    return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, localFallbackId);

                return new EngineResolveResult(EngineResolveStatus.NotFound, engineVersion);
            }

            if (MainActivity.IsEngineAvailableLocally(filesDir, engineVersion, forkId, out var localId))
                return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, localId);

            foreach (var candidate in candidates)
            {
                var fileName = $"Robust.Android.{candidate}.zip";
                var url = $"{baseUrl}/{Uri.EscapeDataString(fileName)}";
                if (await RemoteAssetExistsAsync(url, cancel).ConfigureAwait(false))
                {
                    await DownloadPackageAsync(filesDir, candidate, url, null, progress, cancel).ConfigureAwait(false);
                    return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, candidate);
                }
            }

            return new EngineResolveResult(EngineResolveStatus.NotFound, engineVersion);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            if (MainActivity.IsEngineAvailableLocally(filesDir, engineVersion, forkId, out var localId))
                return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, localId);

            global::Android.Util.Log.Warn("SS14Launcher", $"Engine asset not found (404) for '{engineVersion}'.");
            return new EngineResolveResult(EngineResolveStatus.NotFound, engineVersion);
        }
        catch (Exception ex)
        {
            if (MainActivity.IsEngineAvailableLocally(filesDir, engineVersion, forkId, out var localId))
            {
                global::Android.Util.Log.Warn("SS14Launcher", $"Engine manifest check failed ({ex.Message}); using cached '{localId}'.");
                return new EngineResolveResult(EngineResolveStatus.Available, engineVersion, localId);
            }

            global::Android.Util.Log.Warn("SS14Launcher", $"Engine resolve failed for '{engineVersion}': {ex.Message}");
            return new EngineResolveResult(EngineResolveStatus.NetworkError, engineVersion, null, ex.Message);
        }
    }

    private static async Task<bool> IsCachedZipMatchingShaAsync(
        string? filesDir,
        string packageId,
        string? expectedSha256,
        CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return false;

        var cacheDir = GetEngineCacheDir(filesDir);
        var path = Path.Combine(cacheDir, $"Robust.Android.{packageId}.zip");
        if (!File.Exists(path))
            return false;

        try
        {
            await using var stream = File.OpenRead(path);
            var actualSha = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel).ConfigureAwait(false));
            if (!string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                return false;

            DownloadCacheStorage.SaveEngineChecksum(global::Android.App.Application.Context, path, actualSha, filesDir);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> BuildCandidates(string engineVersion, string? forkId)
    {
        var list = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(forkId))
        {
            var forkPkg = $"{engineVersion}.{forkId}";
            if (MainActivity.IsEnginePackageId(forkPkg))
                list.Add(forkPkg);
        }

        if (MainActivity.IsEnginePackageId(engineVersion))
            list.Add(engineVersion);

        return list;
    }

    private async Task<Dictionary<string, RemoteEngineEntry>?> TryFetchManifestAsync(string baseUrl, CancellationToken cancel)
    {
        var manifestUrl = $"{baseUrl}/engines.json";
        if (_manifestCache != null &&
            string.Equals(_manifestCacheUrl, manifestUrl, StringComparison.Ordinal) &&
            DateTimeOffset.UtcNow - _manifestCacheTime < TimeSpan.FromMinutes(10))
        {
            return _manifestCache;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, manifestUrl);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(TimeSpan.FromSeconds(12));

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return null;

        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        var map = new Dictionary<string, RemoteEngineEntry>(StringComparer.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("engines", out var enginesElem) && enginesElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in enginesElem.EnumerateObject())
            {
                var v = prop.Value;
                var file = v.TryGetProperty("file", out var f) ? f.GetString() : null;
                if (string.IsNullOrWhiteSpace(file))
                    file = $"Robust.Android.{prop.Name}.zip";

                var sha = v.TryGetProperty("sha256", out var s) ? s.GetString() : null;
                var size = v.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var parsedSz) ? parsedSz : 0L;
                var url = v.TryGetProperty("url", out var u) ? u.GetString() : null;
                map[prop.Name] = new RemoteEngineEntry(file, sha, size, url);
            }
        }

        _manifestCache = map;
        _manifestCacheUrl = manifestUrl;
        _manifestCacheTime = DateTimeOffset.UtcNow;
        return map;
    }

    private async Task<bool> RemoteAssetExistsAsync(string url, CancellationToken cancel)
    {
        using var req = new HttpRequestMessage(HttpMethod.Head, url);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return false;

        if (resp.StatusCode == HttpStatusCode.MethodNotAllowed)
        {
            using var getReq = new HttpRequestMessage(HttpMethod.Get, url);
            using var getResp = await _http.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (getResp.StatusCode == HttpStatusCode.NotFound)
                return false;
            getResp.EnsureSuccessStatusCode();
            return true;
        }

        resp.EnsureSuccessStatusCode();
        return true;
    }

    private async Task DownloadPackageAsync(
        string? filesDir,
        string packageId,
        string url,
        string? expectedSha256,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        var cacheDir = GetEngineCacheDir(filesDir);
        var targetZip = Path.Combine(cacheDir, $"Robust.Android.{packageId}.zip");
        var tempZip = Path.Combine(cacheDir, $"Robust.Android.{packageId}.{Guid.NewGuid():N}.tmp");

        try
        {
            progress?.Invoke(0, 100, $"Downloading engine {packageId}...");
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using var netStream = await resp.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);

            await using (var outStream = new FileStream(tempZip, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                long readTotal = 0;
                var lastPct = -1;
                int read;
                while ((read = await netStream.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
                {
                    await outStream.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    readTotal += read;

                    if (totalBytes > 0)
                    {
                        var pct = (int)(readTotal * 100L / totalBytes);
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            progress?.Invoke(pct, 100, $"Downloading engine {packageId} ({readTotal / 1048576.0:F1} / {totalBytes / 1048576.0:F1} MB)");
                        }
                    }
                    else
                    {
                        progress?.Invoke(0, 0, $"Downloading engine {packageId} ({readTotal / 1048576.0:F1} MB)");
                    }
                }
            }

            string actualSha;
            await using (var checkStream = File.OpenRead(tempZip))
            {
                actualSha = Convert.ToHexString(await SHA256.HashDataAsync(checkStream, cancel).ConfigureAwait(false));
                if (!string.IsNullOrWhiteSpace(expectedSha256) &&
                    !string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Engine checksum mismatch for {packageId}: expected {expectedSha256}, got {actualSha}");
            }

            File.Move(tempZip, targetZip, overwrite: true);
            DownloadCacheStorage.SaveEngineChecksum(global::Android.App.Application.Context, targetZip, actualSha, filesDir);
            global::Android.Util.Log.Info("SS14Launcher", $"Downloaded engine '{packageId}' to {targetZip}");
        }
        catch
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            throw;
        }
    }
}
