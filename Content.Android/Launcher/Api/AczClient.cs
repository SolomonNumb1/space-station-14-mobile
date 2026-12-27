using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Content.Android.Launcher.Models;
using Content.Android.Launcher.Utility;
using Robust.Shared.Utility;
using SharpZstd.Interop;
using SpaceWizards.Sodium;

namespace Content.Android.Launcher.Api;

public sealed class AczClient
{
    private const int ContentHashLength = 32;
    public const string DirectoryReadyMarker = ".ss14_ready";
    private delegate void EntryWriter(string entryPath, ReadOnlySpan<byte> data);
    private sealed record ManifestEntry(int Index, string Path, byte[] Hash);

    private static bool _nativeInitialized;
    private static readonly object _nativeLock = new();

    private readonly HttpClient _http;

    public AczClient()
    {
        InitNative();
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public static void InitNative()
    {
        lock (_nativeLock)
        {
            if (_nativeInitialized) return;
            _nativeInitialized = true;

            try { Java.Lang.JavaSystem.LoadLibrary("zstd"); } catch { }
            try { Java.Lang.JavaSystem.LoadLibrary("sodium"); } catch { }

            try
            {
                NativeLibrary.SetDllImportResolver(typeof(Zstd).Assembly, (name, asm, path) =>
                {
                    if (name is "zstd" or "libzstd")
                    {
                        if (NativeLibrary.TryLoad("libzstd.so", asm, path, out var handle)) return handle;
                        if (NativeLibrary.TryLoad("zstd", asm, path, out handle)) return handle;
                    }
                    return IntPtr.Zero;
                });
            }
            catch { }
        }
    }

    private static readonly TimeSpan PartialCacheTtl = TimeSpan.FromHours(24);

    private static bool IsFreshPartialFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (DateTime.UtcNow - info.LastWriteTimeUtc > PartialCacheTtl)
            {
                info.Delete();
                return false;
            }
            return info.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<string> DownloadDirectZipAsync(
        ServerBuildInfo build,
        string cacheDir,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        var downloadUrl = build.DownloadUrl!;
        var hashHex = ContentCacheManager.GetBuildCacheKey(build.Hash)
            ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(downloadUrl)));
        var targetZip = Path.Combine(cacheDir, $"{hashHex}.zip");
        if (File.Exists(targetZip) && new FileInfo(targetZip).Length > 0)
        {
            return targetZip;
        }

        Directory.CreateDirectory(cacheDir);
        var partialZip = Path.Combine(cacheDir, $"{hashHex}.partial.zip");
        var existingBytes = IsFreshPartialFile(partialZip) ? new FileInfo(partialZip).Length : 0L;

        progress?.Invoke(0, 100, existingBytes > 0 ? "Resuming client package..." : "Downloading client package...");
        using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        if (existingBytes > 0)
            req.Headers.Range = new RangeHeaderValue(existingBytes, null);

        using var response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
        {
            existingBytes = 0;
            try { File.Delete(partialZip); } catch { }
            using var fullResp = await _http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            fullResp.EnsureSuccessStatusCode();
            await WriteDirectZipAsync(fullResp, partialZip, 0L, progress, cancel).ConfigureAwait(false);
        }
        else
        {
            response.EnsureSuccessStatusCode();
            var append = response.StatusCode == System.Net.HttpStatusCode.PartialContent && existingBytes > 0;
            if (!append) existingBytes = 0;
            await WriteDirectZipAsync(response, partialZip, existingBytes, progress, cancel).ConfigureAwait(false);
        }

