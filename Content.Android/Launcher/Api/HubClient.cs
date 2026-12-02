using System;
using System.Collections.Generic;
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
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SS14.Android/1.4.1");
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
        var result = new Dictionary<string, ServerListEntry>(StringComparer.OrdinalIgnoreCase);
        var anySucceeded = false;
        string? lastError = null;

        foreach (var rawHub in hubUrls)
        {
            if (string.IsNullOrWhiteSpace(rawHub)) continue;

            var hubUrl = rawHub.Trim();
            if (!hubUrl.EndsWith('/')) hubUrl += "/";

            var endpoint = hubUrl + "api/servers";
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                if (attempt > 1)
                {
                    try { await Task.Delay(900, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }

                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(18));

                    var entries = await Http.GetFromJsonAsync<ServerListEntry[]>(endpoint, JsonOptions, cts.Token).ConfigureAwait(false);
                    anySucceeded = true;
                    if (entries != null)
                    {
                        foreach (var entry in entries)
                        {
                            if (string.IsNullOrWhiteSpace(entry.Address)) continue;
                            if (!result.ContainsKey(entry.Address))
                            {
                                result[entry.Address] = entry;
                            }
                        }
                    }
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    global::Android.Util.Log.Warn("SS14Launcher", $"Failed to fetch servers from {hubUrl} (attempt {attempt}/2): {ex.Message}");
                }
            }
        }

        return new HubFetchResult(new List<ServerListEntry>(result.Values), anySucceeded, lastError);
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

        var hub = fallbackHubUrl ?? "https://hub.spacestation14.com/";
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
