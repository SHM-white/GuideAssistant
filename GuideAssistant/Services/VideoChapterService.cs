using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using GuideAssistant.Models;

namespace GuideAssistant.Services;

public static class VideoChapterService
{
    private static readonly Regex DescriptionLine = new(
        @"^\s*(?:(?<square>\[)|(?<round>\())?\s*(?<time>(?>[0-9]+[:：][0-9]{2}(?:[:：][0-9]{2})?))"
        + @"(?(square)\s*\])(?(round)\s*\))(?:\s*[-–—:：]\s*|\s+)(?<title>\S.*)$");

    public static IReadOnlyList<VideoChapter> ParseDescriptionChapters(
        string? description, double? totalDurationSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(description)) return Array.Empty<VideoChapter>();

        var entries = new HashSet<(double Start, string Title)>();
        using var lines = new StringReader(description);
        while (lines.ReadLine() is { } line)
        {
            var match = DescriptionLine.Match(line);
            if (match.Success && ParseDescriptionTime(match.Groups["time"].Value) is { } start)
                entries.Add((start, match.Groups["title"].Value.TrimEnd()));
        }

        var ordered = entries.OrderBy(entry => entry.Start).ToArray();
        return ordered.Select((entry, index) => new VideoChapter(index, entry.Title, entry.Start,
            index + 1 < ordered.Length ? ordered[index + 1].Start :
                totalDurationSeconds > entry.Start ? totalDurationSeconds : null,
            VideoChapterSource.Description)).ToArray();
    }

    private static double? ParseDescriptionTime(string timestamp)
    {
        var parts = timestamp.Split(':', '：');
        var leading = double.Parse(parts[0], CultureInfo.InvariantCulture);
        var seconds = int.Parse(parts[^1], CultureInfo.InvariantCulture);
        if (seconds >= 60) return null;

        var total = leading * 60 + seconds;
        if (parts.Length == 3)
        {
            var minutes = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (minutes >= 60) return null;
            total = leading * 3600 + minutes * 60 + seconds;
        }

        return double.IsFinite(total) ? total : null;
    }

    public static IReadOnlyList<VideoChapter> ParseBilibiliViewPointsJson(string? json) =>
        ParseBilibiliChapters(json, "view_points", viewPoints =>
        {
            var chapters = new List<VideoChapter>();
            foreach (var item in viewPoints.EnumerateArray())
            {
                if (ReadSeconds(item, "from") is { } start && ReadSeconds(item, "to") is { } end &&
                    ReadProperty(item, "content") is { ValueKind: JsonValueKind.String } content)
                {
                    chapters.Add(new VideoChapter(0, content.GetString()!, start, end,
                        VideoChapterSource.ApiViewPoints));
                }
            }

            return chapters.OrderBy(chapter => chapter.StartSeconds)
                .Select((chapter, index) => chapter with { Index = index }).ToArray();
        });

    public static IReadOnlyList<VideoChapter> ParseBilibiliPagesJson(string? json) =>
        ParseBilibiliChapters(json, "pages", pages =>
        {
            var parts = new List<(int Page, string Title, double Duration)>();
            foreach (var item in pages.EnumerateArray())
            {
                if (ReadProperty(item, "page") is { ValueKind: JsonValueKind.Number } page &&
                    page.TryGetInt32(out var number) && number > 0 &&
                    ReadProperty(item, "part") is { ValueKind: JsonValueKind.String } part &&
                    ReadSeconds(item, "duration") is { } duration)
                {
                    parts.Add((number, part.GetString()!, duration));
                }
            }

            var chapters = new List<VideoChapter>(parts.Count);
            double start = 0;
            foreach (var part in parts.OrderBy(part => part.Page))
            {
                var end = start + part.Duration;
                if (!double.IsFinite(end)) break;

                chapters.Add(new VideoChapter(chapters.Count, part.Title, start, end, VideoChapterSource.ApiPages));
                start = end;
            }

            return chapters;
        });

    private static IReadOnlyList<VideoChapter> ParseBilibiliChapters(
        string? json, string arrayName, Func<JsonElement, IReadOnlyList<VideoChapter>> parse)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<VideoChapter>();

        try
        {
            using var document = JsonDocument.Parse(json);
            var array = ReadProperty(document.RootElement, arrayName);
            if (array.ValueKind != JsonValueKind.Array)
                array = ReadProperty(ReadProperty(document.RootElement, "data"), arrayName);

            return array.ValueKind == JsonValueKind.Array ? parse(array) : Array.Empty<VideoChapter>();
        }
        catch (JsonException)
        {
            return Array.Empty<VideoChapter>();
        }
    }

    private static JsonElement ReadProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static double? ReadSeconds(JsonElement item, string name)
    {
        var value = ReadProperty(item, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var seconds) &&
            double.IsFinite(seconds) && seconds >= 0 ? seconds : null;
    }

    public static IReadOnlyList<VideoChapter> BuildFromSubtitleGaps(
        SubtitleData? data, double minGapSeconds = 8.0, int maxChapters = 25)
    {
        if (data?.Items is not { Count: > 0 } items || maxChapters <= 0)
            return Array.Empty<VideoChapter>();

        var chapters = new List<VideoChapter>();
        var first = items[0];
        for (int i = 1; i < items.Count && chapters.Count < maxChapters - 1; i++)
        {
            var previousEnd = items[i - 1].To;
            if (items[i].From - previousEnd >= minGapSeconds)
            {
                chapters.Add(SubtitleChapter(chapters.Count, first, previousEnd));
                first = items[i];
            }
        }

        chapters.Add(SubtitleChapter(chapters.Count, first, items[^1].To));
        return chapters;
    }

    private static VideoChapter SubtitleChapter(int index, SubtitleItem first, double end)
    {
        var title = first.Content.Trim();
        if (title.Length > 32) title = title[..31] + "…";
        return new VideoChapter(index, title, first.From, end, VideoChapterSource.SubtitleSegments);
    }

    public static VideoChapter? FindActiveChapter(IReadOnlyList<VideoChapter> chapters, double currentSeconds)
    {
        VideoChapter? covering = null;
        VideoChapter? lastStarted = null;
        foreach (var chapter in chapters)
        {
            if (chapter.StartSeconds <= currentSeconds)
            {
                if (lastStarted is null || chapter.StartSeconds >= lastStarted.StartSeconds)
                    lastStarted = chapter;
                if ((chapter.EndSeconds is null || currentSeconds < chapter.EndSeconds) &&
                    (covering is null || chapter.StartSeconds >= covering.StartSeconds))
                    covering = chapter;
            }
        }

        return covering ?? lastStarted;
    }

    public static VideoChapter? GetNextChapter(IReadOnlyList<VideoChapter> chapters, double currentSeconds) =>
        chapters.Where(chapter => chapter.StartSeconds > currentSeconds).MinBy(chapter => chapter.StartSeconds);

    public static VideoChapter? GetPreviousChapter(IReadOnlyList<VideoChapter> chapters, double currentSeconds)
    {
        var active = FindActiveChapter(chapters, currentSeconds);
        return active is null ? null :
            chapters.Where(chapter => chapter.StartSeconds < active.StartSeconds).MaxBy(chapter => chapter.StartSeconds);
    }

    public static IReadOnlyList<VideoChapter> SearchChapters(IReadOnlyList<VideoChapter> chapters, string? query) =>
        string.IsNullOrWhiteSpace(query) ? chapters :
            chapters.Where(chapter => chapter.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

    public static string FormatTimestamp(double seconds)
    {
        var whole = double.IsFinite(seconds) && seconds > 0 ? Math.Floor(seconds) : 0;
        var minutes = (int)(whole % 3600) / 60;
        var remainder = (int)(whole % 60);
        return whole >= 3600
            ? FormattableString.Invariant($"{Math.Floor(whole / 3600):0}:{minutes:00}:{remainder:00}")
            : FormattableString.Invariant($"{minutes:00}:{remainder:00}");
    }

    public static string BuildChapterJumpUrl(string videoUrl, VideoChapter chapter) =>
        SiteAdapterRegistry.BuildTimestampUrl(videoUrl, chapter.StartSeconds);
}
