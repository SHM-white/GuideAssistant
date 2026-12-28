using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace GuideAssistant.Services;

public enum VideoSiteKind
{
    Generic,
    Bilibili,
    YouTube
}

public sealed record ParsedVideoInfo(
    VideoSiteKind Site,
    string VideoId,
    int Page,
    double? TimestampSeconds,
    string CanonicalKey);

public interface ISiteAdapter
{
    VideoSiteKind Kind { get; }
    bool CanHandle(Uri uri);
    bool TryParseVideo(Uri uri, out ParsedVideoInfo info);
    string BuildTimestampUrl(Uri uri, double seconds);
}

public static class SiteAdapterRegistry
{
    private static readonly ISiteAdapter Bilibili = new BilibiliSiteAdapter();
    private static readonly ISiteAdapter YouTube = new YouTubeSiteAdapter();
    private static readonly ISiteAdapter Generic = new GenericSiteAdapter();

    public static ISiteAdapter Resolve(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? ResolveAdapter(uri) : Generic;

    public static bool TryParseVideo(string? url, out ParsedVideoInfo info)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return ResolveAdapter(uri).TryParseVideo(uri, out info);

        info = null!;
        return false;
    }

    public static string BuildTimestampUrl(string? url, double seconds)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !SiteAdapterUrl.IsHttpUri(uri))
            return url ?? "";

        return ResolveAdapter(uri).BuildTimestampUrl(uri, seconds);
    }

    private static ISiteAdapter ResolveAdapter(Uri uri)
    {
        if (Bilibili.CanHandle(uri))
            return Bilibili;
        if (YouTube.CanHandle(uri))
            return YouTube;
        return Generic;
    }
}

internal sealed class BilibiliSiteAdapter : ISiteAdapter
{
    private static readonly Regex VideoPath = new(@"\A/video/[Bb][Vv]([0-9A-Za-z]{10})/?\z");

    public VideoSiteKind Kind => VideoSiteKind.Bilibili;

    public bool CanHandle(Uri uri) =>
        SiteAdapterUrl.IsHttpUri(uri) && SiteAdapterUrl.IsHostOrSubdomain(uri, "bilibili.com");

    public bool TryParseVideo(Uri uri, out ParsedVideoInfo info)
    {
        info = null!;
        if (!CanHandle(uri))
            return false;

        var match = VideoPath.Match(uri.AbsolutePath);
        if (!match.Success)
            return false;

        var videoId = "BV" + match.Groups[1].Value;
        var page = int.TryParse(SiteAdapterUrl.GetQueryValue(uri, "p"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var part) && part >= 1 ? part : 1;
        var timestamp = SiteAdapterUrl.ParseNumericTimestamp(SiteAdapterUrl.GetQueryValue(uri, "t"));
        info = new ParsedVideoInfo(Kind, videoId, page, timestamp, $"bilibili:{videoId}#p{page}");
        return true;
    }

    public string BuildTimestampUrl(Uri uri, double seconds) => SiteAdapterUrl.BuildTimestampUrl(uri, seconds);
}

internal sealed class YouTubeSiteAdapter : ISiteAdapter
{
    private const string ShortsPrefix = "/shorts/";
    private static readonly Regex VideoId = new(@"\A[0-9A-Za-z_-]+\z");
    private static readonly Regex TimestampDuration = new(
        @"\A(?:(?<hours>[0-9]+)h)?(?:(?<minutes>[0-9]+)m)?(?:(?<seconds>[0-9]+(?:\.[0-9]+)?)s)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public VideoSiteKind Kind => VideoSiteKind.YouTube;

    public bool CanHandle(Uri uri) =>
        SiteAdapterUrl.IsHttpUri(uri)
        && (IsShortLink(uri) || SiteAdapterUrl.IsHostOrSubdomain(uri, "youtube.com"));

    public bool TryParseVideo(Uri uri, out ParsedVideoInfo info)
    {
        info = null!;
        if (!CanHandle(uri))
            return false;

        var path = uri.AbsolutePath.TrimEnd('/');
        string? videoId;
        if (IsShortLink(uri))
            videoId = path.Length > 1 ? Uri.UnescapeDataString(path[1..]) : null;
        else if (path == "/watch")
            videoId = SiteAdapterUrl.GetQueryValue(uri, "v");
        else if (path.StartsWith(ShortsPrefix, StringComparison.Ordinal))
            videoId = Uri.UnescapeDataString(path[ShortsPrefix.Length..]);
        else
            return false;

        if (videoId is null || !VideoId.IsMatch(videoId))
            return false;

        var timestamp = ParseTimestamp(SiteAdapterUrl.GetQueryValue(uri, "t"));
        info = new ParsedVideoInfo(Kind, videoId, 1, timestamp, $"youtube:{videoId}");
        return true;
    }

    public string BuildTimestampUrl(Uri uri, double seconds) => SiteAdapterUrl.BuildTimestampUrl(uri, seconds);

    private static bool IsShortLink(Uri uri) =>
        string.Equals(uri.Host, "youtu.be", StringComparison.OrdinalIgnoreCase);

    private static double? ParseTimestamp(string? value)
    {
        var numericSeconds = SiteAdapterUrl.ParseNumericTimestamp(value);
        if (numericSeconds.HasValue || string.IsNullOrWhiteSpace(value))
            return numericSeconds;

        var match = TimestampDuration.Match(value.Trim());
        if (!match.Success)
            return null;

        var seconds = ReadComponent(match.Groups["hours"]) * 3600
            + ReadComponent(match.Groups["minutes"]) * 60
            + ReadComponent(match.Groups["seconds"]);
        return double.IsFinite(seconds) ? seconds : null;
    }

    private static double ReadComponent(Group component) =>
        component.Success ? double.Parse(component.Value, CultureInfo.InvariantCulture) : 0;
}

internal sealed class GenericSiteAdapter : ISiteAdapter
{
    public VideoSiteKind Kind => VideoSiteKind.Generic;

