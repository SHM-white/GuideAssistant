using GuideAssistant.Models;

namespace GuideAssistant.Services;

internal static class GameGuideScope
{
    /// <summary>A guide session survives Alt+Tab, but not the end of the game process.</summary>
    internal static GameConfig? Resolve(GameConfig? focused, GameConfig? previous,
        IReadOnlyDictionary<int, GameConfig> running) =>
        focused ?? (previous is not null && running.TryGetValue(previous.Id, out var current) ? current : null);

    internal static List<Bookmark> Filter(List<Bookmark> bookmarks, int? gameConfigId) =>
        gameConfigId is int id ? bookmarks.Where(b => b.GameConfigId == id).ToList() : bookmarks;
}
