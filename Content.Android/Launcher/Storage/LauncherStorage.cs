using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Content.Android.Launcher.Models;
using Content.Android.Launcher.Utility;

namespace Content.Android.Launcher.Storage;

public sealed class LauncherData
{
    [JsonPropertyName("accounts")]
    public List<AccountInfo> Accounts { get; set; } = new();

    [JsonPropertyName("activeUserId")]
    public string? ActiveUserId { get; set; }

    [JsonPropertyName("guestUsername")]
    public string GuestUsername { get; set; } = "AndroidPlayer";

    [JsonPropertyName("favorites")]
    public HashSet<string> Favorites { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("favoriteNames")]
    public Dictionary<string, string> FavoriteNames { get; set; } = new();

    [JsonPropertyName("serverFilters")]
    public ServerFilters ServerFilters { get; set; } = new();

    [JsonPropertyName("lastServer")]
    public string? LastServer { get; set; }

    public const string DefaultEngineReleaseBaseUrl = "https://github.com/SolomonNumb1/RobustToolbox/releases/download/android-engines";
    public const string DefaultIssuesNewUrl = "https://github.com/SolomonNumb1/space-station-14-mobile/issues/new";

    [JsonPropertyName("hubUrls")]
    public List<string> HubUrls { get; set; } = [Utility.HubUrls.Default];

    [JsonPropertyName("engineReleaseBaseUrl")]
    public string EngineReleaseBaseUrl { get; set; } = DefaultEngineReleaseBaseUrl;

    [JsonPropertyName("disclaimerAccepted")]
    public bool DisclaimerAccepted { get; set; } = false;

    [JsonPropertyName("serverBuildCache")]
    public Dictionary<string, string> ServerBuildCache { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class LauncherStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _lock = new();
    public LauncherData Data { get; private set; } = new();

    public LauncherStorage(string? baseDir = null)
    {
        var dir = baseDir;
        if (string.IsNullOrEmpty(dir))
        {
            try
            {
                dir = global::Android.App.Application.Context.FilesDir?.AbsolutePath;
            }
            catch
            {
                dir = AppDomain.CurrentDomain.BaseDirectory;
            }
        }

        dir ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "ss14_launcher_data.json");
        Load();
    }

    public void Load()
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(_filePath);
            var legacyPath = !string.IsNullOrEmpty(dir) ? Path.Combine(dir, "launcher_data.json") : null;
            if (!File.Exists(_filePath) && legacyPath != null && File.Exists(legacyPath))
            {
                try { File.Copy(legacyPath, _filePath, true); } catch {}
            }

            try
            {
                if (File.Exists(_filePath))
                {
                    var text = File.ReadAllText(_filePath);
                    var data = JsonSerializer.Deserialize<LauncherData>(text, JsonOptions);
                    if (data != null)
                    {
                        data.HubUrls = HubUrls.WithDefault(data.HubUrls);
                        data.ServerFilters ??= new ServerFilters();
                        if (string.IsNullOrWhiteSpace(data.EngineReleaseBaseUrl))
                            data.EngineReleaseBaseUrl = LauncherData.DefaultEngineReleaseBaseUrl;
                        Data = data;
                        CheckAndImportAuthJson(dir);
                        Save();
                        return;
                    }
                }
            }
            catch
            {
            }

