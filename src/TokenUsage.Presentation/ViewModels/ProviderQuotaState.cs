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
}
