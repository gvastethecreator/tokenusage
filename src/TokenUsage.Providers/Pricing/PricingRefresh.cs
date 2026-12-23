using System.Security.Cryptography;
using System.Text;

namespace TokenUsage.Providers.Pricing;

public enum PricingRefreshReadStatus
{
    Available,
    Unavailable,
    Oversized,
    UnsupportedContentType,
}

public sealed record PricingRefreshSourceDefinition(
    PricingSourceEvidence Source,
    string FixtureFileName,
    int MaximumBytes,
    IReadOnlyList<string> RequiredMarkers);

public sealed record PricingRefreshSourceInput(
    string SourceId,
    PricingRefreshReadStatus Status,
    string? Content);

public sealed record PricingRefreshSourceCheck(
    string SourceId,
    PricingBillingScope BillingScope,
    PricingRefreshReadStatus ReadStatus,
    int MatchedMarkers,
    int TotalMarkers,
    string ProjectionSha256,
    string ExpectedProjectionSha256)
{
    public bool RequiresReview =>
        ReadStatus == PricingRefreshReadStatus.Available
        && MatchedMarkers != TotalMarkers;
}

public sealed record PricingRefreshResult(
    IReadOnlyList<PricingRefreshSourceCheck> SourceChecks,
    IReadOnlyList<PricingDiagnostic> CatalogDiagnostics)
{
    public bool HasHardFailure =>
        SourceChecks.Any(check => check.ReadStatus != PricingRefreshReadStatus.Available)
        || CatalogDiagnostics.Any(item =>
            item.Kind == PricingDiagnosticKind.ExpiredPromotionWithoutSuccessor);

    public bool RequiresReview =>
        SourceChecks.Any(check => check.RequiresReview)
        || CatalogDiagnostics.Any(item => item.Kind == PricingDiagnosticKind.StaleSource);
}

