using TokenUsage.App.ViewModels.Dashboard;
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

    /// <summary>The current reading time and the reason a refresh did not replace it.</summary>
    public static QuotaReading Reading(ProviderSnapshot snapshot, ProviderOutcome? outcome,
        TimeProvider clock, TimeSpan staleAfter, Func<string, string> text, bool expired = false)
    {
        string observed = UsageValueFormatter.ShortDateTime(snapshot.SourceObservedAtUtc, clock.GetUtcNow());
        string status = outcome switch
        {
            ProviderOutcome.TransientFailure or ProviderOutcome.ContractFailure => text("QuotaReadingFailed"),
            ProviderOutcome.Throttled => text("QuotaReadingRetry"),
            _ when expired || SnapshotFreshness.IsStale(snapshot, clock, staleAfter) => text("CodexAccountStale"),
            _ => string.Empty,
        };
        string detail = outcome switch
        {
            ProviderOutcome.TransientFailure failure => failure.Error.Message,
            ProviderOutcome.ContractFailure failure => failure.Error.Message,
            _ => string.Empty,
        };
        return QuotaReading.Create("", status, observed, status.Length > 0, text, detail);
    }
}
