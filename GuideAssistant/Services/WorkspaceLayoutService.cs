using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace GuideAssistant.Services;

public sealed record PanelLayout(string PanelId, double X, double Y, double Width, double Height,
    bool Visible = true, double DpiScale = 1.0);

public sealed record WorkspaceLayoutProfile(string PresetId, string DisplayName, IReadOnlyList<PanelLayout> Panels);

public static class WorkspaceLayoutService
{
    public static IReadOnlyList<WorkspaceLayoutProfile> GetBuiltInPresets() => new WorkspaceLayoutProfile[]
    {
        new("desktop", "Desktop", new PanelLayout[]
        {
            new("toolbar", 24, 64, 480, 56),
            new("subtitle", 400, 880, 1120, 144),
            new("direction", 24, 144, 240, 180),
            new("webview", 1040, 64, 856, 784)
        }),
        new("ultrawide", "Ultrawide", new PanelLayout[]
        {
            new("toolbar", 32, 64, 640, 64),
            new("subtitle", 1000, 1184, 1440, 192),
            new("direction", 32, 160, 300, 220),
            new("webview", 2112, 64, 1296, 1088)
        }),
        new("compact", "Compact", new PanelLayout[]
        {
            new("toolbar", 16, 48, 384, 48),
            new("subtitle", 160, 568, 960, 112),
            new("direction", 16, 112, 192, 144),
            new("webview", 544, 48, 720, 504)
        }),
        new("split", "Split", new PanelLayout[]
        {
            new("toolbar", 1000, 64, 880, 56),
            new("subtitle", 1000, 144, 880, 176),
            new("direction", 1000, 344, 320, 224),
            new("webview", 24, 64, 952, 960)
        })
    };

    public static WorkspaceLayoutProfile RemapToMonitors(WorkspaceLayoutProfile profile,
        IReadOnlyList<ScreenRect> monitors, double targetDpiScale = 1.0)
    {
        if (!double.IsFinite(targetDpiScale) || targetDpiScale <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetDpiScale));

        var panels = profile.Panels.Select(panel =>
        {
            double sourceDpiScale = double.IsFinite(panel.DpiScale) && panel.DpiScale > 0 ? panel.DpiScale : 1.0;
            double scale = targetDpiScale / sourceDpiScale;
            var desired = new ScreenRect(
                (int)Math.Round(panel.X * scale), (int)Math.Round(panel.Y * scale),
                (int)Math.Round(panel.Width * scale), (int)Math.Round(panel.Height * scale));

            // A full-panel visible margin keeps even partially overlapping panels inside the work area.
            var bounds = MonitorBoundsClamper.ClampWindowRect(desired, monitors,
                minWidth: 1, minHeight: 1, minVisibleMargin: int.MaxValue);
            return panel with
            {
                X = bounds.Left,
                Y = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                DpiScale = targetDpiScale
            };
        }).ToArray();

        return profile with { Panels = panels };
    }

    public static string SerializeLayout(WorkspaceLayoutProfile profile) => JsonSerializer.Serialize(profile);

    public static WorkspaceLayoutProfile DeserializeLayout(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new FormatException("Workspace layout JSON is empty.");

        WorkspaceLayoutProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<WorkspaceLayoutProfile>(json);
        }
        catch (JsonException exception)
        {
            throw new FormatException("Invalid workspace layout JSON.", exception);
        }

        if (profile is null || string.IsNullOrWhiteSpace(profile.PresetId) || profile.Panels is null)
            throw new FormatException("A workspace layout requires a PresetId and Panels.");
        if (profile.Panels.Any(panel => panel is null))
            throw new FormatException("Workspace layout panels cannot be null.");

        return profile;
    }
}
