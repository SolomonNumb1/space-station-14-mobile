using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Content.Android.Launcher.Models;
using Content.Android.Launcher.Utility;

namespace Content.Android.Launcher.Api;

public sealed record HubFetchResult(
    List<ServerListEntry> Servers,
    bool AnyHubSucceeded,
    string? ErrorMessage);

public sealed class HubClient
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new global::Xamarin.Android.Net.AndroidMessageHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SS14.Android/1.5.1");
        return client;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public async Task<List<ServerListEntry>> FetchAllServersAsync(IEnumerable<string> hubUrls, CancellationToken ct = default)
    {
        var res = await FetchAllServersWithStatusAsync(hubUrls, ct).ConfigureAwait(false);
        return res.Servers;
    }

    public async Task<HubFetchResult> FetchAllServersWithStatusAsync(IEnumerable<string> hubUrls, CancellationToken ct = default)
    {
        var hubs = hubUrls.Select(url => HubUrls.TryNormalize(url, out var hub) ? hub : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal);
        var responses = await Task.WhenAll(hubs.Select(hub => FetchHubAsync(hub, ct))).ConfigureAwait(false);
        var servers = new Dictionary<string, ServerListEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var response in responses)
        {
            foreach (var entry in response.Servers)
            {
                if (!string.IsNullOrWhiteSpace(entry.Address))
                    servers.TryAdd(entry.Address, entry);
            }
        }

        return new HubFetchResult(new List<ServerListEntry>(servers.Values),
            responses.Any(response => response.AnyHubSucceeded), responses.LastOrDefault(response => response.ErrorMessage != null)?.ErrorMessage);
    }

    private static async Task<HubFetchResult> FetchHubAsync(string hub, CancellationToken ct)
    {
        string? error = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            if (attempt > 1)
                await Task.Delay(900, ct).ConfigureAwait(false);

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(18));
                var entries = await Http.GetFromJsonAsync<ServerListEntry[]>(hub + "api/servers", JsonOptions, timeout.Token)
                    .ConfigureAwait(false);
                var servers = entries?.Select(entry => entry with { HubAddress = hub }).ToList() ?? [];
                return new HubFetchResult(servers, true, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                global::Android.Util.Log.Warn("SS14Launcher", $"Failed to fetch servers from {hub} (attempt {attempt}/2): {ex.Message}");
            }
        }

        return new HubFetchResult([], false, error);
    }

    public async Task<ServerStatus?> FetchServerStatusAsync(string address, CancellationToken ct)
    {
        if (!UriHelper.TryParseSs14Uri(address, out var uri))
            return null;

        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        requestTimeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            return await Http.GetFromJsonAsync<ServerStatus>(UriHelper.GetServerStatusAddress(uri), JsonOptions, requestTimeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    public async Task<ServerInfo?> FetchServerInfoAsync(string address, string? fallbackHubUrl = null, CancellationToken ct = default)
    {
        if (!UriHelper.TryParseSs14Uri(address, out var parsedAddress))
        {
            global::Android.Util.Log.Error("SS14Launcher", $"Invalid SS14 URI: {address}");
            return null;
        }

        var infoAddr = UriHelper.GetServerInfoAddress(parsedAddress);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            if (attempt > 1)
            {
                try { await Task.Delay(500, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));

                global::Android.Util.Log.Info("SS14Launcher", $"Querying direct server info (attempt {attempt}): {infoAddr}");
                var info = await Http.GetFromJsonAsync<ServerInfo>(infoAddr, JsonOptions, cts.Token).ConfigureAwait(false);
                if (info != null)
                {
                    PostProcessServerInfo(info, parsedAddress);
                    global::Android.Util.Log.Info("SS14Launcher", $"Direct server info succeeded: connect={info.ConnectAddress}, acz={info.Build?.Acz}, manifest={info.Build?.ManifestUrl}");
                    return info;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("SS14Launcher", $"Direct /info query to {infoAddr} failed (attempt {attempt}): {ex.Message}");
            }
        }

        var hub = fallbackHubUrl ?? HubUrls.Default;
        if (!hub.EndsWith('/')) hub += "/";

        var normalized = address.Trim();
        if (!normalized.Contains("://", StringComparison.Ordinal))
            normalized = "ss14://" + normalized;

        var candidates = new List<string>(3);
        void AddCandidate(string value)
        {
            if (!string.IsNullOrEmpty(value) && !candidates.Contains(value, StringComparer.Ordinal))
                candidates.Add(value);
        }

        AddCandidate(normalized);
        AddCandidate(normalized.TrimEnd('/'));
        AddCandidate(parsedAddress.ToString());

        foreach (var candidateUrl in candidates)
        {
            try
            {
                var hubInfoUrl = $"{hub}api/servers/info?url={Uri.EscapeDataString(candidateUrl)}";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));

                global::Android.Util.Log.Info("SS14Launcher", $"Querying hub server info: {hubInfoUrl}");
                var info = await Http.GetFromJsonAsync<ServerInfo>(hubInfoUrl, JsonOptions, cts.Token);
                if (info != null)
                {
                    PostProcessServerInfo(info, parsedAddress);
                    global::Android.Util.Log.Info("SS14Launcher", $"Hub server info succeeded: connect={info.ConnectAddress}, acz={info.Build?.Acz}");
                    return info;
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("SS14Launcher", $"Hub server info query failed for '{candidateUrl}': {ex.Message}");
            }
        }

        return null;
    }

    public static void PostProcessServerInfo(ServerInfo info, Uri serverAddress)
    {
        if (info.Build is { } buildInfo && (buildInfo.Acz || string.IsNullOrEmpty(buildInfo.DownloadUrl)))
        {
            var acz = buildInfo.Acz;
            var apiAddress = UriHelper.GetServerApiAddress(serverAddress);

            if (string.IsNullOrEmpty(buildInfo.DownloadUrl))
                buildInfo.DownloadUrl = new Uri(apiAddress, "client.zip").ToString();

            if (acz)
            {
                if (string.IsNullOrEmpty(buildInfo.ManifestUrl))
                    buildInfo.ManifestUrl = new Uri(apiAddress, "manifest.txt").ToString();

                if (string.IsNullOrEmpty(buildInfo.ManifestDownloadUrl))
                    buildInfo.ManifestDownloadUrl = new Uri(apiAddress, "download").ToString();
            }
        }
    }
}
