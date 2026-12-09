using System.Text.Json;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Grok;

namespace TokenUsage.Providers.Tests.Grok;

public sealed class GrokUsageEventSourceTests
{
    [Fact]
    public async Task RefreshSkipsUnchangedInventoryAndDetectsInPlaceSessionWrites()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession("session-a", Snapshot("2026-07-22T11:00:00Z", 100, 10));
        var source = corpus.CreateSource(withCheckpoint: true);
        Assert.Single((await source.ReadForRefreshAsync(false)).Events);
        UsageSourceReadResult hit = await source.ReadForRefreshAsync(false);
        Assert.Equal(UsageObservationMode.Unchanged, hit.ObservationMode);
        Assert.Empty(hit.Events);
        string path = Path.Combine(corpus.Root, "sessions", "cwd", "session-a", "updates.jsonl");
        string dir = Path.GetDirectoryName(path)!;
        DateTime directoryStamp = Directory.GetLastWriteTimeUtc(dir);
        corpus.WriteSession("session-a", Snapshot("2026-07-22T11:00:00Z", 122, 11));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(3));
        Directory.SetLastWriteTimeUtc(dir, directoryStamp);
        UsageSourceReadResult updated = await source.ReadForRefreshAsync(false);
        Assert.Equal(UsageObservationMode.Delta, updated.ObservationMode);
        Assert.Equal(122, Assert.Single(updated.Events).Tokens.Input);
        Assert.Equal(122, Assert.Single((await source.ReadForRefreshAsync(true)).Events).Tokens.Input);
    }

    [Fact]
    public async Task UsageCommandMapsTheQuotaAndKeepsTheLastGoodReadingWhenItFails()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteUsageCommand(
            """{"status":"ok","plan":"Premium","period":"weekly","usedPercent":24,"resetsAt":"2026-07-25T09:00:00Z","payAsYouGo":{"mode":"unlimited","usedCents":250},"partialFailure":null}""");

        var runtime = new GrokQuotaRuntime(corpus.Root, "UTC");
        ProviderOutcome result = await runtime.RefreshAsync(new RefreshContext(GrokCorpus.FixtureClock), CancellationToken.None);
        ProviderSnapshot snapshot = Assert.IsType<ProviderOutcome.Success>(result).Snapshot;
        ProgressMetricSnapshot quota = Assert.Single(snapshot.Metrics.OfType<ProgressMetricSnapshot>());
        Assert.Equal(76m, quota.RemainingPercent);
        Assert.Equal(new DateTimeOffset(2026, 7, 25, 9, 0, 0, TimeSpan.Zero), quota.ResetsAtUtc);
        Assert.Equal(ProgressResetCadence.Weekly, quota.ResetCadence);
        Assert.Equal(GrokCorpus.FixtureClock.GetUtcNow(), snapshot.SourceObservedAtUtc);
        Assert.Equal(2.50m, Assert.Single(snapshot.Metrics.OfType<ScalarMetricSnapshot>()).Value);

        // A fresh reading is reused until a forced refresh; a failed run keeps it as the last good one.
        corpus.WriteUsageCommand("not json");
        Assert.Same(snapshot, Assert.IsType<ProviderOutcome.Success>(await runtime.RefreshAsync(
            new RefreshContext(GrokCorpus.FixtureClock, snapshot), CancellationToken.None)).Snapshot);
        ProviderOutcome.TransientFailure? failure = null;
        foreach (string reply in new[] { "not json", """{"status":"error","partialFailure":"leader unavailable"}""" })
        {
            corpus.WriteUsageCommand(reply);
            failure = Assert.IsType<ProviderOutcome.TransientFailure>(await runtime.RefreshAsync(
                new RefreshContext(GrokCorpus.FixtureClock, snapshot, forceRefresh: true), CancellationToken.None));
            Assert.Same(snapshot, failure.LastGood);
        }

        string Translate(string key) => key switch
        {
            "AppearanceRemainingPercentFormat" => "{0:0.#}",
            "LocalUsageUsdFormat" => "{0}",
            _ => key,
        };
        var current = ProviderQuotaState.Empty with { Snapshot = snapshot };
        GrokQuotaCard card = Assert.IsType<GrokQuotaCard>(GrokQuotaCard.Create(current, GrokCorpus.FixtureClock, Translate));
        Assert.Equal("76", card.Window.CompactRemainingText);
        Assert.True(card.Window.ShowRing);
        Assert.True(GrokQuotaCard.Create(current, GrokCorpus.FixtureClock, Translate,
            new TokenUsage.Core.Appearance.AppearanceSettings(
                TokenUsage.Core.Appearance.AppThemeMode.System,
                TokenUsage.Core.Appearance.AppDensityMode.Regular,
                transparencyAmount: 0,
                TokenUsage.Core.Appearance.UsageDisplayMode.Remaining,
                TokenUsage.Core.Appearance.ResetTimeDisplayMode.Relative,
                quotaDisplay: TokenUsage.Core.Appearance.QuotaDisplayStyle.Bars))?.Window.ShowBar);
        Assert.True(card.HasPayAsYouGo);
        Assert.False(card.Window.HasAttention);

        GrokQuotaCard failed = Assert.IsType<GrokQuotaCard>(GrokQuotaCard.Create(
            current with { Outcome = failure }, GrokCorpus.FixtureClock, Translate));
        Assert.True(failed.Window.HasAttention);
        Assert.Equal("QuotaReadingFailed", failed.Window.Reading!.Status);
        Assert.Equal(failure!.Error.Message.TrimEnd('.'), failed.Window.Reading.Detail);
        Assert.Equal(failed.Window.Reading.Rows[0], failed.Window.Tooltip.Rows[0]);
        Assert.True(failed.Window.Tooltip.Rows[0].IsAttention);
        Assert.Equal("GrokQuotaAttention", failed.Window.AttentionText);

        var afterReset = new FixedTimeProvider(quota.ResetsAtUtc!.Value);
        GrokQuotaCard expired = Assert.IsType<GrokQuotaCard>(GrokQuotaCard.Create(current, afterReset, Translate));
        Assert.True(expired.Window.HasAttention);
        Assert.Equal("GrokQuotaWaitingForReading", expired.Window.RemainingText);
        Assert.False(expired.Window.ShowRing || expired.Window.ShowBar);
        Assert.Equal(44d, expired.Window.IndicatorWidth);
        Assert.False(expired.Window.IsDepleted);
    }

    [Fact]
    public async Task UsageCommandIsNotConfiguredWithoutItsExecutableAndIsKilledOnTimeout()
    {
        using var corpus = new GrokCorpus();
        var runtime = new GrokQuotaRuntime(corpus.Root, "UTC", TimeSpan.FromSeconds(1));
        Assert.IsType<ProviderOutcome.NotConfigured>(await runtime.RefreshAsync(
            new RefreshContext(GrokCorpus.FixtureClock), CancellationToken.None));

        string executable = corpus.WriteUsageCommand("hang");
        DateTimeOffset now = GrokCorpus.FixtureClock.GetUtcNow();
        var lastGood = new ProviderSnapshot(new ProviderId("grok"), "Grok Build", null, now, now, "UTC",
            [new ProgressMetricSnapshot(new MetricId(GrokQuotaRuntime.IncludedMetricId), 10m, 100m, now.AddDays(2),
                new DataProvenance(SourceKind.OfficialLocalApi, MeasurementKind.ProviderReported, "test/1"))],
            CoverageKind.Partial, 1);
        ProviderOutcome.TransientFailure failure = Assert.IsType<ProviderOutcome.TransientFailure>(
            await runtime.RefreshAsync(new RefreshContext(GrokCorpus.FixtureClock, lastGood, forceRefresh: true),
                CancellationToken.None));
        Assert.Same(lastGood, failure.LastGood);
        // Deleting the image is only possible once the timed-out process is gone. Windows signals a
        // killed process before it unmaps its image, so a loaded machine needs a moment for that.
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                File.Delete(executable);
                break;
            }
            catch (UnauthorizedAccessException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
        }
    }

    [Fact]
    public void RootDetectionDoesNotReadFiles()
    {
        string root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        string trap = Path.Combine(root, "auth.json");
        File.WriteAllText(trap, "Bearer private-account@example.test");
        try
        {
            using (var locked = new FileStream(
                       trap, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var source = new GrokUsageEventSource("UTC", grokHomeOverride: root);
                Assert.True(source.IsRootAvailable);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MissingGrokDataIsReportedAsNoData()
    {
        string home = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var source = new GrokUsageEventSource("UTC", homeDirectory: home);

        UsageSourceReadResult result = await source.ReadAsync();

        Assert.False(source.IsRootAvailable);
        Assert.Equal("grok", source.AgentId.Value);
        Assert.Equal(SourceKind.LocalLog, source.SourceKind);
        Assert.Empty(result.Events);
        Assert.Equal(UsageSourceReadStatus.NoData, result.Status);
        Assert.Equal(UsageSourceIssueKind.RootUnavailable, result.Issue);
    }

    [Fact]
    public async Task UsesLatestSessionSnapshotAndEmitsEachModel()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-a",
            Snapshot("2026-07-22T10:00:00Z", 10, 2, model: "old-model"),
            Snapshot(
                "2026-07-22T11:00:00Z",
                999,
                999,
                costUsdTicks: 9_999_999_999,
                modelUsage: new Dictionary<string, object?>
                {
                    ["grok-4.5-build"] = ModelUsage(100, 20, 30, 1_250_000_000),
                    ["grok-4.1-fast"] = ModelUsage(40, 8, 50, 0),
                }));

        GrokUsageEventSource source = corpus.CreateSource();
        UsageSourceReadResult result = await source.ReadAsync();

        Assert.True(source.IsRootAvailable);
        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Collection(
            result.Events.OrderBy(value => value.ModelId.Value),
            usageEvent =>
            {
                Assert.Equal("grok-4.1-fast", usageEvent.ModelId.Value);
                Assert.Equal(new TokenBreakdown(0, 8, 0, 40, 0), usageEvent.Tokens);
                Assert.Equal(CostKind.CatalogEstimated, usageEvent.Cost.Kind);
                Assert.Equal(
                    GrokPricingCatalog.Resolve(
                        "grok-4.1-fast",
                        usageEvent.Tokens,
                        usageEvent.OccurredAtUtc).EstimatedCostUsd,
                    usageEvent.Cost.EstimatedCostUsd);
            },
            usageEvent =>
            {
                Assert.Equal("grok-4.5-build", usageEvent.ModelId.Value);
                Assert.Equal(new TokenBreakdown(70, 20, 0, 30, 0), usageEvent.Tokens);
                Assert.Equal(0.125m, usageEvent.Cost.ReportedCostUsd);
            });
    }

    [Fact]
    public async Task ReadsCurrentSessionUpdateMethodAndUnixTimestamp()
    {
        using var corpus = new GrokCorpus();
        long timestamp = new DateTimeOffset(
            2026,
            7,
            27,
            12,
            0,
            0,
            TimeSpan.Zero).ToUnixTimeSeconds();
        corpus.WriteSession(
            "session-current",
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["method"] = "_x.ai/session/update",
                ["timestamp"] = timestamp,
                ["params"] = new Dictionary<string, object?>
                {
                    ["update"] = new Dictionary<string, object?>
                    {
                        ["usage"] = new Dictionary<string, object?>
                        {
                            ["inputTokens"] = 100L,
                            ["outputTokens"] = 30L,
                            ["cachedReadTokens"] = 30L,
                            ["cacheCreationTokens"] = 15L,
                            ["reasoningTokens"] = 10L,
                            ["costUsdTicks"] = 1_250_000_000L,
                            ["current_model_id"] = "grok-4.5-build",
                            ["usageIsIncomplete"] = false,
                        },
                    },
                },
            }));

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal(
            DateTimeOffset.FromUnixTimeSeconds(timestamp),
            usageEvent.OccurredAtUtc);
        Assert.Equal(new TokenBreakdown(55, 20, 10, 30, 15), usageEvent.Tokens);
        Assert.Equal(130, usageEvent.Tokens.Total);
        Assert.Equal(0.125m, usageEvent.Cost.ReportedCostUsd);
    }

    [Fact]
    public async Task IncompleteCurrentSnapshotKeepsDataAndMarksReadPartial()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-incomplete",
            JsonSerializer.Serialize(new
            {
                method = "_x.ai/session/update",
                timestamp = 1_774_785_600L,
                @params = new
                {
                    update = new
                    {
                        usage = new
                        {
                            inputTokens = 100L,
                            outputTokens = 20L,
                            costUsdTicks = 1_000_000L,
                            current_model_id = "grok-4.5-build",
                            usageIsIncomplete = true,
                        },
                    },
                },
            }));

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();

        Assert.Single(result.Events);
        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
    }

    [Fact]
    public async Task UsesTotalsWhenModelUsageIsEmptyAndKeepsKeysStable()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-totals",
            Snapshot(
                "2026-07-22T11:00:00Z",
                input: 25,
                output: 4,
                cacheRead: 40,
                costUsdTicks: 0,
                model: "GROK-4.5-BUILD"));
        GrokUsageEventSource source = corpus.CreateSource();

        UsageEvent first = Assert.Single((await source.ReadAsync()).Events);
        UsageEvent second = Assert.Single((await source.ReadAsync()).Events);

        Assert.Equal("grok-4.5-build", first.ModelId.Value);
        Assert.Equal(new TokenBreakdown(0, 4, 0, 25, 0), first.Tokens);
        Assert.Equal(CostKind.CatalogEstimated, first.Cost.Kind);
        Assert.Equal(
            GrokPricingCatalog.Resolve("GROK-4.5-BUILD", first.Tokens, first.OccurredAtUtc).EstimatedCostUsd,
            first.Cost.EstimatedCostUsd);
        Assert.Equal(first.EventKey, second.EventKey);
        Assert.Equal(64, first.EventKey.Value.Length);
    }

    [Fact]
    public async Task SessionFallbackLeavesAmbiguousContextTierUnpriced()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-cumulative",
            Snapshot("2026-07-22T11:00:00Z", 300_000, 1_000, costUsdTicks: 0));

        UsageEvent sessionEvent = Assert.Single(
            (await corpus.CreateSource().ReadAsync()).Events);

        Assert.Equal(CostKind.Unavailable, sessionEvent.Cost.Kind);
        Assert.Null(sessionEvent.Cost.EstimatedCostUsd);
    }

    [Fact]
    public async Task UnchangedSessionFilesReplayCachedEventsWithoutRereading()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession("session-a", Snapshot("2026-07-22T11:00:00Z", 100, 10));
        corpus.WriteSession("session-b", Snapshot("2026-07-22T12:00:00Z", 200, 20));
        GrokUsageEventSource source = corpus.CreateSource(withCheckpoint: true);

        IReadOnlyList<UsageEvent> first = (await source.ReadAsync()).Events;
        Assert.Equal(2, first.Count);

        // Rewrite session-a with different numbers, the same byte length, and the
        // original last-write time: a checkpoint hit must keep the cached events
        // even though the bytes on disk changed.
        string sessionAUpdates = Path.Combine(
            corpus.Root, "sessions", "cwd", "session-a", "updates.jsonl");
        DateTime originalWrite = File.GetLastWriteTimeUtc(sessionAUpdates);
        string different = Snapshot("2026-07-22T11:00:00Z", 999, 99);
        // Two trailing spaces replace the CRLF WriteAllLines added, so the file
        // keeps the exact byte length the checkpoint recorded.
        File.WriteAllText(sessionAUpdates, different.PadRight(different.Length + 2));
        File.SetLastWriteTimeUtc(sessionAUpdates, originalWrite);

        IReadOnlyList<UsageEvent> second = (await source.ReadAsync()).Events;

        Assert.Equal(first.OrderBy(item => item.EventKey.Value), second.OrderBy(item => item.EventKey.Value));
        UsageEvent replayed = Assert.Single(second, item => item.Tokens.Input == 100);
        Assert.Equal(10, replayed.Tokens.Output);

        // A parser upgrade must re-read even a file whose checkpoint metadata is unchanged.
        string checkpoint = Path.Combine(corpus.Root, "checkpoints", "grok-usage.v1.json");
        File.WriteAllText(checkpoint, File.ReadAllText(checkpoint).Replace(
            GrokUsageEventSource.ParserVersion, "grok-local/8", StringComparison.Ordinal));
        UsageEvent reparsed = Assert.Single((await corpus.CreateSource(withCheckpoint: true).ReadAsync()).Events,
            item => item.Tokens.Input == 999);
        Assert.Equal(replayed.EventKey, reparsed.EventKey);
        Assert.Equal(GrokUsageEventSource.ParserVersion, reparsed.ParserVersion);
    }

    [Fact]
    public async Task ChangedSessionFileRefreshesItsEventOnTheNextRead()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession("session-a", Snapshot("2026-07-22T11:00:00Z", 100, 10));
        GrokUsageEventSource source = corpus.CreateSource(withCheckpoint: true);
        Assert.Single((await source.ReadAsync()).Events);

        string sessionAUpdates = Path.Combine(
            corpus.Root, "sessions", "cwd", "session-a", "updates.jsonl");
        File.WriteAllText(sessionAUpdates, Snapshot("2026-07-22T13:00:00Z", 500, 50));
        File.SetLastWriteTimeUtc(sessionAUpdates, DateTime.UtcNow);

        UsageEvent updated = Assert.Single((await source.ReadAsync()).Events);
        Assert.Equal(500, updated.Tokens.Input);
    }

    [Fact]
    public async Task ShrunkSessionFileRereadsInsteadOfReplayingStaleCache()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-a",
            Snapshot("2026-07-22T11:00:00Z", 100_000, 1_000).PadRight(2_000));
        GrokUsageEventSource source = corpus.CreateSource(withCheckpoint: true);
        UsageEvent first = Assert.Single((await source.ReadAsync()).Events);
        Assert.Equal(100_000, first.Tokens.Input);

        string sessionAUpdates = Path.Combine(
            corpus.Root, "sessions", "cwd", "session-a", "updates.jsonl");
        File.WriteAllText(sessionAUpdates, Snapshot("2026-07-22T11:00:00Z", 42, 4));
        File.SetLastWriteTimeUtc(sessionAUpdates, DateTime.UtcNow);

        UsageEvent second = Assert.Single((await source.ReadAsync()).Events);
        Assert.Equal(42, second.Tokens.Input);
    }

    [Fact]
    public async Task DeletedSessionsStayCollectedAndNewSessionsMergeAfterCleanup()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession("session-a", Snapshot("2026-07-22T11:00:00Z", 100, 10));
        corpus.WriteSession("session-b", Snapshot("2026-07-22T12:00:00Z", 200, 20));
        GrokUsageEventSource source = corpus.CreateSource(withCheckpoint: true);
        Assert.Equal(2, (await source.ReadAsync()).Events.Count);
        var refresh = new LocalUsageRefresh(Path.Combine(corpus.Root, "usage.db"), source, GrokCorpus.FixtureClock);
        Assert.Equal(330, (await refresh.RefreshAsync()).Rollups.Sum(row => row.Tokens.Total));

        Directory.Delete(Path.Combine(corpus.Root, "sessions", "cwd", "session-a"), true);

        UsageEvent remaining = Assert.Single((await source.ReadAsync()).Events);
        Assert.Equal(200, remaining.Tokens.Input);
        Assert.Equal(330, (await refresh.RefreshAsync()).Rollups.Sum(row => row.Tokens.Total));
        Directory.Delete(Path.Combine(corpus.Root, "sessions"), true);
        Assert.Equal(330, (await refresh.RefreshAsync()).Rollups.Sum(row => row.Tokens.Total));
        corpus.WriteSession("session-new", Snapshot("2026-07-22T12:00:00Z", 300, 30));
        for (int repeat = 0; repeat < 2; repeat++)
        {
            var merged = await refresh.RefreshAsync();
            Assert.Equal(660, merged.Rollups.Sum(row => row.Tokens.Total));
            Assert.Equal(3, merged.Rollups.Sum(row => row.EventCount));
        }
    }

    [Fact]
    public async Task SessionKeysIncludeTheRelativeWorkingDirectory()
    {
        using var corpus = new GrokCorpus();
        string snapshot = Snapshot("2026-07-22T11:00:00Z", 25, 4);
        corpus.WriteSessionInCwd("cwd-a", "same-session", snapshot);
        corpus.WriteSessionInCwd("cwd-b", "same-session", snapshot);

        IReadOnlyList<UsageEvent> events = (await corpus.CreateSource().ReadAsync()).Events;

        Assert.Equal(2, events.Count);
        Assert.Equal(2, events.Select(value => value.EventKey).Distinct().Count());
    }

    [Fact]
    public async Task UnifiedLogTakesPriorityOverSessionSnapshots()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-preferred",
            Snapshot("2026-07-22T11:00:00Z", 25, 4, model: "grok-session-model"));
        corpus.WriteUnified(
            "{\"ts\":\"2026-06-17T11:00:00Z\",\"pid\":1,\"msg\":\"shell.turn.inference_done\",\"ctx\":{\"prompt_tokens\":1,\"completion_tokens\":1}}",
            "{\"ts\":\"2026-07-22T10:00:00Z\",\"pid\":1,\"msg\":\"model changed\",\"ctx\":{\"model\":\"grok-fallback-model\"}}",
            "{\"ts\":\"2026-07-22T10:01:00Z\",\"pid\":1,\"msg\":\"shell.turn.inference_done\",\"ctx\":{\"prompt_tokens\":100,\"completion_tokens\":20}}");

        UsageEvent usageEvent = Assert.Single(
            (await corpus.CreateSource(clock: GrokCorpus.FixtureClock).ReadAsync()).Events);

        Assert.Equal("grok-fallback-model", usageEvent.ModelId.Value);
    }

    [Fact]
    public async Task SelfContainedSessionWithoutSummaryIsStillCounted()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession("child", Snapshot("2026-07-22T11:00:00Z", 25, 4, model: "grok-4.5"));
        File.Delete(Path.Combine(corpus.Root, "sessions", "cwd", "child", "summary.json"));

        UsageSourceReadResult result = await corpus.CreateSource(maximumFiles: 1).ReadAsync();

        UsageEvent usageEvent = Assert.Single(result.Events);
        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal("grok-4.5", usageEvent.ModelId.Value);
        Assert.Equal(new TokenBreakdown(25, 4, 0, 0, 0), usageEvent.Tokens);
    }

    [Fact]
    public async Task RotatedUnifiedLogFallsBackToSessionSnapshots()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-history",
            Snapshot(
                "2026-08-09T11:00:00Z",
                250,
                40,
                costUsdTicks: 2_500_000_000,
                model: "grok-4.6-build"));
        corpus.WriteUnified(
            "{\"ts\":\"2026-08-25T10:00:00Z\",\"pid\":1,\"msg\":\"model changed\",\"ctx\":{\"model\":\"grok-4.6\"}}",
            "{\"ts\":\"2026-08-25T10:01:00Z\",\"pid\":1,\"msg\":\"shell.turn.inference_done\",\"ctx\":{\"prompt_tokens\":100,\"completion_tokens\":20}}");

        UsageSourceReadResult result = await corpus.CreateSource(
            clock: new FixedTimeProvider(
                new DateTimeOffset(2026, 8, 25, 12, 0, 0, TimeSpan.Zero)))
            .ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal("grok-4.6-build", usageEvent.ModelId.Value);
        Assert.Equal(new TokenBreakdown(250, 40, 0, 0, 0), usageEvent.Tokens);
        Assert.Equal(CostKind.ProviderReported, usageEvent.Cost.Kind);
        Assert.Equal(0.25m, usageEvent.Cost.ReportedCostUsd);
    }

    [Fact]
    public async Task UnreadableUnifiedLogFallsBackToSessionSnapshots()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteUnified(new string('x', 2_000));
        corpus.WriteSession(
            "session-fallback",
            Snapshot("2026-07-22T11:00:00Z", 25, 4, model: "session-model"));

        UsageSourceReadResult result = await corpus.CreateSource(
            maximumLineCharacters: 512).ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
        Assert.Equal("session-model", usageEvent.ModelId.Value);
    }

    [Fact]
    public async Task ReadsAndPricesUnifiedAsPrimarySource()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteUnified(
            "{\"ts\":\"2026-07-22T10:00:00Z\",\"pid\":7,\"msg\":\"model catalog: notifying clients\",\"ctx\":{\"current_model_id\":\"grok-build\"}}",
            "{\"ts\":\"2026-07-22T10:01:00Z\",\"pid\":7,\"msg\":\"shell.turn.inference_done\",\"ctx\":{\"prompt_tokens\":100,\"cached_prompt_tokens\":30,\"completion_tokens\":20,\"reasoning_tokens\":5}}");

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal(new TokenBreakdown(70, 15, 5, 30, 0), usageEvent.Tokens);
        Assert.Equal(CostKind.CatalogEstimated, usageEvent.Cost.Kind);
        Assert.Equal(0.000116m, usageEvent.Cost.EstimatedCostUsd);
        Assert.Equal(GrokPricingCatalog.Version, usageEvent.Cost.CatalogVersion);
        Assert.Equal(CoverageKind.Partial, usageEvent.Coverage);
        Assert.Equal(GrokUsageEventSource.ParserVersion, corpus.CreateSource().EventParserVersion);
        Assert.Equal(35, corpus.CreateSource().ReconciliationWindowDays);
    }

    [Fact]
    public async Task TurnWhoseModelIsNotInTheLogKeepsItsTokensWithoutAPrice()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteUnified(
            "{\"ts\":\"2026-07-22T10:00:00Z\",\"pid\":7,\"msg\":\"model changed\",\"ctx\":{\"model\":\"grok-build\"}}",
            "{\"ts\":\"2026-07-22T10:01:00Z\",\"pid\":7,\"msg\":\"shell.turn.inference_done\",\"ctx\":{\"prompt_tokens\":100,\"completion_tokens\":20}}",
            "{\"ts\":\"2026-07-22T10:02:00Z\",\"pid\":9,\"msg\":\"shell.turn.inference_done\",\"ctx\":{\"prompt_tokens\":40,\"completion_tokens\":8}}");

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();

        Assert.Equal(2, result.Events.Count);
        UsageEvent unnamed = Assert.Single(
            result.Events,
            item => item.ModelId.Value == GrokUsageEventSource.UnknownModel);
        Assert.Equal(new TokenBreakdown(40, 8, 0, 0, 0), unnamed.Tokens);
        Assert.Equal(CostKind.Unavailable, unnamed.Cost.Kind);
        Assert.Equal(CoverageKind.Unpriced, unnamed.Coverage);
    }

    [Fact]
    public async Task InferenceDoneUsesTheModelIdOnTheTurnContext()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteUnified(
            "{\"ts\":\"2026-07-22T10:00:00Z\",\"pid\":11,\"msg\":\"model changed\",\"ctx\":{\"model\":\"grok-build\"}}",
            "{\"ts\":\"2026-07-22T10:01:00Z\",\"pid\":11,\"msg\":\"shell.turn.inference_done\",\"ctx\":{\"current_model_id\":\"grok-4.5\",\"prompt_tokens\":100,\"completion_tokens\":20}}");

        UsageEvent usageEvent = Assert.Single((await corpus.CreateSource().ReadAsync()).Events);

        Assert.Equal("grok-4.5", usageEvent.ModelId.Value);
        Assert.Equal(CostKind.CatalogEstimated, usageEvent.Cost.Kind);
        Assert.Equal(0.00032m, usageEvent.Cost.EstimatedCostUsd);
    }

    [Fact]
    public async Task BadUsageAndScanLimitsReturnPartialWithoutLosingValidData()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-partial",
            "{\"method\":\"params.update\",\"params\":{\"update\":{\"usage\":",
            Snapshot("2026-07-22T11:00:00Z", 25, 4));

        UsageSourceReadResult malformed = await corpus.CreateSource().ReadAsync();
        UsageSourceReadResult limited = await corpus.CreateSource(maximumFiles: 1).ReadAsync();

        Assert.Single(malformed.Events);
        Assert.Equal(UsageSourceReadStatus.Partial, malformed.Status);
        Assert.Empty(limited.Events);
        Assert.Equal(UsageSourceReadStatus.Partial, limited.Status);
    }

    [Fact]
    public async Task OversizedLinesAreSkippedAndCancellationIsObserved()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-large",
            "{\"usage\":\"" + new string('x', 2_000) + "\"}",
            Snapshot("2026-07-22T11:00:00Z", 25, 4));
        GrokUsageEventSource source = corpus.CreateSource(maximumLineCharacters: 512);

        UsageSourceReadResult result = await source.ReadAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Single(result.Events);
        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.ReadAsync(cancellation.Token));
    }

    [Fact]
    public async Task LargeSessionUsesTheLatestSnapshotFromTheBoundedTail()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-large-tail",
            Snapshot("2026-07-22T10:00:00Z", 10, 2, model: "old-model"),
            new string('x', 5 * 1024 * 1024),
            Snapshot(
                "2026-07-22T11:00:00Z",
                25,
                4,
                model: "latest-model",
                modelUsage: new Dictionary<string, object?>
                {
                    ["latest-model"] = ModelUsage(25, 4, 0),
                }));

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal("latest-model", usageEvent.ModelId.Value);
        Assert.Equal(new TokenBreakdown(25, 4, 0, 0, 0), usageEvent.Tokens);
    }

    [Fact]
    public async Task IgnoresCredentialAndChatFiles()
    {
        using var corpus = new GrokCorpus();
        File.WriteAllText(Path.Combine(corpus.Root, "auth.json"), "forbidden and invalid");
        File.WriteAllText(Path.Combine(corpus.Root, "chat_history.jsonl"), "forbidden and invalid");

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();

        Assert.Empty(result.Events);
        Assert.Equal(UsageSourceReadStatus.NoData, result.Status);
        Assert.Equal(UsageSourceIssueKind.Empty, result.Issue);
    }

    [Fact]
    public async Task InvalidModelBreakdownMarksAnOtherwiseReadableSnapshotPartial()
    {
        using var corpus = new GrokCorpus();
        corpus.WriteSession(
            "session-partial-models",
            Snapshot(
                "2026-07-22T11:00:00Z",
                100,
                20,
                modelUsage: new Dictionary<string, object?>
                {
                    ["grok-4.5-build"] = ModelUsage(100, 20, 0, 1_000_000),
                    ["broken-model"] = new { inputTokens = -1, outputTokens = 2 },
                }));

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();

        Assert.Single(result.Events);
        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
    }

    [Fact]
    public async Task InvalidGrokHomeFallsBackToTheDefaultRoot()
    {
        using var corpus = new GrokCorpus();
        var source = new GrokUsageEventSource(
            "UTC",
            homeDirectory: corpus.Root,
            grokHomeOverride: "\0invalid");

        UsageSourceReadResult result = await source.ReadAsync();

        Assert.Equal(UsageSourceReadStatus.NoData, result.Status);
    }

    private static Dictionary<string, object?> ModelUsage(
        long inputTokens,
        long outputTokens,
        long cacheReadInputTokens,
        long? costUsdTicks = null) => new Dictionary<string, object?>
        {
            ["inputTokens"] = inputTokens,
            ["outputTokens"] = outputTokens,
            ["cachedReadTokens"] = cacheReadInputTokens,
            ["costUsdTicks"] = costUsdTicks,
        };

    private static string Snapshot(
        string timestamp,
        long input,
        long output,
        long cacheRead = 0,
        long? costUsdTicks = null,
        string model = "grok-4.5-build",
        Dictionary<string, object?>? modelUsage = null)
    {
        var usage = new Dictionary<string, object?>
        {
            ["inputTokens"] = input,
            ["outputTokens"] = output,
            ["cacheReadInputTokens"] = cacheRead,
            ["current_model_id"] = model,
        };
        if (costUsdTicks is long ticks)
        {
            usage["costUsdTicks"] = ticks;
        }

        if (modelUsage is not null)
        {
            usage["modelUsage"] = modelUsage;
        }

        return JsonSerializer.Serialize(
            new Dictionary<string, object?>
            {
                ["method"] = "params.update",
                ["params"] = new Dictionary<string, object?>
                {
                    ["update"] = new Dictionary<string, object?>
                    {
                        ["timestamp"] = timestamp,
                        ["usage"] = usage,
                    },
                },
            });
    }

    private sealed class GrokCorpus : IDisposable
    {
        private readonly string _path = Path.Combine(
            Path.GetTempPath(),
            "tokenusage-grok-corpus",
            Guid.NewGuid().ToString("N"));

        public GrokCorpus() => Directory.CreateDirectory(Path.Combine(_path, "sessions"));

        public string Root => _path;

        public GrokUsageEventSource CreateSource(
            int maximumFiles = 100,
            int maximumLineCharacters = 8 * 1024 * 1024,
            TimeProvider? clock = null,
            bool withCheckpoint = false) => new(
            "UTC",
            homeDirectory: _path,
            grokHomeOverride: _path,
            maximumFiles: maximumFiles,
            maximumLineCharacters: maximumLineCharacters,
            checkpointPath: withCheckpoint
                ? Path.Combine(_path, "checkpoints", "grok-usage.v1.json")
                : null,
            clock: clock ?? FixtureClock);

        public static TimeProvider FixtureClock { get; } = new FixedTimeProvider(
            new DateTimeOffset(2026, 7, 22, 12, 0, 0, TimeSpan.Zero));

        public void WriteSession(string id, params string[] lines)
            => WriteSessionInCwd("cwd", id, lines);

        public void WriteSessionInCwd(string cwd, string id, params string[] lines)
        {
            string session = Directory.CreateDirectory(
                Path.Combine(_path, "sessions", cwd, id)).FullName;
            File.WriteAllText(
                Path.Combine(session, "summary.json"),
                "{\"updated_at\":\"2026-07-22T11:00:00Z\",\"current_model_id\":\"grok-4.5-build\"}");
            File.WriteAllLines(Path.Combine(session, "updates.jsonl"), lines);
        }

        public void WriteUnified(params string[] lines)
        {
            string logs = Directory.CreateDirectory(Path.Combine(_path, "logs")).FullName;
            File.WriteAllLines(Path.Combine(logs, "unified.jsonl"), lines);
        }

        /// <summary>Puts the fake host in bin as grok.exe, with the reply its usage command prints.</summary>
        public string WriteUsageCommand(string reply)
        {
            string bin = Directory.CreateDirectory(Path.Combine(_path, "bin")).FullName;
            string executable = Path.Combine(bin, "grok.exe");
            if (!File.Exists(executable))
            {
                foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "FakeCodex"), "codex.*"))
                {
                    string name = Path.GetFileName(file);
                    File.Copy(file, Path.Combine(bin, name == "codex.exe" ? "grok.exe" : name));
                }
            }

            File.WriteAllText(Path.Combine(bin, "grok-usage.txt"), reply);
            return executable;
        }
        public void Dispose() => Directory.Delete(_path, recursive: true);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow.ToUniversalTime();
    }
}