public static class PricingRefreshManifest
{
    public static IReadOnlyList<PricingRefreshSourceDefinition> Sources { get; } =
    [
        Define(
            PricingOfficialSources.Anthropic,
            "anthropic-model-pricing.html",
            ["Claude Sonnet 5.5", "$2", "$2.50", "$10", "Claude Opus 5.5", "$4", "$0.20", "$20",
             "Claude Haiku 5.5", "100,000", "$0.10", "$0.50", "$0.125", "$0.625", "$0.01", "$0.05",
             "Claude Fable 5.2", "Claude Mythos 5.2", "$8 / MTok", "$16 / MTok", "$40 / MTok", "$80 USD / MTok",
             "Claude Opus 5.6", "Claude Sonnet 5.6", "$40 USD / MTok"]),
        Define(
            PricingOfficialSources.Cursor,
            "cursor-model-pricing.html",
            ["Composer 2.5", "Grok 4.5", "Grok 4.6", "Grok 4.7", "Fast", "Claude Sonnet 5.5",
             "Gemini 4 Neon", "$<!-- -->0.15"]),
        Define(
            PricingOfficialSources.CursorGemini,
            "cursor-gemini-3-8-pricing.html",
            ["Gemini 3.8 Flash", "$0.75", "$0.075", "$3.75"]),
        Define(
            PricingOfficialSources.CursorArgon,
            "cursor-gemini-4-argon-pricing.html",
            ["Gemini 4 Argon", "$<!-- -->4</span>", "$<!-- -->0.2</span>", "$<!-- -->20</span>"]),
        Define(
            PricingOfficialSources.CursorCarbon,
            "cursor-gemini-4-carbon-pricing.html",
            ["Gemini 4 Carbon", "$<!-- -->4</span>", "$<!-- -->0.2</span>", "$<!-- -->20</span>"]),
        Define(
            PricingOfficialSources.CursorHydrogen,
            "cursor-gemini-4-hydrogen-pricing.html",
            ["Gemini 4 Hydrogen", "$<!-- -->1.5", "$<!-- -->0.075", "$<!-- -->7.5"]),
        Define(
            PricingOfficialSources.CursorHelium,
            "cursor-gemini-helium-pricing.html",
            ["gemini-helium", "$<!-- -->1.5", "$<!-- -->0.075", "$<!-- -->7.5", "no cache-write charge"]),
        Define(
            PricingOfficialSources.CursorEmber,
            "cursor-muse-ember-pricing.html",
            ["muse-ember-1.1", "December 15, 2026", "$0.07 input", "$0.002 cache read", "$0.35 output"]),
        Define(
            PricingOfficialSources.CursorWonder,
            "cursor-muse-wonder-pricing.html",
            ["muse-wonder-1.0", "$<!-- -->4", "$<!-- -->0.2", "$<!-- -->20", "no long-context multiplier", "no cache-write charge"]),
        Define(
            PricingOfficialSources.CursorGrok,
            "cursor-grok-4-7-pricing.html",
            ["Grok 4.7", "256k", "$2", "$0.50", "$6", "$4", "$1", "$12", "3x"]),
        Define(
            PricingOfficialSources.CursorMuse,
            "cursor-muse-spark-pricing.html",
            ["muse-spark-1.3", "$1.25", "$0.15", "$4.25", "no long-context multiplier", "no cache-write charge"]),
        Define(
            PricingOfficialSources.Google,
            "google-gemini-api-pricing.html",
            ["Gemini 3.6 Flash", "Gemini 3.8 Flash", "$0.75", "$0.075", "$3.75", "December 31, 2026",
             "$1.50 starting January 1, 2027", "$0.15 starting January 1, 2027", "$7.50 starting January 1, 2027",
             "gemini-4-carbon", "$4.00", "$0.20", "$20.00", "gemini-helium", "January 12, 2027", "1.25x",
             "gemini-4-hydrogen", "$1.50", "$7.50", "Implicit caching only (explicit caching is not supported)",
             "gemini-4-neon", "$3.00", "$0.15", "$15.00"]),
        Define(
            PricingOfficialSources.Moonshot,
            "moonshot-model-pricing.html",
            ["kimi-k3", "$3.00 / MTok", "$6.00 / MTok", "$0.30 / MTok", "$15.00 / MTok",
             "kimi-k3.1-pro", "kimi-k3.1-pro-highspeed", "$2.00 / MTok", "$4.00 / MTok",
             "$0.20 / MTok", "$10.00 / MTok", "$20.00 / MTok", "$8.00 / MTok",
             "kimi-k3.2-flash", "$0.006 / MTok", "$1.20 / MTok", "5m writes", "1h writes"]),
        Define(
            PricingOfficialSources.OpenAi,
            "openai-model-pricing.html",
            ["GPT-5.6 Sol", "$5.00", "$0.50", "$6.25", "$30.00", "272K"]),
        Define(
            PricingOfficialSources.OpenAiTerra,
            "openai-terra-pricing.html",
            ["GPT-6.1 Terra", "$1.00", "$0.05", "$1.25", "$5.00", "272K", "1.5x"]),
        Define(
            PricingOfficialSources.OpenAiCyberSix,
            "openai-cyber-six-pricing.html",
            ["gpt-6-cyber", "$20.00", "$2.00", "$25.00", "$100.00", "short-context", "272K", "$40", "$150", "$50"]),
        Define(
            PricingOfficialSources.OpenAiCyberSixTwo,
            "openai-cyber-6-2-pricing.html",
            ["gpt-6.2-cyber", "$40.00", "$2.00", "$50.00", "$200.00", "272,000", "$80", "$300", "$100"]),
        Define(
            PricingOfficialSources.OpenAiAstra,
            "openai-astra-pricing.html",
            ["GPT-6 Astra", "$10.00", "$1.00", "$12.50", "$50.00", "272K", "1.5x"]),
        Define(
            PricingOfficialSources.OpenAiAstraSixTwo,
            "openai-astra-6-2-pricing.html",
            ["GPT-6.2 Astra", "$8.00", "$0.40", "$10.00", "$40.00", "272K", "1.5 times"]),
        Define(
            PricingOfficialSources.OpenAiSolSixTwo,
            "openai-sol-6-2-pricing.html",
            ["GPT-6.2 Sol", "$2.00", "$0.10", "$2.50", "$10.00", "272K", "1.5 times"]),
        Define(
            PricingOfficialSources.OpenAiAstraSixThree,
            "openai-astra-6-3-pricing.html",
            ["GPT-6.3 Astra", "$8.00", "$0.40", "$10.00", "$40.00", "272,000", "$16", "$0.80", "$20", "$60"]),
        Define(
            PricingOfficialSources.OpenAiCyber,
            "openai-cyber-pricing.html",
            ["GPT-5.6 Cyber", "$12.50", "$1.25", "$75.00", "272K", "1.25x", "1.5x"]),
        Define(
            PricingOfficialSources.OpenAiFlagship,
            "openai-flagship-pricing.html",
            ["gpt-6.1-sol", "$2.00", "$0.10", "$2.50", "$10.00", "gpt-6-luna", "$0.01", "$0.50"]),
        Define(
            PricingOfficialSources.Xai,
            "xai-model-pricing.html",
            ["grok-4.6", "grok-4.7", "$2.00", "$0.50", "$6.00"]),
        Define(
            PricingOfficialSources.GrokBuildFast,
            "xai-grok-build-fast-pricing.html",
            ["Grok 4.7 Fast", "reaches 200k tokens", "$4.00", "$1.00", "$12.00", "$6.00", "$1.50", "$18.00"]),
        Define(
            PricingOfficialSources.Zai,
            "zai-model-pricing.html",
            ["GLM-5.4", "$1.4", "$0.26", "$4.4", "GLM-5.3-Flash", "$0.15", "$0.03", "$0.50", "GLM-5.3-FlashX", "GLM-5.3-FlashX-Legal"]),
    ];

