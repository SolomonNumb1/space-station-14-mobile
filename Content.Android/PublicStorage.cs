using System;
using System.IO;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;

namespace Content.Android;

internal static class PublicStorage
{
    public const string FolderName = "SS14";

    public static string PublicRoot
    {
        get
        {
            try
            {
                var storage = global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath;
                if (!string.IsNullOrEmpty(storage))
                    return Path.Combine(storage, FolderName);
            }
            catch { }
            return $"/storage/emulated/0/{FolderName}";
        }
    }

    public static bool NeedsAllFilesAccessPrompt =>
        (int)Build.VERSION.SdkInt >= (int)BuildVersionCodes.R && !HasAllFilesAccess;

    public static bool HasAllFilesAccess
    {
        get
        {
            try
            {
                if ((int)Build.VERSION.SdkInt >= (int)BuildVersionCodes.R)
                    return global::Android.OS.Environment.IsExternalStorageManager;

                var ctx = Application.Context;
                return ctx.CheckSelfPermission(Manifest.Permission.WriteExternalStorage) == Permission.Granted;
            }
            catch
            {
                return false;
            }
        }
    }

    public static string? GetExternalAppFilesDir(Context? context)
    {
        try
        {
            var dir = context?.GetExternalFilesDir(null)?.AbsolutePath;
            if (!string.IsNullOrEmpty(dir))
                return dir;
        }
        catch { }
        return null;
    }

    public static string GetAccessibleRoot(Context? context)
    {
        if (HasAllFilesAccess)
        {
            try
            {
                var root = PublicRoot;
                Directory.CreateDirectory(root);
                return root;
            }
            catch { }
        }

        var external = GetExternalAppFilesDir(context);
        if (!string.IsNullOrEmpty(external))
            return external;

        try
        {
            var internalDir = context?.FilesDir?.AbsolutePath;
            if (!string.IsNullOrEmpty(internalDir))
                return internalDir;
        }
        catch { }

        return "/data/data/io.spacestation14.android/files";
    }

    public static string GetSandboxDir(string internalFilesDir)
    {
        var accessibleRoot = GetAccessibleRoot(Application.Context);
        var target = Path.Combine(accessibleRoot, "sandbox");
        var legacy = Path.Combine(internalFilesDir, "sandbox");

        if (!string.Equals(target, legacy, StringComparison.Ordinal))
        {
            try
            {
                Directory.CreateDirectory(target);
                MigrateIfTargetEmpty(legacy, target);
            }
            catch
            {
                return legacy;
            }
        }

        return target;
    }

    public static void RequestAllFilesAccess(Activity activity)
    {
        try
        {
            if ((int)Build.VERSION.SdkInt >= (int)BuildVersionCodes.R)
            {
                try
                {
                    using var intent = new Intent(Settings.ActionManageAppAllFilesAccessPermission);
                    intent.SetData(global::Android.Net.Uri.Parse($"package:{activity.PackageName}"));
                    activity.StartActivity(intent);
                    return;
                }
                catch
                {
                    using var fallback = new Intent(Settings.ActionManageAllFilesAccessPermission);
                    activity.StartActivity(fallback);
                    return;
                }
            }

            activity.RequestPermissions(
                [Manifest.Permission.ReadExternalStorage, Manifest.Permission.WriteExternalStorage],
                2001);
        }
        catch (Exception ex)
        {
            global::Android.Widget.Toast.MakeText(activity, $"Could not open storage settings: {ex.Message}", global::Android.Widget.ToastLength.Long)?.Show();
        }
    }

    private static void MigrateIfTargetEmpty(string sourceDir, string targetDir)
    {
        if (!Directory.Exists(sourceDir) || !Directory.Exists(targetDir))
            return;

        // Skip if target already has server data/config.
        if (Directory.EnumerateFileSystemEntries(targetDir).GetEnumerator().MoveNext())
            return;

        CopyDirectoryRecursive(sourceDir, targetDir);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var dest = Path.Combine(targetDir, Path.GetFileName(file));
            if (!File.Exists(dest))
            {
                try { File.Copy(file, dest, overwrite: false); } catch { }
            }
        }

        foreach (var sub in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(targetDir, Path.GetFileName(sub));
            try { CopyDirectoryRecursive(sub, destSub); } catch { }
        }
    }
}
