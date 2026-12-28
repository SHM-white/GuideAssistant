using System;
using System.Collections.Generic;
using System.Linq;

namespace GuideAssistant.Services;

public sealed record TabActivitySnapshot(
    string TabId,
    DateTimeOffset LastActiveUtc,
    bool IsActive,
    bool IsPlayingAudio,
    bool IsSuspended);

public sealed record TabLifecycleDecision(
    IReadOnlyList<string> TabsToSuspend,
    IReadOnlyList<string> TabsToEvict);

public static class TabLifecyclePolicy
{
    public static TabLifecycleDecision Evaluate(
        IReadOnlyList<TabActivitySnapshot> tabs,
        DateTimeOffset nowUtc,
        TimeSpan suspendIdleAfter,
        int maxWarmBackgroundTabs = 4)
    {
        var backgroundCount = tabs.Count(tab => !tab.IsActive);
        var evictionCount = Math.Max(0, backgroundCount - Math.Max(0, maxWarmBackgroundTabs));
        var quietBackgroundTabs = tabs
            .Where(tab => !tab.IsActive && !tab.IsPlayingAudio)
            .OrderBy(tab => tab.LastActiveUtc)
            .ThenBy(tab => tab.TabId, StringComparer.Ordinal)
            .ToArray();

        var tabsToEvict = quietBackgroundTabs
            .Take(evictionCount)
            .Select(tab => tab.TabId)
            .ToArray();
        var evictedIds = tabsToEvict.ToHashSet(StringComparer.Ordinal);

        var tabsToSuspend = quietBackgroundTabs
            .Where(tab => !evictedIds.Contains(tab.TabId)
                && !tab.IsSuspended
                && nowUtc - tab.LastActiveUtc >= suspendIdleAfter)
            .Select(tab => tab.TabId)
            .ToArray();

        return new TabLifecycleDecision(tabsToSuspend, tabsToEvict);
    }
}
