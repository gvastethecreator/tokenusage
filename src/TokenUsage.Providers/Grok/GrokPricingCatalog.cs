using TokenUsage.Core.Usage;
using TokenUsage.Providers.Pricing;

namespace TokenUsage.Providers.Grok;

/// <summary>
/// Local Grok and Composer cost estimates using official xAI API rates, plus
/// host-specific rates for Composer and Fast variants.
/// </summary>
public static class GrokPricingCatalog
{
    public const string Version = "xai-api-2026-09-22";
    private const string GrokBuildFastVersion = "grok-build-2026-11-27";
    private const long LongContextThreshold = 200_000;

    private static readonly Dictionary<string, Rates> RatesByModel =
        new(StringComparer.Ordinal)
        {
            ["composer-2"] = new("composer-2", 0.5m, 0.2m, 2.5m, false, true),
            ["composer-2-fast"] = new("composer-2-fast", 1.5m, 0.35m, 7.5m, false, true),
            ["composer-2.5"] = new("composer-2.5", 0.5m, 0.2m, 2.5m, false, true),
            ["composer-2.5-fast"] = new("composer-2.5-fast", 3m, 0.5m, 15m, false, true),
            ["grok-build"] = new("grok-build", 1m, 0.2m, 2m, true),
            ["grok-composer-2"] = new("composer-2", 0.5m, 0.2m, 2.5m, false, true),
            ["grok-composer-2-fast"] = new("composer-2-fast", 1.5m, 0.35m, 7.5m, false, true),
            ["grok-composer-2.5"] = new("composer-2.5", 0.5m, 0.2m, 2.5m, false, true),
            ["grok-composer-2.5-fast"] = new("composer-2.5-fast", 3m, 0.5m, 15m, false, true),
            ["grok-4.1-fast"] = new("xai/grok-4-1-fast", 0.2m, 0.05m, 0.5m, false),
            ["grok-4.3"] = new("grok-4.3", 1.25m, 0.2m, 2.5m, true),
            ["grok-4.5"] = new("grok-4.5", 2m, 0.3m, 6m, true),
            ["grok-4.5-fast"] = new("grok-4.5-fast", 4m, 1m, 18m, false, true),
            ["grok-4.6"] = new("grok-4.6", 2m, 0.5m, 6m, true),
            ["grok-4.6-fast"] = new("grok-4.6-fast", 4m, 1m, 12m, false, true),
            ["grok-4.7"] = new("grok-4.7", 2m, 0.5m, 6m, true),
            ["grok-4.7-fast"] = new("grok-4.7-fast", 4m, 1m, 12m, false, true),
            ["grok-4.20-0309-reasoning"] = new("grok-4.3", 1.25m, 0.2m, 2.5m, true),
            ["grok-4.20-0309-non-reasoning"] = new("grok-4.3", 1.25m, 0.2m, 2.5m, true),
            ["grok-4.20-multi-agent-0309"] = new("grok-4.3", 1.25m, 0.2m, 2.5m, true),
        };

    private static readonly PricingSchedule<Rates> Schedule = BuildSchedule();

    public static IReadOnlyList<PricingRateEvidence> EvidenceEntries => Schedule.Evidence;

    public static CostObservation Resolve(
        string model,
        TokenBreakdown tokens,
        DateTimeOffset occurredAtUtc,
        bool applyLongContextSurcharge = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(tokens);

        string normalized = Normalize(model);
        if (!RatesByModel.TryGetValue(normalized, out Rates? matched))
        {
            return CostObservation.Unavailable();
        }

        bool isGrokBuildFast = matched.PriceMatch == "grok-4.7-fast";
        string catalogVersion = isGrokBuildFast ? GrokBuildFastVersion : CatalogVersion(matched);
        if (!Schedule.TryResolve(catalogVersion, matched.PriceMatch, occurredAtUtc, out Rates? rates))
        {
            return CostObservation.Unavailable();
        }

        long promptTokens = checked(tokens.Input + tokens.CacheRead + tokens.CacheWrite);
        bool longContext = (rates.HasLongContext || isGrokBuildFast) && promptTokens >= LongContextThreshold;
        if (!applyLongContextSurcharge && longContext)
        {
            // Session totals do not reveal any individual request's context length.
            return CostObservation.Unavailable();
        }
        decimal multiplier = 1m;
        if (longContext)
        {
            multiplier = isGrokBuildFast ? 1.5m : 2m;
        }

        return CostObservation.CatalogEstimated(
            LinearTokenPrice.Estimate(tokens, rates.Input, rates.CacheRead, rates.Output,
                inputMultiplier: multiplier, outputMultiplier: multiplier),
            catalogVersion,
            rates.PriceMatch);
    }

    private static string CatalogVersion(Rates rates) =>
        rates.HostSpecific ? PricingCatalogVersions.CursorModels : Version;

    private static string Normalize(string model)
    {
        string normalized = KnownModelPricingCatalog.Canonicalize(model);
        if (normalized.StartsWith("grok-build-", StringComparison.Ordinal))
        {
            return "grok-build";
        }

        // xAI publishes no per-version rate for the CLI build variants (grok-4.5-build,
        // grok-4.6-build, ...); grok-build is the only published build-agent rate.
        if (normalized.StartsWith("grok-4.", StringComparison.Ordinal)
            && normalized.EndsWith("-build", StringComparison.Ordinal))
        {
            return "grok-build";
        }

        if (normalized.StartsWith("grok-4.5-", StringComparison.Ordinal))
        {
            return normalized.Contains("-fast", StringComparison.Ordinal)
                ? "grok-4.5-fast"
                : "grok-4.5";
        }

        if (normalized.StartsWith("grok-4.6-", StringComparison.Ordinal))
        {
            return normalized.Contains("-fast", StringComparison.Ordinal)
                ? "grok-4.6-fast"
                : "grok-4.6";
        }

        if (normalized.StartsWith("grok-4.7-", StringComparison.Ordinal))
        {
            return normalized.Contains("-fast", StringComparison.Ordinal)
                ? "grok-4.7-fast"
                : "grok-4.7";
        }

        if (normalized.StartsWith("grok-4.3-", StringComparison.Ordinal))
        {
            return "grok-4.3";
        }

        return normalized;
    }

    private sealed record Rates(
        string PriceMatch,
        decimal Input,
        decimal CacheRead,
        decimal Output,
        bool HasLongContext,
        bool HostSpecific = false);

    private static PricingSchedule<Rates> BuildSchedule()
    {
        var schedule = new PricingSchedule<Rates>(RatesByModel.Values
            .DistinctBy(rate => (rate.PriceMatch, rate.HostSpecific))
            .Select(rate => (PricingEvidence.Ongoing(
                CatalogVersion(rate),
                rate.PriceMatch,
                rate.HostSpecific ? PricingOfficialSources.Cursor : PricingOfficialSources.Xai), rate))
            .Append((PricingEvidence.Ongoing(
                GrokBuildFastVersion, "grok-4.7-fast", PricingOfficialSources.GrokBuildFast),
                RatesByModel["grok-4.7-fast"])));
        PricingCatalogAudit.ValidateCoverage(
            Version,
            RatesByModel.Values.Where(rate => !rate.HostSpecific).Select(rate => rate.PriceMatch),
            schedule.Evidence);
        PricingCatalogAudit.ValidateCoverage(
            PricingCatalogVersions.CursorModels,
            RatesByModel.Values.Where(rate => rate.HostSpecific).Select(rate => rate.PriceMatch),
            schedule.Evidence);
        return schedule;
    }
}
