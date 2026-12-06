using System.Numerics;
using Windows.UI.ViewManagement;

namespace TokenUsage.App.Controls;

/// <summary>
/// Every motion value in the app: springs for entrances and the window edges, Fluent curves for fades and implicit motion,
/// and the stagger that reveals data. Change the feel here, not at the call sites.
/// </summary>
internal static class MotionSettings
{
    private static readonly UISettings Settings = new();

    /// <summary>
    /// True while the report is being captured to an image. Controls that start their own
    /// motion (share bars) settle at their final state instead. UI thread only.
    /// </summary>
    public static bool IsCapturing { get; set; }

    // Springs for explicit entrances and the window edges. As in Composition, the period T is
    // the spring's time constant (natural frequency 1/T rad/s; Composition's default is 80 ms).
    // A damping ratio below 1 overshoots by exp(-ζπ/√(1-ζ²)): 0.8 gives about 1.5%, a hair past
    // the target on a 14 px slide. A slide of A px is within half a pixel after about
    // ln(2A)·T/ζ: about 300 ms for a 14 px entrance.

    // Budgets, from trigger to settled: a view or tab switch about 450 ms, a row reveal or
    // hide about 350 ms, the window resize 300-400 ms, a data reveal about 300 ms.

    /// <summary>Content that arrives from a short offset: views, tabs, rows and data items.</summary>
    public const float EntranceDampingRatio = 0.8f;

    public static readonly TimeSpan EntrancePeriod = TimeSpan.FromMilliseconds(70);

    /// <summary>
    /// The flyout window following its content height. Critically damped, so an edge never
    /// overshoots; a 200 px change is within half a pixel after about 8.2·T, about 310 ms.
    /// </summary>
    public const float ResizeDampingRatio = 1f;

    public static readonly TimeSpan ResizePeriod = TimeSpan.FromMilliseconds(38);

    // Fluent curves for opacity and for the few size changes that layout must follow.
    public static readonly Vector2 DecelerateStart = new(0.1f, 0.9f);

    public static readonly Vector2 DecelerateEnd = new(0.2f, 1f);

    public static readonly Vector2 AccelerateStart = new(0.7f, 0f);

    public static readonly Vector2 AccelerateEnd = new(1f, 0.5f);

    /// <summary>Shortest fade for content that arrives; it lengthens with the distance travelled.</summary>
    public static readonly TimeSpan EntranceFadeMinimum = TimeSpan.FromMilliseconds(300);

    public static readonly TimeSpan EntranceFadeMaximum = TimeSpan.FromMilliseconds(420);

    /// <summary>Content that leaves fades faster than content arrives, so the new view leads.</summary>
    public static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(180);

    /// <summary>Distance a view, tab or provider slides in from, in DIPs, toward its direction.</summary>
    public const double ViewTransitionOffset = 24;

    /// <summary>Distance outgoing content drifts while it fades, against the direction of travel.</summary>
    public const float ViewExitOffset = 14;

    /// <summary>A row that appears rises from this far above its place.</summary>
    public const float RevealDistance = -10;

    // Staggered data reveal: first open, period and provider changes, and the report. It moves
    // one group per card, never row by row: 28 ms apart, the last group starting by 200 ms, so
    // six cards settle about 350 ms after the first frame.

    /// <summary>Distance each data group rises or slides in from.</summary>
    public const float StaggerOffset = 6;

    /// <summary>
    /// Opacity that revealed data starts from: on first open the data is already in place,
    /// faint, on the window's first frame, and swapped values (a period or a provider) replace
    /// the old ones at once and stay readable while they settle.
    /// </summary>
    public const float RevealFromOpacity = 0.55f;

    /// <summary>Slide of each data group, on the decelerate curve: a fixed length keeps the stagger's end predictable.</summary>
    public static readonly TimeSpan StaggerSlide = TimeSpan.FromMilliseconds(220);

    /// <summary>Fade of each data group; shorter than a view's, since several play in a row.</summary>
    public static readonly TimeSpan StaggerFade = TimeSpan.FromMilliseconds(200);

    /// <summary>Delay between neighboring groups.</summary>
    public static readonly TimeSpan StaggerStep = TimeSpan.FromMilliseconds(28);

    /// <summary>Latest start; more than eight groups tighten their step so the reveal still ends near 400 ms.</summary>
    public static readonly TimeSpan StaggerLastStart = TimeSpan.FromMilliseconds(200);

    /// <summary>Numbers in the report's first reveal count up to their value this long, from the start of their group.</summary>
    public static readonly TimeSpan CountUpDuration = TimeSpan.FromMilliseconds(220);

    /// <summary>Heatmap days arrive in a diagonal wave, one diagonal this far after the last.</summary>
    public static readonly TimeSpan HeatmapWaveStep = TimeSpan.FromMilliseconds(14);

    public static readonly TimeSpan HeatmapCellDuration = TimeSpan.FromMilliseconds(240);

    public static readonly TimeSpan QuotaRevealDuration = TimeSpan.FromMilliseconds(240);

    public static readonly TimeSpan DonutRevealDuration = TimeSpan.FromMilliseconds(260);

    /// <summary>Weekly bars rise from their baseline with their row.</summary>
    public static readonly TimeSpan WeeklyBarsGrowDuration = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Rows that glide to a new place when a neighbor appears or leaves. Implicit motion runs
    /// on the decelerate curve: a spring in an implicit collection did not reset a view's exit.
    /// </summary>
    public static readonly TimeSpan LayoutShiftDuration = TimeSpan.FromMilliseconds(300);

    /// <summary>Height changes that layout must follow (options panels, limits, visualizations).</summary>
    public static readonly TimeSpan LayoutResizeDuration = TimeSpan.FromMilliseconds(340);

    public const double ProviderCarouselMinimumOpacity = 0.68;

    public const double ProviderCarouselOffset = 10;

    public static readonly TimeSpan ProviderCarouselDuration = TimeSpan.FromMilliseconds(320);

    public static readonly TimeSpan ChartHoverDuration = TimeSpan.FromMilliseconds(220);

    public static readonly TimeSpan ThemeSwitchDuration = TimeSpan.FromMilliseconds(480);

    public static readonly TimeSpan ReportBarGrowDuration = TimeSpan.FromMilliseconds(280);

    public static readonly TimeSpan ReportChartGrowDuration = TimeSpan.FromMilliseconds(240);

    /// <summary>Per-day delay for the chart column reveal; 30 days finish inside ~0.3 s.</summary>
    public static readonly TimeSpan ReportChartGrowStagger = TimeSpan.FromMilliseconds(2);

    /// <summary>Fade length for content that moves <paramref name="distance"/> DIPs: farther travel, longer fade.</summary>
    public static TimeSpan EntranceFade(float distance)
    {
        double share = Math.Clamp(Math.Abs(distance) / 32d, 0, 1);
        return EntranceFadeMinimum + ((EntranceFadeMaximum - EntranceFadeMinimum) * share);
    }

    public static bool AreAnimationsEnabled() => !IsCapturing && Settings.AnimationsEnabled;
}
