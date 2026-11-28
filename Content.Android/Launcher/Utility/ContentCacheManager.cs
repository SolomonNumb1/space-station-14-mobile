using System;
using System.IO;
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
        var dir = Path.Combine(context.FilesDir?.AbsolutePath ?? AppContext.BaseDirectory, "content_cache");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetEngineCacheDir(Context context)
    {
        var dir = Path.Combine(context.FilesDir?.AbsolutePath ?? AppContext.BaseDirectory, "engine_cache");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static long GetTotalCacheSizeBytes(Context context)
    {
        long total = 0;
        var baseDir = context.FilesDir?.AbsolutePath ?? AppContext.BaseDirectory;
        foreach (var folder in new[] { "content_cache", "engine_cache", "engines" })
        {
            try
            {
                var path = Path.Combine(baseDir, folder);
                if (Directory.Exists(path))
                {
                    total += Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                        .Sum(f => new FileInfo(f).Length);
                }
            }
            catch { }
        }

        return total;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 MB";
        double mb = bytes / (1024.0 * 1024.0);
        return $"{mb:F1} MB";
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
            var contentDir = GetContentCacheDir(context);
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

    // [SolomonNumb1] wipes all cached server content and engine builds on user request, freeing storage
    public static long ClearAllCache(Context context, LauncherStorage storage)
    {
        long freedBytes = 0;
        try
        {
            var contentDir = GetContentCacheDir(context);
            if (Directory.Exists(contentDir))
            {
                foreach (var file in Directory.EnumerateFiles(contentDir))
                {
                    try
                    {
                        var len = new FileInfo(file).Length;
                        File.Delete(file);
                        freedBytes += len;
                    }
                    catch { }
                }
            }

            var baseDir = context.FilesDir?.AbsolutePath ?? AppContext.BaseDirectory;
            foreach (var folder in new[] { "engine_cache", "engines" })
            {
                var dir = Path.Combine(baseDir, folder);
                if (!Directory.Exists(dir)) continue;

                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var len = new FileInfo(file).Length;
                        File.Delete(file);
                        freedBytes += len;
                    }
                    catch { }
                }

                try { Directory.Delete(dir, recursive: true); } catch { }
            }

            storage.ClearServerBuildCache();
            global::Android.Util.Log.Info(Tag, $"Cleared all server cache. Freed {FormatBytes(freedBytes)}");
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn(Tag, $"ClearAllCache failed: {ex.Message}");
        }

        return freedBytes;
    }
}
