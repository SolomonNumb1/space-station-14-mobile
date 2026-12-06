using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Android.Content;

namespace Content.Android.Launcher.Utility;

internal static class DownloadCacheStorage
{
    internal const string ContentFolder = "content_cache";
    internal const string EngineFolder = "engine_cache";
    internal const string ExtractedEnginesFolder = "engines";
    private const string ExternalMarker = "use_external_download_cache";
    private const string EngineChecksumsFolder = "engine_checksums";
    private static readonly string[] DownloadFolders = [ContentFolder, EngineFolder];
    internal static readonly object CacheLock = new();

    internal static string InternalRoot(Context context, string? filesDir = null) =>
        string.IsNullOrEmpty(filesDir) ? context.FilesDir?.AbsolutePath ?? AppContext.BaseDirectory : filesDir;

    internal static string? ExternalRoot(Context context) => context.GetExternalFilesDir(null)?.AbsolutePath;

    internal static bool IsExternalSelected(Context context, string? filesDir = null) =>
        File.Exists(Path.Combine(InternalRoot(context, filesDir), ExternalMarker));

    internal static string CurrentRoot(Context context, string? filesDir = null) =>
        IsExternalSelected(context, filesDir) ? ExternalRoot(context) ?? InternalRoot(context, filesDir) : InternalRoot(context, filesDir);

    internal static string EngineDirectory(Context context, string? filesDir = null) =>
        Path.Combine(CurrentRoot(context, filesDir), EngineFolder);

    internal static IEnumerable<string> GetDirectories(Context context, string folder)
    {
        var internalRoot = InternalRoot(context);
        yield return Path.Combine(internalRoot, folder);
        if (ExternalRoot(context) is { } externalRoot && externalRoot != internalRoot)
            yield return Path.Combine(externalRoot, folder);
    }

    internal static void ChangeLocation(Context context, bool useExternal)
    {
        lock (CacheLock)
        {
            var internalRoot = InternalRoot(context);
            var sourceRoot = CurrentRoot(context);
            var targetRoot = useExternal
                ? ExternalRoot(context) ?? throw new IOException("App-specific external storage is not available.")
                : internalRoot;

            var copied = new List<string>();
            if (!string.Equals(sourceRoot, targetRoot, StringComparison.Ordinal))
            {
                foreach (var folder in DownloadFolders)
                {
                    var source = Path.Combine(sourceRoot, folder);
                    if (!Directory.Exists(source))
                        continue;

                    var target = Path.Combine(targetRoot, folder);
                    Directory.CreateDirectory(target);
                    foreach (var file in Directory.EnumerateFiles(source, "*.zip")
                        .Where(file => !Path.GetFileName(file).StartsWith(".", StringComparison.Ordinal)))
                    {
                        var dest = Path.Combine(target, Path.GetFileName(file));
                        var temp = Path.Combine(target, $".move-{Guid.NewGuid():N}.tmp");
                        try
                        {
                            string? engineHash = null;
                            if (folder == EngineFolder)
                            {
                                using var archive = File.OpenRead(file);
                                engineHash = Convert.ToHexString(SHA256.HashData(archive));
                                if (!MatchesEngineChecksum(context, file, engineHash))
                                    continue;
                            }

                            File.Copy(file, temp);
                            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(file));
                            if (engineHash != null)
                            {
                                using var staged = File.OpenRead(temp);
                                if (!string.Equals(engineHash, Convert.ToHexString(SHA256.HashData(staged)), StringComparison.Ordinal))
                                    throw new IOException("An engine archive changed while moving the download cache.");
                            }

                            File.Move(temp, dest, overwrite: true);
                            if (engineHash != null)
                                SaveEngineChecksum(context, dest, engineHash);

                            copied.Add(file);
                        }
                        finally
                        {
                            File.Delete(temp);
                        }
                    }
                }
            }

            var marker = Path.Combine(internalRoot, ExternalMarker);
            if (useExternal)
                WriteAtomic(marker, "external");
            else
                File.Delete(marker);

            // The old location stays usable until every copy and the preference update succeed.
            foreach (var file in copied)
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    global::Android.Util.Log.Warn("SS14Cache", $"Could not remove migrated cache file: {ex.Message}");
                }
            }
        }
    }

    internal static bool HasEngineChecksum(Context context, string archive, string? filesDir = null) =>
        IsInternalEngine(context, archive, filesDir) || File.Exists(EngineChecksumPath(context, archive, filesDir));

    internal static bool MatchesEngineChecksum(Context context, string archive, string sha256, string? filesDir = null)
    {
        if (IsInternalEngine(context, archive, filesDir))
            return true;

        var checksum = EngineChecksumPath(context, archive, filesDir);
        return File.Exists(checksum) &&
            string.Equals(File.ReadAllText(checksum), sha256, StringComparison.OrdinalIgnoreCase);
    }

    internal static void SaveEngineChecksum(Context context, string archive, string sha256, string? filesDir = null)
    {
        if (!IsInternalEngine(context, archive, filesDir))
            WriteAtomic(EngineChecksumPath(context, archive, filesDir), sha256);
    }

    internal static string EngineChecksumsDirectory(Context context) => Path.Combine(InternalRoot(context), EngineChecksumsFolder);

    private static bool IsInternalEngine(Context context, string archive, string? filesDir) =>
        Path.GetDirectoryName(archive) == Path.Combine(InternalRoot(context, filesDir), EngineFolder);

    private static string EngineChecksumPath(Context context, string archive, string? filesDir) =>
        Path.Combine(InternalRoot(context, filesDir), EngineChecksumsFolder, Path.GetFileName(archive) + ".sha256");

    private static void WriteAtomic(string path, string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, value);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
