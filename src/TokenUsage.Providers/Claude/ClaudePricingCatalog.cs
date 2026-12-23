using TokenUsage.Core.Usage;
using TokenUsage.Providers.Pricing;

namespace TokenUsage.Providers.Claude;

public static class ClaudePricingCatalog
{
    public const string Version = "anthropic-api-2026-12-23";
    private const decimal TokensPerMillion = 1_000_000m;
    private static readonly DateTimeOffset Haiku55LaunchUtc = new(2026, 10, 7, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Fable52LaunchUtc = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Claude56LaunchUtc = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);

    private static readonly Dictionary<string, Rates> RatesByModel =
        new Dictionary<string, Rates>(StringComparer.Ordinal)
        {
            ["claude-fable-5"] = new(10m, 50m, 12.5m, 20m, 1m),
            ["claude-fable-5-1"] = new(10m, 50m, 12.5m, 20m, 0.25m),
            ["claude-fable-5-2"] = new(8m, 40m, 10m, 16m, 0.2m),
            ["claude-fable-5-2-fast"] = new(16m, 80m, 20m, 32m, 0.4m),
            ["claude-haiku-4-5"] = new(1m, 5m, 1.25m, 2m, 0.1m),
            ["claude-haiku-4-5-20251001"] = new(1m, 5m, 1.25m, 2m, 0.1m),
            ["claude-haiku-5-5"] = new(0.1m, 0.5m, 0.125m, 0.2m, 0.01m),
            ["claude-mythos-5"] = new(10m, 50m, 12.5m, 20m, 1m),
            ["claude-mythos-5-1"] = new(10m, 50m, 12.5m, 20m, 0.25m),
            ["claude-mythos-5-2"] = new(8m, 40m, 10m, 16m, 0.2m),
            ["claude-mythos-5-2-fast"] = new(16m, 80m, 20m, 32m, 0.4m),
            ["claude-opus-4-5"] = new(5m, 25m, 6.25m, 10m, 0.5m),
            ["claude-opus-4-6"] = new(5m, 25m, 6.25m, 10m, 0.5m),
            ["claude-opus-4-7"] = new(5m, 25m, 6.25m, 10m, 0.5m),
            ["claude-opus-4-8"] = new(5m, 25m, 6.25m, 10m, 0.5m),
            ["claude-opus-4-8-fast"] = new(10m, 50m, 12.5m, 20m, 1m),
            ["claude-opus-5"] = new(5m, 25m, 6.25m, 10m, 0.5m),
            ["claude-opus-5-fast"] = new(10m, 50m, 12.5m, 20m, 1m),
            ["claude-opus-5-5"] = new(4m, 20m, 5m, 8m, 0.2m),
            ["claude-opus-5-5-fast"] = new(8m, 40m, 10m, 16m, 0.4m),
            ["claude-opus-5-6"] = new(4m, 20m, 5m, 8m, 0.2m),
            ["claude-opus-5-6-fast"] = new(8m, 40m, 10m, 16m, 0.4m),
            ["claude-sonnet-4"] = new(3m, 15m, 3.75m, 6m, 0.3m),
            ["claude-sonnet-4-5"] = new(3m, 15m, 3.75m, 6m, 0.3m),
            ["claude-sonnet-4-5-20250929"] = new(3m, 15m, 3.75m, 6m, 0.3m),
            ["claude-sonnet-4-6"] = new(3m, 15m, 3.75m, 6m, 0.3m),
            ["claude-sonnet-5"] = new(2m, 10m, 2.5m, 4m, 0.2m),
            ["claude-sonnet-5-5"] = new(2m, 10m, 2.5m, 4m, 0.1m),
            ["claude-sonnet-5-6"] = new(2m, 10m, 2.5m, 4m, 0.1m),
        };

    private static readonly PricingSchedule<Rates> Schedule = BuildSchedule();

    public static IReadOnlyList<PricingRateEvidence> EvidenceEntries => Schedule.Evidence;