    public bool CanHandle(Uri uri) => SiteAdapterUrl.IsHttpUri(uri);

    public bool TryParseVideo(Uri uri, out ParsedVideoInfo info)
    {
        info = null!;
        return false;
    }

    public string BuildTimestampUrl(Uri uri, double seconds) => SiteAdapterUrl.BuildTimestampUrl(uri, seconds);
}

internal static class SiteAdapterUrl
{
    internal static bool IsHttpUri(Uri uri) =>
        uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    internal static bool IsHostOrSubdomain(Uri uri, string domain) =>
        string.Equals(uri.Host, domain, StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    internal static string? GetQueryValue(Uri uri, string key)
    {
        foreach (var parameter in GetQueryParameters(uri))
        {
            var separator = parameter.IndexOf('=');
            if (HasQueryKey(parameter, separator, key))
                return separator < 0 ? "" : WebUtility.UrlDecode(parameter[(separator + 1)..]);
        }

        return null;
    }

    internal static double? ParseNumericTimestamp(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
        && double.IsFinite(seconds) ? seconds : null;

    internal static string BuildTimestampUrl(Uri uri, double seconds)
    {
        var wholeSeconds = double.IsFinite(seconds) && seconds > 0 ? Math.Floor(seconds) : 0;
        var timestamp = "t=" + wholeSeconds.ToString("F0", CultureInfo.InvariantCulture);
        var query = new List<string>();
        var timestampAdded = false;

        foreach (var parameter in GetQueryParameters(uri))
        {
            if (!HasQueryKey(parameter, parameter.IndexOf('='), "t"))
            {
                query.Add(parameter);
            }
            else if (!timestampAdded)
            {
                query.Add(timestamp);
                timestampAdded = true;
            }
        }

        if (!timestampAdded)
            query.Add(timestamp);

        return uri.GetLeftPart(UriPartial.Path) + "?" + string.Join("&", query) + uri.Fragment;
    }

    private static string[] GetQueryParameters(Uri uri) =>
        uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped)
            .Split('&', StringSplitOptions.RemoveEmptyEntries);

    private static bool HasQueryKey(string parameter, int separator, string key)
    {
        var name = separator < 0 ? parameter : parameter[..separator];
        return string.Equals(WebUtility.UrlDecode(name), key, StringComparison.OrdinalIgnoreCase);
    }
}
