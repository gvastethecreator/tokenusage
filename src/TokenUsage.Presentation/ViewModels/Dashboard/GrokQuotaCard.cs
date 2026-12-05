using System.Globalization;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Grok;

namespace TokenUsage.App.ViewModels.Dashboard;

public sealed record GrokQuotaCard(QuotaWindow Window, string Observed, string? Prepaid, bool IsStale)
{
    public bool HasPrepaid => Prepaid is not null;

    public static GrokQuotaCard? Create(ProviderSnapshot? snapshot, TimeProvider clock, Func<string, string> getString,
        QuotaDisplayStyle displayStyle = QuotaDisplayStyle.Rings)
    {
        if (snapshot is null || snapshot.Metrics.OfType<ProgressMetricSnapshot>()
                .FirstOrDefault(metric => metric.Id.Value == GrokQuotaRuntime.IncludedMetricId) is not { ResetsAtUtc: { } reset } quota)
            return null;

        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(snapshot.TimeZoneId);
        CultureInfo culture = CultureInfo.CurrentCulture;
        string LocalTime(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, zone).ToString("g", culture);
        bool expired = reset <= clock.GetUtcNow();
        bool stale = expired || SnapshotFreshness.IsStale(snapshot, clock);
        string provider = getString("GrokQuotaHeading");
        string period = getString(quota.ResetCadence == ProgressResetCadence.Weekly ? "GrokQuotaWeekly" : "GrokQuotaMonthly");
        double remaining = expired ? 0 : (double)quota.RemainingPercent;
        string available = expired ? getString("GrokQuotaWaitingForReading")
            : string.Format(culture, getString("AppearanceRemainingPercentFormat"), remaining);
        string resetText = string.Format(culture, getString(expired ? "GrokQuotaElapsedResetFormat" : "GrokQuotaResetFormat"), LocalTime(reset));
        string observed = string.Format(culture, getString(stale ? "GrokQuotaObservedStaleFormat" : "GrokQuotaObservedFormat"),
            LocalTime(snapshot.SourceObservedAtUtc));
        var window = new QuotaWindow(period, remaining, available, resetText, $"{provider}, {period}: {available}. {resetText}. {observed}",
            IsNearLimit: !expired && remaining <= 15d, ResetAtUtc: reset)
        {
            ProviderId = snapshot.ProviderId.Value,
            ProfileLabel = provider,
            DisplayStyle = expired ? QuotaDisplayStyle.Numbers : displayStyle,
            CompactRemainingLabel = expired ? getString("CodexUsageMissing") : null,
        };
        decimal? prepaid = snapshot.Metrics.OfType<ScalarMetricSnapshot>()
            .FirstOrDefault(metric => metric.Id.Value == GrokQuotaRuntime.PrepaidMetricId)?.Value;
        // An empty prepaid balance is noise in the compact view, so only a positive credit is shown.
        return new GrokQuotaCard(window, observed, prepaid is { } usd and > 0m ? UsageValueFormatter.Usd(usd, getString) : null, stale);
    }
}
