namespace TokenUsage.Platform.Windows.Placement;

public static class TrayPopoverPlacement
{
    public static PlatformRect MoveNextToIcon(
        PlatformRect bounds,
        PlatformRect iconBounds,
        FlyoutAnchorEdge anchorEdge,
        int gapPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(gapPixels);

        return anchorEdge switch
        {
            FlyoutAnchorEdge.Bottom => WithTop(
                bounds,
                iconBounds.Top - gapPixels - bounds.Height),
            FlyoutAnchorEdge.Top => WithTop(
                bounds,
                iconBounds.Bottom + gapPixels),
            FlyoutAnchorEdge.Left => WithLeft(
                bounds,
                iconBounds.Right + gapPixels),
            FlyoutAnchorEdge.Right => WithLeft(
                bounds,
                iconBounds.Left - gapPixels - bounds.Width),
            _ => bounds,
        };
    }

    /// <summary>Pulls a popover that hangs off the work area back inside it, shrinking it when it cannot fit.</summary>
    public static PlatformRect Contain(PlatformRect bounds, PlatformRect workArea)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            throw new ArgumentException("The work area must have positive width and height.", nameof(workArea));
        }

        int width = Math.Clamp(bounds.Width, 1, workArea.Width);
        int height = Math.Clamp(bounds.Height, 1, workArea.Height);
        int left = Math.Clamp(bounds.Left, workArea.Left, workArea.Right - width);
        int top = Math.Clamp(bounds.Top, workArea.Top, workArea.Bottom - height);
        return new PlatformRect(left, top, left + width, top + height);
    }

    public const double ComfortAccountHeightDips = 360d;

    /// <summary>
    /// Height of the account list inside a tray popover. The list keeps its own height up to
    /// 360 DIPs, then shrinks so the popover stays inside <paramref name="maxContentDips"/>.
    /// </summary>
    public static double AccountViewportDips(
        double desiredDips,
        double chromeDips,
        double maxContentDips,
        bool hasAccounts)
    {
        if (!hasAccounts || !double.IsFinite(desiredDips) || desiredDips <= 0)
        {
            return 0;
        }

        if (!double.IsFinite(chromeDips) || chromeDips < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(chromeDips), chromeDips, null);
        }

        if (double.IsNaN(maxContentDips) || maxContentDips < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxContentDips), maxContentDips, null);
        }

        double capped = Math.Min(desiredDips, ComfortAccountHeightDips);
        double room = double.IsPositiveInfinity(maxContentDips)
            ? double.PositiveInfinity
            : Math.Max(0, maxContentDips - chromeDips - 8d);
        return Math.Min(capped, room);
    }

    private static PlatformRect WithTop(PlatformRect bounds, int top) =>
        new(bounds.Left, top, bounds.Right, top + bounds.Height);

    private static PlatformRect WithLeft(PlatformRect bounds, int left) =>
        new(left, bounds.Top, left + bounds.Width, bounds.Bottom);
}
