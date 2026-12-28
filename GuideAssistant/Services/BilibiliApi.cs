using System.Net;
using System.Net.Http;
using System.Text.Json;
using Serilog;

namespace GuideAssistant.Services;

public class BilibiliApi
{
    private readonly HttpClient _http;
    private string? _cookieHeader;

    // Intercepted subtitle data from WebView2 fetch interceptor (keyed by bvid and part)
    private static readonly Dictionary<string, SubtitleData> InterceptedCache = new();

    public BilibiliApi()
    {
        _http = new HttpClient();
        _http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        _http.DefaultRequestHeaders.Add("Referer", "https://www.bilibili.com");
        _http.DefaultRequestHeaders.Add("Origin", "https://www.bilibili.com");
    }

    /// <summary>Set cookies extracted from WebView2 for API authentication.</summary>
    public void SetCookies(string cookies)
    {
        if (string.IsNullOrEmpty(cookies)) return;
        _cookieHeader = cookies;
        _http.DefaultRequestHeaders.Remove("Cookie");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookies);
        Log.Information("BilibiliApi: cookies set (length={Len})", cookies.Length);
    }

    /// <summary>Store subtitle data intercepted from WebView2 fetch/XHR.</summary>
    public static void CacheInterceptedSubtitle(string bvid, string jsonBody, int page = 1)
    {
        var normalizedPage = Math.Max(1, page);
        var key = BuildVideoKey(bvid, normalizedPage);

        try
        {
            using var doc = JsonDocument.Parse(jsonBody);
            var body = doc.RootElement.GetProperty("body");
            var items = new List<SubtitleItem>();
            foreach (var item in body.EnumerateArray())
            {
                items.Add(new SubtitleItem
                {
                    From = item.GetProperty("from").GetDouble(),
                    To = item.GetProperty("to").GetDouble(),
                    Content = item.GetProperty("content").GetString() ?? ""
                });
            }
            lock (InterceptedCache)
            {
                InterceptedCache[key] = new SubtitleData { Page = normalizedPage, Items = items };
            }
            Log.Information("BilibiliApi: intercepted subtitle cached for {VideoKey}, {Count} items", key, items.Count);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "BilibiliApi: failed to parse intercepted subtitle for {VideoKey}", key);
        }
    }

    public static SubtitleData? GetInterceptedSubtitle(string bvid, int page = 1)
    {
        lock (InterceptedCache)
        {
            return InterceptedCache.GetValueOrDefault(BuildVideoKey(bvid, page));
        }
    }

    public async Task<SubtitleData?> GetSubtitle(string url)
    {
        try
        {
            var bvid = ExtractBvid(url);
            if (bvid == null) return null;

            var page = ExtractPartNumber(url);
            var videoKey = BuildVideoKey(bvid, page);

            // Check intercepted cache first (data captured from WebView2 fetch)
            var cached = GetInterceptedSubtitle(bvid, page);
            if (cached != null)
            {
                Log.Information("BilibiliApi: using intercepted subtitle for {VideoKey}, {Count} items", videoKey, cached.Items.Count);
                return cached;
            }

            // Get video info
            var apiUrl = $"https://api.bilibili.com/x/web-interface/view?bvid={bvid}";
            var response = await _http.GetStringAsync(apiUrl);
            using var doc = JsonDocument.Parse(response);
            var data = doc.RootElement.GetProperty("data");
            var cid = ResolvePageCid(data, page);
            if (!cid.HasValue)
            {
                Log.Warning("BilibiliApi: no cid in response for {VideoKey}", videoKey);
                return null;
            }
            var aid = data.TryGetProperty("aid", out var aidEl) ? aidEl.GetInt64() : 0L;
            Log.Information("BilibiliApi: video={VideoKey} aid={Aid} cid={Cid}", videoKey, aid, cid.Value);

            // Get player info (subtitles) — use wbi/v2 endpoint which is more stable
            var playerUrl = $"https://api.bilibili.com/x/player/wbi/v2?aid={aid}&cid={cid.Value}";
            var playerResponse = await _http.GetStringAsync(playerUrl);
            using var playerDoc = JsonDocument.Parse(playerResponse);
            var playerData = playerDoc.RootElement.GetProperty("data");

            if (!playerData.TryGetProperty("subtitle", out var subtitleWrap))
            {
                Log.Debug("BilibiliApi: no subtitle field in player response for {Bvid}", bvid);
                return null;
            }
            if (!subtitleWrap.TryGetProperty("subtitles", out var subtitleJson))
            {
                Log.Debug("BilibiliApi: no subtitles array in response for {Bvid}", bvid);
                return null;
            }

            Log.Debug("BilibiliApi: subtitle candidate languages: {Langs}",
                string.Join(",", subtitleJson.EnumerateArray().Select(s =>
                {
                    try { return s.GetProperty("lan").GetString() ?? "?"; }
                    catch { return "?"; }
                })));

            if (subtitleJson.GetArrayLength() == 0) return null;

            // Dump subtitle candidates for debugging
            foreach (var sub in subtitleJson.EnumerateArray())
            {
                try
                {
                    var raw = sub.GetRawText();
                    Log.Information("BilibiliApi: subtitle candidate raw={Raw}", raw);
                }
                catch { }
            }

            // Prefer Chinese subtitle (including AI-generated)
            var subtitle = subtitleJson.EnumerateArray()
                .FirstOrDefault(s =>
                {
                    var lan = s.GetProperty("lan").GetString();
                    return lan == "zh-CN" || lan == "zh-Hans" || lan == "ai-zh" ||
                           (s.TryGetProperty("lan_doc", out var ld) &&
                            (ld.GetString()?.Contains("中文") == true || ld.GetString()?.Contains("AI") == true));
                });

            // Fallback to first
            if (subtitle.ValueKind == JsonValueKind.Undefined)
                subtitle = subtitleJson[0];

            // Try subtitle_url first, fallback to url field
            var subtitleUrl = "";
            if (subtitle.TryGetProperty("subtitle_url", out var surl) && !string.IsNullOrWhiteSpace(surl.GetString()))
            {
                subtitleUrl = surl.GetString()!;
            }
            else if (subtitle.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
            {
                subtitleUrl = u.GetString()!;
            }

            if (string.IsNullOrWhiteSpace(subtitleUrl))
            {
                Log.Warning("BilibiliApi: subtitle URL is empty for bvid={Bvid}", bvid);
                return null;
            }

            if (!subtitleUrl.StartsWith("http"))
                subtitleUrl = $"https:{subtitleUrl}";

            var lan = subtitle.GetProperty("lan").GetString() ?? "?";
            Log.Information("BilibiliApi: fetching subtitle lang={Lang} url={Url}", lan, subtitleUrl);

            var subtitleContent = await _http.GetStringAsync(subtitleUrl);
            using var subDoc = JsonDocument.Parse(subtitleContent);
            var body = subDoc.RootElement.GetProperty("body");

            var items = new List<SubtitleItem>();
            foreach (var item in body.EnumerateArray())
            {
                items.Add(new SubtitleItem
                {
                    From = item.GetProperty("from").GetDouble(),
                    To = item.GetProperty("to").GetDouble(),
                    Content = item.GetProperty("content").GetString() ?? ""
                });
            }

            // Log first 5 items for debugging
            var preview = items.Take(5).Select(i => $"[{i.From:F1}s] {i.Content}");
            Log.Information("BilibiliApi: {Count} subtitle items loaded, preview: {Preview}",
                items.Count, string.Join(" | ", preview));

            return new SubtitleData { Page = page, Cid = cid.Value, Language = lan, Items = items };
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to get subtitle from {Url}", url);
            return null;
        }
    }

    public static int ExtractPartNumber(string url)
    {
        var fragmentIndex = url.IndexOf('#');
        var query = fragmentIndex >= 0 ? url[..fragmentIndex] : url;
        var queryIndex = query.IndexOf('?');
        var firstSeparator = query.IndexOfAny(new[] { '=', '&' });
        var isBareQuery = firstSeparator >= 0 &&
                          (queryIndex < 0 || firstSeparator < queryIndex) &&
                          query[..firstSeparator].IndexOfAny(new[] { ':', '/' }) < 0;
        if (!isBareQuery)
        {
            if (queryIndex < 0) return 1;
            query = query[(queryIndex + 1)..];
        }

        foreach (var parameter in query.Split('&'))
        {
            var separator = parameter.IndexOf('=');
            var name = separator >= 0 ? parameter[..separator] : parameter;
            if (!string.Equals(WebUtility.UrlDecode(name), "p", StringComparison.OrdinalIgnoreCase))
                continue;

            return separator >= 0 &&
                   int.TryParse(WebUtility.UrlDecode(parameter[(separator + 1)..]), out var page) &&
                   page >= 1 ? page : 1;
        }

        return 1;
    }

    public static string BuildVideoKey(string bvid, int page) => $"{bvid}#p{Math.Max(1, page)}";

    public static string BuildSubtitleCacheKey(string bvid, int page, long? cid = null, string? lang = null)
    {
        var key = BuildVideoKey(bvid, page);
        if (cid is > 0)
            key += $"|cid={cid.Value}";
        if (!string.IsNullOrWhiteSpace(lang))
            key += $"|lan={lang.Trim().ToLowerInvariant()}";
        return key;
    }

    public static long? ResolvePageCid(JsonElement viewData, int page)
    {
        var targetPage = Math.Max(1, page);
        if (viewData.ValueKind != JsonValueKind.Object) return null;

        if (viewData.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in pages.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object &&
                    part.TryGetProperty("page", out var pageEl) && pageEl.ValueKind == JsonValueKind.Number &&
                    pageEl.TryGetInt32(out var partNumber) && partNumber == targetPage &&
                    part.TryGetProperty("cid", out var partCid) && partCid.ValueKind == JsonValueKind.Number &&
                    partCid.TryGetInt64(out var cid))
                    return cid;
            }
        }

        return viewData.TryGetProperty("cid", out var cidEl) && cidEl.ValueKind == JsonValueKind.Number &&
               cidEl.TryGetInt64(out var defaultCid) ? defaultCid : null;
    }

    public static string? ExtractBvid(string url)
    {
        var match = System.Text.RegularExpressions.Regex.Match(url, @"BV[a-zA-Z0-9_]{8,}");
        return match.Success ? match.Value : null;
    }
}
