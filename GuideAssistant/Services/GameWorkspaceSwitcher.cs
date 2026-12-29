using System;
using System.Collections.Generic;
using System.Linq;
using GuideAssistant.Models;

namespace GuideAssistant.Services;

public sealed record WorkspaceSwitchRequest(
    GameConfig? ActiveGame,
    IReadOnlyList<HotkeyBinding> DefaultHotkeys,
    IReadOnlyList<HotkeyProfile> GameHotkeyProfiles,
    IReadOnlyList<WorkspaceLayoutProfile> SavedLayouts,
    WorkspaceLayoutProfile? DefaultLayout,
    IReadOnlyList<ScreenRect> Monitors,
    double TargetDpiScale,
    IReadOnlyList<Bookmark> Bookmarks,
    string? LastVideoUrl,
    double LastVideoSeconds,
    double LastVideoDurationSeconds);

public sealed record WorkspaceSwitchPlan(
    int? GameConfigId,
    string GameName,
    IReadOnlyList<HotkeyBinding> EffectiveHotkeys,
    WorkspaceLayoutProfile Layout,
    IReadOnlyList<Bookmark> ScopedBookmarks,
    string? ResumeVideoUrl,
    bool WasChanged);

public sealed class GameWorkspaceSwitcher
{
    private int? _activeGameConfigId;
    private bool _initialized;

    public int? CurrentGameConfigId => _activeGameConfigId;

    public WorkspaceSwitchPlan SwitchTo(WorkspaceSwitchRequest request, bool forceRefresh = false)
    {
        var targetGameId = request.ActiveGame?.Id;
        var wasChanged = forceRefresh || !_initialized || targetGameId != _activeGameConfigId;
        _activeGameConfigId = targetGameId;
        _initialized = true;

        HotkeyProfile? matchingProfile = null;
        WorkspaceLayoutProfile? savedLayout = null;
        if (targetGameId is int gameId)
        {
            matchingProfile = request.GameHotkeyProfiles.FirstOrDefault(profile => profile.GameConfigId == gameId)
                ?? request.GameHotkeyProfiles.FirstOrDefault(profile => profile.GameId == gameId);

            var presetId = $"game:{gameId}";
            savedLayout = request.SavedLayouts.FirstOrDefault(layout =>
                string.Equals(layout.PresetId, presetId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(layout.PresetId, request.ActiveGame!.GameName, StringComparison.OrdinalIgnoreCase));
        }

        var mergedHotkeys = HotkeyProfileMerger.Merge(request.DefaultHotkeys, matchingProfile?.Bindings);
        var chosenLayout = savedLayout ?? request.DefaultLayout ?? WorkspaceLayoutService.GetBuiltInPresets()[0];
        var remappedLayout = WorkspaceLayoutService.RemapToMonitors(chosenLayout, request.Monitors, request.TargetDpiScale);

        var scopedBookmarks = request.Bookmarks
            .Where(bookmark => targetGameId.HasValue
                ? bookmark.GameConfigId == targetGameId || (bookmark.GameConfigId is null && bookmark.GameId == targetGameId)
                : bookmark.GameConfigId is null && bookmark.GameId is null)
            .OrderByDescending(bookmark => bookmark.IsFavorite)
            .ThenByDescending(bookmark => bookmark.UpdatedAt)
            .ThenBy(bookmark => bookmark.Id)
            .ToArray();

        var resumeUrl = !string.IsNullOrWhiteSpace(request.LastVideoUrl) &&
            VideoProgressPolicy.ShouldAutoResume(request.LastVideoSeconds, request.LastVideoDurationSeconds, request.LastVideoUrl)
            ? SiteAdapterRegistry.BuildTimestampUrl(request.LastVideoUrl, request.LastVideoSeconds)
            : null;

        return new WorkspaceSwitchPlan(targetGameId, request.ActiveGame?.GameName ?? "Desktop",
            mergedHotkeys, remappedLayout, scopedBookmarks, resumeUrl, wasChanged);
    }

    public void Reset()
    {
        _activeGameConfigId = null;
        _initialized = false;
    }
}
