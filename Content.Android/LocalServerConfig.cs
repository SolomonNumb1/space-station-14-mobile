using System;
using System.Collections.Generic;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;

namespace Content.Android;

internal sealed class LocalServerConfig
{
    private const string PrefsName = "ss14_local_server";
    private const string KeyMapId = "map_id";
    private const string KeyPort = "port";
    private const string KeyLanEnabled = "lan_enabled";
    private const string KeyCustomServerDir = "custom_server_dir";

    public static readonly (string Id, string Label)[] BundledMaps =
    [
        ("Saltern", "Saltern (Classic)"),
        ("Box", "Box Station"),
        ("Bagel", "Bagel Station"),
        ("Marathon", "Marathon Station"),
        ("Packed", "Packed"),
        ("Relic", "Relic"),
        ("Elkridge", "Elkridge Depot"),
        ("Exo", "Exo"),
        ("Hike", "Hike Habitat"),
        ("Plasma", "Plasma"),
        ("TestMap", "Test Station (Tiny)"),
        ("Dev", "Dev"),
        ("Empty", "Empty"),
        ("", "Server / Config Default")
    ];

    public string MapId { get; set; } = "Saltern";
    public int Port { get; set; } = 32124;
    public bool LanEnabled { get; set; }
    public string CustomServerDir { get; set; } = string.Empty;

    public static LocalServerConfig Load(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        var cfg = new LocalServerConfig();
        if (prefs == null)
            return cfg;

        cfg.MapId = prefs.GetString(KeyMapId, "Saltern") ?? "Saltern";
        var port = prefs.GetInt(KeyPort, 32124);
        cfg.Port = port is >= 1024 and <= 65535 ? port : 32124;
        cfg.LanEnabled = prefs.GetBoolean(KeyLanEnabled, false);
        cfg.CustomServerDir = prefs.GetString(KeyCustomServerDir, string.Empty) ?? string.Empty;
        return cfg;
    }

    public void Save(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        var editor = prefs?.Edit();
        if (editor == null)
            return;

        editor.PutString(KeyMapId, MapId ?? string.Empty);
        editor.PutInt(KeyPort, Port is >= 1024 and <= 65535 ? Port : 32124);
        editor.PutBoolean(KeyLanEnabled, LanEnabled);
        editor.PutString(KeyCustomServerDir, CustomServerDir ?? string.Empty);
        editor.Commit();
    }

    public static string GetSandboxDir(string filesDir) => PublicStorage.GetSandboxDir(filesDir);
    public static string GetConsoleLogPath(string filesDir) => Path.Combine(GetSandboxDir(filesDir), "server-console.log");
    public static string GetServerStatePath(string filesDir) => Path.Combine(GetSandboxDir(filesDir), "server.state");
    public static string GetCustomServerImportDir(string filesDir) => Path.Combine(filesDir, "custom_server");

    public static bool TryGetServerStatus(Context context, string filesDir, out string state, out int pid, out int port, out bool lan)
    {
        state = "stopped";
        pid = 0;
        port = 32124;
        lan = false;

        var path = GetServerStatePath(filesDir);
        if (!File.Exists(path))
            return false;

        try
        {
            var parts = File.ReadAllText(path).Trim().Split('|');
            if (parts.Length < 2 || !int.TryParse(parts[0], out pid) || pid <= 0)
                return false;

            if (!IsSandboxProcessAlive(context, pid))
                return false;

            state = parts[1];
            if (parts.Length >= 3 && int.TryParse(parts[2], out var parsedPort))
                port = parsedPort;
            if (parts.Length >= 4 && bool.TryParse(parts[3], out var parsedLan))
                lan = parsedLan;
            return state is "starting" or "ready";
        }
        catch
        {
            return false;
        }
    }

    public static bool IsServerRunning(Context context, string filesDir) =>
        TryGetServerStatus(context, filesDir, out _, out _, out _, out _);

    private static bool IsSandboxProcessAlive(Context context, int pid)
    {
        try
        {
            var am = (ActivityManager?)context.GetSystemService(Context.ActivityService);
            var procs = am?.RunningAppProcesses;
            if (procs != null)
            {
                foreach (var proc in procs)
                {
                    if (proc.Pid == pid)
                        return true;
                }
                return false;
            }
        }
        catch
        {
        }

        return Directory.Exists($"/proc/{pid}");
    }

    public static void WriteServerState(string filesDir, string state, int port, bool lan)
    {
        try
        {
            var dir = GetSandboxDir(filesDir);
            Directory.CreateDirectory(dir);
            var pid = global::Android.OS.Process.MyPid();
            File.WriteAllText(GetServerStatePath(filesDir), $"{pid}|{state}|{port}|{lan}");
        }
        catch
        {
        }
    }

    public static string ReadConsoleTail(string filesDir, int maxBytes = 24576)
    {
        var path = GetConsoleLogPath(filesDir);
        if (!File.Exists(path))
            return string.Empty;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length > maxBytes)
            {
                fs.Seek(-maxBytes, SeekOrigin.End);
                using var readerSkip = new StreamReader(fs);
                readerSkip.ReadLine(); // drop partial first line
                return readerSkip.ReadToEnd();
            }

            using var reader = new StreamReader(fs);
            return reader.ReadToEnd();
        }
        catch
        {
            return string.Empty;
        }
    }

    public static List<string> GetLocalIpv4Addresses()
    {
        var result = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !System.Net.IPAddress.IsLoopback(ua.Address))
                    {
                        result.Add(ua.Address.ToString());
                    }
                }
            }
        }
        catch
        {
        }
        return result;
    }

    public static int ImportSafTree(Context context, global::Android.Net.Uri treeUri, string targetDir)
    {
        if (Directory.Exists(targetDir))
            Directory.Delete(targetDir, true);
        Directory.CreateDirectory(targetDir);

        var rootDocId = DocumentsContract.GetTreeDocumentId(treeUri);
        if (string.IsNullOrEmpty(rootDocId))
            throw new InvalidOperationException("Invalid folder URI.");

        var copied = 0;
        CopySafDirectory(context, treeUri, rootDocId, targetDir, ref copied);
        return copied;
    }

    private static void CopySafDirectory(
        Context context,
        global::Android.Net.Uri treeUri,
        string docId,
        string localDir,
        ref int copied)
    {
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, docId);
        if (childrenUri == null || context.ContentResolver == null)
            return;

        string[] projection =
        [
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType
        ];

        using var cursor = context.ContentResolver.Query(childrenUri, projection, null, null, null);
        if (cursor == null)
            return;

        var idCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        var nameCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        var mimeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);

        while (cursor.MoveToNext())
        {
            var childId = idCol >= 0 ? cursor.GetString(idCol) : null;
            var name = nameCol >= 0 ? cursor.GetString(nameCol) : null;
            var mime = mimeCol >= 0 ? cursor.GetString(mimeCol) : null;
            if (string.IsNullOrEmpty(childId) || string.IsNullOrEmpty(name))
                continue;

            // Skip git metadata or huge build intermediates if user picked a repo/output folder.
            if (name is ".git" or ".vs" or "obj")
                continue;

            var destPath = Path.Combine(localDir, name);
            if (string.Equals(mime, DocumentsContract.Document.MimeTypeDir, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(destPath);
                CopySafDirectory(context, treeUri, childId, destPath, ref copied);
                continue;
            }

            var fileUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, childId);
            if (fileUri == null)
                continue;

            using var input = context.ContentResolver.OpenInputStream(fileUri);
            if (input == null)
                continue;

            using var output = File.Create(destPath);
            input.CopyTo(output);
            copied++;
        }
    }
}
