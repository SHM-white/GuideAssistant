namespace GuideAssistant.Models;

public enum VideoChapterSource
{
    Description,
    ApiViewPoints,
    ApiPages,
    SubtitleSegments
}

public sealed record VideoChapter(
    int Index, string Title, double StartSeconds, double? EndSeconds, VideoChapterSource Source);
