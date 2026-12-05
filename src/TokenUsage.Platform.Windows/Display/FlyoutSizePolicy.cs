using TokenUsage.Platform.Windows.Placement;

namespace TokenUsage.Platform.Windows.Display;

public static class FlyoutSizePolicy
{
    public const double WidthDips = 480d;
    public const double MinimumHeightDips = 200d;
    public const double WorkAreaHeightFraction = 0.85d;
    private const double DefaultDpi = 96d;

    /// <summary>Windows text size at which the views switch to their roomier, stacked layouts.</summary>
    public const double LargeTextScale = 1.2d;

    /// <summary>
    /// Flyout width for the Windows text size. Text grows faster than the frame needs, so the
    /// width follows 60% of the extra scale: 480 DIPs at 100%, 624 at 150%, 840 at 225%.
    /// </summary>
    public static double WidthForTextScale(double textScale)
    {
        double extra = double.IsFinite(textScale) ? Math.Clamp(textScale - 1d, 0d, 1.25d) : 0d;
        return Math.Round(WidthDips * (1d + extra * 0.6d));
    }

    public static double ClampWidthDips(
        double desiredWidthDips,
        PlatformRect workArea,
        uint dpi)
    {
        if (!double.IsFinite(desiredWidthDips) || desiredWidthDips <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(desiredWidthDips),
                desiredWidthDips,
                "Desired width must be finite and greater than zero.");
        }

        ValidateWorkAreaAndDpi(workArea, dpi);
        double workAreaWidthDips = workArea.Width * DefaultDpi / dpi;
        return Math.Min(desiredWidthDips, workAreaWidthDips);
    }

    public static double ClampHeightDips(
        double desiredHeightDips,
        PlatformRect workArea,
        uint dpi)
    {
        if (!double.IsFinite(desiredHeightDips) || desiredHeightDips <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(desiredHeightDips),
                desiredHeightDips,
                "Desired height must be finite and greater than zero.");
        }

        ValidateWorkAreaAndDpi(workArea, dpi);

        var workAreaHeightDips = workArea.Height * DefaultDpi / dpi;
        var maximumHeightDips = workAreaHeightDips * WorkAreaHeightFraction;
        var heightWithMinimum = Math.Max(MinimumHeightDips, desiredHeightDips);
        return Math.Min(maximumHeightDips, heightWithMinimum);
    }

    private static void ValidateWorkAreaAndDpi(PlatformRect workArea, uint dpi)
    {
        if (dpi == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "DPI must be greater than zero.");
        }

        if (workArea.Right <= workArea.Left || workArea.Bottom <= workArea.Top)
        {
            throw new ArgumentException(
                "The work area must have positive width and height.",
                nameof(workArea));
        }
    }
}
