using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Antigravity;
using TokenUsage.Providers.Copilot;

namespace TokenUsage.App.ViewModels;

/// <summary>
/// Projects the limits Antigravity's <c>agy usage</c> and GitHub's Copilot user endpoint report:
/// one window per progress metric, with the window length the reader stored beside it.
/// </summary>
public static class CliQuotaDashboardProjector
{
    /// <summary>The providers this projector serves, in dashboard order.</summary>
    public static IReadOnlyList<string> ProviderIds { get; } = ["antigravity", "copilot"];

    private const string WindowMinutesSuffix = ".window-minutes";

    public static ProviderCard Create(ProviderSnapshot snapshot, TimeProvider clock, Func<string, string> getString,
        ProviderOutcome? outcome = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(getString);
        string providerId = snapshot.ProviderId.Value;
        if (!ProviderIds.Contains(providerId, StringComparer.Ordinal))
            throw new ArgumentException("The provider has no command line quota card.", nameof(snapshot));

        bool isCopilot = providerId == "copilot";
        string name = getString(isCopilot ? "LocalUsageAgentCopilot" : "LocalUsageAgentAntigravity");
        Dictionary<string, decimal> durations = snapshot.Metrics.OfType<ScalarMetricSnapshot>()
            .Where(metric => metric.Id.Value.EndsWith(WindowMinutesSuffix, StringComparison.Ordinal))
            .ToDictionary(metric => metric.Id.Value[..^WindowMinutesSuffix.Length], metric => metric.Value,
                StringComparer.Ordinal);
        QuotaWindow[] windows = snapshot.Metrics.OfType<ProgressMetricSnapshot>()
            .Select(metric => (Metric: metric, Minutes: durations.GetValueOrDefault(metric.Id.Value)))
            .OrderBy(item => Order(item.Metric))
            .ThenBy(item => item.Minutes > 0m && item.Minutes <= 1440m ? 0 : 1)
            .Select(item => CreateWindow(item.Metric, item.Minutes, name, clock, getString))
            .ToArray();
        QuotaReading reading = ProviderQuotaState.Reading(snapshot, outcome, clock, SnapshotFreshness.DefaultMaxAge, getString);
        string observed = UsageValueFormatter.ShortDateTime(snapshot.SourceObservedAtUtc, clock.GetUtcNow());
        return new ProviderCard(
            providerId,
            isCopilot ? "Provider.Copilot" : "Provider.Antigravity",
            name,
            snapshot.PlanLabel ?? string.Empty,
            getString(isCopilot ? "CopilotCapabilityLimits" : "AntigravityCapabilityLimits"),
            NoticeText: reading.Detail.Length > 0 ? reading.Detail : reading.Status.Length > 0 ? reading.Status : null,
            Windows: windows,
            Metrics: [],
            SecondaryMetrics: [],
            SourceLabel: getString("ProviderSourceLabel"),
            SourceValue: getString(isCopilot ? "CopilotQuotaSourceValue" : "AntigravityQuotaSourceValue"),
            ObservedLabel: getString("ProviderObservedLabel"),
            ObservedValue: CodexDashboardProjector.Format(getString, "ProviderObservedValueFormat", observed),
            DetailsAutomationName: CodexDashboardProjector.Format(getString, "ProviderDetailsAutomationNameFormat", name));
    }

    /// <summary>Gemini before the third-party models; Copilot's premium requests before chat and completions.</summary>
    private static int Order(ProgressMetricSnapshot metric) => metric.Id.Value switch
    {
        CopilotQuotaRuntime.PremiumMetricId => 0,
        CopilotQuotaRuntime.ChatMetricId => 1,
        CopilotQuotaRuntime.CompletionsMetricId => 2,
        _ => metric.LabelEvidence?.ProviderMetricId == "gemini" ? 0 : 1,
    };

    private static QuotaWindow CreateWindow(ProgressMetricSnapshot metric, decimal durationMinutes, string provider,
        TimeProvider clock, Func<string, string> text)
    {
        double remaining = decimal.ToDouble(metric.RemainingPercent);
        double used = decimal.ToDouble(Math.Clamp(metric.Used / metric.Limit * 100m, 0m, 100m));
        bool isSession = durationMinutes is > 0m and <= 1440m;
        string title = Title(metric, isSession, text);
        string usage = CodexDashboardProjector.Format(text, "CodexUsageFormat", remaining, used);
        string reset = CodexDashboardProjector.FormatReset(metric.ResetsAtUtc, clock, text);
        (string? paceText, bool isPaceBehind) = CodexDashboardProjector.CreatePace(metric, durationMinutes, clock, text);
        return new QuotaWindow(
            title,
            remaining,
            usage,
            reset,
            $"{provider}, {title}: {usage}. {reset}",
            remaining <= 15d,
            paceText,
            isPaceBehind,
            $"QuotaPace.{metric.Id.Value}",
            LayoutMetricId: metric.Id.Value,
            ResetAtUtc: metric.ResetsAtUtc,
            LabelEvidenceText: text("CodexLabelProviderSupplied"))
        {
            IconRole = isSession ? QuotaIconWindowRole.Session : QuotaIconWindowRole.Weekly,
            // Copilot's limits are monthly, so the weekly and model letters would misname them.
            IconLetter = metric.Id.Value switch
            {
                CopilotQuotaRuntime.PremiumMetricId => text("CopilotIconLetterPremium"),
                CopilotQuotaRuntime.ChatMetricId => text("CopilotIconLetterChat"),
                CopilotQuotaRuntime.CompletionsMetricId => text("CopilotIconLetterCompletions"),
                _ => null,
            },
        };
    }

    private static string Title(ProgressMetricSnapshot metric, bool isSession, Func<string, string> text)
    {
        switch (metric.Id.Value)
        {
            case CopilotQuotaRuntime.PremiumMetricId: return text("CopilotWindowPremium");
            case CopilotQuotaRuntime.ChatMetricId: return text("CopilotWindowChat");
            case CopilotQuotaRuntime.CompletionsMetricId: return text("CopilotWindowCompletions");
        }

        string family = metric.LabelEvidence?.ProviderMetricId switch
        {
            "gemini" => "Gemini",
            "3p" => "Claude/GPT",
            _ => metric.LabelEvidence?.ProviderMetricName ?? metric.Id.Value[AntigravityQuotaRuntime.MetricPrefix.Length..],
        };
        return CodexDashboardProjector.Format(text,
            isSession ? "QuotaWindowFiveHourScopeFormat" : "QuotaWindowWeeklyScopeFormat", family);
    }
}
