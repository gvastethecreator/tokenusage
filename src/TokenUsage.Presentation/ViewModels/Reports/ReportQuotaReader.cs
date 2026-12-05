using System.Globalization;
using TokenUsage.Core.Automation;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Reports;

/// <summary>One quota history to show: the panel's own (one reading per provider) or a selected switcher account.</summary>
public sealed record ReportQuotaSource(string Prefix, string HistoryPath, ProviderInstanceKey? Scope,
    IReadOnlySet<string> Providers, bool TokensAttributable);

/// <summary>Chooses the quota histories the usage report shows and reads their windows.</summary>
public static class ReportQuotaReader
{
    /// <summary>
    /// The panel's own history holds one reading per provider; a provider read through
    /// code-swap or claude-swap accounts is shown per account instead. Local tokens cannot be
    /// assigned to one account, so only the panel's own readings get tokens per quota point.
    /// </summary>
    public static IReadOnlyList<ReportQuotaSource> Sources(string resetHistoryPath,
        IProviderAccountService? accounts, Func<string, string> text)
    {
        var globalProviders = new HashSet<string>(StringComparer.Ordinal) { "codex", "claude", "zcode" };
        if (accounts?.IsActivated("codex") == true) globalProviders.Remove("codex");
        if (accounts?.IsActivated("claude") == true) globalProviders.Remove("claude");
        var sources = new List<ReportQuotaSource> { new("", resetHistoryPath, null, globalProviders, TokensAttributable: true) };
        var histories = accounts?.SelectedHistories() ?? [];
        var profileCounts = histories.GroupBy(history => history.Account.InstanceKey.ProviderId)
            .ToDictionary(group => group.Key, group => group.Count());
        foreach (ProviderAccountHistory history in histories)
        {
            string providerId = history.Account.InstanceKey.ProviderId.Value;
            string? profile = history.Account.Alias ?? (profileCounts[history.Account.InstanceKey.ProviderId] > 1
                ? string.Format(CultureInfo.CurrentCulture, text("CodexAccountProfileFormat"), history.Account.Number)
                : null);
            string name = ReportProjection.AgentName(providerId);
            sources.Add(new ReportQuotaSource(profile is null ? name : $"{name} · {profile}", history.HistoryPath,
                history.Account.InstanceKey, new HashSet<string>(StringComparer.Ordinal) { providerId }, TokensAttributable: false));
        }
        return sources;
    }

    /// <summary>
    /// Reads the last <paramref name="cycleCount"/> cycles of every day-long or longer quota window.
    /// Token totals per cycle come from the usage database only for sources whose tokens are attributable.
    /// </summary>
    public static async Task<IReadOnlyList<ReportQuotaInput>> ReadAsync(IReadOnlyList<ReportQuotaSource> sources,
        string databasePath, bool hasDatabase, DateTimeOffset now, int cycleCount, TimeProvider clock,
        Func<string, string> text, CancellationToken cancellationToken)
    {
        var inputs = new List<ReportQuotaInput>();
        UsageRepository? repository = null;
        var windowTokens = new Dictionary<(string ProviderId, DateTimeOffset From, DateTimeOffset To), long>();
        foreach (ReportQuotaSource source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var store = new QuotaResetHistoryStore(source.HistoryPath, clock, source.Scope);
            QuotaHistoryReadResult read = await store.ReadAsync(cancellationToken);
            if (read.Availability != QuotaHistoryAvailability.Available || read.History is null) continue;
            foreach (string providerId in read.History.Windows.Select(window => window.ProviderId).Distinct()
                         .Where(source.Providers.Contains))
            {
                foreach (IGrouping<string, QuotaResetCycle> metric in QuotaResetCycleQuery.Build(read.History, providerId, now)
                             .GroupBy(cycle => cycle.MetricId))
                {
                    QuotaResetCycle[] cycles = metric.OrderBy(cycle => cycle.FromUtc).ToArray();
                    QuotaResetCycle? current = cycles.LastOrDefault(cycle => cycle.IsCurrent);
                    // Day-long and longer windows decide whether work can continue; five-hour
                    // windows refill within a session and would crowd the page.
                    if (current is null || ReportProjection.Duration(current) < TimeSpan.FromDays(1)) continue;
                    bool scoped = metric.Key.Contains(".scoped.", StringComparison.Ordinal);
                    if (scoped && current.UsedPercent < 1m) continue;
                    var observations = new Dictionary<DateTimeOffset, IReadOnlyList<QuotaObservation>>();
                    Dictionary<DateTimeOffset, long>? tokens = source.TokensAttributable && hasDatabase ? [] : null;
                    foreach (QuotaResetCycle cycle in cycles.TakeLast(cycleCount))
                    {
                        (DateTimeOffset from, DateTimeOffset to) = ReportProjection.Window(cycle, now);
                        if (to <= from) continue;
                        observations[cycle.FromUtc] = (await store.Journal.ReadAsync(providerId, metric.Key, from, to,
                            cancellationToken)).Observations;
                        if (tokens is null) continue;
                        var key = (providerId, from, to);
                        if (!windowTokens.TryGetValue(key, out long total))
                        {
                            repository ??= await Task.Run(() => UsageRepository.OpenReadOnlyAsync(databasePath, cancellationToken),
                                cancellationToken);
                            UsageRepository usage = repository;
                            total = await Task.Run(() => usage.SumTokensAsync(from, to, new AgentId(providerId),
                                cancellationToken), cancellationToken);
                            windowTokens.Add(key, total);
                        }
                        tokens.Add(cycle.FromUtc, total);
                    }
                    inputs.Add(new ReportQuotaInput(Title(source.Prefix, providerId, current, scoped, text), providerId,
                        cycles, observations, tokens));
                }
            }
        }
        return inputs;
    }

    private static string Title(string prefix, string providerId, QuotaResetCycle cycle, bool scoped,
        Func<string, string> text)
    {
        double days = Math.Round(ReportProjection.Duration(cycle).TotalDays);
        string window = days == 7 ? text(scoped ? "ReportWindowWeeklyScoped" : "ReportWindowWeekly")
            : string.Format(CultureInfo.CurrentCulture, text("ReportWindowDaysFormat"), days);
        string name = prefix.Length > 0 ? prefix : ReportProjection.AgentName(providerId);
        return name + " · " + window;
    }
}
