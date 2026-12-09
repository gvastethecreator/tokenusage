using TokenUsage.App.ViewModels.Reports;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace TokenUsage.Providers.Tests.Presentation;

public sealed class ReportQuotaReaderTests
{
    private static readonly DateTimeOffset ObservedAt = new(2026, 8, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] PanelProviders = ["claude", "zcode"];

    [Fact]
    public async Task AccountQuotaKeepsLongWindowsAndNoTokensWhileThePanelHistorySkipsTheProvider()
    {
        string root = Path.Combine(Path.GetTempPath(), "TokenUsage.ReportQuotaReader.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string panelPath = Path.Combine(root, QuotaResetHistoryStore.DefaultFileName);
            string accountPath = Path.Combine(root, "account-" + QuotaResetHistoryStore.DefaultFileName);
            var scope = new ProviderInstanceKey(new ProviderId("codex"), new string('a', 64));
            await new QuotaResetHistoryStore(panelPath).ObserveAsync(Snapshot());
            await new QuotaResetHistoryStore(accountPath, scope: scope)
                .ObserveAsync(Snapshot().ForAccount(scope.AccountKey!));
            var accounts = new FakeAccounts(new ProviderAccountHistory(
                new ProviderAccountInfo(scope, 1, null, IsActive: true, IsSelected: true, ProviderAccountStatus.Available),
                accountPath));

            IReadOnlyList<ReportQuotaSource> sources = ReportQuotaReader.Sources(panelPath, accounts, key => key);
            // The usage database path does not exist: reading tokens for a quota point would fail.
            IReadOnlyList<ReportQuotaInput> quotas = await ReportQuotaReader.ReadAsync(sources,
                Path.Combine(root, "missing.db"), hasDatabase: true, ObservedAt.AddHours(1), cycleCount: 4,
                TimeProvider.System, key => key, CancellationToken.None);

            Assert.Equal(PanelProviders, sources[0].Providers.Order());
            Assert.True(sources[0].TokensAttributable);
            Assert.False(Assert.Single(sources.Skip(1)).TokensAttributable);
            ReportQuotaInput quota = Assert.Single(quotas);
            Assert.Equal($"{ReportProjection.AgentName("codex")} · ReportWindowWeekly", quota.Title);
            Assert.Equal("quota.weekly", Assert.Single(quota.Cycles).MetricId);
            Assert.Null(quota.CycleTokens);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A weekly window, a five-hour window, and a scoped weekly window under 1%.
    private static ProviderSnapshot Snapshot()
    {
        var provenance = new DataProvenance(SourceKind.OfficialLocalApi, MeasurementKind.ProviderReported, "test/1");
        var metrics = new List<MetricSnapshot>();
        foreach ((string metricId, decimal used, decimal minutes) in new[]
                 {
                     ("quota.weekly", 40m, 10_080m),
                     ("quota.primary", 50m, 300m),
                     ("quota.weekly.scoped.model", 0.5m, 10_080m),
                 })
        {
            metrics.Add(new ProgressMetricSnapshot(new MetricId(metricId), used, 100m,
                ObservedAt.AddMinutes((double)minutes / 2), provenance));
            metrics.Add(new ScalarMetricSnapshot(new MetricId($"{metricId}.window-minutes"), minutes, "minutes", provenance));
        }

        return new ProviderSnapshot(new ProviderId("codex"), "Codex", "Pro", ObservedAt, ObservedAt, "UTC",
            metrics, CoverageKind.Complete, adapterContractVersion: 1);
    }

    private sealed class FakeAccounts(ProviderAccountHistory history) : IProviderAccountService
    {
        public bool WasActivated => true;
        public bool IsActivated(string providerId) => providerId == "codex";
        public IReadOnlyList<ProviderAccountInfo> Accounts => [history.Account];
        public bool DiscoveryUnavailable => false;
        public Task<IReadOnlyList<ProviderAccountInfo>> DiscoverAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Accounts);
        public Task SaveSelectionAsync(IReadOnlyCollection<string> accountKeys,
            IReadOnlyDictionary<string, IReadOnlyCollection<string>>? hiddenWindows = null,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public IReadOnlyList<ProviderAccountHistory> SelectedHistories() => [history];
    }
}
