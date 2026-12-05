using Windows.UI.ViewManagement;

namespace TokenUsage.App.Controls;

internal static class MotionSettings
{
    private static readonly UISettings Settings = new();

    /// <summary>
    /// True while the report is being captured to an image. Controls that start their own
    /// motion (share bars) settle at their final state instead. UI thread only.
    /// </summary>
    public static bool IsCapturing { get; set; }

    public static readonly TimeSpan QuotaRevealDuration = TimeSpan.FromMilliseconds(560);

    public static readonly TimeSpan DonutRevealDuration = TimeSpan.FromMilliseconds(480);

    public static readonly TimeSpan ViewTransitionDuration = TimeSpan.FromMilliseconds(260);

    /// <summary>Distance a view, tab or period slides in from, in DIPs, toward its direction.</summary>
    public const double ViewTransitionOffset = 24;

    /// <summary>Content swapped in place (tab, period, state) slides and fades in this long.</summary>
    public static readonly TimeSpan ContentEntranceDuration = TimeSpan.FromMilliseconds(240);

    /// <summary>A row that appears fades and slides in; one that leaves fades out faster.</summary>
    public static readonly TimeSpan RevealDuration = TimeSpan.FromMilliseconds(220);

    public static readonly TimeSpan HideDuration = TimeSpan.FromMilliseconds(150);

    /// <summary>Rows that move because a neighbor appeared or left glide to their new place.</summary>
    public static readonly TimeSpan LayoutShiftDuration = TimeSpan.FromMilliseconds(250);

    public static readonly TimeSpan ReportSwitchExitDuration = TimeSpan.FromMilliseconds(140);

    public static readonly TimeSpan ReportSwitchDuration = TimeSpan.FromMilliseconds(240);

    public const double ReportSwitchMinimumOpacity = 0;

    public const double ReportSwitchOffset = 12;

    public static readonly TimeSpan ProviderSwitchExitDuration = TimeSpan.FromMilliseconds(140);

    public static readonly TimeSpan ProviderSwitchDuration = TimeSpan.FromMilliseconds(240);

    public const double ProviderSwitchMinimumOpacity = 0;

    public static readonly TimeSpan ProviderCarouselDuration = TimeSpan.FromMilliseconds(220);

    public const double ProviderCarouselMinimumOpacity = 0.68;

    public const double ProviderCarouselOffset = 10;

    public static readonly TimeSpan VisualizationSwitchDuration = TimeSpan.FromMilliseconds(280);

    public static readonly TimeSpan ProviderLimitsRevealDuration = TimeSpan.FromMilliseconds(260);

    public static readonly TimeSpan ProviderLimitsFadeDuration = TimeSpan.FromMilliseconds(200);

    public static readonly TimeSpan ChartHoverDuration = TimeSpan.FromMilliseconds(220);

    public static readonly TimeSpan ThemeSwitchDuration = TimeSpan.FromMilliseconds(480);

    public static readonly TimeSpan ReportBarGrowDuration = TimeSpan.FromMilliseconds(460);

    public static readonly TimeSpan ReportChartGrowDuration = TimeSpan.FromMilliseconds(420);

    public static readonly TimeSpan ReportContentFadeDuration = TimeSpan.FromMilliseconds(167);

    /// <summary>Per-day delay for the chart column reveal; 30 days finish inside ~0.8 s.</summary>
    public static readonly TimeSpan ReportChartGrowStagger = TimeSpan.FromMilliseconds(12);

    public static bool AreAnimationsEnabled() => !IsCapturing && Settings.AnimationsEnabled;
}
