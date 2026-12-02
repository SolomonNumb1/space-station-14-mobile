using Android.Content;
using Android.Content.Res;

namespace Content.Android;

internal static class BundledResources
{
    public static void EnsurePresent(Context context, string directory)
    {
        var pkg = context.PackageManager!.GetPackageInfo(context.PackageName!, 0)!;
        var apkPath = context.ApplicationInfo?.SourceDir;
        var apkInfo = !string.IsNullOrEmpty(apkPath) && File.Exists(apkPath) ? new FileInfo(apkPath) : null;
        var version = apkInfo != null
            ? $"{pkg.VersionName}|{pkg.LastUpdateTime}|{apkInfo.Length}|{apkInfo.LastWriteTimeUtc.Ticks}"
            : (pkg.VersionName ?? string.Empty);
        EnsureAsset(context, directory, "resources.zip", "resources.version", version);
        EnsureAsset(context, directory, "client_assemblies.zip", "client_assemblies.version", version);
    }

    private static void EnsureAsset(Context context, string directory, string assetName, string stampName, string version)
    {
        var archive = Path.Combine(directory, assetName);
        var stamp = Path.Combine(directory, stampName);
        if (File.Exists(archive) && new FileInfo(archive).Length > 0 &&
            File.Exists(stamp) && File.ReadAllText(stamp) == version)
        {
            return;
        }

        Directory.CreateDirectory(directory);
        var staging = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = context.Assets!.Open(assetName, Access.Streaming))
            using (var output = File.Create(staging))
                input.CopyTo(output);

            File.Move(staging, archive, overwrite: true);
            File.WriteAllText(stamp, version);
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }
}
