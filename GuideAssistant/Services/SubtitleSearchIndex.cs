using System;
using System.Collections.Generic;

namespace GuideAssistant.Services;

public sealed record SubtitleSearchHit(
    int Index,
    double FromSeconds,
    double ToSeconds,
    string Content,
    string ContextSnippet,
    DirectionMatch? Direction);

public static class SubtitleSearchIndex
{
    public static IReadOnlyList<SubtitleSearchHit> Search(
        SubtitleData? data, string? query, int maxResults = 50, bool directionOnly = false, bool minimapFilter = true)
    {
        if (data == null || data.Items.Count == 0 || maxResults <= 0)
            return Array.Empty<SubtitleSearchHit>();

        var q = query?.Trim() ?? "";
        if (q.Length == 0 && !directionOnly)
            return Array.Empty<SubtitleSearchHit>();

        var results = new List<SubtitleSearchHit>();
        for (var i = 0; i < data.Items.Count; i++)
        {
            var item = data.Items[i];
            var content = item.Content ?? "";
            if (q.Length > 0 && !content.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;

            var direction = DirectionWords.TryResolve(content, minimapFilter);
            if (directionOnly && direction == null)
                continue;

            var context = new List<string>(3);
            for (var j = Math.Max(0, i - 1); j <= Math.Min(data.Items.Count - 1, i + 1); j++)
            {
                var text = data.Items[j].Content;
                if (!string.IsNullOrWhiteSpace(text))
                    context.Add(text.Trim());
            }

            results.Add(new SubtitleSearchHit(i, item.From, item.To, content, string.Join(" / ", context), direction));
            if (results.Count >= maxResults)
                break;
        }

        return results;
    }

    public static string BuildTimestampUrl(string videoUrl, double seconds) =>
        string.IsNullOrWhiteSpace(videoUrl) ? videoUrl : SiteAdapterRegistry.BuildTimestampUrl(videoUrl, seconds);
}
