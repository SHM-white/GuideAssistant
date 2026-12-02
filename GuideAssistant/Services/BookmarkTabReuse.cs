using System;
using System.Collections.Generic;
using System.Linq;

namespace GuideAssistant.Services;

internal static class BookmarkTabReuse
{
    internal static T? Find<T>(IEnumerable<T> tabs, T? activeTab, string requestedUrl, Func<T, string> tabUrl)
        where T : class
    {
        // Opening a saved moment must start at that time again, not resume the
        // matching tab wherever the user has played it to since opening it.
        if (IsBilibiliMoment(requestedUrl))
            return null;

        // Keep the full address, including part index, query, and fragment.
        if (activeTab != null && string.Equals(tabUrl(activeTab), requestedUrl, StringComparison.Ordinal))
            return activeTab;
        return tabs.FirstOrDefault(tab => string.Equals(tabUrl(tab), requestedUrl, StringComparison.Ordinal));
    }

    private static bool IsBilibiliMoment(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
            return false;
        var host = uri.IdnHost.TrimEnd('.');
        return (host.Equals("bilibili.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase)) &&
            uri.AbsolutePath.StartsWith("/video/", StringComparison.OrdinalIgnoreCase) &&
            uri.Query.TrimStart('?').Split('&').Any(part =>
                part.StartsWith("t=", StringComparison.OrdinalIgnoreCase));
    }
}
