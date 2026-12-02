using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Robust.Packaging;
using Robust.Packaging.AssetProcessing;
using Robust.Packaging.AssetProcessing.Passes;
using Robust.Server.ServerStatus;

namespace Content.Android;

internal sealed class AndroidMagicAczProvider(string filesDir, string? customServerDir) : IMagicAczProvider
{
    private static readonly string[] IgnoredResourcePrefixes =
    [
        "Maps/",
        "ConfigPresets/",
        "EngineCredits/",
        "EngineFonts/",
        "EngineLicenses/",
        "EnginePrototypes/",
        "Textures/debugRotation.rsi/",
        "Textures/error.rsi/",
        "Assemblies/",
        ".git/"
    ];

    public Task Package(AssetPass pass, IPackageLogger logger, CancellationToken cancel)
    {
        var inputPass = new AssetPassPipe { Parallelize = false, Name = "AndroidAczInput" };
        pass.AddDependency(inputPass);
        AssetGraph.CalculateGraph([inputPass, pass], logger);

        if (!string.IsNullOrWhiteSpace(customServerDir))
        {
            var prebuiltZip = Path.Combine(customServerDir, "Content.Client.zip");
            if (File.Exists(prebuiltZip))
            {
                logger.Info($"Android ACZ: serving prebuilt {prebuiltZip}");
                using var zip = ZipFile.OpenRead(prebuiltZip);
                foreach (var entry in zip.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(entry.Name))
                        continue;

                    using var s = entry.Open();
                    inputPass.InjectFile(new AssetFileMemory(entry.FullName.Replace('\\', '/'), ReadAllBytes(s, entry.Length)));
                }
                inputPass.InjectFinished();
                return Task.CompletedTask;
            }
        }

        // Track overridden relative paths so custom server assets cleanly replace built-in ones without duplicates.
        var customRelativePaths = new HashSet<string>(StringComparer.Ordinal);
        var customResDir = FindCustomResourcesDir(customServerDir);
        var customResZip = !string.IsNullOrWhiteSpace(customServerDir)
            ? Path.Combine(customServerDir, "resources.zip")
            : null;
        var customClientDllDir = FindCustomClientAssembliesDir(customServerDir);

        // 1. Collect paths provided by custom server folder first (highest precedence).
        var customDirFiles = new List<(string RelPath, string FullPath)>();
        if (customResDir != null)
        {
            foreach (var file in Directory.EnumerateFiles(customResDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(customResDir, file).Replace('\\', '/').TrimStart('/');
                if (IsIgnoredResource(rel))
                    continue;

                if (customRelativePaths.Add(rel))
                    customDirFiles.Add((rel, file));
            }
        }

        var customZipEntries = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(customResZip) && File.Exists(customResZip))
        {
            using var z = ZipFile.OpenRead(customResZip);
            foreach (var entry in z.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;
                var rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (IsIgnoredResource(rel) || customRelativePaths.Contains(rel))
                    continue;

                customRelativePaths.Add(rel);
                customZipEntries.Add(rel);
            }
        }

        // 2. Inject assemblies (custom client assemblies if present, otherwise bundled client_assemblies.zip).
        if (customClientDllDir != null)
        {
            logger.Info($"Android ACZ: using custom client assemblies from {customClientDllDir}");
            foreach (var file in Directory.EnumerateFiles(customClientDllDir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                cancel.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                if (!ShouldIncludeClientAssembly(name))
                    continue;

                var aczPath = $"Assemblies/{name}";
                customRelativePaths.Add(aczPath);
                inputPass.InjectFile(new AssetFileMemory(aczPath, File.ReadAllBytes(file)));
            }
        }
        else
        {
            var bundledClientZip = Path.Combine(filesDir, "client_assemblies.zip");
            if (File.Exists(bundledClientZip))
            {
                using var zip = ZipFile.OpenRead(bundledClientZip);
                foreach (var entry in zip.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(entry.Name))
                        continue;

                    var aczPath = $"Assemblies/{entry.Name}";
                    customRelativePaths.Add(aczPath);
                    using var s = entry.Open();
                    inputPass.InjectFile(new AssetFileMemory(aczPath, ReadAllBytes(s, entry.Length)));
                }
            }
        }

