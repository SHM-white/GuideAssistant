using System.Globalization;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace GuideAssistant.Helpers;

internal static class WindowPlacement
{
    internal static RectInt32 Capture(AppWindow window) => new()
    {
        X = window.Position.X,
        Y = window.Position.Y,
        Width = window.Size.Width,
        Height = window.Size.Height
    };

    internal static string Serialize(RectInt32 rect) =>
        FormattableString.Invariant($"{rect.X},{rect.Y},{rect.Width},{rect.Height}");

    internal static RectInt32? Parse(string? value)
    {
        var parts = value?.Split(',');
        if (parts?.Length != 4) return null;
        Span<int> values = stackalloc int[4];
        for (var i = 0; i < values.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i])) return null;
        if (values[0] is < -1_000_000 or > 1_000_000 || values[1] is < -1_000_000 or > 1_000_000 ||
            values[2] is < 1 or > 65_535 || values[3] is < 1 or > 65_535)
            return null;
        return new() { X = values[0], Y = values[1], Width = values[2], Height = values[3] };
    }

    internal static RectInt32 FitToDisplay(RectInt32 requested, bool centerOnPrimary = false)
    {
        var existingDisplay = centerOnPrimary ? null : DisplayArea.GetFromRect(requested, DisplayAreaFallback.None);
        var display = existingDisplay ?? DisplayArea.Primary;
        if (display is null) return requested;

        var outer = display.OuterBounds;
        var work = display.WorkArea;
        if (work.Width <= 0 || work.Height <= 0) return requested;
        // WorkArea's offset is relative to this monitor; MoveAndResize expects screen pixels.
        var left = outer.X + work.X;
        var top = outer.Y + work.Y;
        var width = Math.Clamp(requested.Width, Math.Min(420, work.Width), work.Width);
        var height = Math.Clamp(requested.Height, Math.Min(220, work.Height), work.Height);
        return new RectInt32
        {
            X = existingDisplay is null ? left + (work.Width - width) / 2
                : Math.Clamp(requested.X, left, left + work.Width - width),
            Y = existingDisplay is null ? top + (work.Height - height) / 2
                : Math.Clamp(requested.Y, top, top + work.Height - height),
            Width = width,
            Height = height
        };
    }
}
