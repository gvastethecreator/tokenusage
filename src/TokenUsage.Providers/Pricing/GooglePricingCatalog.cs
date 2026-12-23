using TokenUsage.Core.Usage;

namespace TokenUsage.Providers.Pricing;

/// <summary>
/// Official Gemini Developer API rates. This is raw API value, not a
/// Google subscription or Antigravity credit charge.
/// </summary>
public static class GooglePricingCatalog
{
    public const string Version = "google-api-2026-12-23";
    private const long LongContextThreshold = 200_000;

    // Google bills Gemini 4 cache writes at 1.25 times the input rate from this date.
    private static readonly DateTimeOffset CacheWriteBillingFromUtc =
        new(2027, 1, 12, 0, 0, 0, TimeSpan.Zero);

    private static readonly Dictionary<string, DatedRates> ListRatesFromUtc =
        new(StringComparer.Ordinal)
        {
            ["gemini-4-carbon"] = new(
                new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
                new("gemini-4-carbon", 4m, 0.2m, 20m)),
            ["gemini-4-argon"] = new(
                new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
                new("gemini-4-argon", 4m, 0.2m, 20m)),
            ["gemini-3.6-flash"] = new(
                new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new("gemini-3.6-flash", 1.5m, 0.15m, 7.5m)),
            ["gemini-3.7-flash"] = new(
                new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new("gemini-3.7-flash", 1.5m, 0.15m, 7.5m)),
            ["gemini-3.8-flash"] = new(
                new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new("gemini-3.8-flash", 1.5m, 0.15m, 7.5m)),
        };

    private static readonly Dictionary<string, Rates> RatesByModel =
        new(StringComparer.Ordinal)
        {
            ["gemini-2.5-flash"] = new("gemini-2.5-flash", 0.3m, 0.03m, 2.5m),
            ["gemini-2.5-pro"] = new(
                "gemini-2.5-pro",
                1.25m, 0.125m, 10m,
                LongContext: new(2.5m, 0.25m, 15m)),
            ["gemini-3-flash"] = new("gemini-3-flash", 0.5m, 0.05m, 3m),
            ["gemini-3-flash-preview"] = new("gemini-3-flash", 0.5m, 0.05m, 3m),
            ["gemini-3-pro"] = new(
                "gemini-3-pro",
                2m, 0.2m, 12m,
                LongContext: new(4m, 0.4m, 18m)),
            ["gemini-3-pro-preview"] = new(
                "gemini-3-pro",
                2m, 0.2m, 12m,
                LongContext: new(4m, 0.4m, 18m)),
            ["gemini-3-pro-image-preview"] = new(
                "gemini-3-pro",
                2m, 0.2m, 12m,
                LongContext: new(4m, 0.4m, 18m)),
            ["gemini-3.1-pro"] = new(
                "gemini-3.1-pro",
                2m, 0.2m, 12m,
                LongContext: new(4m, 0.4m, 18m)),
            ["gemini-3.1-pro-preview"] = new(
                "gemini-3.1-pro",
                2m, 0.2m, 12m,
                LongContext: new(4m, 0.4m, 18m)),
            ["gemini-3.1-flash-lite"] = new(
                "gemini-3.1-flash-lite",
                0.25m, 0.025m, 1.5m),
            // Placeholder id the Gemini CLI writes for its default pro profile.
            ["gemini-pro-default"] = new(
                "gemini-3.1-pro",
                2m, 0.2m, 12m,
                LongContext: new(4m, 0.4m, 18m)),
            ["gemini-3.5-flash"] = new("gemini-3.5-flash", 1.5m, 0.15m, 9m),
            ["gemini-3.5-flash-lite"] = new("gemini-3.5-flash-lite", 0.3m, 0.03m, 2.5m),
            ["gemini-3.6-flash"] = new("gemini-3.6-flash", 0.75m, 0.075m, 3.75m),
            ["gemini-3.7-flash"] = new("gemini-3.7-flash", 0.75m, 0.075m, 3.75m),
            ["gemini-3.8-flash"] = new("gemini-3.8-flash", 0.75m, 0.075m, 3.75m),
            ["gemini-4-argon"] = new("gemini-4-argon", 2m, 0.1m, 10m),
            ["gemini-4-carbon"] = new("gemini-4-carbon", 2m, 0.1m, 10m),
            ["gemini-4-hydrogen"] = new("gemini-4-hydrogen", 1.5m, 0.075m, 7.5m),
            ["gemini-4-neon"] = new("gemini-4-neon", 3m, 0.15m, 15m),
            ["gemini-helium"] = new("gemini-helium", 1.5m, 0.075m, 7.5m),
            // Antigravity records Helium under the Gemini 4 family name.
            ["gemini-4-helium"] = new("gemini-helium", 1.5m, 0.075m, 7.5m),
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
        if (!RatesByModel.TryGetValue(normalized, out Rates? matched)
            || !Schedule.TryResolve(Version, matched.PriceMatch, occurredAtUtc, out Rates? rates))
        {
            return CostObservation.Unavailable();
        }

        // Helium has no published cache-write rate, and Gemini 4 has none before the billing date.
        bool isGeminiFour = normalized.StartsWith("gemini-4-", StringComparison.Ordinal);
        if (tokens.CacheWrite > 0
            && (rates.PriceMatch == "gemini-helium" || isGeminiFour && occurredAtUtc < CacheWriteBillingFromUtc))
        {
            return CostObservation.Unavailable();
        }

        // Google publishes higher pro rates for prompts over 200k tokens; the
        // higher tier then applies to the whole request. The boundary itself
        // (exactly 200k) stays on the standard tier.
        TieredRates? tier = rates.LongContext;
        bool longContext = tier is not null
            && checked(tokens.Input + tokens.CacheRead + tokens.CacheWrite)
                > LongContextThreshold;
        if (longContext && !perRequestTokenCounters)
        {
            return CostObservation.Unavailable();
        }
        decimal inputRate = longContext ? tier!.Input : rates.Input;
        decimal cacheRate = longContext ? tier!.CacheRead : rates.CacheRead;
        decimal outputRate = longContext ? tier!.Output : rates.Output;

        return CostObservation.CatalogEstimated(
            LinearTokenPrice.Estimate(tokens, inputRate, cacheRate, outputRate,
                cacheWrite: isGeminiFour ? inputRate * 1.25m : null),
            Version,
            rates.PriceMatch);
    }

