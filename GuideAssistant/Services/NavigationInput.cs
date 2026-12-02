using System;
using System.Text.RegularExpressions;

namespace GuideAssistant.Services;

/// <summary>Resolves the toolbar's address or search text without touching the WebView.</summary>
internal static class NavigationInput
{
    private static readonly Regex BilibiliId = new(@"\A[Bb][Vv][A-Za-z0-9]{10}\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex SharedWebLink = new(
        @"(?<![A-Za-z0-9/])(?:https?://|(?=(?:b23\.tv|(?:[A-Za-z0-9-]+\.)*bilibili\.com)/))[^\s<>""'，。！？；、“”【】（）]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ExplicitScheme = new(@"\A[A-Za-z][A-Za-z0-9+.-]*:",
        RegexOptions.CultureInvariant);

    internal static string? Resolve(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var text = input.Trim();

        if (BilibiliId.IsMatch(text))
            return $"https://www.bilibili.com/video/BV{text[2..]}";

        if (!ContainsWhitespace(text))
        {
            if (TryWebUri(text, out var absolute))
                return absolute!.AbsoluteUri;

            if (TryWebUri("https://" + text, out var bare) && IsAddressHost(bare!))
                return bare!.AbsoluteUri;

            // Do not navigate to file:, javascript:, or custom protocol handlers.
            if (ExplicitScheme.IsMatch(text))
                return null;
        }

        foreach (Match match in SharedWebLink.Matches(text))
        {
            var candidate = match.Value.TrimEnd('.', ',', ';', '!', '?', ')', ']', '}');
            if (!TryWebUri(candidate, out var link) && !TryWebUri("https://" + candidate, out link))
                continue;

            if (IsBilibiliHost(link!.IdnHost))
                return link.AbsoluteUri;
        }

        // An explicit non-web URI is not a search, even if its payload has spaces.
        if (ExplicitScheme.IsMatch(text) && !text.StartsWith("http:", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
            return null;

        return $"https://www.bing.com/search?q={Uri.EscapeDataString(text)}";
    }

    private static bool TryWebUri(string candidate, out Uri? uri)
    {
        return Uri.TryCreate(candidate, UriKind.Absolute, out uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            uri.HostNameType != UriHostNameType.Unknown && uri.HostNameType != UriHostNameType.Basic &&
            uri.UserInfo.Length == 0;
    }

    private static bool IsAddressHost(Uri uri) =>
        uri.HostNameType == UriHostNameType.IPv4 || uri.HostNameType == UriHostNameType.IPv6 ||
        uri.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        uri.IdnHost.TrimEnd('.').Contains('.');

    private static bool IsBilibiliHost(string host)
    {
        host = host.TrimEnd('.');
        return host.Equals("b23.tv", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("bilibili.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsWhitespace(string value)
    {
        foreach (var character in value)
        {
            if (char.IsWhiteSpace(character)) return true;
        }
        return false;
    }
}
