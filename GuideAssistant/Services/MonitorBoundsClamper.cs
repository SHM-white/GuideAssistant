namespace GuideAssistant.Services;

public readonly record struct ScreenRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public bool IsValid => Width > 0 && Height > 0;
}

public static class MonitorBoundsClamper
{
    public static ScreenRect ClampWindowRect(ScreenRect desired, IReadOnlyList<ScreenRect> monitorWorkAreas,
        int minWidth = 320, int minHeight = 200, int minVisibleMargin = 48)
    {
        ScreenRect? bestMonitor = null;
        long largestOverlap = 0;
        double nearestDistance = double.PositiveInfinity;

        foreach (var monitor in monitorWorkAreas)
        {
            if (!monitor.IsValid) continue;

            var overlapWidth = Math.Max(0L, Math.Min((long)desired.Left + desired.Width, (long)monitor.Left + monitor.Width)
                - Math.Max(desired.Left, monitor.Left));
            var overlapHeight = Math.Max(0L, Math.Min((long)desired.Top + desired.Height, (long)monitor.Top + monitor.Height)
                - Math.Max(desired.Top, monitor.Top));
            var overlap = overlapWidth * overlapHeight;
            var dx = (desired.Left + desired.Width / 2.0) - (monitor.Left + monitor.Width / 2.0);
            var dy = (desired.Top + desired.Height / 2.0) - (monitor.Top + monitor.Height / 2.0);
            var distance = dx * dx + dy * dy;

            if (overlap > largestOverlap || (largestOverlap == 0 && distance < nearestDistance))
            {
                bestMonitor = monitor;
                largestOverlap = overlap;
                nearestDistance = distance;
            }
        }

        if (bestMonitor is not { } target)
            return new ScreenRect(desired.Left, desired.Top, Math.Max(desired.Width, minWidth), Math.Max(desired.Height, minHeight));

        int w = Math.Clamp(desired.Width, Math.Min(minWidth, target.Width), target.Width);
        int h = Math.Clamp(desired.Height, Math.Min(minHeight, target.Height), target.Height);
        if (largestOverlap == 0)
        {
            int x = Math.Clamp(desired.Left, target.Left, target.Right - w);
            int y = Math.Clamp(desired.Top, target.Top, target.Bottom - h);
            return new ScreenRect(x, y, w, h);
        }

        int marginX = Math.Min(minVisibleMargin, w);
        int marginY = Math.Min(minVisibleMargin, h);
        return new ScreenRect(
            Math.Clamp(desired.Left, target.Left - w + marginX, target.Right - marginX),
            Math.Clamp(desired.Top, target.Top, Math.Max(target.Top, target.Bottom - marginY)),
            w, h);
    }
}