        if (!string.IsNullOrEmpty(build.Hash))
        {
            await using var checkStream = File.OpenRead(partialZip);
            var actualHash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(checkStream, cancel).ConfigureAwait(false));
            if (!string.Equals(actualHash, build.Hash, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(partialZip); } catch { }
                throw new InvalidOperationException($"Client zip hash mismatch: expected {build.Hash}, got {actualHash}");
            }
        }

        File.Move(partialZip, targetZip, overwrite: true);
        progress?.Invoke(100, 100, "Download complete.");
        return targetZip;
    }

    private static async Task WriteDirectZipAsync(
        HttpResponseMessage response,
        string partialZip,
        long initialBytes,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        var contentLen = response.Content.Headers.ContentLength ?? -1;
        var totalBytes = contentLen > 0 ? initialBytes + contentLen : -1;
        var mode = initialBytes > 0 ? FileMode.Append : FileMode.Create;
        try
        {
            await using var src = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            await using var dst = new FileStream(partialZip, mode, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920];
            var readTotal = initialBytes;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var lastProgressTime = -150L;
            int read;
            while ((read = await src.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                readTotal += read;
                if (sw.ElapsedMilliseconds - lastProgressTime >= 150)
                {
                    lastProgressTime = sw.ElapsedMilliseconds;
                    if (totalBytes > 0)
                    {
                        var pct = (int)Math.Clamp(readTotal * 100 / totalBytes, 0, 100);
                        progress?.Invoke(pct, 100, $"Downloading client zip ({readTotal / (1024 * 1024.0):F1} / {totalBytes / (1024 * 1024.0):F1} MB)");
                    }
                    else
                    {
                        progress?.Invoke(50, 100, $"Downloading client zip ({readTotal / (1024 * 1024.0):F1} MB)");
                    }
                }
            }
        }
        finally
        {
            if (File.Exists(partialZip))
            {
                try { File.SetLastWriteTimeUtc(partialZip, DateTime.UtcNow); } catch { }
            }
        }
    }

    public static (string manifestUrl, string downloadUrl) GetUrls(ServerBuildInfo build, string serverAddress)
    {
        var manifestUrl = build.ManifestUrl;
        var downloadUrl = build.ManifestDownloadUrl;

        if (string.IsNullOrEmpty(manifestUrl) || string.IsNullOrEmpty(downloadUrl))
        {
            if (UriHelper.TryParseSs14Uri(serverAddress, out var uri))
            {
                var api = UriHelper.GetServerApiAddress(uri);
                if (string.IsNullOrEmpty(manifestUrl))
                    manifestUrl = new Uri(api, "manifest.txt").ToString();
                if (string.IsNullOrEmpty(downloadUrl))
                    downloadUrl = new Uri(api, "download").ToString();
            }
        }

        return (manifestUrl ?? "", downloadUrl ?? "");
    }

    public async Task<string> DownloadManifestBuildAsync(
        ServerBuildInfo build,
        string serverAddress,
        string cacheDir,
        string? previousZipName,
        Action<int, int, string>? progress,
        CancellationToken cancel = default)
    {
        var expectedHashHex = ContentCacheManager.GetBuildCacheKey(build.ManifestHash);
        if (!string.IsNullOrEmpty(expectedHashHex))
        {
            var cachedZip = Path.Combine(cacheDir, $"{expectedHashHex}.zip");
            if (File.Exists(cachedZip) && new FileInfo(cachedZip).Length > 0)
            {
                return cachedZip;
            }
        }

        if (!build.Acz && string.IsNullOrEmpty(build.ManifestUrl) && !string.IsNullOrEmpty(build.DownloadUrl))
        {
            return await DownloadDirectZipAsync(build, cacheDir, progress, cancel).ConfigureAwait(false);
        }

        var (manifestUrl, downloadUrl) = GetUrls(build, serverAddress);

        progress?.Invoke(0, 0, "Fetching server manifest...");
        using var manifestReq = new HttpRequestMessage(HttpMethod.Get, manifestUrl);
        manifestReq.Headers.UserAgent.ParseAdd("SS14.Launcher/61");
        using var manifestResp = await _http.SendAsync(manifestReq, HttpCompletionOption.ResponseHeadersRead, cancel);
        manifestResp.EnsureSuccessStatusCode();

        using var manifestStream = await manifestResp.Content.ReadAsStreamAsync(cancel);
        using var reader = new StreamReader(manifestStream, Encoding.UTF8);

        var header = await reader.ReadLineAsync(cancel);
        if (header != "Robust Content Manifest 1")
        {
            throw new InvalidOperationException($"Invalid manifest header: {header}");
        }

        var entries = new List<ManifestEntry>();
        string? line;
        while ((line = await reader.ReadLineAsync(cancel)) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var sep = line.IndexOf(' ');
            if (sep <= 0) continue;

            var path = line.Substring(sep + 1).Trim().Replace('\\', '/').TrimStart('/');
            var hash = Convert.FromHexString(line.AsSpan(0, sep));
            if (hash.Length != ContentHashLength)
                throw new InvalidDataException($"Invalid manifest hash for {path}");

            entries.Add(new ManifestEntry(entries.Count, path, hash));
        }

        if (entries.Count == 0)
        {
            throw new InvalidOperationException("Manifest contains 0 entries.");
        }

        var finalHash = expectedHashHex ?? ContentCacheManager.GetBuildCacheKey(build.Version) ?? Guid.NewGuid().ToString("N");
        var targetDir = Path.Combine(cacheDir, finalHash);
        var readyMarker = Path.Combine(targetDir, DirectoryReadyMarker);
        if (Directory.Exists(targetDir) && File.Exists(readyMarker))
        {
            return targetDir;
        }

        var targetZip = Path.Combine(cacheDir, $"{finalHash}.zip");
        if (File.Exists(targetZip) && new FileInfo(targetZip).Length > 0)
        {
            return targetZip;
        }

        Directory.CreateDirectory(targetDir);
        var prevDirs = new List<string>(2);
        var prevArchives = new List<ZipArchive>(2);
        try
        {
            if (!string.IsNullOrEmpty(previousZipName))
            {
                var prevCandidateDir = Path.Combine(cacheDir, Path.GetFileNameWithoutExtension(previousZipName));
                if (Directory.Exists(prevCandidateDir) && !string.Equals(prevCandidateDir, targetDir, StringComparison.OrdinalIgnoreCase))
                    prevDirs.Add(prevCandidateDir);

                var prevArc = OpenPreviousZip(cacheDir, previousZipName);
                if (prevArc != null)
                    prevArchives.Add(prevArc);
            }

            var missing = ReuseCachedEntriesToDir(prevDirs, prevArchives, targetDir, entries, progress, cancel);

            if (missing.Count > 0)
            {
                await DownloadEntriesAsync(
                    downloadUrl,
                    (entryPath, data) => WriteFileEntry(targetDir, entryPath, data),
                    missing,
                    progress,
                    cancel);
            }

            File.WriteAllText(readyMarker, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
            return targetDir;
        }
        finally
        {
            foreach (var arc in prevArchives)
            {
                try { arc.Dispose(); } catch { }
            }
        }
    }

    private static string ResolveSafeEntryPath(string rootDir, string entryPath)
    {
        var normalized = entryPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var fullRoot = Path.GetFullPath(rootDir);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;
        var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, normalized));
        if (!fullTarget.StartsWith(fullRoot, StringComparison.Ordinal))
            throw new InvalidDataException($"Unsafe manifest entry path: {entryPath}");
        return fullTarget;
    }

    private static void WriteFileEntry(string targetDir, string entryPath, ReadOnlySpan<byte> data)
    {
        var fullPath = ResolveSafeEntryPath(targetDir, entryPath);
        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        fs.Write(data);
    }

    private static bool MatchesFileHash(string fullPath, byte[] expected, byte[] buffer, CancellationToken cancel)
    {
        if (!File.Exists(fullPath))
            return false;

        var state = new CryptoGenericHashBlake2B.State();
        CryptoGenericHashBlake2B.Init(ref state, ReadOnlySpan<byte>.Empty, ContentHashLength);
        try
        {
            using var fs = File.OpenRead(fullPath);
            int read;
            while ((read = fs.Read(buffer)) != 0)
            {
                cancel.ThrowIfCancellationRequested();
                CryptoGenericHashBlake2B.Update(ref state, buffer.AsSpan(0, read));
            }
        }
        catch (IOException)
        {
            return false;
        }

        Span<byte> actual = stackalloc byte[ContentHashLength];
        CryptoGenericHashBlake2B.Final(ref state, actual);
        return actual.SequenceEqual(expected);
    }

    private static List<ManifestEntry> ReuseCachedEntriesToDir(
        List<string> previousDirs,
        List<ZipArchive> previousArchives,
        string targetDir,
        List<ManifestEntry> entries,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        var validArchives = new List<ZipArchive>(previousArchives.Count);
        foreach (var arc in previousArchives)
        {
            try
            {
                _ = arc.Entries.Count;
                validArchives.Add(arc);
            }
            catch (InvalidDataException) { }
        }

        var missing = new List<ManifestEntry>();
        var buffer = new byte[65536];
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var lastProgressTime = -150L;

        for (var i = 0; i < entries.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (elapsed.ElapsedMilliseconds - lastProgressTime >= 150)
            {
                lastProgressTime = elapsed.ElapsedMilliseconds;
                progress?.Invoke(i, entries.Count, $"Checking cached files… ({i}/{entries.Count})");
            }

            var entry = entries[i];
            var destPath = ResolveSafeEntryPath(targetDir, entry.Path);

            // Already downloaded in targetDir (supports instant resume after cancel/drop).
            if (MatchesFileHash(destPath, entry.Hash, buffer, cancel))
                continue;

            var reused = false;
            foreach (var prevDir in previousDirs)
            {
                var candidatePath = ResolveSafeEntryPath(prevDir, entry.Path);
                if (MatchesFileHash(candidatePath, entry.Hash, buffer, cancel))
                {
                    var parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    File.Copy(candidatePath, destPath, overwrite: true);
                    reused = true;
                    break;
                }
            }

            if (reused)
                continue;

            foreach (var arc in validArchives)
            {
                var candidate = arc.GetEntry(entry.Path);
                if (candidate != null && MatchesHash(candidate, entry.Hash, buffer, cancel))
                {
                    var parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    using var input = candidate.Open();
                    using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
                    int read;
                    while ((read = input.Read(buffer)) != 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        output.Write(buffer.AsSpan(0, read));
                    }
                    reused = true;
                    break;
                }
            }

            if (!reused)
                missing.Add(entry);
        }

        progress?.Invoke(entries.Count, entries.Count, $"Reused {entries.Count - missing.Count} cached files");
        global::Android.Util.Log.Info("SS14Launcher", $"Content dir update: reusing {entries.Count - missing.Count} files, downloading {missing.Count}");
        return missing;
    }

    private static ZipArchive? OpenPreviousZip(string cacheDir, string? previousZipName)
    {
        if (string.IsNullOrEmpty(previousZipName) ||
            !string.Equals(previousZipName, Path.GetFileName(previousZipName), StringComparison.Ordinal) ||
            !previousZipName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            return ZipFile.OpenRead(Path.Combine(cacheDir, previousZipName));
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            // A missing or corrupt old cache should fall back to a full download.
            return null;
        }
    }

    private static List<ManifestEntry> ReuseCachedEntries(
        List<ZipArchive> previousArchives,
        ZipArchive output,
        List<ManifestEntry> entries,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        var validArchives = new List<ZipArchive>(previousArchives.Count);
        foreach (var arc in previousArchives)
        {
            try
            {
                _ = arc.Entries.Count;
                validArchives.Add(arc);
            }
            catch (InvalidDataException) { }
        }
        if (validArchives.Count == 0)
            return entries;

        var missing = new List<ManifestEntry>();
        var buffer = new byte[65536];
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var lastProgressTime = -150L;
        for (var i = 0; i < entries.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (elapsed.ElapsedMilliseconds - lastProgressTime >= 150)
            {
                lastProgressTime = elapsed.ElapsedMilliseconds;
                progress?.Invoke(i, entries.Count, $"Checking cached files… ({i}/{entries.Count})");
            }

            var entry = entries[i];
            ZipArchiveEntry? oldEntry = null;
            foreach (var arc in validArchives)
            {
                var candidate = arc.GetEntry(entry.Path);
                if (candidate != null && MatchesHash(candidate, entry.Hash, buffer, cancel))
                {
                    oldEntry = candidate;
                    break;
                }
            }
            if (oldEntry == null)
            {
                missing.Add(entry);
                continue;
            }

            using var input = oldEntry.Open();
            using var target = output.CreateEntry(entry.Path, CompressionLevel.Fastest).Open();
            int read;
            while ((read = input.Read(buffer)) != 0)
            {
                cancel.ThrowIfCancellationRequested();
                target.Write(buffer.AsSpan(0, read));
            }
        }

        progress?.Invoke(entries.Count, entries.Count, $"Reused {entries.Count - missing.Count} cached files");
        global::Android.Util.Log.Info("SS14Launcher", $"Content update: reusing {entries.Count - missing.Count} files, downloading {missing.Count}");
        return missing;
    }

    private static bool MatchesHash(ZipArchiveEntry entry, byte[] expected, byte[] buffer, CancellationToken cancel)
    {
        var state = new CryptoGenericHashBlake2B.State();
        CryptoGenericHashBlake2B.Init(ref state, ReadOnlySpan<byte>.Empty, ContentHashLength);
        try
        {
            using var stream = entry.Open();
            int read;
            while ((read = stream.Read(buffer)) != 0)
            {
                cancel.ThrowIfCancellationRequested();
                CryptoGenericHashBlake2B.Update(ref state, buffer.AsSpan(0, read));
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            return false;
        }

        Span<byte> actual = stackalloc byte[ContentHashLength];
        CryptoGenericHashBlake2B.Final(ref state, actual);
        return actual.SequenceEqual(expected);
    }

    private async Task DownloadEntriesAsync(
        string downloadUrl,
        EntryWriter writeEntry,
        List<ManifestEntry> entries,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        const int batchSize = 2000;
        var completed = 0;

        while (completed < entries.Count)
        {
            var remaining = entries.Count - completed;
            var count = Math.Min(batchSize, remaining);
            var batchStart = completed;

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    var writtenInBatch = await DownloadBatchAsync(
                        downloadUrl,
                        writeEntry,
                        entries,
                        completed,
                        batchStart + count - completed,
                        completed,
                        entries.Count,
                        progress,
                        cancel);
                    completed += writtenInBatch;
                    break;
                }
                catch (Exception ex) when (attempt < 3 && !cancel.IsCancellationRequested && ex is HttpRequestException or IOException or TaskCanceledException)
                {
                    global::Android.Util.Log.Warn("SS14Launcher", $"ACZ batch retry {attempt}/3 at entry {completed}/{entries.Count}: {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancel);
                }
            }
        }
    }

    private async Task<int> DownloadBatchAsync(
        string downloadUrl,
        EntryWriter writeEntry,
        List<ManifestEntry> allEntries,
        int offset,
        int count,
        int baseCompleted,
        int totalEntries,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        var requestBody = new byte[count * 4];
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(requestBody.AsSpan(i * 4, 4), allEntries[offset + i].Index);
        }

        using var dlReq = new HttpRequestMessage(HttpMethod.Post, downloadUrl);
        dlReq.Headers.Add("X-Robust-Download-Protocol", "1");
        dlReq.Headers.UserAgent.ParseAdd("SS14.Launcher/61");
        dlReq.Headers.TryAddWithoutValidation("Accept-Encoding", "zstd");
        dlReq.Content = new ByteArrayContent(requestBody);
        dlReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        progress?.Invoke(baseCompleted, totalEntries, $"Downloading content: {baseCompleted * 100L / totalEntries}%\n({baseCompleted}/{totalEntries} files)");
        using var dlResp = await _http.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, cancel);
        dlResp.EnsureSuccessStatusCode();

        var rawStream = await dlResp.Content.ReadAsStreamAsync(cancel);
        Stream decompressStream = dlResp.Content.Headers.ContentEncoding.Any(e => e.Equals("zstd", StringComparison.OrdinalIgnoreCase))
            ? new ZStdDecompressStream(rawStream)
            : rawStream;

        using var stream = new BufferedStream(decompressStream, 1048576);

        var streamHeaderBuf = new byte[4];
        await stream.ReadExactlyAsync(streamHeaderBuf, cancel);
        var streamFlags = BinaryPrimitives.ReadInt32LittleEndian(streamHeaderBuf);
        var preCompressed = (streamFlags & 1) != 0;

        var readBuffer = new byte[65536];
        var compressBuffer = new byte[65536];
        var fileHeaderBuf = new byte[preCompressed ? 8 : 4];

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var lastProgressTime = 0L;
        var actualHash = new byte[ContentHashLength];
        var written = 0;

        try
        {
            for (var i = 0; i < count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var entry = allEntries[offset + i];

                await stream.ReadExactlyAsync(fileHeaderBuf, cancel);
                var uncompressedLength = BinaryPrimitives.ReadInt32LittleEndian(fileHeaderBuf.AsSpan(0, 4));

                ReadOnlyMemory<byte> entryData;

                var overallDone = baseCompleted + written;

                if (preCompressed)
                {
                    var compressedLength = BinaryPrimitives.ReadInt32LittleEndian(fileHeaderBuf.AsSpan(4, 4));
                    if (compressedLength > 0)
                    {
                        EnsureBuffer(ref compressBuffer, compressedLength);
                        await ReadEntryBytesAsync(stream, compressBuffer, compressedLength, overallDone, totalEntries, sw, lastProgressTime, t => lastProgressTime = t, progress, cancel);

                        EnsureBuffer(ref readBuffer, uncompressedLength);
                        unsafe
                        {
                            fixed (byte* dst = readBuffer)
                            fixed (byte* src = compressBuffer)
                            {
                                var ret = Zstd.ZSTD_decompress(dst, (nuint)uncompressedLength, src, (nuint)compressedLength);
                                if (Zstd.ZSTD_isError(ret) != 0)
                                {
                                    var err = Marshal.PtrToStringUTF8((IntPtr)Zstd.ZSTD_getErrorName(ret));
                                    throw new InvalidOperationException($"Zstd decompress error for {entry.Path}: {err}");
                                }
                            }
                        }
                        entryData = readBuffer.AsMemory(0, uncompressedLength);
                    }
                    else
                    {
                        EnsureBuffer(ref readBuffer, uncompressedLength);
                        await ReadEntryBytesAsync(stream, readBuffer, uncompressedLength, overallDone, totalEntries, sw, lastProgressTime, t => lastProgressTime = t, progress, cancel);
                        entryData = readBuffer.AsMemory(0, uncompressedLength);
                    }
                }
                else
                {
                    EnsureBuffer(ref readBuffer, uncompressedLength);
                    await ReadEntryBytesAsync(stream, readBuffer, uncompressedLength, overallDone, totalEntries, sw, lastProgressTime, t => lastProgressTime = t, progress, cancel);
                    entryData = readBuffer.AsMemory(0, uncompressedLength);
                }

                CryptoGenericHashBlake2B.Hash(actualHash, entryData.Span, ReadOnlySpan<byte>.Empty);
                if (!actualHash.AsSpan().SequenceEqual(entry.Hash))
                    throw new InvalidDataException($"Downloaded file hash does not match the manifest: {entry.Path}");

                writeEntry(entry.Path, entryData.Span);

                written++;
                overallDone = baseCompleted + written;
                if (sw.ElapsedMilliseconds - lastProgressTime >= 150 || overallDone == totalEntries)
                {
                    lastProgressTime = sw.ElapsedMilliseconds;
                    var pct = (int)(overallDone * 100L / totalEntries);
                    progress?.Invoke(overallDone, totalEntries, $"Downloading content: {pct}%\n({overallDone}/{totalEntries} files)");
                }
            }
        }
        catch (Exception) when (written > 0)
        {
            // Preserve partial batch progress so a retry resumes cleanly from the next unwritten entry.
            throw;
        }

        return written;
    }

    private static async Task ReadEntryBytesAsync(
        Stream stream,
        byte[] buffer,
        int length,
        int overallDone,
        int totalEntries,
        System.Diagnostics.Stopwatch sw,
        long lastProgressTime,
        Action<long> updateLastProgressTime,
        Action<int, int, string>? progress,
        CancellationToken cancel)
    {
        if (length < 262144 || progress == null)
        {
            await stream.ReadExactlyAsync(buffer.AsMemory(0, length), cancel).ConfigureAwait(false);
            return;
        }

        var readTotal = 0;
        while (readTotal < length)
        {
            var chunk = Math.Min(65536, length - readTotal);
            var n = await stream.ReadAsync(buffer.AsMemory(readTotal, chunk), cancel).ConfigureAwait(false);
            if (n == 0)
                throw new EndOfStreamException();
            readTotal += n;

            var now = sw.ElapsedMilliseconds;
            if (now - lastProgressTime >= 250)
            {
                lastProgressTime = now;
                updateLastProgressTime(now);
                var pct = (int)(overallDone * 100L / totalEntries);
                progress.Invoke(overallDone, totalEntries,
                    $"Downloading content: {pct}%\n({overallDone}/{totalEntries} files • {readTotal / 1048576.0:F1} / {length / 1048576.0:F1} MB)");
            }
        }
    }

    private static void EnsureBuffer(ref byte[] buffer, int size)
    {
        if (buffer.Length < size)
        {
            var newSize = Math.Max(buffer.Length * 2, size);
            buffer = new byte[newSize];
        }
    }
}
