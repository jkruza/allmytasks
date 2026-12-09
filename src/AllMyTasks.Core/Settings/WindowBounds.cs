namespace AllMyTasks.Core.Settings;

/// <summary>A rectangle on the desktop, in device-independent pixels.</summary>
public readonly record struct Area(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    internal double OverlapWith(Area other)
    {
        var w = Math.Min(Right, other.Right) - Math.Max(X, other.X);
        var h = Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }
}

/// <summary>
/// Rules for restoring a small window's saved position and size, so it never comes back off screen after a monitor
/// was unplugged or the layout changed. Pure so the rules are unit-tested.
/// </summary>
public static class WindowBounds
{
    public const double MinimumWidth = 280;
    public const double MinimumHeight = 160;
    public const double DefaultWidth = 320;
    public const double DefaultHeight = 380;

    /// <summary>
    /// Returns <paramref name="saved"/> with a valid size, moved fully inside the screen it overlaps most (the first
    /// screen when it overlaps none). Without a saved value or without screens it returns null: let the system place the
    /// window.
    /// </summary>
    public static Area? Restore(Area? saved, IReadOnlyList<Area> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (saved is not { } area || screens.Count == 0 || !IsFinite(area))
        {
            return null;
        }

        var screen = screens.OrderByDescending(s => s.OverlapWith(area)).First();
        var width = Math.Clamp(area.Width, MinimumWidth, Math.Max(screen.Width, MinimumWidth));
        var height = Math.Clamp(area.Height, MinimumHeight, Math.Max(screen.Height, MinimumHeight));
        var x = Math.Clamp(area.X, screen.X, Math.Max(screen.X, screen.Right - width));
        var y = Math.Clamp(area.Y, screen.Y, Math.Max(screen.Y, screen.Bottom - height));
        return new Area(x, y, width, height);
    }

    private static bool IsFinite(Area a) =>
        double.IsFinite(a.X) && double.IsFinite(a.Y) && double.IsFinite(a.Width) && double.IsFinite(a.Height);
}
