namespace TokenUsage.Providers.Catalog;

/// <summary>
/// Presentation facts that every surface should take from the provider catalog:
/// list rank and mark file from <see cref="ProviderModuleCatalog"/>, and the translated name key.
/// Screens must not keep their own ID tables.
/// </summary>
public static class ProviderPresentationCatalog
{
    private static readonly Dictionary<string, ProviderModuleDefinition> Modules = ProviderModuleCatalog.Entries
        .ToDictionary(entry => entry.Id.Value, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> DisplayNameResourceKeys =
        new(StringComparer.Ordinal)
        {
            ["antigravity"] = "LocalUsageAgentAntigravity",
            ["claude"] = "LocalUsageAgentClaude",
            ["codex"] = "LocalUsageAgentCodex",
            ["copilot"] = "LocalUsageAgentCopilot",
            ["cursor"] = "LocalUsageAgentCursor",
            ["grok"] = "LocalUsageAgentGrok",
            ["opencode"] = "LocalUsageAgentOpenCode",
            ["zcode"] = "LocalUsageAgentZcode",
        };

    public static int CuratedRank(string? providerId) =>
        providerId is not null && Modules.TryGetValue(providerId, out ProviderModuleDefinition? module)
            ? module.Rank
            : int.MaxValue;

    public static string? MarkFileName(string? providerId) =>
        providerId is not null && Modules.TryGetValue(providerId, out ProviderModuleDefinition? module)
            ? module.MarkFileName
            : null;

    public static string? DisplayNameResourceKey(string? providerId) =>
        providerId is not null
            && DisplayNameResourceKeys.TryGetValue(providerId, out string? key)
            ? key
            : null;
}
