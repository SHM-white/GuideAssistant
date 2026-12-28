using System.Globalization;
using System.Text.RegularExpressions;

namespace GuideAssistant.Services;

public static class VideoProgressPolicy
{
    public static bool TryBuildVideoKey(string? url, out string videoKey)
    {
        videoKey = "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !(uri.Host.Equals("bilibili.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase)) ||
            !uri.AbsolutePath.StartsWith("/video/", StringComparison.OrdinalIgnoreCase))
            return false;

        var match = Regex.Match(uri.AbsolutePath, @"[Bb][Vv][0-9A-Za-z]{10}");
        if (!match.Success) return false;

        var bvid = "BV" + match.Value[2..];
        var page = 1;
        var pageValue = GetQueryValues(uri, "p").FirstOrDefault();
        if (int.TryParse(pageValue, CultureInfo.InvariantCulture, out var parsedPage) && parsedPage >= 1)
            page = parsedPage;

        videoKey = $"{bvid}#p{page}";
        return true;
    }

    public static bool HasExplicitTimestamp(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;

        foreach (var value in GetQueryValues(uri, "t"))
        {
            if (double.TryParse(value, CultureInfo.InvariantCulture, out var seconds) &&
                double.IsFinite(seconds) && seconds > 0)
                return true;
        }

        return false;
    }

    public static bool ShouldPersistProgress(double currentSeconds, double durationSeconds,
        double minSaveSeconds = 5.0, double nearEndMarginSeconds = 10.0) =>
        double.IsFinite(currentSeconds) && currentSeconds >= minSaveSeconds &&
        (!double.IsFinite(durationSeconds) || durationSeconds <= 0 || currentSeconds < durationSeconds - nearEndMarginSeconds);

    public static bool ShouldClearCompleted(double currentSeconds, double durationSeconds,
        double minSaveSeconds = 5.0, double nearEndMarginSeconds = 10.0) =>
        double.IsFinite(currentSeconds) && double.IsFinite(durationSeconds) && durationSeconds > minSaveSeconds &&
        currentSeconds >= durationSeconds - nearEndMarginSeconds;

    public static bool ShouldAutoResume(double savedSeconds, double durationSeconds, string? url) =>
        !HasExplicitTimestamp(url) && ShouldPersistProgress(savedSeconds, durationSeconds);

    private static IEnumerable<string> GetQueryValues(Uri uri, string name)
    {
        var query = uri.Query;
        if (query.Length == 0) yield break;

        foreach (var parameter in query[1..].Split('&'))
        {
            var separator = parameter.IndexOf('=');
            if (separator >= 0 && Uri.UnescapeDataString(parameter[..separator]).Equals(name, StringComparison.OrdinalIgnoreCase))
                yield return Uri.UnescapeDataString(parameter[(separator + 1)..]);
        }
    }
}
