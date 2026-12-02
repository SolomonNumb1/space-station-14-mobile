using Android.Content;
using Android.Content.Res;

namespace Content.Android;

internal static class BundledResources
{
    public static void EnsurePresent(Context context, string directory)
    {
        var archive = Path.Combine(directory, "resources.zip");
        var stamp = Path.Combine(directory, "resources.version");
        var version = context.PackageManager!.GetPackageInfo(context.PackageName!, 0)!.VersionName;
        if (File.Exists(archive) && new FileInfo(archive).Length > 0 &&
            File.Exists(stamp) && File.ReadAllText(stamp) == version)
            return;

        Directory.CreateDirectory(directory);
        var staging = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = context.Assets!.Open("resources.zip", Access.Streaming))
            using (var output = File.Create(staging))
                input.CopyTo(output);

            File.Move(staging, archive, overwrite: true);
            File.WriteAllText(stamp, version);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