    private static PricingRefreshSourceDefinition Define(
        PricingSourceEvidence source,
        string fixtureFileName,
        IReadOnlyList<string> requiredMarkers) =>
        new(source, fixtureFileName, 1_048_576, requiredMarkers);
}

public static class PricingRefreshEvaluator
{
    public static PricingRefreshResult Evaluate(
        IReadOnlyList<PricingRefreshSourceDefinition> definitions,
        IReadOnlyList<PricingRefreshSourceInput> inputs,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(inputs);
        if (nowUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The timestamp must use the UTC offset.", nameof(nowUtc));
        }

        if (definitions.Select(item => item.Source.Id).Distinct(StringComparer.Ordinal).Count()
            != definitions.Count)
        {
            throw new InvalidDataException("Pricing refresh source ids must be unique.");
        }

        var checks = new List<PricingRefreshSourceCheck>(definitions.Count);
        foreach (PricingRefreshSourceDefinition definition in definitions
                     .OrderBy(item => item.Source.Id, StringComparer.Ordinal))
        {
            PricingRefreshSourceInput input = inputs.SingleOrDefault(item =>
                    item.SourceId == definition.Source.Id)
                ?? new PricingRefreshSourceInput(
                    definition.Source.Id,
                    PricingRefreshReadStatus.Unavailable,
                    null);
            int[] actualProjection = definition.RequiredMarkers
                .Select(marker => input.Status == PricingRefreshReadStatus.Available
                                  && input.Content?.Contains(
                                      marker,
                                      StringComparison.OrdinalIgnoreCase) == true
                    ? 1
                    : 0)
                .ToArray();
            int[] expectedProjection = definition.RequiredMarkers.Select(_ => 1).ToArray();
            checks.Add(new(
                definition.Source.Id,
                definition.Source.BillingScope,
                input.Status,
                actualProjection.Sum(),
                actualProjection.Length,
                HashProjection(definition.RequiredMarkers, actualProjection),
                HashProjection(definition.RequiredMarkers, expectedProjection)));
        }

        IReadOnlyList<PricingDiagnostic> diagnostics = PricingCatalogAudit.Evaluate(
            PricingEvidenceCatalog.AllRates,
            nowUtc,
            TimeSpan.FromDays(45),
            TimeSpan.FromDays(30));
        return new(checks, diagnostics);
    }