    private sealed record TieredRates(
        decimal Input,
        decimal CacheRead,
        decimal Output);

    private sealed record Rates(
        string PriceMatch,
        decimal Input,
        decimal CacheRead,
        decimal Output,
        TieredRates? LongContext = null);

    private sealed record DatedRates(
        DateTimeOffset ListEffectiveFromUtc,
        Rates ListRates);

    private static PricingSchedule<Rates> BuildSchedule()
    {
        Rates[] priced = RatesByModel.Values
            .DistinctBy(rate => rate.PriceMatch, StringComparer.Ordinal)
            .ToArray();
        var entries = new List<(PricingRateEvidence, Rates)>();
        foreach (Rates rates in priced)
        {
            string priceMatch = rates.PriceMatch;
            if (ListRatesFromUtc.TryGetValue(priceMatch, out DatedRates? dated))
            {
                entries.Add((PricingEvidence.Promotion(
                    Version,
                    priceMatch,
                    PricingOfficialSources.Google,
                    dated.ListEffectiveFromUtc), rates));
                entries.Add((PricingEvidence.FollowOn(
                    Version,
                    priceMatch,
                    PricingOfficialSources.Google,
                    dated.ListEffectiveFromUtc), dated.ListRates));
            }
            else
            {
                entries.Add((PricingEvidence.Ongoing(
                    Version,
                    priceMatch,
                    PricingOfficialSources.Google,
                    PricingOfficialSources.GeminiLaunchUtc(priceMatch)), rates));
            }
        }

        var schedule = new PricingSchedule<Rates>(entries);
        PricingCatalogAudit.ValidateCoverage(
            Version, priced.Select(rate => rate.PriceMatch), schedule.Evidence);
        return schedule;
    }
}
