using System.Globalization;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Claude;
using TokenUsage.Providers.Codex;
using TokenUsage.Providers.Cursor;
using TokenUsage.Providers.Grok;
using TokenUsage.Providers.Pricing;

namespace TokenUsage.Providers.Tests.Pricing;

public sealed class KnownModelPricingCatalogTests
{
    private static readonly DateTimeOffset OccurredAtUtc =
        new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    private static readonly TokenBreakdown MillionInHundredKOut =
        new(1_000_000, 100_000, 0, 0, 0);

    [Fact]
    public void MuseWonderUsesOnlyItsPublishedCursorRatesAtMaxContext()
    {
        var tokens = new TokenBreakdown(400_000, 100_000, 0, 100_000, 1_000_000);
        CostObservation cost = CursorPricingCatalog.Resolve("meta/muse-wonder-1.0", OccurredAtUtc, tokens);

        Assert.Equal(3.62m, cost.EstimatedCostUsd);
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve(
            "muse-wonder-1.0", OccurredAtUtc, tokens).Kind);
    }

    [Theory]
    [InlineData("composer-2.5", 0.75, "composer-2.5")]
    [InlineData("cursor-composer-2.5", 0.75, "composer-2.5")]
    [InlineData("claude-4.5-sonnet", 4.5, "claude-sonnet-4-5")]
    [InlineData("anthropic/claude-4.6-sonnet", 4.5, "claude-sonnet-4-6")]
    [InlineData("claude-4.5-sonnet-thinking", 4.5, "claude-sonnet-4-5")]
    [InlineData("claude-opus-4-7", 7.5, "claude-opus-4-7")]
    [InlineData("claude-sonnet-5", 3.0, "claude-sonnet-5")]
    [InlineData("claude-sonnet-5.5", 3.0, "claude-sonnet-5-5")]
    [InlineData("anthropic/claude-sonnet-5-5", 3.0, "claude-sonnet-5-5")]
    [InlineData("claude-opus-5.5", 6.0, "claude-opus-5-5")]
    [InlineData("gpt-5.1-codex", 2.25, "gpt-5.1-codex")]
    [InlineData("gpt-5-mini", 0.45, "gpt-5-mini")]
    [InlineData("gpt-5.6 sol", 11.0, "gpt-5.6-sol")]
    [InlineData("gpt-5.6-luna", 0.58, "gpt-5.6-luna")]
    [InlineData("gpt-5.6-terra", 5.8, "gpt-5.6-terra")]
    [InlineData("gpt-5.6-cyber", 36.25, "gpt-5.6-cyber")]
    [InlineData("gpt-6-astra", 27.5, "gpt-6-astra")]
    [InlineData("gpt-6-sol", 5.5, "gpt-6-sol")]
    [InlineData("openai/gpt-6.1-sol", 5.5, "gpt-6.1-sol")]
    [InlineData("gpt-6-luna", 0.275, "gpt-6-luna")]
    [InlineData("openai/gpt-6-astra-max", 27.5, "gpt-6-astra")]
    [InlineData("grok-4.6", 2.6, "grok-4.6")]
    [InlineData("grok-4.7", 5.2, "grok-4.7")]
    [InlineData("muse-spark-1.3", 1.675, "muse-spark-1.3")]
    [InlineData("glm-5.3-flashx", 0.495, "glm-5.3-flashx")]
    [InlineData("gemini-3.6-flash", 1.125, "gemini-3.6-flash")]
    [InlineData("gemini-2.5-flash", 0.55, "gemini-2.5-flash")]
    [InlineData("gemini-3-pro-preview", 5.8, "gemini-3-pro")]
    [InlineData("antigravity-gemini-3-pro-high", 5.8, "gemini-3-pro")]
    [InlineData("gemini-3-6-flash", 1.125, "gemini-3.6-flash")]
    [InlineData("gemini-3.7-flash", 1.125, "gemini-3.7-flash")]
    [InlineData("gemini-3.7-flash-control", 1.125, "gemini-3.7-flash")]
    [InlineData("gemini-3.8-flash", 1.125, "gemini-3.8-flash")]
    [InlineData("gemini-4-argon", 3.0, "gemini-4-argon")]
    [InlineData("muse-wonder-1.0", 6.0, "muse-wonder-1.0")]
    [InlineData("claude-sonnet-4.6", 4.5, "claude-sonnet-4-6")]
    [InlineData("grok-4-5", 2.6, "grok-4.5")]
    public void PricesCursorModelIdsFromOfficialProviderRates(
        string model,
        decimal expectedUsd,
        string exactPriceMatch)
    {
        CostObservation cost = CursorPricingCatalog.Resolve(
            model,
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
        Assert.Equal(exactPriceMatch, cost.ExactPriceMatch);
    }

    [Theory]
    [InlineData("composer-2.5", "cursor-models-2026-12-23")]
    [InlineData("claude-4.5-sonnet", "anthropic-api-2026-12-23")]
    [InlineData("gpt-5.1-codex", "openai-api-2026-12-23")]
    [InlineData("gemini-3.6-flash", "google-api-2026-12-23")]
    [InlineData("gemini-3.8-flash", "google-api-2026-12-23")]
    [InlineData("gemini-4-argon", "google-api-2026-12-23")]
    [InlineData("glm-5.3-flash", "zai-api-2026-12-23")]
    [InlineData("kimi-k3", "moonshot-api-2026-12-23")]
    public void UsesTheOfficialCatalogVersion(string model, string catalogVersion)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            model,
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(catalogVersion, cost.CatalogVersion);
    }

    [Theory]
    [InlineData("cursor-auto")]
    [InlineData("auto")]
    [InlineData("unknown-model")]
    [InlineData("kimi-k3-max")]
    [InlineData("gpt-6")]
    [InlineData("gpt-6-astra-preview")]
    [InlineData("gpt-6-astra-fast")]
    public void LeavesUnknownAndAutoModelsUnpriced(string model)
    {
        CostObservation cost = CursorPricingCatalog.Resolve(
            model,
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.Unavailable, cost.Kind);
        Assert.Null(cost.EstimatedCostUsd);
    }

    [Fact]
    public void ClaudeOpusFastUsesTheDocumentedFastApiRate()
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "claude-opus-5-fast",
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(15m, cost.EstimatedCostUsd);
        Assert.Equal("claude-opus-5-fast", cost.ExactPriceMatch);
        Assert.Equal(ClaudePricingCatalog.Version, cost.CatalogVersion);
    }

    [Fact]
    public void OpenAiGptFiveRemainsPricedAtTheOfficialRate()
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "gpt-5",
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(2.25m, cost.EstimatedCostUsd);
        Assert.Equal(CodexPricingCatalog.Version, cost.CatalogVersion);
    }

    [Theory]
    [InlineData("gpt-6-astra", 270_000, 2.9635)]
    [InlineData("gpt-6-astra", 270_001, 5.80202)]
    [InlineData("gpt-6.1-sol", 270_000, 0.5926)]
    [InlineData("gpt-6.1-sol", 270_001, 1.160204)]
    [InlineData("gpt-5.6-cyber", 270_000, 3.766875)]
    [InlineData("gpt-5.6-cyber", 270_001, 7.346275)]
    public void OpenAiPricesCacheWritesAndReasoningAcrossTheLongContextBoundary(
        string model, long input, decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            model,
            OccurredAtUtc,
            new TokenBreakdown(input, 4_000, 1_000, 1_000, 1_000));

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
        Assert.Equal(CodexPricingCatalog.Version, cost.CatalogVersion);
        Assert.Equal(model, cost.ExactPriceMatch);
    }

    [Fact]
    public void GrokComposerAliasKeepsTheSameRateAsTheCursorModelId()
    {
        CostObservation cursorName = GrokPricingCatalog.Resolve(
            "composer-2.5",
            MillionInHundredKOut,
            OccurredAtUtc);
        CostObservation grokName = GrokPricingCatalog.Resolve(
            "grok-composer-2.5",
            MillionInHundredKOut,
            OccurredAtUtc);

        Assert.Equal(cursorName.EstimatedCostUsd, grokName.EstimatedCostUsd);
        Assert.Equal("composer-2.5", cursorName.ExactPriceMatch);
        Assert.Equal("composer-2.5", grokName.ExactPriceMatch);
    }

    [Fact]
    public void ReportedZeroPrefersTheCatalogForAKnownModel()
    {
        CostObservation cost = KnownModelPricingCatalog.ResolveReportedOrCatalog(
            0m,
            "gemini-3.6-flash",
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(1.125m, cost.EstimatedCostUsd);
        Assert.Null(cost.ReportedCostUsd);
    }

    [Theory]
    [InlineData("Gemini 3.6 Flash (High)", "gemini-3.6-flash")]
    [InlineData("claude-sonnet-4-6@20250929", "claude-sonnet-4-6-20250929")]
    [InlineData("gpt-5.1-codex_max", "gpt-5.1-codex-max")]
    [InlineData("GPT-6 Astra", "gpt-6-astra")]
    [InlineData("openai/gpt-6-astra-max", "gpt-6-astra")]
    [InlineData("gpt-6-astra-ultra", "gpt-6-astra")]
    public void SanitizesRawModelStringsIntoReadableStableIds(string raw, string expected)
    {
        Assert.Equal(expected, ModelIdentity.ForStorage(raw));
        Assert.False(ModelIdentity.ForStorage(raw).StartsWith("unknown-", StringComparison.Ordinal));
    }

    [Fact]
    public void GrokFourFiveUsesTheOfficialCachedInputRate()
    {
        CostObservation cost = GrokPricingCatalog.Resolve(
            "grok-4.5",
            new TokenBreakdown(0, 0, 0, 100_000, 0),
            OccurredAtUtc);

        Assert.Equal(0.03m, cost.EstimatedCostUsd);
        Assert.Equal(GrokPricingCatalog.Version, cost.CatalogVersion);
    }

    [Fact]
    public void GrokFourFiveDoublesWhenThePromptCrossesTheOfficialLongContextLine()
    {
        CostObservation shortContext = GrokPricingCatalog.Resolve(
            "grok-4.5",
            new TokenBreakdown(199_999, 0, 0, 0, 0),
            OccurredAtUtc);
        CostObservation longContext = GrokPricingCatalog.Resolve(
            "grok-4.5",
            new TokenBreakdown(200_000, 0, 0, 0, 0),
            OccurredAtUtc);

        Assert.Equal(0.399998m, shortContext.EstimatedCostUsd);
        Assert.Equal(0.8m, longContext.EstimatedCostUsd);
    }

    [Fact]
    public void CursorGrokUsesCursorCachedInputWithoutTheXaiLongContextSurcharge()
    {
        CostObservation cached = CursorPricingCatalog.Resolve(
            "grok-4.5",
            OccurredAtUtc,
            new TokenBreakdown(0, 0, 0, 100_000, 0));
        CostObservation longContext = CursorPricingCatalog.Resolve(
            "grok-4.5",
            OccurredAtUtc,
            new TokenBreakdown(200_000, 0, 0, 0, 0));

        Assert.Equal(0.05m, cached.EstimatedCostUsd);
        Assert.Equal(0.4m, longContext.EstimatedCostUsd);
        Assert.Equal(CursorPricingCatalog.Version, cached.CatalogVersion);
        Assert.Equal(CursorPricingCatalog.Version, longContext.CatalogVersion);
    }

    [Fact]
    public void GrokFourFiveFastUsesTheOfficialOutputRate()
    {
        CostObservation cost = GrokPricingCatalog.Resolve(
            "grok-4.5-fast",
            MillionInHundredKOut,
            OccurredAtUtc);

        Assert.Equal(5.8m, cost.EstimatedCostUsd);
        Assert.Equal("grok-4.5-fast", cost.ExactPriceMatch);
    }

    [Theory]
    [InlineData(199_999, 0.799996)]
    [InlineData(200_000, 1.2)]
    [InlineData(200_001, 1.200006)]
    public void GrokFourSevenFastUsesItsPublishedLongContextTier(long promptTokens, decimal expectedUsd)
    {
        CostObservation cost = GrokPricingCatalog.Resolve(
            "grok-4.7-fast",
            new TokenBreakdown(promptTokens, 0, 0, 0, 0),
            OccurredAtUtc);

        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
        Assert.Contains(PricingEvidenceCatalog.AllRates, rate =>
            rate.CatalogVersion == cost.CatalogVersion
            && rate.ExactPriceMatch == cost.ExactPriceMatch
            && rate.Source == PricingOfficialSources.GrokBuildFast);
    }

    [Theory]
    [InlineData("grok-4.7", 156_000, 0.434)]
    [InlineData("grok-4.7", 156_001, 0.868004)]
    [InlineData("grok-4.7-fast", 156_000, 0.868)]
    [InlineData("grok-4.7-fast", 156_001, 1.302006)]
    public void CursorGrokFourSevenUsesItsOwnInputThreshold(string model, long input, decimal expectedUsd)
    {
        CostObservation cost = CursorPricingCatalog.Resolve(model, OccurredAtUtc,
            new TokenBreakdown(input, 10_000, 2_000, 100_000, 0));
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
    }

    [Fact]
    public void XaiPrefixedGrokIdsResolveLikeTheBareId()
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "xai-grok-4.5",
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal("grok-4.5", cost.ExactPriceMatch);
        Assert.Equal(5.2m, cost.EstimatedCostUsd);
    }

    [Fact]
    public void GrokBuildVariantsUseTheOnlyPublishedBuildRate()
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "grok-4.6-build",
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal("grok-build", cost.ExactPriceMatch);
        Assert.Equal(2.4m, cost.EstimatedCostUsd);
    }

    [Fact]
    public void GlmFiveThreeFlashPricesAtTheZaiPromoRate()
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "glm-5.3-flash",
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(0.1m, cost.EstimatedCostUsd);
    }

    [Fact]
    public void GeminiProDefaultPricesLikeTheCurrentProModel()
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "gemini-pro-default",
            OccurredAtUtc,
            MillionInHundredKOut);

        CostObservation pro = KnownModelPricingCatalog.Resolve(
            "gemini-3.1-pro",
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(pro.EstimatedCostUsd, cost.EstimatedCostUsd);
        Assert.Equal("gemini-3.1-pro", cost.ExactPriceMatch);
    }

    [Fact]
    public void GeminiProChargesTheLongContextTierOnlyAboveTwoHundredKPromptTokens()
    {
        CostObservation atTheLine = GooglePricingCatalog.Resolve(
            "gemini-3.1-pro",
            new TokenBreakdown(200_000, 0, 0, 0, 0),
            OccurredAtUtc);
        CostObservation justAbove = GooglePricingCatalog.Resolve(
            "gemini-3.1-pro",
            new TokenBreakdown(200_001, 0, 0, 0, 0),
            OccurredAtUtc);
        CostObservation longCached = GooglePricingCatalog.Resolve(
            "gemini-3-pro",
            new TokenBreakdown(0, 0, 0, 200_001, 0),
            OccurredAtUtc);

        Assert.Equal(0.4m, atTheLine.EstimatedCostUsd);
        Assert.Equal(0.800004m, justAbove.EstimatedCostUsd);
        Assert.Equal(0.08m, longCached.EstimatedCostUsd);
    }

    [Fact]
    public void GeminiTwoFiveProPricesOnBothPublishedTiers()
    {
        CostObservation baseTier = GooglePricingCatalog.Resolve(
            "gemini-2.5-pro",
            new TokenBreakdown(200_000, 0, 0, 0, 0),
            OccurredAtUtc);
        CostObservation longTier = GooglePricingCatalog.Resolve(
            "gemini-2.5-pro",
            new TokenBreakdown(200_001, 0, 0, 0, 0),
            OccurredAtUtc);

        Assert.Equal(0.25m, baseTier.EstimatedCostUsd);
        Assert.Equal(0.500003m, longTier.EstimatedCostUsd);
    }

    [Fact]
    public void GeminiFlashModelsKeepOneRateAtAnyPromptSize()
    {
        CostObservation huge = GooglePricingCatalog.Resolve(
            "gemini-3.6-flash",
            new TokenBreakdown(1_000_000, 0, 0, 0, 0),
            OccurredAtUtc);

        Assert.Equal(0.75m, huge.EstimatedCostUsd);
    }

    [Theory]
    [InlineData(100_000, 100_000, 0, 0, 0, "0.06")]
    [InlineData(100_001, 100_000, 0, 0, 0, "0.300001")]
    [InlineData(50_000, 10_000, 20_000, 20_000, 10_000, "0.0147")]
    [InlineData(50_000, 10_000, 20_000, 20_000, 10_001, "0.073501")]
    [InlineData(0, 100_000, 100_000, 0, 0, "0.051")]
    [InlineData(0, 100_000, 100_001, 0, 0, "0.255")]
    [InlineData(0, 0, 0, 100_001, 0, "0.062501")]
    public void Haiku55PricesTheWholeRequestUsingInputAndCacheThreshold(
        long input, long output, long cacheRead, long write5m, long write1h, string expectedUsd)
    {
        var date = new DateTimeOffset(2026, 10, 7, 0, 0, 0, TimeSpan.Zero);
        var tokens = new TokenBreakdown(input, output, 0, cacheRead, write5m + write1h);
        CostObservation cost = ClaudePricingCatalog.Resolve(
            "claude-haiku-5-5", date, tokens, write5m, write1h, null, false);

        Assert.Equal(decimal.Parse(expectedUsd, CultureInfo.InvariantCulture), cost.EstimatedCostUsd);
        Assert.Equal("claude-haiku-5-5", cost.ExactPriceMatch);
        Assert.True(PricingCatalogAudit.CanReproduce(cost, date, PricingEvidenceCatalog.AllRates));
    }

    [Fact]
    public void Haiku55SharedCatalogRespectsRequestCountersLaunchAndReportedCost()
    {
        const string model = "anthropic/claude-haiku-5.5";
        var date = new DateTimeOffset(2026, 10, 7, 0, 0, 0, TimeSpan.Zero);
        var tokens = new TokenBreakdown(100_000, 100_000, 0, 0, 0);

        Assert.Equal(0.06m, KnownModelPricingCatalog.Resolve(model, date, tokens).EstimatedCostUsd);
        Assert.Equal(0.06m, CursorPricingCatalog.Resolve("claude-haiku-5-5", date, tokens).EstimatedCostUsd);
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve(model, date, tokens, false).Kind);
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve(model, date.AddTicks(-1), tokens).Kind);
        CostObservation reported = KnownModelPricingCatalog.ResolveReportedOrCatalog(0.123m, model, date, tokens, false);
        Assert.Equal(CostKind.ProviderReported, reported.Kind);
        Assert.Equal(0.123m, reported.ReportedCostUsd);
    }

    [Theory]
    [InlineData("gpt-6.1-sol", 272_000, 0.544)]
    [InlineData("gemini-2.5-pro", 200_000, 0.25)]
    [InlineData("grok-4.5", 199_999, 0.399998)]
    [InlineData("grok-4.7-fast", 199_999, 0.799996)]
    public void SessionTotalsDoNotInventAPerRequestContextTier(string model, long lastCertainInput, decimal expectedUsd)
    {
        var date = new DateTimeOffset(2026, 11, 7, 0, 0, 0, TimeSpan.Zero);
        CostObservation small = KnownModelPricingCatalog.Resolve(
            model, date, new TokenBreakdown(lastCertainInput, 0, 0, 0, 0), perRequestTokenCounters: false);
        Assert.Equal(expectedUsd, small.EstimatedCostUsd);

        var ambiguous = new TokenBreakdown(lastCertainInput + 1, 0, 0, 0, 0);
        Assert.Equal(CostKind.Unavailable,
            KnownModelPricingCatalog.Resolve(model, date, ambiguous, perRequestTokenCounters: false).Kind);
        Assert.Equal(CostKind.CatalogEstimated,
            KnownModelPricingCatalog.Resolve(model, date, ambiguous, perRequestTokenCounters: true).Kind);
    }

    [Theory]
    [InlineData("gpt-6.2-astra", "2026-11-17T00:00:00Z", 5.56, 9.120016)]
    [InlineData("gpt-6.2-sol", "2026-11-17T00:00:00Z", 1.390, 2.280004)]
    [InlineData("gpt-6.3-astra", "2026-12-11T00:00:00Z", 5.56, 9.120016)]
    [InlineData("gpt-6.2-cyber", "2026-12-21T00:00:00Z", 27.8, 45.60008)]
    public void PricesGptSixFromLaunchAtStandardRequestRates(
        string model, string launchedAt, decimal shortCost, decimal longCost)
    {
        var launch = DateTimeOffset.Parse(launchedAt, CultureInfo.InvariantCulture);
        var shortRequest = new TokenBreakdown(100_000, 100_000, 0, 100_000, 72_000);
        var longRequest = new TokenBreakdown(100_001, 100_000, 0, 100_000, 72_000);

        Assert.Equal(CostKind.Unavailable,
            KnownModelPricingCatalog.Resolve(model, launch.AddTicks(-1), shortRequest).Kind);
        Assert.Equal(shortCost,
            KnownModelPricingCatalog.Resolve("openai/" + model, launch, shortRequest).EstimatedCostUsd);
        Assert.Equal(longCost,
            KnownModelPricingCatalog.Resolve(model, launch, longRequest).EstimatedCostUsd);
        Assert.Equal(CostKind.Unavailable,
            KnownModelPricingCatalog.Resolve(model, launch, longRequest, perRequestTokenCounters: false).Kind);
    }

    [Fact]
    public void ClaudeFastFlagOnAModelWithoutAFastEntryKeepsBaseRates()
    {
        CostObservation cost = ClaudePricingCatalog.Resolve(
            "claude-sonnet-4-6",
            OccurredAtUtc,
            MillionInHundredKOut,
            cacheWrite5Minutes: 0,
            cacheWrite1Hour: 0,
            reportedCostUsd: null,
            isFast: true);

        CostObservation baseCost = ClaudePricingCatalog.Resolve(
            "claude-sonnet-4-6",
            OccurredAtUtc,
            MillionInHundredKOut,
            cacheWrite5Minutes: 0,
            cacheWrite1Hour: 0,
            reportedCostUsd: null,
            isFast: false);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(baseCost.EstimatedCostUsd, cost.EstimatedCostUsd);
    }

    [Fact]
    public void ClaudeOpusFourSevenFastStaysUnpricedBecauseTheApiRejectsIt()
    {
        CostObservation cost = ClaudePricingCatalog.Resolve(
            "claude-opus-4-7-fast",
            OccurredAtUtc,
            new TokenBreakdown(1_000_000, 0, 0, 0, 0),
            cacheWrite5Minutes: 0,
            cacheWrite1Hour: 0,
            reportedCostUsd: null,
            isFast: true);

        Assert.Equal(CostKind.Unavailable, cost.Kind);
        Assert.Null(cost.EstimatedCostUsd);
    }

    [Fact]
    public void ClaudeUnseenDatedSnapshotPricesAsItsBaseModel()
    {
        CostObservation snapshot = ClaudePricingCatalog.Resolve(
            "claude-sonnet-5-20260115",
            OccurredAtUtc,
            new TokenBreakdown(1_000_000, 0, 0, 0, 0),
            cacheWrite5Minutes: 0,
            cacheWrite1Hour: 0,
            reportedCostUsd: null,
            isFast: false);

        CostObservation baseModel = ClaudePricingCatalog.Resolve(
            "claude-sonnet-5",
            OccurredAtUtc,
            new TokenBreakdown(1_000_000, 0, 0, 0, 0),
            cacheWrite5Minutes: 0,
            cacheWrite1Hour: 0,
            reportedCostUsd: null,
            isFast: false);

        Assert.Equal(CostKind.CatalogEstimated, snapshot.Kind);
        Assert.Equal(baseModel.EstimatedCostUsd, snapshot.EstimatedCostUsd);
        Assert.Equal(2m, snapshot.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("2026-08-31T23:59:59Z", 3.0)]
    [InlineData("2026-09-01T00:00:00Z", 3.0)]
    public void ClaudeSonnetFiveKeepsThePublishedStandardRate(
        string occurredAt,
        decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "claude-sonnet-5",
            DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture),
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
        Assert.Equal("claude-sonnet-5", cost.ExactPriceMatch);
    }

    [Theory]
    [InlineData("gpt-5.6-sol", "2026-11-21T12:00:00Z", 100_000, 0.712)]
    [InlineData("gpt-5.6-sol", "2026-11-22T00:00:00Z", 100_000, 0.712)]
    [InlineData("gpt-5.6-sol", "2026-11-30T23:59:59Z", 100_000, 0.712)]
    [InlineData("gpt-5.6", "2026-12-01T00:00:00Z", 100_000, 0.94)]
    [InlineData("gpt-5.6-sol", "2026-12-01T00:00:00Z", 222_000, 1.55)]
    [InlineData("gpt-5.6-sol", "2026-12-01T00:00:00Z", 222_001, 2.95001)]
    public void GptFiveSixSolSwitchesToTheListRateAfterThePromoCutoff(
        string model,
        string occurredAt,
        long input,
        decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            model,
            DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture),
            new TokenBreakdown(input, 10_000, 0, 30_000, 20_000));

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal("gpt-5.6-sol", cost.ExactPriceMatch);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("2026-09-09T15:59:59Z", 0.1)]
    [InlineData("2026-09-09T16:00:00Z", 0.2)]
    public void GlmFiveThreeFlashSwitchesToTheListRateAfterThePromoCutoff(
        string occurredAt,
        decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "glm-5.3-flash",
            DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture),
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("2026-12-31T23:59:59Z", 1.125)]
    [InlineData("2027-01-01T00:00:00Z", 2.25)]
    public void GeminiThreeSevenFlashDoublesAfterTheIntroductoryPeriod(
        string occurredAt,
        decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "gemini-3.7-flash",
            DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture),
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("gemini-3.8-flash", "2026-12-31T23:59:59Z", 1.125)]
    [InlineData("gemini-3.8-flash", "2027-01-01T00:00:00Z", 2.25)]
    [InlineData("gemini-4-argon", "2026-11-30T23:59:59Z", 3.0)]
    [InlineData("gemini-4-argon", "2026-12-01T00:00:00Z", 6.0)]
    public void GeminiUsesThePublishedPromotionalCutoff(
        string model,
        string occurredAt,
        decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            model,
            DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture),
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("gemini-4-argon", "2026-11-30T23:59:59Z", 2.61)]
    [InlineData("gemini-4-argon", "2026-12-01T00:00:00Z", 5.22)]
    [InlineData("gemini-4-carbon", "2026-11-30T23:59:59Z", 2.61)]
    [InlineData("gemini-4-carbon", "2026-12-01T00:00:00Z", 5.22)]
    [InlineData("gemini-4-hydrogen", "2026-11-13T00:00:00Z", 1.9575)]
    [InlineData("gemini-4-hydrogen", "2026-12-01T00:00:00Z", 1.9575)]
    [InlineData("gemini-4-neon", "2026-11-18T00:00:00Z", 3.915)]
    public void GeminiFourUsesPublishedDirectAndCursorRatesAtTheUsageDate(
        string model,
        string occurredAt,
        decimal expectedUsd)
    {
        var date = DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture);
        var tokens = new TokenBreakdown(800_000, 100_000, 0, 100_000, 0);
        CostObservation direct = KnownModelPricingCatalog.Resolve(model, date, tokens);
        CostObservation hosted = CursorPricingCatalog.Resolve("google/" + model, date, tokens);

        Assert.Equal(CostKind.CatalogEstimated, direct.Kind);
        Assert.Equal(CostKind.CatalogEstimated, hosted.Kind);
        Assert.Equal(expectedUsd, direct.EstimatedCostUsd);
        Assert.Equal(expectedUsd, hosted.EstimatedCostUsd);
        Assert.Equal(GooglePricingCatalog.Version, direct.CatalogVersion);
        Assert.Equal(CursorPricingCatalog.Version, hosted.CatalogVersion);
        Assert.True(PricingCatalogAudit.CanReproduce(direct, date, PricingEvidenceCatalog.AllRates));
        Assert.True(PricingCatalogAudit.CanReproduce(hosted, date, PricingEvidenceCatalog.AllRates));
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve(
            model, date, new TokenBreakdown(800_000, 100_000, 0, 100_000, 1)).Kind);
        Assert.Equal(CostKind.Unavailable, CursorPricingCatalog.Resolve(
            model, date, new TokenBreakdown(800_000, 100_000, 0, 100_000, 1)).Kind);
    }

    [Theory]
    [InlineData("claude-opus-5.6", "2026-12-21T00:00:00Z", 6.06)]
    [InlineData("claude-opus-5-6-fast", "2026-12-21T00:00:00Z", 12.12)]
    [InlineData("claude-sonnet-5.6", "2026-12-21T00:00:00Z", 3.03)]
    [InlineData("gemini-helium", "2026-12-18T00:00:00Z", 2.2725)]
    public void DecemberModelsArePricedFromLaunchDirectlyAndInCursor(string model, string launchedAt, decimal expectedUsd)
    {
        var launch = DateTimeOffset.Parse(launchedAt, CultureInfo.InvariantCulture);
        var tokens = new TokenBreakdown(1_000_000, 100_000, 0, 300_000, 0);

        Assert.Equal(expectedUsd, KnownModelPricingCatalog.Resolve(model, launch, tokens).EstimatedCostUsd);
        Assert.Equal(expectedUsd, CursorPricingCatalog.Resolve(model, launch, tokens).EstimatedCostUsd);
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve(model, launch.AddTicks(-1), tokens).Kind);
        Assert.Equal(CostKind.Unavailable, CursorPricingCatalog.Resolve(model, launch.AddTicks(-1), tokens).Kind);
    }

    [Theory]
    [InlineData("2026-12-15T23:59:59Z", 0)]
    [InlineData("2026-12-16T00:00:00Z", 0.105)]
    public void MuseEmberBillsAfterItsFreePeriodInCursor(string occurredAt, decimal expectedUsd)
    {
        CostObservation cost = CursorPricingCatalog.Resolve("muse-ember-1.1",
            DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture), MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
    }

    [Fact]
    public void GeminiFourCacheWritesBillFromThePublishedDate()
    {
        DateTimeOffset billing = new(2027, 1, 12, 0, 0, 0, TimeSpan.Zero);
        var tokens = new TokenBreakdown(0, 0, 0, 0, 1_000_000);

        Assert.Equal(CostKind.Unavailable,
            KnownModelPricingCatalog.Resolve("gemini-4-carbon", billing.AddTicks(-1), tokens).Kind);
        Assert.Equal(5m, KnownModelPricingCatalog.Resolve("gemini-4-carbon", billing, tokens).EstimatedCostUsd);
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve("gemini-helium", billing, tokens).Kind);
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve("gemini-4-helium", billing, tokens).Kind);
        Assert.Equal(CostKind.Unavailable, CursorPricingCatalog.Resolve("gemini-4-carbon", billing, tokens).Kind);
    }

    [Fact]
    public void GeminiFourNeonHasNoPriceBeforeLaunch()
    {
        DateTimeOffset beforeLaunch = new(2026, 11, 17, 23, 59, 59, TimeSpan.Zero);
        Assert.Equal(CostKind.Unavailable, KnownModelPricingCatalog.Resolve(
            "gemini-4-neon", beforeLaunch, MillionInHundredKOut).Kind);
        Assert.Equal(CostKind.Unavailable, CursorPricingCatalog.Resolve(
            "gemini-4-neon", beforeLaunch, MillionInHundredKOut).Kind);
    }

    [Theory]
    [InlineData("2026-12-31T23:59:59Z", 1.125)]
    [InlineData("2027-01-01T00:00:00Z", 2.25)]
    public void GeminiThreeSixFlashUsesTheSamePromotionalCutoff(
        string occurredAt,
        decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "gemini-3.6-flash",
            DateTimeOffset.Parse(occurredAt, CultureInfo.InvariantCulture),
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("gemini-3.1-flash-lite", 0.4)]
    [InlineData("gemini-3.5-flash-lite", 0.55)]
    public void PricesCurrentGeminiFlashLiteModels(string model, decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            model,
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
        Assert.Equal(GooglePricingCatalog.Version, cost.CatalogVersion);
    }

    [Fact]
    public void ClaudeMythosFiveUsesThePlatformDocsRate()
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            "claude-mythos-5",
            OccurredAtUtc,
            MillionInHundredKOut);

        // 10 in / 50 out with the standard 100k output share of the fixture.
        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(15m, cost.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("claude-fable-5-1", false, 0.25, 0.65)]
    [InlineData("claude-mythos-5-1", false, 0.25, 0.65)]
    [InlineData("claude-fable-5-2", false, 0.20, 0.52)]
    [InlineData("claude-mythos-5-2", false, 0.20, 0.52)]
    [InlineData("claude-fable-5-2", true, 0.40, 1.04)]
    [InlineData("claude-mythos-5-2", true, 0.40, 1.04)]
    public void ClaudeFiveModelsUseThePublishedCacheReadAndWriteRates(
        string model, bool isFast, decimal expectedReadUsd, decimal expectedWriteUsd)
    {
        var date = new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
        CostObservation read = KnownModelPricingCatalog.Resolve(
            isFast ? model + "-fast" : model, date,
            new TokenBreakdown(0, 0, 0, 1_000_000, 0));
        CostObservation write = ClaudePricingCatalog.Resolve(
            model, date, new TokenBreakdown(0, 0, 0, 0, 40_000),
            20_000, 20_000, null, isFast);

        Assert.Equal(CostKind.CatalogEstimated, read.Kind);
        Assert.Equal(expectedReadUsd, read.EstimatedCostUsd);
        Assert.Equal(CostKind.CatalogEstimated, write.Kind);
        Assert.Equal(expectedWriteUsd, write.EstimatedCostUsd);
    }

    [Theory]
    [InlineData("kimi-k3", 4.5)]
    [InlineData("kimi-k2.6", 1.35)]
    [InlineData("kimi-k2.7-code-highspeed", 2.7)]
    public void PricesCurrentKimiCodingModels(string model, decimal expectedUsd)
    {
        CostObservation cost = KnownModelPricingCatalog.Resolve(
            model,
            OccurredAtUtc,
            MillionInHundredKOut);

        Assert.Equal(CostKind.CatalogEstimated, cost.Kind);
        Assert.Equal(expectedUsd, cost.EstimatedCostUsd);
        Assert.Equal(MoonshotPricingCatalog.Version, cost.CatalogVersion);
        if (model == "kimi-k3")
        {
            var writesWithoutTtl = new TokenBreakdown(1000, 100, 0, 0, 1000);
            Assert.Equal(CostKind.Unavailable,
                KnownModelPricingCatalog.Resolve(model, OccurredAtUtc, writesWithoutTtl).Kind);
            Assert.Equal(CostKind.ProviderReported,
                KnownModelPricingCatalog.ResolveReportedOrCatalog(0.25m, model, OccurredAtUtc, writesWithoutTtl).Kind);
        }
    }
}
