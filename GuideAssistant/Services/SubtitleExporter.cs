using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GuideAssistant.Services;

public static class SubtitleExporter
{
    private static readonly Regex SrtTiming = CreateTimingPattern(isVtt: false);
    private static readonly Regex VttTiming = CreateTimingPattern(isVtt: true);
    private static readonly Regex VttMetadata = new(@"^(?:(?:WEBVTT|NOTE)(?:[ \t]|$)|(?:STYLE|REGION)[ \t]*$)");

    public static string ToSrt(SubtitleData? data) => ExportCues(data, isVtt: false);

    public static string ToVtt(SubtitleData? data) => ExportCues(data, isVtt: true);

    public static string ToMarkdown(SubtitleData? data, string? videoUrl = null, bool includeDirections = true)
    {
        if (data?.Items is not { Count: > 0 } items) return "";

        var hasVideoUrl = Uri.TryCreate(videoUrl, UriKind.Absolute, out var uri) && SiteAdapterUrl.IsHttpUri(uri);
        var output = new StringBuilder();
        foreach (var item in items)
        {
            var timestamp = FormatTimestamp(item.From, '.');
            if (hasVideoUrl)
            {
                var url = SiteAdapterRegistry.BuildTimestampUrl(videoUrl, item.From)
                    .Replace("(", "\\(").Replace(")", "\\)");
                timestamp = $"[{timestamp}]({url})";
            }

            output.Append("- ").Append(timestamp);
            if (includeDirections && DirectionWords.TryResolve(item.Content, false) is { } direction)
                output.Append(" **[").Append(direction.Label).Append("]**");

            var content = string.Join(" ", NormalizeLineEndings(item.Content ?? "")
                .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            if (content.Length > 0)
                output.Append(' ').Append(content);
            output.Append('\n');
        }

        return output.ToString();
    }

    public static SubtitleData ParseSrt(string? srt) => ParseCues(srt, isVtt: false);

    public static SubtitleData ParseVtt(string? vtt) => ParseCues(vtt, isVtt: true);

    private static string ExportCues(SubtitleData? data, bool isVtt)
    {
        var output = new StringBuilder(isVtt ? "WEBVTT\n\n" : "");
        if (data?.Items is not { } items) return output.ToString();

        var separator = isVtt ? '.' : ',';
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (!isVtt)
                output.Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append('\n');
            output.Append(FormatTimestamp(item.From, separator)).Append(" --> ")
                .Append(FormatTimestamp(item.To, separator)).Append('\n')
                .Append(NormalizeLineEndings(item.Content ?? "")).Append("\n\n");
        }

        return output.ToString();
    }

    private static SubtitleData ParseCues(string? input, bool isVtt)
    {
        var data = new SubtitleData();
        if (string.IsNullOrWhiteSpace(input)) return data;

        var timingPattern = isVtt ? VttTiming : SrtTiming;
        var blocks = NormalizeLineEndings(input.TrimStart('\uFEFF')).Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            var lines = block.Trim('\n').Split('\n');
            if (isVtt && VttMetadata.IsMatch(lines[0])) continue;

            var timingIndex = 0;
            var timing = timingPattern.Match(lines[timingIndex]);
            if (!timing.Success && lines.Length > 1 &&
                (isVtt || uint.TryParse(lines[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                timingIndex = 1;
                timing = timingPattern.Match(lines[timingIndex]);
            }

            if (!timing.Success) continue;

            var from = ParseTimestamp(timing.Groups["from"].Value);
            var to = ParseTimestamp(timing.Groups["to"].Value);
            if (!double.IsFinite(from) || !double.IsFinite(to)) continue;

            var textIndex = timingIndex + 1;
            data.Items.Add(new SubtitleItem
            {
                From = from,
                To = to,
                Content = string.Join("\n", lines, textIndex, lines.Length - textIndex)
            });
        }

        return data;
    }

    private static Regex CreateTimingPattern(bool isVtt)
    {
        var hours = isVtt ? @"(?:[0-9]{2,}:)?" : @"[0-9]{2,}:";
        var fraction = isVtt ? @"\." : ",";
        var timestamp = $@"{hours}[0-5][0-9]:[0-5][0-9]{fraction}[0-9]{{3}}";
        var settings = isVtt ? @"(?:[ \t]+.*)?" : "";
        return new Regex($@"^[ \t]*(?<from>{timestamp})[ \t]+-->[ \t]+(?<to>{timestamp}){settings}[ \t]*$");
    }

    private static double ParseTimestamp(string timestamp)
    {
        var parts = timestamp.Split(':', ',', '.');
        var culture = CultureInfo.InvariantCulture;
        var hours = parts.Length == 4 ? double.Parse(parts[0], culture) : 0;
        var minutes = int.Parse(parts[^3], culture);
        var seconds = int.Parse(parts[^2], culture);
        var milliseconds = int.Parse(parts[^1], culture);
        return ((hours * 3600 + minutes * 60 + seconds) * 1000 + milliseconds) / 1000;
    }

    private static string FormatTimestamp(double seconds, char separator)
    {
        var milliseconds = double.IsFinite(seconds) && seconds > 0
            ? long.CreateSaturating(Math.Round(seconds * 1000, MidpointRounding.AwayFromZero))
            : 0;
        return FormattableString.Invariant(
            $"{milliseconds / 3_600_000:00}:{milliseconds / 60_000 % 60:00}:{milliseconds / 1000 % 60:00}{separator}{milliseconds % 1000:000}");
    }

    private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}
