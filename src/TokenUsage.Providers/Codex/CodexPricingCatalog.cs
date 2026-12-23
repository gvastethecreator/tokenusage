using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Pricing;

namespace TokenUsage.Providers.Codex;

public static class CodexPricingCatalog
{
    public const string Version = "openai-api-2026-12-23";
    private const long LongContextThreshold = 272_000;

    private static readonly DateTimeOffset SolListEffectiveFromUtc =
        new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Rates SolListRates = new("gpt-5.6-sol", 5m, 0.5m, 30m, 6.25m, true);

    private static readonly Dictionary<string, Rates> RatesByModel =
        new(StringComparer.Ordinal)
        {
            ["gpt-5"] = new("gpt-5", 1.25m, 0.125m, 10m, 1.25m, false),
            ["gpt-5-codex"] = new("gpt-5-codex", 1.25m, 0.125m, 10m, 1.25m, false),
            ["gpt-5-fast"] = new("gpt-5-fast", 2.5m, 0.25m, 20m, 2.5m, false),
            ["gpt-5-mini"] = new("gpt-5-mini", 0.25m, 0.025m, 2m, 0.25m, false),
            ["gpt-5-nano"] = new("gpt-5-nano", 0.05m, 0.005m, 0.4m, 0.05m, false),
            ["gpt-5.1"] = new("gpt-5.1", 1.25m, 0.125m, 10m, 1.25m, false),
            ["gpt-5.1-codex"] = new("gpt-5.1-codex", 1.25m, 0.125m, 10m, 1.25m, false),
            ["gpt-5.1-codex-max"] = new("gpt-5.1-codex-max", 1.25m, 0.125m, 10m, 1.25m, false),
            ["gpt-5.1-codex-mini"] = new("gpt-5.1-codex-mini", 0.25m, 0.025m, 2m, 0.25m, false),
            ["gpt-5.2"] = new("gpt-5.2", 1.75m, 0.175m, 14m, 1.75m, false),
            ["gpt-5.2-codex"] = new("gpt-5.2-codex", 1.75m, 0.175m, 14m, 1.75m, false),
            ["gpt-5.3-codex"] = new("gpt-5.3-codex", 1.75m, 0.175m, 14m, 1.75m, false),
            ["gpt-5.4"] = new("gpt-5.4", 2.5m, 0.25m, 15m, 2.5m, true),
            ["gpt-5.4-mini"] = new("gpt-5.4-mini", 0.75m, 0.075m, 4.5m, 0.75m, false),
            ["gpt-5.4-nano"] = new("gpt-5.4-nano", 0.2m, 0.02m, 1.25m, 0.2m, false),
            ["gpt-5.5"] = new("gpt-5.5", 5m, 0.5m, 30m, 5m, true),
            ["gpt-5.6"] = new("gpt-5.6-sol", 4m, 0.4m, 20m, 5m, true),
            ["gpt-5.6-cyber"] = new("gpt-5.6-cyber", 12.5m, 1.25m, 75m, 15.625m, true),
            ["gpt-5.6-luna"] = new("gpt-5.6-luna", 0.2m, 0.02m, 1.2m, 0.25m, true),
            ["gpt-5.6-sol"] = new("gpt-5.6-sol", 4m, 0.4m, 20m, 5m, true),
            ["gpt-5.6-terra"] = new("gpt-5.6-terra", 2m, 0.2m, 12m, 2.5m, true),
            ["gpt-6-astra"] = new("gpt-6-astra", 10m, 1m, 50m, 12.5m, true),
            ["gpt-6-cyber"] = new("gpt-6-cyber", 20m, 2m, 100m, 25m, true),
            ["gpt-6-luna"] = new("gpt-6-luna", 0.10m, 0.01m, 0.50m, 0.125m, true),
            ["gpt-6-sol"] = new("gpt-6-sol", 2m, 0.20m, 10m, 2.5m, true),
            ["gpt-6.1-sol"] = new("gpt-6.1-sol", 2m, 0.10m, 10m, 2.5m, true),
            ["gpt-6.1-terra"] = new("gpt-6.1-terra", 1m, 0.05m, 5m, 1.25m, true),
            ["gpt-6.2-astra"] = new("gpt-6.2-astra", 8m, 0.40m, 40m, 10m, true),
            ["gpt-6.2-cyber"] = new("gpt-6.2-cyber", 40m, 2m, 200m, 50m, true),
            ["gpt-6.2-sol"] = new("gpt-6.2-sol", 2m, 0.10m, 10m, 2.5m, true),
            ["gpt-6.3-astra"] = new("gpt-6.3-astra", 8m, 0.40m, 40m, 10m, true),
        };

    private static readonly PricingSchedule<Rates> Schedule = BuildSchedule();

