using TokenUsage.Core.Usage;

namespace TokenUsage.Providers.Pricing;

/// <summary>
/// Official Moonshot API rates for Kimi models that agent tools can select.
/// kimi-k3-max has no published rate (not on Cursor's model page nor on
/// Moonshot's pricing page), so it stays unavailable instead of guessed.
/// </summary>
public static class MoonshotPricingCatalog
{
    public const string Version = "moonshot-api-2026-12-23";

    private static readonly Dictionary<string, Rates> RatesByModel =
        new(StringComparer.Ordinal)
        {
            ["kimi-k3"] = new(3m, 0.3m, 15m),
            ["kimi-k3.1-pro"] = new(2m, 0.2m, 10m),
            ["kimi-k3.1-pro-highspeed"] = new(4m, 0.2m, 20m),
            ["kimi-k3.2-flash"] = new(0.3m, 0.006m, 1.2m),
            ["kimi-k2.7-code"] = new(0.95m, 0.19m, 4m),
            ["kimi-k2.7-code-highspeed"] = new(1.9m, 0.38m, 8m),
            ["kimi-k2.6"] = new(0.95m, 0.16m, 4m),
        };

    private static readonly PricingSchedule<Rates> Schedule = BuildSchedule();

    public static IReadOnlyList<PricingRateEvidence> EvidenceEntries => Schedule.Evidence;

    public static CostObservation Resolve(string model, TokenBreakdown tokens, DateTimeOffset occurredAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(tokens);

        string normalized = KnownModelPricingCatalog.Canonicalize(model);
        if (!Schedule.TryResolve(Version, normalized, occurredAtUtc, out Rates? rates))
        {
            return CostObservation.Unavailable();
        }

        // K3-series cache writes have separate 5-minute and 1-hour rates.
        // Generic events retain only their total, so the TTL cannot be recovered.
        if (normalized.StartsWith("kimi-k3", StringComparison.Ordinal) && tokens.CacheWrite > 0)
            return CostObservation.Unavailable();

        return CostObservation.CatalogEstimated(
            LinearTokenPrice.Estimate(tokens, rates.Input, rates.CacheRead, rates.Output),
            Version,
            normalized);
    }

    private sealed record Rates(
        decimal Input,
        decimal CacheRead,
        decimal Output);

    private static PricingSchedule<Rates> BuildSchedule()
    {
        var schedule = new PricingSchedule<Rates>(RatesByModel.Select(pair => (
            PricingEvidence.Ongoing(Version, pair.Key, PricingOfficialSources.Moonshot),
            pair.Value)));
        PricingCatalogAudit.ValidateCoverage(Version, RatesByModel.Keys, schedule.Evidence);
        return schedule;
    }
}
