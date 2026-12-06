using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Content.Android.Launcher.Utility;

internal static class HubUrls
{
    internal const string Default = "https://hub.spacestation14.com/";

    internal static bool TryNormalize(string? value, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;

        normalized = uri.AbsoluteUri.TrimEnd('/') + "/";
        return true;
    }

    internal static List<string> WithDefault(IEnumerable<string>? urls) =>
        new[] { Default }.Concat((urls ?? []).Select(url => TryNormalize(url, out var normalized) ? normalized : null)
            .OfType<string>()).Distinct(StringComparer.Ordinal).ToList();
}