    public static CostObservation Resolve(
        string model,
        DateTimeOffset occurredAtUtc,
        TokenBreakdown tokens,
        long cacheWrite5Minutes,
        long cacheWrite1Hour,
        decimal? reportedCostUsd,
        bool isFast,
        bool perRequestTokenCounters = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (occurredAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The timestamp must use the UTC offset.", nameof(occurredAtUtc));
        }

        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentOutOfRangeException.ThrowIfNegative(cacheWrite5Minutes);
        ArgumentOutOfRangeException.ThrowIfNegative(cacheWrite1Hour);

        if (reportedCostUsd is decimal reported && reported > 0m)
        {
            return CostObservation.ProviderReported(RoundUsd(reported));
        }

        if (!TryResolvePriceMatch(model, isFast, out string priceMatch)
            || !Schedule.TryResolve(Version, priceMatch, occurredAtUtc, out Rates? rates))
        {
            return CostObservation.Unavailable();
        }

        decimal multiplier = 1m;
        if (priceMatch == "claude-haiku-5-5")
        {
            // Session totals cannot establish the per-request pricing tier.
            if (!perRequestTokenCounters)
                return CostObservation.Unavailable();
            if (checked(tokens.Input + tokens.CacheRead + tokens.CacheWrite) > 100_000)
                multiplier = 5m;
        }

        decimal amount =
            ((tokens.Input * rates.Input)
             + (tokens.Output * rates.Output)
             + (cacheWrite5Minutes * rates.CacheWrite5Minutes)
             + (cacheWrite1Hour * rates.CacheWrite1Hour)
             + (tokens.CacheRead * rates.CacheRead))
            * multiplier / TokensPerMillion;
        return CostObservation.CatalogEstimated(RoundUsd(amount), Version, priceMatch);
    }

    private static bool TryResolvePriceMatch(
        string model,
        bool isFast,
        out string priceMatch)
    {
        string matchedKey = model;
        if (!RatesByModel.ContainsKey(model))
        {
            // Anthropic ships dated snapshot ids beyond the hardcoded pair; a
            // snapshot prices like its base model.
            if (IsDatedSnapshot(model) && RatesByModel.ContainsKey(model[..^9]))
            {
                matchedKey = model[..^9];
            }
            else
            {
                priceMatch = string.Empty;
                return false;
            }
        }

        // A fast flag on a model without a published fast rate keeps its base rate.
        priceMatch = isFast && RatesByModel.ContainsKey(matchedKey + "-fast")
            ? matchedKey + "-fast"
            : matchedKey;
        return true;
    }

    private static bool IsDatedSnapshot(string model) =>
        model.Length > 9
        && model[^9] == '-'
        && IsEightAsciiDigits(model[^8..]);

    private static bool IsEightAsciiDigits(string value)
    {
        foreach (char character in value)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private static decimal RoundUsd(decimal amount) =>
        decimal.Round(amount, 6, MidpointRounding.AwayFromZero);

    private static DateTimeOffset EffectiveFromUtc(string priceMatch) => priceMatch switch
    {
        "claude-haiku-5-5" => Haiku55LaunchUtc,
        "claude-fable-5-2" or "claude-fable-5-2-fast"
            or "claude-mythos-5-2" or "claude-mythos-5-2-fast" => Fable52LaunchUtc,
        "claude-opus-5-6" or "claude-opus-5-6-fast" or "claude-sonnet-5-6" => Claude56LaunchUtc,
        _ => PricingEvidence.HistoricalStartUtc,
    };

    private sealed record Rates(
        decimal Input,
        decimal Output,
        decimal CacheWrite5Minutes,
        decimal CacheWrite1Hour,
        decimal CacheRead);

    private static PricingSchedule<Rates> BuildSchedule()
    {
        var schedule = new PricingSchedule<Rates>(RatesByModel.Select(pair => (
            PricingEvidence.Ongoing(
                Version,
                pair.Key,
                PricingOfficialSources.Anthropic,
                EffectiveFromUtc(pair.Key)),
            pair.Value)));
        PricingCatalogAudit.ValidateCoverage(Version, RatesByModel.Keys, schedule.Evidence);
        return schedule;
    }
}