    public static IReadOnlyList<PricingRateEvidence> EvidenceEntries => Schedule.Evidence;

    public static CostObservation Resolve(
        string model,
        TokenBreakdown tokens,
        DateTimeOffset occurredAtUtc,
        bool perRequestTokenCounters = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(tokens);

        string normalized = model.Trim().ToLowerInvariant();
        if (!TryResolveRates(normalized, out Rates? matched)
            || !Schedule.TryResolve(Version, matched.PriceMatch, occurredAtUtc, out Rates? rates))
        {
            return CostObservation.Unavailable();
        }

        decimal inputMultiplier = 1m;
        decimal outputMultiplier = 1m;
        if (rates.HasLongContext
            && checked(tokens.Input + tokens.CacheRead + tokens.CacheWrite)
                > LongContextThreshold)
        {
            // A session total does not identify any individual request's tier.
            if (!perRequestTokenCounters)
                return CostObservation.Unavailable();

            inputMultiplier = 2m;
            outputMultiplier = 1.5m;
        }

        return CostObservation.CatalogEstimated(
            LinearTokenPrice.Estimate(tokens, rates.Input, rates.CachedInput, rates.Output,
                rates.CacheWrite, inputMultiplier, outputMultiplier),
            Version,
            rates.PriceMatch);
    }

    private static bool TryResolveRates(string model, [NotNullWhen(true)] out Rates? rates)
    {
        if (RatesByModel.TryGetValue(model, out Rates? exact) && exact is not null)
        {
            rates = exact;
            return true;
        }

        foreach ((string baseModel, Rates candidate) in RatesByModel)
        {
            if (IsDatedSnapshot(model, baseModel))
            {
                rates = candidate;
                return true;
            }
        }

        rates = null;
        return false;
    }

    private static bool IsDatedSnapshot(string model, string baseModel)
    {
        if (!model.StartsWith(baseModel + '-', StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> suffix = model.AsSpan(baseModel.Length + 1);
        return suffix.Length == 10
               && suffix[4] == '-'
               && suffix[7] == '-'
               && DateOnly.TryParseExact(
                   suffix,
                   "yyyy-MM-dd",
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.None,
                   out _);
    }

    private sealed record Rates(
        string PriceMatch,
        decimal Input,
        decimal CachedInput,
        decimal Output,
        decimal CacheWrite,
        bool HasLongContext);

    private static PricingSchedule<Rates> BuildSchedule()
    {
        Rates[] priced = RatesByModel.Values
            .DistinctBy(rate => rate.PriceMatch, StringComparer.Ordinal)
            .ToArray();
        var entries = new List<(PricingRateEvidence, Rates)>();
        foreach (Rates rates in priced)
        {
            string priceMatch = rates.PriceMatch;
            if (priceMatch == "gpt-5.6-sol")
            {
                entries.Add((PricingEvidence.Promotion(
                    Version,
                    priceMatch,
                    PricingOfficialSources.OpenAi,
                    SolListEffectiveFromUtc), rates));
                entries.Add((PricingEvidence.FollowOn(
                    Version,
                    priceMatch,
                    PricingOfficialSources.OpenAiFlagship,
                    SolListEffectiveFromUtc), SolListRates));
            }
            else
            {
                entries.Add((PricingEvidence.Ongoing(
                    Version,
                    priceMatch,
                    priceMatch switch
                    {
                        "gpt-5.6-cyber" => PricingOfficialSources.OpenAiCyber,
                        "gpt-6-cyber" => PricingOfficialSources.OpenAiCyberSix,
                        "gpt-6.1-terra" => PricingOfficialSources.OpenAiTerra,
                        "gpt-6-astra" => PricingOfficialSources.OpenAiAstra,
                        "gpt-6.2-astra" => PricingOfficialSources.OpenAiAstraSixTwo,
                        "gpt-6.2-cyber" => PricingOfficialSources.OpenAiCyberSixTwo,
                        "gpt-6.2-sol" => PricingOfficialSources.OpenAiSolSixTwo,
                        "gpt-6.3-astra" => PricingOfficialSources.OpenAiAstraSixThree,
                        "gpt-6-sol" or "gpt-6.1-sol" or "gpt-6-luna" => PricingOfficialSources.OpenAiFlagship,
                        _ => PricingOfficialSources.OpenAi,
                    },
                    priceMatch switch
                    {
                        "gpt-6.2-astra" or "gpt-6.2-sol" => new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero),
                        "gpt-6.3-astra" => new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero),
                        "gpt-6.2-cyber" => new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero),
                        _ => null,
                    }), rates));
            }
        }

        var schedule = new PricingSchedule<Rates>(entries);
        PricingCatalogAudit.ValidateCoverage(
            Version, priced.Select(rate => rate.PriceMatch), schedule.Evidence);
        return schedule;
    }
}
