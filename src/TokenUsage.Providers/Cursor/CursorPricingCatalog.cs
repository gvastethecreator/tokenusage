using TokenUsage.Core.Usage;
using TokenUsage.Providers.Pricing;

namespace TokenUsage.Providers.Cursor;

/// <summary>
/// Estimates raw API value from official Anthropic, OpenAI, Google, and xAI
/// rates when Cursor stores a concrete model and real per-turn token counters.
/// It does not estimate a Cursor subscription or credit-pool charge.
/// </summary>
public static class CursorPricingCatalog
{
    public const string Version = PricingCatalogVersions.CursorModels;
    private const long GrokFourSevenLongContextThreshold = 256_000;
    private static readonly DateTimeOffset GeminiFourListEffectiveFromUtc =
        new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Rates GeminiFourListRates = new(4m, 0.2m, 20m);

    // Muse Ember is free through 4:00 PM PST on December 15, 2026.
    private static readonly DateTimeOffset MuseEmberListEffectiveFromUtc =
        new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
    private static readonly Rates MuseEmberListRates = new(0.07m, 0.002m, 0.35m);

    private static readonly Dictionary<string, Rates> FirstPartyRatesByModel =
        new(StringComparer.Ordinal)
        {
            ["composer-2.5"] = new(0.5m, 0.2m, 2.5m),
            ["composer-2.5-fast"] = new(3m, 0.5m, 15m),
            ["gemini-3.8-flash"] = new(0.75m, 0.075m, 3.75m),
            ["gemini-4-argon"] = new(2m, 0.1m, 10m),
            ["gemini-4-carbon"] = new(2m, 0.1m, 10m),
            ["gemini-4-hydrogen"] = new(1.5m, 0.075m, 7.5m),
            ["gemini-4-neon"] = new(3m, 0.15m, 15m),
            ["gemini-helium"] = new(1.5m, 0.075m, 7.5m, CacheWrite: 0m),
            ["grok-4.5"] = new(2m, 0.5m, 6m),
            ["grok-4.5-fast"] = new(4m, 1m, 18m),
            ["grok-4.6"] = new(2m, 0.5m, 6m),
            ["grok-4.6-fast"] = new(4m, 1m, 12m),
            ["grok-4.7"] = new(2m, 0.5m, 6m),
            ["grok-4.7-fast"] = new(4m, 1m, 12m),
            ["muse-ember-1.1"] = new(0m, 0m, 0m),
            ["muse-spark-1.3"] = new(1.25m, 0.15m, 4.25m, CacheWrite: 0m),
            ["muse-wonder-1.0"] = new(4m, 0.2m, 20m, CacheWrite: 0m),
        };

    private static readonly PricingSchedule<Rates> Schedule = BuildSchedule();

    public static IReadOnlyList<PricingRateEvidence> EvidenceEntries => Schedule.Evidence;

    public static CostObservation Resolve(
        string model,
        DateTimeOffset occurredAtUtc,
        TokenBreakdown tokens)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(tokens);

        string normalized = KnownModelPricingCatalog.Canonicalize(model);
        if (!FirstPartyRatesByModel.ContainsKey(normalized))
        {
            return KnownModelPricingCatalog.Resolve(model, occurredAtUtc, tokens);
        }

        if (!Schedule.TryResolve(Version, normalized, occurredAtUtc, out Rates? rates))
        {
            return CostObservation.Unavailable();
        }

        // Cursor leaves these cache-write rates unpublished.
        if (tokens.CacheWrite > 0
            && normalized is ("gemini-4-argon" or "gemini-4-carbon" or "gemini-4-hydrogen" or "gemini-4-neon"
                or "muse-ember-1.1"))
        {
            return CostObservation.Unavailable();
        }

        // Cursor publishes a 256k input threshold, distinct from the xAI API's 200k tier.
        bool longContext = checked(tokens.Input + tokens.CacheRead + tokens.CacheWrite)
            > GrokFourSevenLongContextThreshold;
        decimal multiplier = longContext ? normalized switch
        {
            "grok-4.7" => 2m,
            "grok-4.7-fast" => 1.5m,
            _ => 1m,
        } : 1m;
        return CostObservation.CatalogEstimated(
            LinearTokenPrice.Estimate(tokens, rates.Input, rates.CacheRead, rates.Output,
                cacheWrite: rates.CacheWrite, inputMultiplier: multiplier, outputMultiplier: multiplier),
            Version,
            normalized);
    }

    private sealed record Rates(
        decimal Input,
        decimal CacheRead,
        decimal Output,
        decimal? CacheWrite = null);

    private static PricingSchedule<Rates> BuildSchedule()
    {
        var entries = new List<(PricingRateEvidence, Rates)>();
        foreach ((string priceMatch, Rates rates) in FirstPartyRatesByModel)
        {
            if (priceMatch is "gemini-4-argon" or "gemini-4-carbon")
            {
                PricingSourceEvidence source = priceMatch == "gemini-4-argon"
                    ? PricingOfficialSources.CursorArgon
                    : PricingOfficialSources.CursorCarbon;
                entries.Add((PricingEvidence.Promotion(
                    Version, priceMatch, source, GeminiFourListEffectiveFromUtc), rates));
                entries.Add((PricingEvidence.FollowOn(
                    Version, priceMatch, source, GeminiFourListEffectiveFromUtc), GeminiFourListRates));
            }
            else if (priceMatch == "muse-ember-1.1")
            {
                entries.Add((PricingEvidence.Promotion(
                    Version, priceMatch, PricingOfficialSources.CursorEmber, MuseEmberListEffectiveFromUtc), rates));
                entries.Add((PricingEvidence.FollowOn(
                    Version, priceMatch, PricingOfficialSources.CursorEmber, MuseEmberListEffectiveFromUtc),
                    MuseEmberListRates));
            }
            else
            {
                entries.Add((PricingEvidence.Ongoing(
                    Version,
                    priceMatch,
                    priceMatch switch
                    {
                        "gemini-3.8-flash" => PricingOfficialSources.CursorGemini,
                        "gemini-4-hydrogen" => PricingOfficialSources.CursorHydrogen,
                        "gemini-helium" => PricingOfficialSources.CursorHelium,
                        "grok-4.7" or "grok-4.7-fast" => PricingOfficialSources.CursorGrok,
                        "muse-spark-1.3" => PricingOfficialSources.CursorMuse,
                        "muse-wonder-1.0" => PricingOfficialSources.CursorWonder,
                        _ => PricingOfficialSources.Cursor,
                    },
                    PricingOfficialSources.GeminiLaunchUtc(priceMatch)), rates));
            }
        }

        var schedule = new PricingSchedule<Rates>(entries);
        PricingCatalogAudit.ValidateCoverage(Version, FirstPartyRatesByModel.Keys, schedule.Evidence);
        return schedule;
    }
}
