using System.Globalization;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Grok;

namespace TokenUsage.App.ViewModels.Dashboard;

public sealed record GrokQuotaCard(QuotaWindow Window, string Observed, string? Prepaid, bool IsStale)
{
    public bool HasPrepaid => Prepaid is not null;

    public static GrokQuotaCard? Create(ProviderSnapshot? snapshot, TimeProvider clock, Func<string, string> getString,
        AppearanceSettings? settings = null)
    {
        if (snapshot is null || snapshot.Metrics.OfType<ProgressMetricSnapshot>()
                .FirstOrDefault(metric => metric.Id.Value == GrokQuotaRuntime.IncludedMetricId) is not { ResetsAtUtc: { } reset } quota)
            return null;

        settings ??= AppearanceSettings.Default;
        CultureInfo culture = CultureInfo.CurrentCulture;
        DateTimeOffset now = clock.GetUtcNow();
        bool expired = reset <= now;
        bool stale = expired || SnapshotFreshness.IsStale(snapshot, clock);
        string provider = getString("GrokQuotaHeading");
        string period = getString(quota.ResetCadence == ProgressResetCadence.Weekly ? "GrokQuotaWeekly" : "GrokQuotaMonthly");
        string observed = string.Format(culture, getString(stale ? "GrokQuotaObservedStaleFormat" : "GrokQuotaObservedFormat"),
            UsageValueFormatter.ShortDateTime(snapshot.SourceObservedAtUtc, now));
        QuotaWindow window;
        if (expired)
        {
            string waiting = getString("GrokQuotaWaitingForReading");
            string resetText = string.Format(culture, getString("GrokQuotaElapsedResetFormat"),
                UsageValueFormatter.ShortDateTime(reset, now));
            window = new QuotaWindow(period, 0, waiting, resetText, $"{provider}, {period}: {waiting}. {resetText}. {observed}",
                IsNearLimit: false, ResetAtUtc: reset)
            {
                DisplayStyle = QuotaDisplayStyle.Numbers,
                CompactRemainingLabel = getString("CodexUsageMissing"),
            };
        }
        else
        {
            // The same used-or-left and reset settings as every other quota, so Grok never disagrees with its neighbours.
            double remaining = (double)quota.RemainingPercent;
            QuotaWindow raw = new(period, remaining, string.Empty, string.Empty, string.Empty,
                IsNearLimit: remaining <= 15d, ResetAtUtc: reset);
            window = AppearanceDashboardProjector.TransformWindows([raw], settings, now, getString)[0];
            window = window with
            {
                AutomationName = $"{provider}, {window.AutomationName}. {observed}",
                DisplayStyle = settings.QuotaDisplay,
            };
        }

        window = window with { ProviderId = snapshot.ProviderId.Value, ProfileLabel = provider };
        decimal? prepaid = snapshot.Metrics.OfType<ScalarMetricSnapshot>()
            .FirstOrDefault(metric => metric.Id.Value == GrokQuotaRuntime.PrepaidMetricId)?.Value;
        // An empty prepaid balance is noise in the compact view, so only a positive credit is shown.
        return new GrokQuotaCard(window, observed, prepaid is { } usd and > 0m ? UsageValueFormatter.Usd(usd, getString) : null, stale);
    }
}
