using System.Globalization;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Grok;

namespace TokenUsage.App.ViewModels.Dashboard;

public sealed record GrokQuotaCard(QuotaWindow Window, string Observed, string? PayAsYouGo, bool IsStale)
{
    public bool HasPayAsYouGo => PayAsYouGo is not null;

    public static GrokQuotaCard? Create(ProviderQuotaState quota, TimeProvider clock, Func<string, string> getString,
        AppearanceSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(quota);
        if (quota.Snapshot is not { } snapshot || snapshot.Metrics.OfType<ProgressMetricSnapshot>()
                .FirstOrDefault(metric => metric.Id.Value == GrokQuotaRuntime.IncludedMetricId) is not { ResetsAtUtc: { } reset } included)
            return null;

        settings ??= AppearanceSettings.Default;
        CultureInfo culture = CultureInfo.CurrentCulture;
        DateTimeOffset now = clock.GetUtcNow();
        bool expired = reset <= now;
        string observedAt = UsageValueFormatter.ShortDateTime(snapshot.SourceObservedAtUtc, now);
        // The shared muted line for a stale or failed reading; a passed reset also makes the reading old.
        string? notice = ProviderQuotaState.Notice(snapshot, quota.Outcome, clock, SnapshotFreshness.DefaultMaxAge, getString)
            ?? (expired ? string.Format(culture, getString("QuotaNoticeStaleFormat"), observedAt) : null);
        string observed = notice ?? string.Format(culture, getString("GrokQuotaObservedFormat"), observedAt);
        string provider = getString("GrokQuotaHeading");
        string period = getString(included.ResetCadence == ProgressResetCadence.Weekly ? "GrokQuotaWeekly" : "GrokQuotaMonthly");
        QuotaWindow window;
        if (expired)
        {
            string waiting = getString("GrokQuotaWaitingForReading");
            string resetText = string.Format(culture, getString("GrokQuotaElapsedResetFormat"),
                UsageValueFormatter.ShortDateTime(reset, now));
            window = new QuotaWindow(period, 0, waiting, resetText, TextParts.Sentences($"{provider}, {period}: {waiting}", resetText, notice is null ? observed : null),
                IsNearLimit: false, ResetAtUtc: reset)
            {
                DisplayStyle = QuotaDisplayStyle.Numbers,
                CompactRemainingLabel = getString("CodexUsageMissing"),
            };
        }
        else
        {
            // The same used-or-left and reset settings as every other quota, so Grok never disagrees with its neighbours.
            double remaining = (double)included.RemainingPercent;
            QuotaWindow raw = new(period, remaining, string.Empty, string.Empty, string.Empty,
                IsNearLimit: remaining <= 15d, ResetAtUtc: reset);
            window = AppearanceDashboardProjector.TransformWindows([raw], settings, now, getString)[0];
            window = window with
            {
                AutomationName = TextParts.Sentences($"{provider}, {window.AutomationName}", notice is null ? observed : null),
                DisplayStyle = settings.QuotaDisplay,
            };
        }

        window = window with
        {
            ProviderId = snapshot.ProviderId.Value,
            ProfileLabel = provider,
            // A stale or failed reading leads the tooltip and the accessible name once.
            ReadingNotice = notice ?? string.Empty,
            AttentionText = notice is null ? string.Empty : getString("GrokQuotaAttention"),
        };
        decimal? payAsYouGo = snapshot.Metrics.OfType<ScalarMetricSnapshot>()
            .FirstOrDefault(metric => metric.Id.Value == GrokQuotaRuntime.PayAsYouGoMetricId)?.Value;
        // Unused pay-as-you-go spend is noise in the compact view, so only a positive amount is shown.
        return new GrokQuotaCard(window, observed,
            payAsYouGo is { } usd and > 0m ? UsageValueFormatter.Usd(usd, getString) : null, notice is not null);
    }
}
