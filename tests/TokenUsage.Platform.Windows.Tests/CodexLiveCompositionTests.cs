using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Sample;
using TokenUsage.Core.Cache;
using TokenUsage.Core.Providers;
using TokenUsage.Platform.Windows.Processes;
using TokenUsage.Providers.Codex;
using TokenUsage.Runtime.Windows.Codex;

namespace TokenUsage.Platform.Windows.Tests;

public sealed class CodexLiveCompositionTests
{
    private const string FakeModeEnvironmentVariable = "TOKENUSAGE_FAKE_CODEX_MODE";
    private const string FakeNowEnvironmentVariable = "TOKENUSAGE_FAKE_NOW_UTC";
    private const string FakePathMarkerEnvironmentVariable = "TOKENUSAGE_FAKE_PATH_MARKER";
    private const string RealSmokeEnvironmentVariable = "TOKENUSAGE_RUN_REAL_CODEX_SMOKE";
    private static readonly DateTimeOffset FakeNow =
        new(2026, 7, 22, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DiscoveryUsesIdentityInsteadOfLabelsAndRejectsAmbiguousInventories()
    {
        using var folder = new TemporaryFolder();
        var keys = new TokenUsage.Core.Usage.HmacOpaqueKeyDeriver(new byte[32]);
        object Profile(int number, string alias, string owner = "synthetic-account") => new
        {
            number, alias, accountId = owner, userId = "synthetic-user", email = "owner@example.test",
            home = folder.Path, savedHome = "not-used", isDefault = true, enabled = true, loginStatus = "present",
        };
        byte[] Inventory(params object[] accounts) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, accounts });
        var first = Assert.Single(CodexSwapDiscovery.Parse(Inventory(Profile(1, "Work")), keys));
        var renamed = Assert.Single(CodexSwapDiscovery.Parse(Inventory(Profile(3, "Renamed")), keys));
        Assert.Equal(first.InstanceKey, renamed.InstanceKey);
        Assert.Equal(first.Fingerprint, renamed.Fingerprint);
        var changed = Assert.Single(CodexSwapDiscovery.Parse(Inventory(Profile(1, "Work", "different-account")), keys));
        Assert.NotEqual(first.InstanceKey, changed.InstanceKey);
        Assert.Null(Assert.Single(CodexSwapDiscovery.Parse(Inventory(Profile(1, "owner@example.test")), keys)).Alias);
        Assert.Throws<IOException>(() => CodexSwapDiscovery.Parse(Inventory(Profile(1, "Work"), Profile(2, "Copy")), keys));
        Assert.Throws<IOException>(() => CodexSwapDiscovery.Parse("{"u8.ToArray(), keys));
        Assert.Throws<IOException>(() => CodexSwapDiscovery.Parse("{\"schemaVersion\":2,\"accounts\":[]}"u8.ToArray(), keys));
    }

    [Fact]
    public async Task FakeProcessFlowsThroughProtocolCacheAndDashboardWithoutAccountData()
    {
        using var folder = new TemporaryFolder();
        string executable = GetFakeCodexPath();
        string? previousExecutable = Environment.GetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable);
        string? previousMode = Environment.GetEnvironmentVariable(
            FakeModeEnvironmentVariable);
        string? previousNow = Environment.GetEnvironmentVariable(
            FakeNowEnvironmentVariable);
        Environment.SetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable,
            executable);
        Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, "quota");
        Environment.SetEnvironmentVariable(
            FakeNowEnvironmentVariable,
            FakeNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

        try
        {
            TimeProvider clock = new FixedTimeProvider(FakeNow);
            var factory = new CodexAppServerQuotaClientFactory(
                clock,
                new CodexClientOptions(
                    "tokenusage-test",
                    "0.1.0",
                    requestTimeout: TimeSpan.FromSeconds(5)));
            Assert.Equal(
                CodexClientAvailability.Available,
                await factory.DetectAsync(CancellationToken.None));
            var registration = CodexRefreshCoordinator.CreateRegistration(folder.Path, clock, factory);

            IReadOnlyList<CacheFirstEvent> events = await CollectAsync(
                CoordinatorRefresh.Run(registration, clock, forceRefresh: true, CancellationToken.None));

            Assert.IsType<SnapshotCacheReadResult.Empty>(
                Assert.IsType<CacheFirstEvent.CachePublished>(events[0]).ReadResult);
            CacheFirstEvent.ProviderCompleted completed =
                Assert.IsType<CacheFirstEvent.ProviderCompleted>(events[1]);
            ProviderOutcome.Success success =
                Assert.IsType<ProviderOutcome.Success>(completed.Outcome);
            Assert.Equal(CacheUpdateStatus.Updated, completed.CacheStatus);

            DashboardSnapshot dashboard = CodexDashboardProjector.Create(
                success.Snapshot,
                clock,
                GetString);
            ProviderCard card = Assert.Single(dashboard.Providers);
            Assert.False(dashboard.HasSpend);
            Assert.Equal("Plus", card.PlanLabel);
            Assert.Equal(2, card.Windows.Count);
            Assert.Equal(58d, card.Windows[0].RemainingPercent);
            Assert.True(card.Windows[0].HasPace);
            Assert.True(card.Windows[0].IsPaceBehind);
            Assert.True(card.Windows[1].HasPace);
            Assert.True(card.Windows[1].IsPaceWithinLimit);
            Assert.Collection(
                card.Metrics,
                metric => Assert.Equal("1200 tokens", metric.Value.Replace(",", string.Empty).Replace(".", string.Empty)),
                metric => Assert.Equal("300 tokens", metric.Value),
                metric => Assert.Equal("1500 tokens", metric.Value.Replace(",", string.Empty).Replace(".", string.Empty)),
                metric => Assert.Equal("1500 tokens", metric.Value.Replace(",", string.Empty).Replace(".", string.Empty)));

            string visibleText = string.Join(
                '\n',
                [
                    .. card.Windows.Select(window =>
                        $"{window.Title}|{window.RemainingText}|{window.ResetText}|{window.PaceText}|{window.AutomationName}"),
                    .. card.Metrics.Select(metric => $"{metric.Label}|{metric.Value}"),
                ]);
            Assert.DoesNotContain("private-live@example.invalid", visibleText, StringComparison.Ordinal);
            Assert.DoesNotContain("auth.json", visibleText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Bearer", visibleText, StringComparison.OrdinalIgnoreCase);

            var store = new SnapshotStore(
                Path.Combine(folder.Path, SnapshotStore.DefaultFileName),
                clock);
            SnapshotCacheReadResult.Loaded cached =
                Assert.IsType<SnapshotCacheReadResult.Loaded>(await store.LoadAsync());
            ProviderSnapshot cachedSnapshot = Assert.Single(cached.Snapshots);
            Assert.Equal("codex", cachedSnapshot.ProviderId.Value);
            ScalarMetricSnapshot todayUsage = Assert.Single(
                cachedSnapshot.Metrics.OfType<ScalarMetricSnapshot>(),
                metric => metric.Id.Value == "usage.tokens.today");
            Assert.Equal(1200m, todayUsage.Value);
            Assert.Equal("tokens", todayUsage.Unit);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                CodexExecutableResolver.OverrideEnvironmentVariable,
                previousExecutable);
            Environment.SetEnvironmentVariable(
                FakeModeEnvironmentVariable,
                previousMode);
            Environment.SetEnvironmentVariable(
                FakeNowEnvironmentVariable,
                previousNow);
        }
    }

    [Fact]
    public async Task InvalidExecutableOverrideFailsClosedWithoutStartingAClient()
    {
        string? previous = Environment.GetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable,
            Path.Combine(Path.GetTempPath(), "private-account", "codex.exe"));

        try
        {
            var factory = new CodexAppServerQuotaClientFactory(TimeProvider.System);

            Assert.Equal(
                CodexClientAvailability.Unavailable,
                await factory.DetectAsync(CancellationToken.None));
            await Assert.ThrowsAsync<CodexClientUnavailableException>(() =>
                factory.CreateAsync(CancellationToken.None));
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                CodexExecutableResolver.OverrideEnvironmentVariable,
                previous);
        }
    }

    [Fact]
    public async Task FactoryWaitsForTheActiveProcessOwnerBeforeStartingAnother()
    {
        string executable = GetFakeCodexPath();
        string? previousExecutable = Environment.GetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable,
            executable);

        try
        {
            var factory = new CodexAppServerQuotaClientFactory(TimeProvider.System);
            await using ICodexQuotaClient first =
                await factory.CreateAsync(CancellationToken.None);
            using var secondCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            Task<ICodexQuotaClient> secondTask =
                factory.CreateAsync(secondCancellation.Token);

            Assert.False(secondTask.IsCompleted);

            await first.DisposeAsync();
            await using ICodexQuotaClient second =
                await secondTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                CodexExecutableResolver.OverrideEnvironmentVariable,
                previousExecutable);
        }
    }

    [Fact]
    public async Task CycleLeasesShareOneProcessUntilTheCycleEndsOrACallFails()
    {
        using var folder = new TemporaryFolder();
        string marker = Path.Combine(folder.Path, "started-path.txt");
        string? previousExecutable = Environment.GetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable);
        string? previousMode = Environment.GetEnvironmentVariable(FakeModeEnvironmentVariable);
        string? previousMarker = Environment.GetEnvironmentVariable(FakePathMarkerEnvironmentVariable);
        Environment.SetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable,
            GetFakeCodexPath());
        Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, "quota");
        Environment.SetEnvironmentVariable(FakePathMarkerEnvironmentVariable, marker);
        var factory = new CodexAppServerQuotaClientFactory(
            TimeProvider.System,
            new CodexClientOptions("tokenusage-cycle-test", "0.1.0", requestTimeout: TimeSpan.FromSeconds(5)),
            cycleSessionLifetime: TimeSpan.FromMinutes(1));

        // Each fake process writes the marker on start, so its presence counts process starts.
        async Task<bool> ReadStartsProcessAsync()
        {
            File.Delete(marker);
            await using ICodexQuotaClient lease = await factory.CreateAsync(CancellationToken.None);
            await lease.HandshakeAsync(CancellationToken.None);
            await lease.ReadRateLimitsAsync(CancellationToken.None);
            return File.Exists(marker);
        }

        try
        {
            Assert.True(await ReadStartsProcessAsync());
            Assert.False(await ReadStartsProcessAsync());

            await factory.EndCycleAsync();
            Assert.True(await ReadStartsProcessAsync());

            await using (ICodexQuotaClient failing = await factory.CreateAsync(CancellationToken.None))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => failing.ReadRateLimitsAsync(new CancellationToken(canceled: true)));
            }

            Assert.True(await ReadStartsProcessAsync());
        }
        finally
        {
            await factory.EndCycleAsync();
            Environment.SetEnvironmentVariable(
                CodexExecutableResolver.OverrideEnvironmentVariable,
                previousExecutable);
            Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, previousMode);
            Environment.SetEnvironmentVariable(FakePathMarkerEnvironmentVariable, previousMarker);
        }
    }

    [Fact]
    public async Task FakeProcessFailuresKeepLastGoodAndRecoverAfterBinaryPathChanges()
    {
        using var folder = new TemporaryFolder();
        using var binaryFolder = new TemporaryFolder();
        string executable = GetFakeCodexPath();
        string? previousExecutable = Environment.GetEnvironmentVariable(
            CodexExecutableResolver.OverrideEnvironmentVariable);
        string? previousMode = Environment.GetEnvironmentVariable(
            FakeModeEnvironmentVariable);
        string? previousMarker = Environment.GetEnvironmentVariable(
            FakePathMarkerEnvironmentVariable);

        try
        {
            Environment.SetEnvironmentVariable(
                CodexExecutableResolver.OverrideEnvironmentVariable,
                executable);
            Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, "quota");
            TimeProvider clock = TimeProvider.System;
            var factory = new CodexAppServerQuotaClientFactory(
                clock,
                new CodexClientOptions(
                    "tokenusage-recovery-test",
                    "0.1.0",
                    requestTimeout: TimeSpan.FromSeconds(2)));
            var registration = CodexRefreshCoordinator.CreateRegistration(folder.Path, clock, factory);

            ProviderOutcome.Success initial = Assert.IsType<ProviderOutcome.Success>(
                Assert.IsType<CacheFirstEvent.ProviderCompleted>(
                    (await CollectAsync(CoordinatorRefresh.Run(registration, clock, true, CancellationToken.None)))[1]).Outcome);

            Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, "crash");
            ProviderOutcome crash = Assert.IsType<CacheFirstEvent.ProviderCompleted>(
                (await CollectAsync(CoordinatorRefresh.Run(registration, clock, true, CancellationToken.None)))[1]).Outcome;
            Assert.True(crash is ProviderOutcome.TransientFailure or ProviderOutcome.ContractFailure);
            Assert.Equal(initial.Snapshot.SourceObservedAtUtc, LastGood(crash)?.SourceObservedAtUtc);

            Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, "timeout");
            ProviderOutcome.TransientFailure timeout = Assert.IsType<ProviderOutcome.TransientFailure>(
                Assert.IsType<CacheFirstEvent.ProviderCompleted>(
                    (await CollectAsync(CoordinatorRefresh.Run(registration, clock, true, CancellationToken.None)))[1]).Outcome);
            Assert.Equal(initial.Snapshot.SourceObservedAtUtc, timeout.LastGood?.SourceObservedAtUtc);

            Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, "contract");
            ProviderOutcome.ContractFailure contract = Assert.IsType<ProviderOutcome.ContractFailure>(
                Assert.IsType<CacheFirstEvent.ProviderCompleted>(
                    (await CollectAsync(CoordinatorRefresh.Run(registration, clock, true, CancellationToken.None)))[1]).Outcome);
            Assert.Equal(initial.Snapshot.SourceObservedAtUtc, contract.LastGood?.SourceObservedAtUtc);

            string replacementDirectory = Path.Combine(binaryFolder.Path, "replacement");
            CopyDirectory(Path.GetDirectoryName(executable)!, replacementDirectory);
            string replacementExecutable = Path.Combine(replacementDirectory, "codex.exe");
            string pathMarker = Path.Combine(binaryFolder.Path, "started-path.txt");
            Environment.SetEnvironmentVariable(
                CodexExecutableResolver.OverrideEnvironmentVariable,
                replacementExecutable);
            Environment.SetEnvironmentVariable(FakeModeEnvironmentVariable, "quota");
            Environment.SetEnvironmentVariable(FakePathMarkerEnvironmentVariable, pathMarker);

            ProviderOutcome.Success recovered = Assert.IsType<ProviderOutcome.Success>(
                Assert.IsType<CacheFirstEvent.ProviderCompleted>(
                    (await CollectAsync(CoordinatorRefresh.Run(registration, clock, true, CancellationToken.None)))[1]).Outcome);

            Assert.True(recovered.Snapshot.SourceObservedAtUtc >= initial.Snapshot.SourceObservedAtUtc);
            Assert.Equal("codex", recovered.Snapshot.ProviderId.Value);
            Assert.Equal(
                replacementExecutable,
                await File.ReadAllTextAsync(pathMarker),
                ignoreCase: true);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                CodexExecutableResolver.OverrideEnvironmentVariable,
                previousExecutable);
            Environment.SetEnvironmentVariable(
                FakeModeEnvironmentVariable,
                previousMode);
            Environment.SetEnvironmentVariable(
                FakePathMarkerEnvironmentVariable,
                previousMarker);
        }
    }

    [Fact]
    [Trait("Category", "OptIn")]
    public async Task RealCodexRecoverySmokeRestartsAfterAControlledClose()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable(RealSmokeEnvironmentVariable),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        using var folder = new TemporaryFolder();
        TimeProvider clock = TimeProvider.System;
        var factory = new CodexAppServerQuotaClientFactory(
            clock,
            new CodexClientOptions(
                "tokenusage-real-smoke",
                "0.1.0",
                requestTimeout: TimeSpan.FromSeconds(10)));
        Assert.Equal(
            CodexClientAvailability.Available,
            await factory.DetectAsync(CancellationToken.None));

        await using (ICodexQuotaClient client =
            await factory.CreateAsync(CancellationToken.None))
        {
            await client.HandshakeAsync(CancellationToken.None);
        }

        var registration = CodexRefreshCoordinator.CreateRegistration(folder.Path, clock, factory);
        ProviderOutcome outcome = Assert.IsType<CacheFirstEvent.ProviderCompleted>(
            (await CollectAsync(CoordinatorRefresh.Run(registration, clock, true, CancellationToken.None)))[1]).Outcome;
        ProviderSnapshot snapshot = outcome switch
        {
            ProviderOutcome.Success success => success.Snapshot,
            ProviderOutcome.PartialSuccess partial => partial.Snapshot,
            _ => throw new InvalidOperationException("The real Codex recovery smoke did not return a snapshot."),
        };

        Assert.Equal("codex", snapshot.ProviderId.Value);
        Assert.All(snapshot.Metrics, metric =>
            Assert.True(
                metric.Id.Value.StartsWith("quota.", StringComparison.Ordinal)
                || metric.Id.Value.StartsWith("usage.", StringComparison.Ordinal)));
    }

    private static string GetFakeCodexPath()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "FakeCodex", "codex.exe");
        Assert.True(File.Exists(path), $"Fake Codex executable is missing: {path}");
        return path;
    }

    private static async Task<IReadOnlyList<CacheFirstEvent>> CollectAsync(
        IAsyncEnumerable<CacheFirstEvent> source)
    {
        var events = new List<CacheFirstEvent>();
        await foreach (CacheFirstEvent item in source)
        {
            events.Add(item);
        }

        return events;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
    }

    private static ProviderSnapshot? LastGood(ProviderOutcome outcome) => outcome switch
    {
        ProviderOutcome.TransientFailure failure => failure.LastGood,
        ProviderOutcome.ContractFailure failure => failure.LastGood,
        ProviderOutcome.Throttled throttled => throttled.LastGood,
        _ => null,
    };

    private static string GetString(string key) => key switch
    {
        "CodexQuotaPeriod" => "Current Codex limits",
        "CodexPlanUnknown" => "Plan unavailable",
        "CodexUsageFormat" => "{0}% left · {1}% used",
        "CodexWindowPrimary" => "Primary limit",
        "CodexWindowSecondary" => "Secondary limit",
        "CodexWindowAdditionalPrimaryFormat" => "Additional limit {0}",
        "CodexWindowAdditionalSecondaryFormat" => "Additional limit {0}",
        "CodexWindowUnnamedFormat" => "Limit {0}",
        "CodexWindowUnnamedDurationFormat" => "Limit {0} · {1}",
        "CodexLabelProviderSupplied" => "Provider label",
        "CodexLabelDurationDerived" => "Name derived from duration",
        "CodexLabelUnknown" => "Provider did not supply a name",
        "CodexResetCreditsTitle" => "Reset credits",
        "CodexResetCreditsUnavailable" => "Unavailable",
        "CodexResetCreditsUnavailableDetail" => "Codex did not report reset-credit availability.",
        "CodexResetCreditsAvailableFormat" => "{0:N0} available",
        "CodexResetCreditsExpired" => "Expired",
        "CodexResetCreditsCountOnlyDetail" => "Credit details were not reported.",
        "CodexResetCreditsExpiredDetailFormat" => "{0:N0} expired",
        "CodexResetCreditsExpiryFormat" => "Next expiry {0}",
        "CodexResetCreditsNoneDetail" => "No reset credits are currently available.",
        "CodexResetCreditsNoExpiryDetail" => "No expiry was reported.",
        "CodexResetUnknown" => "Reset time unavailable",
        "CodexResetDue" => "Reset due",
        "SampleWindowSession" => "Session",
        "SampleWindowWeekly" => "Weekly",
        "SampleResetHoursFormat" => "Resets in {0} h",
        "SampleResetDaysFormat" => "Resets in {0} d",
        "SampleResetDaysHoursFormat" => "Resets in {0} d {1} h",
        "CodexPartialUsageNotice" => "Daily token usage is incomplete.",
        "CodexCapabilityUsage" => "Limits and official usage",
        "ProviderSourceLabel" => "Source",
        "ProviderSourceOfficialLocalApi" => "Official local API",
        "ProviderObservedLabel" => "Updated",
        "ProviderObservedValueFormat" => "{0}",
        "ProviderDetailsTooltipFormat" => "Source: {0}. Updated: {1}.",
        "ProviderDetailsAutomationNameFormat" => "Details for {0}",
        "CodexUsageToday" => "Today",
        "CodexUsageYesterday" => "Yesterday",
        "CodexUsageLast7Days" => "Last 7 days",
        "CodexUsageLast30Days" => "Last 30 days",
        "CodexUsageMissing" => "No data",
        "CodexTokenCountFormat" => "{0:N0} tokens",
        "CodexTokenCountSingular" => "{0:N0} token",
        "CodexQuotaUsedTokensFormat" => "{0} tokens used",
        "CodexPaceAheadFormat" => "{0}% projected · below pace",
        "CodexPaceOnTrackFormat" => "{0}% projected · on pace",
        "CodexPaceBehindFormat" => "{0}% projected · above pace",
        "CodexPaceBehindEtaFormat" => "{0}% projected · limit in {1}",
        "CodexDurationHoursFormat" => "{0} h",
        "CodexDurationMinutesFormat" => "{0} min",
        "CodexDurationHoursMinutesFormat" => "{0} h {1} min",
        _ => throw new InvalidOperationException($"Unexpected resource '{key}'."),
    };

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "tokenusage-live-composition-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
