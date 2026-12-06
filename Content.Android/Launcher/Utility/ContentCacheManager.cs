using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Android.Content;
using Content.Android.Launcher.Services;
using Content.Android.Launcher.Storage;

namespace Content.Android.Launcher.Utility;

public static class ContentCacheManager
{
    private const string Tag = "SS14Cache";

    public static string GetContentCacheDir(Context context)
    {
        var dir = Path.Combine(DownloadCacheStorage.CurrentRoot(context), DownloadCacheStorage.ContentFolder);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetEngineCacheDir(Context context)
    {
        var dir = DownloadCacheStorage.EngineDirectory(context);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static long GetServerCacheSizeBytes(Context context) =>
        GetSize(DownloadCacheStorage.GetDirectories(context, DownloadCacheStorage.ContentFolder));

    public static long GetEngineCacheSizeBytes(Context context) => GetSize(EngineDirectories(context));

    private static IEnumerable<string> EngineDirectories(Context context) =>
        DownloadCacheStorage.GetDirectories(context, DownloadCacheStorage.EngineFolder)
            .Append(Path.Combine(DownloadCacheStorage.InternalRoot(context), DownloadCacheStorage.ExtractedEnginesFolder));

    private static long GetSize(IEnumerable<string> directories)
    {
        long bytes = 0;
        foreach (var dir in directories)
        {
            try
            {
                if (Directory.Exists(dir))
                    bytes += Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                global::Android.Util.Log.Warn(Tag, $"Could not read cache size: {ex.Message}");
            }
        }
        return bytes;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 MB";
        double mb = bytes / (1024.0 * 1024.0);
        return $"{mb:F1} MB";
    }

    internal static string? GetBuildCacheKey(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        var key = value.ToUpperInvariant();
        if (key.Length <= 128 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            return key;

        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
    }

    public static string? FindDeltaBase(LauncherStorage storage, string serverAddress, string connectAddress, string cacheDir)
    {
        return storage.GetServerBuildCandidates(serverAddress, connectAddress)
            .FirstOrDefault(name => IsZipFileName(name) && File.Exists(Path.Combine(cacheDir, name)));
    }

    public static void PurgeOldBuildForServer(Context context, LauncherStorage storage, string serverAddress, string connectAddress, string newZipPath)
    {
        try
        {
            var obsolete = storage.SetServerBuildZip(serverAddress, connectAddress, Path.GetFileName(newZipPath));
            var contentDir = Path.GetDirectoryName(newZipPath) ?? GetContentCacheDir(context);
            foreach (var oldZipName in obsolete.Where(IsZipFileName))
            {
                var oldZipPath = Path.Combine(contentDir, oldZipName);
                if (File.Exists(oldZipPath))
                {
                    File.Delete(oldZipPath);
                    global::Android.Util.Log.Info(Tag, $"Deleted old server build zip: {oldZipPath}");
                }
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn(Tag, $"Failed to purge old build for {serverAddress}: {ex.Message}");
        }
    }

    private static bool IsPartialZipName(string name) =>
        name.EndsWith(".partial.zip", StringComparison.OrdinalIgnoreCase);

    private static bool IsZipFileName(string name) =>
        !string.IsNullOrEmpty(name) && Path.GetFileName(name) == name && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !IsPartialZipName(name);

    private static void DeleteExpiredTempFiles(string dir, string pattern, DateTime cutoffUtc)
    {
        if (!Directory.Exists(dir)) return;

        foreach (var tmp in Directory.EnumerateFiles(dir, pattern))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(tmp) < cutoffUtc)
                    File.Delete(tmp);
            }
            catch { }
        }
    }

    // [SolomonNumb1] removes abandoned .tmp files and prunes builds older than retention threshold
    public static void PruneStaleCache(Context context, LauncherStorage storage, int maxBuildsToKeep = 5, int maxDaysOld = 14)
    {
        lock (DownloadCacheStorage.CacheLock)
        {
            try
            {
                var contentDir = GetContentCacheDir(context);
                if (!Directory.Exists(contentDir)) return;

                var tmpCutoff = DateTime.UtcNow - TimeSpan.FromMinutes(30);
                var partialCutoff = DateTime.UtcNow - TimeSpan.FromHours(24);
                if (!ContentDownloadService.IsDownloading)
                {
                    DeleteExpiredTempFiles(contentDir, "*.tmp", tmpCutoff);
                    DeleteExpiredTempFiles(contentDir, ".tmp_*.zip", tmpCutoff);
                    DeleteExpiredTempFiles(contentDir, "*.partial.zip", partialCutoff);
                }

                DeleteExpiredTempFiles(GetEngineCacheDir(context), "*.tmp", tmpCutoff);

                // 2. Clean up old builds in content_cache
                var cutoff = DateTime.UtcNow - TimeSpan.FromDays(maxDaysOld);
                var zipFiles = Directory.EnumerateFiles(contentDir, "*.zip")
                    .Select(f => new FileInfo(f))
                    .Where(f => !IsPartialZipName(f.Name))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ToList();

                for (var i = 0; i < zipFiles.Count; i++)
                {
                    var f = zipFiles[i];
                    // If it exceeds the max allowed builds or is older than cutoff (except the newest build)
                    if (i >= maxBuildsToKeep || (i > 0 && f.LastWriteTimeUtc < cutoff))
                    {
                        try
                        {
                            f.Delete();
                            global::Android.Util.Log.Info(Tag, $"Pruned stale cached build: {f.Name}");
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn(Tag, $"PruneStaleCache failed: {ex.Message}");
            }
        }
    }

    public static long ClearServerCache(Context context, LauncherStorage storage)
    {
        lock (DownloadCacheStorage.CacheLock)
        {
            var freed = ClearDirectories(DownloadCacheStorage.GetDirectories(context, DownloadCacheStorage.ContentFolder));
            storage.ClearServerBuildCache();
            return freed;
        }
    }

    public static long ClearEngineCache(Context context)
    {
        lock (DownloadCacheStorage.CacheLock)
        {
            var freed = ClearDirectories(EngineDirectories(context));
            ClearDirectories([DownloadCacheStorage.EngineChecksumsDirectory(context)]);
            return freed;
        }
    }

    private static long ClearDirectories(IEnumerable<string> directories)
    {
        long bytes = 0;
        foreach (var dir in directories)
        {
            if (!Directory.Exists(dir))
                continue;

            var size = GetSize([dir]);
            try
            {
                Directory.Delete(dir, recursive: true);
                bytes += size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                bytes += Math.Max(0, size - GetSize([dir]));
                global::Android.Util.Log.Warn(Tag, $"Could not fully remove cached files from {dir}: {ex.Message}");
            }
        }

        return bytes;
    }
}
