using System.Globalization;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Sample;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.ViewModels;

public static class AppearanceDashboardProjector
{
    public static DashboardSnapshot Apply(
        DashboardSnapshot dashboard,
        AppearanceSettings settings,
        DateTimeOffset nowUtc,
        Func<string, string> getString)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(getString);

        ProviderCard[] providers = dashboard.Providers
            .Select(provider => provider with
            {
                Windows = TransformWindows(provider.Windows, settings, nowUtc, getString),
                SecondaryWindows = TransformWindows(
                    provider.SecondaryWindowItems,
                    settings,
                    nowUtc,
                    getString),
            })
            .ToArray();
        return dashboard with { Providers = providers };
    }

    /// <summary>
    /// Applies the used-or-left and reset-time settings to quota windows that were projected
    /// with their remaining share. Every quota surface uses this, so the label, the number, and
    /// the meter agree for every provider and account.
    /// </summary>
    public static QuotaWindow[] TransformWindows(
        IReadOnlyList<QuotaWindow> windows,
        AppearanceSettings settings,
        DateTimeOffset nowUtc,
        Func<string, string> getString) =>
        windows.Select(window => TransformWindow(window, settings, nowUtc, getString)).ToArray();

    private static QuotaWindow TransformWindow(
        QuotaWindow window,
        AppearanceSettings settings,
        DateTimeOffset nowUtc,
        Func<string, string> getString)
    {
        double remaining = Math.Clamp(window.RemainingPercent, 0d, 100d);
        bool showUsed = settings.UsageDisplay == UsageDisplayMode.Used;
        double displayPercent = showUsed ? 100d - remaining : remaining;
        string usageText = Format(
            getString,
            showUsed ? "AppearanceUsedPercentFormat" : "AppearanceRemainingPercentFormat",
            displayPercent);
        string resetText = FormatReset(window, settings, nowUtc, getString);
        return window with
        {
            RemainingPercent = displayPercent,
            QuotaRemainingPercent = remaining,
            RemainingText = usageText,
            ResetText = resetText,
            AutomationName = TextParts.Sentences($"{window.Title}: {usageText}", resetText),
        };
    }

    /// <summary>The reset text the reset-time setting asks for.</summary>
    public static string FormatReset(
        QuotaWindow window,
        AppearanceSettings settings,
        DateTimeOffset nowUtc,
        Func<string, string> getString)
    {
        if (window.ResetAtUtc is not DateTimeOffset resetAtUtc)
        {
            return settings.ResetTimeDisplay == ResetTimeDisplayMode.Exact
                ? getString("AppearanceResetExactUnavailable")
                : window.ResetText;
        }

        if (settings.ResetTimeDisplay == ResetTimeDisplayMode.Exact)
        {
            return Format(
                getString,
                "AppearanceResetExactFormat",
                UsageValueFormatter.ShortDateTime(resetAtUtc, nowUtc));
        }

        TimeSpan remaining = resetAtUtc.ToUniversalTime() - nowUtc.ToUniversalTime();
        if (remaining <= TimeSpan.Zero)
        {
            return getString("CodexResetDue");
        }

        int totalHours = Math.Max(1, (int)Math.Ceiling(remaining.TotalHours));
        int days = totalHours / 24;
        int hours = totalHours % 24;
        return days switch
        {
            0 => Format(getString, "SampleResetHoursFormat", hours),
            _ when hours == 0 => Format(getString, "SampleResetDaysFormat", days),
            _ => Format(getString, "SampleResetDaysHoursFormat", days, hours),
        };
    }

    private static string Format(
        Func<string, string> getString,
        string key,
        params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, getString(key), values);
}
