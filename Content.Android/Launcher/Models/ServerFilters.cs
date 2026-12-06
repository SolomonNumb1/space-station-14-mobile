using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Content.Android.Launcher.Models;

public enum ServerFilterGroup
{
    Language,
    Region,
    RolePlay,
    Hub
}

public sealed partial class ServerFilters
{
    public const string Unspecified = "";

    public HashSet<string> Languages { get; set; } = new();
    public HashSet<string> Regions { get; set; } = new();
    public HashSet<string> RolePlay { get; set; } = new();
    public HashSet<string> Hubs { get; set; } = new();
    public HashSet<bool> AgeRestrictions { get; set; } = new();
    public HashSet<bool> Whitelist { get; set; } = new();
    public bool HideEmpty { get; set; }
    public bool HideFull { get; set; }
    public int? MinimumPlayers { get; set; }
    public int? MaximumPlayers { get; set; }

    public HashSet<string> Selected(ServerFilterGroup group) => group switch
    {
        ServerFilterGroup.Language => Languages,
        ServerFilterGroup.Region => Regions,
        ServerFilterGroup.RolePlay => RolePlay,
        ServerFilterGroup.Hub => Hubs,
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };

    private static string Prefix(ServerFilterGroup group) => group switch
    {
        ServerFilterGroup.Language => "lang:",
        ServerFilterGroup.Region => "region:",
        ServerFilterGroup.RolePlay => "rp:",
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };

    public static IEnumerable<string> GetOptions(IEnumerable<ServerListEntry> servers, ServerFilterGroup group)
    {
        if (group == ServerFilterGroup.Hub)
            return servers.Select(server => server.HubAddress).OfType<string>()
                .Where(hub => hub.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

        return servers.SelectMany(server => TagValues(GetTags(server), group))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public bool IsActive(IReadOnlyCollection<ServerListEntry> servers) =>
        HideEmpty || HideFull || MinimumPlayers.HasValue || MaximumPlayers.HasValue ||
        AgeRestrictions.Count == 1 || Whitelist.Count == 1 ||
        GetActiveChoices(servers, ServerFilterGroup.Language).Count > 0 ||
        GetActiveChoices(servers, ServerFilterGroup.Region).Count > 0 ||
        GetActiveChoices(servers, ServerFilterGroup.RolePlay).Count > 0 ||
        GetActiveChoices(servers, ServerFilterGroup.Hub).Count > 0;

    public IEnumerable<ServerListEntry> Apply(IEnumerable<ServerListEntry> matches, IReadOnlyCollection<ServerListEntry> all)
    {
        var languages = GetActiveChoices(all, ServerFilterGroup.Language);
        var regions = GetActiveChoices(all, ServerFilterGroup.Region);
        var rolePlay = GetActiveChoices(all, ServerFilterGroup.RolePlay);
        var hubs = GetActiveChoices(all, ServerFilterGroup.Hub);
        var age = AgeRestrictions.Count == 1 ? AgeRestrictions.Single() : (bool?)null;
        var whitelist = Whitelist.Count == 1 ? Whitelist.Single() : (bool?)null;

        return matches.Where(server =>
        {
            var players = server.StatusData?.Players ?? 0;
            var max = server.StatusData?.SoftMaxPlayers ?? 0;
            if ((HideEmpty && players == 0) || (HideFull && max > 0 && players >= max) ||
                players < MinimumPlayers || players > MaximumPlayers)
                return false;

            if (hubs.Count > 0 && server.HubAddress is { } hub && !hubs.Contains(hub))
                return false;

            if (age == null && whitelist == null && languages.Count == 0 && regions.Count == 0 && rolePlay.Count == 0)
                return true;

            var tags = GetTags(server);
            return (age == null || age == tags.Contains("18+", StringComparer.OrdinalIgnoreCase)) &&
                (whitelist == null || whitelist == tags.Contains("whitelist", StringComparer.OrdinalIgnoreCase)) &&
                MatchesTags(tags, ServerFilterGroup.Language, languages) &&
                MatchesTags(tags, ServerFilterGroup.Region, regions) &&
                MatchesTags(tags, ServerFilterGroup.RolePlay, rolePlay);
        });
    }

    private HashSet<string> GetActiveChoices(IReadOnlyCollection<ServerListEntry> servers, ServerFilterGroup group)
    {
        var selected = Selected(group);
        var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0)
            return available;

        available.UnionWith(GetOptions(servers, group));
        if (group != ServerFilterGroup.Hub)
            available.Add(Unspecified);
        available.IntersectWith(selected);
        return available;
    }

    private static bool MatchesTags(string[] tags, ServerFilterGroup group, HashSet<string> allowed)
    {
        if (allowed.Count == 0)
            return true;

        var values = TagValues(tags, group).ToArray();
        return values.Length == 0 ? allowed.Contains(Unspecified) : values.Any(allowed.Contains);
    }

    private static IEnumerable<string> TagValues(string[] tags, ServerFilterGroup group)
    {
        var prefix = Prefix(group);
        foreach (var tag in tags)
        {
            if (string.IsNullOrEmpty(tag) || !tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || tag.Length == prefix.Length)
                continue;

            var value = tag[prefix.Length..].ToLowerInvariant();
            if (group == ServerFilterGroup.Language)
            {
                var separator = value.IndexOf('-');
                if (separator > 0)
                    value = value[..separator];
            }
            yield return value;
        }
    }

    private static string[] GetTags(ServerListEntry server)
    {
        var tags = server.StatusData?.Tags ?? [];
        if (tags.Contains("no_tag_infer", StringComparer.OrdinalIgnoreCase))
            return tags;

        // Current hubs supply inferred tags. Older cached entries and hubs can omit them.
        var inferred = server.InferredTags ?? InferTags(server.StatusData?.Name ?? "", tags);
        return inferred.Length == 0 ? tags : [..tags, ..inferred];
    }

    private static string[] InferTags(string name, string[] tags)
    {
        var labels = ServerNameTags().Matches(name)
            .Select(match => match.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inferred = new List<string>();
        if (!TagValues(tags, ServerFilterGroup.Language).Any())
        {
            if (labels.Contains("en")) inferred.Add("lang:en");
            else if (labels.Contains("ru") || labels.Contains("rus")) inferred.Add("lang:ru");
        }
        if (labels.Overlaps(["18+", "+18", "18", "ERP"]))
            inferred.Add("18+");
        if (labels.Overlaps(["wl", "whitelist", "whitelisted"]))
            inferred.Add("whitelist");
        if (!TagValues(tags, ServerFilterGroup.RolePlay).Any())
        {
            if (labels.Contains("nrp")) inferred.Add("rp:none");
            else if (labels.Contains("lrp")) inferred.Add("rp:low");
            else if (labels.Contains("mrp")) inferred.Add("rp:med");
            else if (labels.Contains("hrp")) inferred.Add("rp:high");
        }
        return inferred.ToArray();
    }

    [GeneratedRegex(@"\[(.*?)\]")]
    private static partial Regex ServerNameTags();
}