            Data = new LauncherData();
            CheckAndImportAuthJson(dir);
            Save();
        }
    }

    private void CheckAndImportAuthJson(string? dir)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            var authPath = Path.Combine(dir, "auth.json");
            if (Data.Accounts.Count == 0 && File.Exists(authPath))
            {
                var json = File.ReadAllText(authPath);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var user = root.TryGetProperty("username", out var u) ? u.GetString() : null;
                var token = root.TryGetProperty("token", out var t) ? t.GetString() : null;
                var userid = root.TryGetProperty("userId", out var id) ? id.GetString() : (root.TryGetProperty("userid", out var id2) ? id2.GetString() : null);
                if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(userid))
                {
                    var acc = new AccountInfo
                    {
                        UserId = userid,
                        Username = user,
                        Token = token
                    };
                    Data.Accounts.Add(acc);
                    Data.ActiveUserId = userid;
                }
            }
        }
        catch {}
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                var text = JsonSerializer.Serialize(Data, JsonOptions);
                var tempPath = _filePath + ".tmp";
                File.WriteAllText(tempPath, text);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch
            {
            }
        }
    }

    public AccountInfo? GetActiveAccount()
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(Data.ActiveUserId))
                return Data.Accounts.FirstOrDefault();

            return Data.Accounts.FirstOrDefault(a => a.UserId == Data.ActiveUserId)
                   ?? Data.Accounts.FirstOrDefault();
        }
    }

    public void SetActiveAccount(string? userId)
    {
        lock (_lock)
        {
            Data.ActiveUserId = userId;
            Save();
        }
    }

    public void AddOrUpdateAccount(AccountInfo account)
    {
        lock (_lock)
        {
            Data.Accounts.RemoveAll(a => a.UserId == account.UserId || a.Username.Equals(account.Username, StringComparison.OrdinalIgnoreCase));
            Data.Accounts.Add(account);
            Data.ActiveUserId = account.UserId;
            Save();
        }
    }

    public void RemoveAccount(string userId)
    {
        lock (_lock)
        {
            Data.Accounts.RemoveAll(a => a.UserId == userId);
            if (Data.ActiveUserId == userId)
            {
                Data.ActiveUserId = Data.Accounts.FirstOrDefault()?.UserId;
            }
            Save();
        }
    }

    public bool IsFavorite(string address)
    {
        lock (_lock)
        {
            return FindFavorite(address) != null;
        }
    }

    public void ToggleFavorite(string address)
    {
        lock (_lock)
        {
            var existing = FindFavorite(address);
            if (existing == null)
                Data.Favorites.Add(address);
            else
            {
                var key = GetFavoriteKey(existing);
                Data.Favorites.RemoveWhere(value => GetFavoriteKey(value) == key);
                Data.FavoriteNames.Remove(key);
            }
            Save();
        }
    }

    public (string Address, string? Name)[] GetFavorites()
    {
        lock (_lock)
        {
            return Data.Favorites
                .DistinctBy(GetFavoriteKey)
                .Select(address => (address, Data.FavoriteNames.GetValueOrDefault(GetFavoriteKey(address))))
                .ToArray();
        }
    }

    public bool CanSaveFavorite(string address, string? originalAddress)
    {
        lock (_lock)
        {
            if (!UriHelper.TryParseSs14Uri(address, out _))
                return false;

            var existing = FindFavorite(address);
            return existing == null || (originalAddress != null && GetFavoriteKey(existing) == GetFavoriteKey(originalAddress));
        }
    }

    public bool SaveFavorite(string address, string? name, string? originalAddress)
    {
        lock (_lock)
        {
            if (!CanSaveFavorite(address, originalAddress))
                return false;

            if (originalAddress != null)
            {
                var oldKey = GetFavoriteKey(originalAddress);
                Data.Favorites.RemoveWhere(value => GetFavoriteKey(value) == oldKey);
                Data.FavoriteNames.Remove(oldKey);
            }

            Data.Favorites.Add(UriHelper.ParseSs14Uri(address).AbsoluteUri);
            if (!string.IsNullOrWhiteSpace(name))
                Data.FavoriteNames[GetFavoriteKey(address)] = name.Trim();
            Save();
            return true;
        }
    }

    private string? FindFavorite(string address)
    {
        var key = GetFavoriteKey(address);
        return Data.Favorites.FirstOrDefault(value => GetFavoriteKey(value) == key);
    }

    private static string GetFavoriteKey(string address) =>
        UriHelper.TryParseSs14Uri(address, out var uri)
            ? UriHelper.GetServerApiAddress(uri).AbsoluteUri
            : address.Trim().ToLowerInvariant();

    public void SetLastServer(string address)
    {
        lock (_lock)
        {
            Data.LastServer = address;
            Save();
        }
    }

    public void SetGuestUsername(string username)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(username))
            {
                Data.GuestUsername = username.Trim();
                Save();
            }
        }
    }

    // [SolomonNumb1] normalizes server URIs into canonical cache keys regardless of protocol scheme
    public static string NormalizeServerKey(string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return string.Empty;
        var s = address.Trim();
        if (s.StartsWith("ss14s://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
        else if (s.StartsWith("ss14://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        else if (s.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)) s = s[6..];
        return s.TrimEnd('/').ToLowerInvariant();
    }

    public string[] GetServerBuildCandidates(string address, string connectAddress)
    {
        lock (_lock)
        {
            var addressKey = NormalizeServerKey(address);
            var connectKey = NormalizeServerKey(connectAddress);
            var candidates = new List<string>();
            if (Data.ServerBuildCache.TryGetValue(connectKey, out var connectZip))
                candidates.Add(connectZip);
            if (Data.ServerBuildCache.TryGetValue(addressKey, out var addressZip))
                candidates.Add(addressZip);

            // Existing installs only recorded the address entered in the launcher.
            // A matching host can supply a delta base. Each reused file is checked against the new manifest.
            if (TryGetServerHost(connectKey, out var host))
            {
                foreach (var (key, zip) in Data.ServerBuildCache)
                {
                    if (TryGetServerHost(key, out var cachedHost) && string.Equals(host, cachedHost, StringComparison.OrdinalIgnoreCase))
                        candidates.Add(zip);
                }
            }

            return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    private static bool TryGetServerHost(string key, out string host)
    {
        host = Uri.TryCreate($"ss14://{key}", UriKind.Absolute, out var uri) ? uri.Host : string.Empty;
        return host.Length > 0;
    }

    public string[] SetServerBuildZip(string address, string connectAddress, string zipFileName)
    {
        lock (_lock)
        {
            var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in new[] { NormalizeServerKey(address), NormalizeServerKey(connectAddress) })
            {
                if (key.Length == 0)
                    continue;
                if (Data.ServerBuildCache.TryGetValue(key, out var previous))
                    replaced.Add(previous);
                Data.ServerBuildCache[key] = zipFileName;
            }

            Save();
            replaced.ExceptWith(Data.ServerBuildCache.Values);
            return replaced.ToArray();
        }
    }

    public void ClearServerBuildCache()
    {
        lock (_lock)
        {
            Data.ServerBuildCache.Clear();
            Save();
        }
    }
}
