using System.Globalization;
using TokenUsage.Core.Providers;

namespace TokenUsage.App.ViewModels;

/// <summary>
/// The live quota state the dashboard keeps for one provider: the reading it shows, the
/// refresh outcome behind it, and the tokens the local store recorded inside each open quota
/// window. The quota APIs only report percents, so spent tokens come from local events summed
/// over each window, keyed by the quota metric ID.
/// </summary>
public sealed record ProviderQuotaState(
    ProviderSnapshot? Snapshot,
    ProviderOutcome? Outcome,
    IReadOnlyDictionary<string, long> WindowUsedTokens)
{
    public static ProviderQuotaState Empty { get; } =
        new(null, null, new Dictionary<string, long>());

    /// <summary>
    /// The one line a quota group shows when its reading is not current: the last reading's
    /// time and why it was not replaced. Null while the reading is fresh and the last refresh
    /// worked.
    /// </summary>
    public static string? Notice(
        ProviderSnapshot snapshot,
        ProviderOutcome? outcome,
        TimeProvider clock,
        TimeSpan staleAfter,
        Func<string, string> text)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(text);
        string observed = UsageValueFormatter.ShortDateTime(snapshot.SourceObservedAtUtc, clock.GetUtcNow());
        string? error = outcome switch
        {
            ProviderOutcome.TransientFailure failure => failure.Error.Message,
            ProviderOutcome.ContractFailure failure => failure.Error.Message,
            _ => null,
        };
        return error is not null
            ? string.Format(CultureInfo.CurrentCulture, text("QuotaNoticeFailedFormat"), observed, error)
            : outcome is ProviderOutcome.Throttled
            ? string.Format(CultureInfo.CurrentCulture, text("QuotaNoticeThrottledFormat"), observed)
            : SnapshotFreshness.IsStale(snapshot, clock, staleAfter)
            ? string.Format(CultureInfo.CurrentCulture, text("QuotaNoticeStaleFormat"), observed)
            : null;
    }
}
