using TokenUsage.Core.Providers;

namespace TokenUsage.Providers.Catalog;

public sealed record ProviderModuleDefinition
{
    public ProviderModuleDefinition(
        string id,
        string displayName,
        IEnumerable<ProviderCapability> capabilities,
        IEnumerable<string>? aliases = null)
    {
        Id = new ProviderId(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(capabilities);

        ProviderCapability[] capabilityArray = capabilities.Distinct().ToArray();
        if (capabilityArray.Length == 0 || capabilityArray.Any(value => !Enum.IsDefined(value)))
        {
            throw new ArgumentException(
                "At least one valid provider capability is required.",
                nameof(capabilities));
        }

        string[] aliasArray = (aliases ?? [])
            .Select(alias => new ProviderId(alias).Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (aliasArray.Contains(Id.Value, StringComparer.Ordinal))
        {
            throw new ArgumentException("A provider alias cannot equal its canonical ID.", nameof(aliases));
        }

        DisplayName = displayName;
        Capabilities = Array.AsReadOnly(capabilityArray);
        Aliases = Array.AsReadOnly(aliasArray);
    }

    public ProviderId Id { get; }

    public string DisplayName { get; }

    public IReadOnlyList<ProviderCapability> Capabilities { get; }

    public IReadOnlyList<string> Aliases { get; }

    /// <summary>Position in provider lists; a lower rank comes first.</summary>
    public int Rank { get; init; } = int.MaxValue;

    /// <summary>The provider's mark file in the app's provider asset folder.</summary>
    public string? MarkFileName { get; init; }
}

/// <summary>
/// The thirteen tools the app reads from disk. Every entry has a bounded local reader.
/// </summary>
public static class ProviderModuleCatalog
{
    private static readonly ProviderCapability[] LocalSpend =
        [ProviderCapability.LocalUsage, ProviderCapability.Spend];

    private static readonly IReadOnlyList<ProviderModuleDefinition> Catalog =
        Array.AsReadOnly<ProviderModuleDefinition>(
        [
            new("claude", "Claude", [ProviderCapability.Limits, ProviderCapability.LocalUsage, ProviderCapability.Spend], ["claude-code"]) { Rank = 6, MarkFileName = "claude.svg" },
            new("codex", "Codex", [ProviderCapability.Limits, ProviderCapability.LocalUsage, ProviderCapability.Spend]) { Rank = 0, MarkFileName = "codex.svg" },
            new("cursor", "Grok Build (ex Cursor)", LocalSpend) { Rank = 4, MarkFileName = "cursor.svg" },
            new("antigravity", "Antigravity", [ProviderCapability.Limits, ProviderCapability.LocalUsage, ProviderCapability.Spend]) { Rank = 2, MarkFileName = "antigravity.svg" },
            new("grok", "Grok Build", [ProviderCapability.Limits, ProviderCapability.LocalUsage, ProviderCapability.Spend], ["grok-build"]) { Rank = 3, MarkFileName = "grok.svg" },
            new("opencode", "OpenCode", LocalSpend) { Rank = 1, MarkFileName = "opencode.svg" },
            new("copilot", "GitHub Copilot", [ProviderCapability.Limits, ProviderCapability.Usage, ProviderCapability.LocalUsage, ProviderCapability.Spend]) { Rank = 5, MarkFileName = "copilot.svg" },
            new("devin", "Devin", [ProviderCapability.LocalUsage]) { Rank = 7, MarkFileName = "devin.svg" },
            new("amp", "Amp", LocalSpend) { Rank = 8, MarkFileName = "amp.svg" },
            new("goose", "Goose", LocalSpend) { Rank = 10, MarkFileName = "goose.svg" },
            new("hermes", "Hermes", LocalSpend) { Rank = 11, MarkFileName = "hermes.svg" },
            new("mux", "Mux", LocalSpend) { Rank = 9, MarkFileName = "mux.svg" },
            new("zcode", "ZCode", LocalSpend) { Rank = 12, MarkFileName = "zcode.svg" },
        ]);

    public static IReadOnlyList<ProviderModuleDefinition> Entries { get; } = Catalog;

    private static readonly HashSet<string> ActiveLocalUsageIds = Catalog
        .Where(entry => entry.Capabilities.Contains(ProviderCapability.LocalUsage))
        .Select(entry => entry.Id.Value)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Tools the app reads from disk. A screen that lists local providers asks this instead of
    /// keeping its own list of IDs.
    /// </summary>
    public static IReadOnlyList<ProviderModuleDefinition> ActiveLocalUsageEntries { get; } =
        Array.AsReadOnly(Catalog
            .Where(entry => entry.Capabilities.Contains(ProviderCapability.LocalUsage))
            .ToArray());

    public static bool IsActiveLocalUsageProvider(string providerId) =>
        !string.IsNullOrWhiteSpace(providerId) && ActiveLocalUsageIds.Contains(providerId);

    public static ProviderModuleDefinition Get(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return Catalog.Single(entry => string.Equals(
            entry.Id.Value,
            providerId,
            StringComparison.Ordinal));
    }

    public static ProviderModuleDefinition Resolve(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return Catalog.Single(entry => string.Equals(entry.Id.Value, providerId, StringComparison.Ordinal)
            || entry.Aliases.Contains(providerId, StringComparer.Ordinal));
    }
}