    public static string RenderMarkdown(PricingRefreshResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var builder = new StringBuilder();
        builder.AppendLine("# Pricing refresh report");
        builder.AppendLine();
        builder.AppendLine(
            "Generated from bounded projections of allowlisted official pricing pages. "
            + "No fetched page content is stored.");
        builder.AppendLine();
        builder.AppendLine("## Source checks");
        builder.AppendLine();
        builder.AppendLine("| Source | Scope | Result | Projection |");
        builder.AppendLine("|---|---|---|---|");
        foreach (PricingRefreshSourceCheck check in result.SourceChecks)
        {
            string status = check.ReadStatus != PricingRefreshReadStatus.Available
                ? Camel(check.ReadStatus)
                : check.RequiresReview
                    ? $"review required ({check.MatchedMarkers}/{check.TotalMarkers} markers)"
                    : $"markers matched ({check.TotalMarkers}/{check.TotalMarkers})";
            builder.Append("| ").Append(check.SourceId)
                .Append(" | ").Append(Camel(check.BillingScope))
                .Append(" | ").Append(status)
                .Append(" | `").Append(check.ProjectionSha256[..12]).AppendLine("` |");
        }

        builder.AppendLine();
        builder.AppendLine("## Catalog candidates");
        builder.AppendLine();
        if (result.SourceChecks.Any(check => check.RequiresReview))
        {
            builder.AppendLine(
                "Unstructured source projections changed. Review the official pages and "
                + "prepare catalog edits manually; this refresh did not edit a price.");
        }
        else if (result.SourceChecks.Any(check => check.ReadStatus != PricingRefreshReadStatus.Available))
        {
            builder.AppendLine("Price checks are incomplete because at least one source could not be read.");
        }
        else
        {
            builder.AppendLine("Expected markers are present. This check does not compare model-price rows or detect new models.");
        }

        builder.AppendLine();
        builder.AppendLine("## Evidence candidates");
        builder.AppendLine();
        PricingDiagnostic[] stale = result.CatalogDiagnostics
            .Where(item => item.Kind == PricingDiagnosticKind.StaleSource)
            .ToArray();
        if (stale.Length == 0)
        {
            builder.AppendLine("No source review date needs an update.");
        }
        else
        {
            foreach (PricingDiagnostic diagnostic in stale)
            {
                builder.Append("- Review and re-date `")
                    .Append(diagnostic.SourceId)
                    .AppendLine("`.");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Scheduled transitions");
        builder.AppendLine();
        PricingDiagnostic[] promotions = result.CatalogDiagnostics
            .Where(item => item.Kind == PricingDiagnosticKind.PromotionNearExpiry)
            .ToArray();
        if (promotions.Length == 0)
        {
            builder.AppendLine("No promotion ends within 30 days.");
        }
        else
        {
            foreach (PricingDiagnostic promotion in promotions)
            {
                builder.Append("- `").Append(promotion.ExactPriceMatch)
                    .Append("` needs its next rate reviewed by ")
                    .Append(promotion.EffectiveUntilUtc!.Value.ToString("O"))
                    .AppendLine("; apply only a verified successor rate.");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Result");
        builder.AppendLine();
        builder.AppendLine(result.HasHardFailure
            ? "Failed: at least one source could not be checked or a promotion lacks a successor."
            : result.RequiresReview
                ? "Review required. The workflow may update one draft pull request; a human must edit, approve, and merge it."
                : "Markers match. Manual review is still required to verify prices and model coverage.");
        return builder.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string HashProjection(
        IReadOnlyList<string> markers,
        int[] values)
    {
        string projection = string.Join(
            '\n',
            markers.Select((marker, index) => $"{marker}={values[index]}"));
        byte[] bytes = Encoding.UTF8.GetBytes(projection);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string Camel<T>(T value) where T : struct, Enum =>
        char.ToLowerInvariant(value.ToString()[0]) + value.ToString()[1..];
}