        // 3. Inject custom directory resources & custom resources.zip entries.
        foreach (var (rel, fullPath) in customDirFiles)
        {
            cancel.ThrowIfCancellationRequested();
            inputPass.InjectFile(new AssetFileMemory(rel, File.ReadAllBytes(fullPath)));
        }

        if (customZipEntries.Count > 0 && !string.IsNullOrEmpty(customResZip) && File.Exists(customResZip))
        {
            using var z = ZipFile.OpenRead(customResZip);
            foreach (var entry in z.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name))
                    continue;
                var rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (!customZipEntries.Contains(rel))
                    continue;

                using var s = entry.Open();
                inputPass.InjectFile(new AssetFileMemory(rel, ReadAllBytes(s, entry.Length)));
            }
        }

        // 4. Inject remaining base client resources from bundled resources.zip.
        var baseResZip = Path.Combine(filesDir, "resources.zip");
        if (File.Exists(baseResZip))
        {
            using var z = ZipFile.OpenRead(baseResZip);
            foreach (var entry in z.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                var rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (IsIgnoredResource(rel) || customRelativePaths.Contains(rel))
                    continue;

                using var s = entry.Open();
                inputPass.InjectFile(new AssetFileMemory(rel, ReadAllBytes(s, entry.Length)));
            }
        }

        inputPass.InjectFinished();
        return Task.CompletedTask;
    }

    public static bool HasCustomClientAssemblies(string? customServerDir)
    {
        if (string.IsNullOrWhiteSpace(customServerDir) || !Directory.Exists(customServerDir))
            return false;

        if (File.Exists(Path.Combine(customServerDir, "Content.Client.zip")))
            return true;

        return FindCustomClientAssembliesDir(customServerDir) != null;
    }

    private static string? FindCustomResourcesDir(string? customServerDir)
    {
        if (string.IsNullOrWhiteSpace(customServerDir))
            return null;

        foreach (var candidate in new[]
        {
            Path.Combine(customServerDir, "Resources"),
            Path.Combine(customServerDir, "bin", "Content.Server", "Resources")
        })
        {
            if (Directory.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static string? FindCustomClientAssembliesDir(string? customServerDir)
    {
        if (string.IsNullOrWhiteSpace(customServerDir))
            return null;

        foreach (var candidate in new[]
        {
            customServerDir,
            Path.Combine(customServerDir, "Assemblies"),
            Path.Combine(customServerDir, "bin", "Content.Client")
        })
        {
            if (File.Exists(Path.Combine(candidate, "Content.Client.dll")))
                return candidate;
        }
        return null;
    }

    private static bool ShouldIncludeClientAssembly(string fileName)
    {
        if (fileName.StartsWith("Robust.", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("Content.Server", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return fileName.StartsWith("Content.", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIgnoredResource(string rel)
    {
        if (string.IsNullOrEmpty(rel))
            return true;

        foreach (var prefix in IgnoredResourcePrefixes)
        {
            if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var fileName = Path.GetFileName(rel);
        return RobustSharedPackaging.SharedIgnoredResources.Contains(fileName);
    }

    private static byte[] ReadAllBytes(Stream stream, long expectedLength)
    {
        if (expectedLength is > 0 and <= int.MaxValue)
        {
            var buf = new byte[(int)expectedLength];
            var read = 0;
            while (read < buf.Length)
            {
                var n = stream.Read(buf, read, buf.Length - read);
                if (n <= 0)
                    break;
                read += n;
            }
            return read == buf.Length ? buf : buf[..read];
        }

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
