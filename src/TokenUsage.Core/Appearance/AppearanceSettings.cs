using TokenUsage.Core.Usage;

namespace TokenUsage.Core.Appearance;

/// <summary>
/// Application theme preference relative to the OS setting.
/// </summary>
public enum AppThemeMode
{
    System,
    Light,
    Dark,
}

/// <summary>
/// Spacing density for UI chrome and content.
/// </summary>
public enum AppDensityMode
{
    Regular,
    Compact,
}

/// <summary>
/// Whether usage meters emphasize remaining or used amounts.
/// </summary>
public enum UsageDisplayMode
{
    Remaining,
    Used,
}

/// <summary>
/// How quota reset times are presented to the user.
/// </summary>
public enum ResetTimeDisplayMode
{
    Relative,
    Exact,
}

/// <summary>
/// The single visualization shown on the global compact dashboard.
/// </summary>
public enum DashboardVisualizationMode
{
    List,
    Donut,
    Heatmap,
}

public enum QuotaDisplayStyle
{
    Rings,
    Bars,
    Numbers,
    Icons,
}

/// <summary>
/// Immutable user-facing appearance preferences.
/// </summary>
public sealed record AppearanceSettings
{
    public const int DefaultDashboardPeriodDays = 7;

    /// <summary>Transparency amount that turns the see-through panel off.</summary>
    public const int MinTransparencyAmount = 0;

    /// <summary>Most transparent panel; text keeps its contrast at this amount.</summary>
    public const int MaxTransparencyAmount = 100;

    /// <summary>
    /// Amount used when transparency is turned on without a chosen value, such as a
    /// schema 5 document whose <c>increaseTransparency</c> switch was on.
    /// </summary>
    public const int DefaultTransparencyAmount = 60;

    /// <summary>
    /// Default appearance: system theme, regular density, transparency off,
    /// remaining usage, relative reset times, and the default tray popover.
    /// </summary>
    public static AppearanceSettings Default { get; } = new(
        AppThemeMode.System,
        AppDensityMode.Regular,
        transparencyAmount: MinTransparencyAmount,
        UsageDisplayMode.Remaining,
        ResetTimeDisplayMode.Relative,
        DashboardVisualizationMode.List);

    public AppearanceSettings(
        AppThemeMode theme,
        AppDensityMode density,
        int transparencyAmount,
        UsageDisplayMode usageDisplay,
        ResetTimeDisplayMode resetTimeDisplay,
        DashboardVisualizationMode dashboardVisualization = DashboardVisualizationMode.List,
        TrayPopoverSettings? trayPopover = null,
        QuotaDisplayStyle quotaDisplay = QuotaDisplayStyle.Rings,
        BackdropType backdropType = BackdropType.Acrylic,
        SurfaceTintSettings? surfaceTint = null,
        int dashboardPeriodDays = DefaultDashboardPeriodDays)
    {
        if (!Enum.IsDefined(theme))
        {
            throw new ArgumentOutOfRangeException(nameof(theme), theme, null);
        }

        if (!Enum.IsDefined(density))
        {
            throw new ArgumentOutOfRangeException(nameof(density), density, null);
        }

        if (transparencyAmount is < MinTransparencyAmount or > MaxTransparencyAmount)
        {
            throw new ArgumentOutOfRangeException(nameof(transparencyAmount), transparencyAmount, null);
        }

        if (!Enum.IsDefined(usageDisplay))
        {
            throw new ArgumentOutOfRangeException(nameof(usageDisplay), usageDisplay, null);
        }

        if (!Enum.IsDefined(resetTimeDisplay))
        {
            throw new ArgumentOutOfRangeException(nameof(resetTimeDisplay), resetTimeDisplay, null);
        }

        if (!Enum.IsDefined(dashboardVisualization))
        {
            throw new ArgumentOutOfRangeException(
                nameof(dashboardVisualization),
                dashboardVisualization,
                null);
        }

        if (dashboardPeriodDays is not (1 or 7 or UsagePeriodPolicy.RollingDisplayDays))
            throw new ArgumentOutOfRangeException(nameof(dashboardPeriodDays));

        if (!Enum.IsDefined(quotaDisplay))
            throw new ArgumentOutOfRangeException(nameof(quotaDisplay));

        if (!Enum.IsDefined(backdropType)) throw new ArgumentOutOfRangeException(nameof(backdropType));
        BackdropType = backdropType;
        SurfaceTint = surfaceTint ?? SurfaceTintSettings.Default;
        QuotaDisplay = quotaDisplay;
        Theme = theme;
        Density = density;
        TransparencyAmount = transparencyAmount;
        UsageDisplay = usageDisplay;
        ResetTimeDisplay = resetTimeDisplay;
        DashboardVisualization = dashboardVisualization;
        DashboardPeriodDays = dashboardPeriodDays;
        TrayPopover = trayPopover ?? TrayPopoverSettings.Default;
    }

    public AppThemeMode Theme { get; }

    public AppDensityMode Density { get; }

    /// <summary>How see-through the panel is, from 0 (solid, off) to 100.</summary>
    public int TransparencyAmount { get; }

    public UsageDisplayMode UsageDisplay { get; }

    public ResetTimeDisplayMode ResetTimeDisplay { get; }

    public DashboardVisualizationMode DashboardVisualization { get; }

    public int DashboardPeriodDays { get; }

    public TrayPopoverSettings TrayPopover { get; }

    public QuotaDisplayStyle QuotaDisplay { get; }
    public BackdropType BackdropType { get; }
    public SurfaceTintSettings SurfaceTint { get; }
}
