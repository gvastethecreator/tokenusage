using TokenUsage.App.Services;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.App.ViewModels.Sample;
using TokenUsage.App.ViewModels.Surfaces;
using TokenUsage.Core.Alerts;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Cache;
using TokenUsage.Core.Layout;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Session;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Catalog;
using TokenUsage.Providers.Claude;

namespace TokenUsage.Providers.Tests.Sessions;

public sealed class SessionModuleTests
{
    [Fact]
    public async Task AppearanceSessionInitializeAndSaveRoundTripsSettings()
    {
        using var folder = new TemporaryFolder();
        string path = Path.Combine(folder.Root, AppearanceSettingsStore.DefaultFileName);
        var store = new AppearanceSettingsStore(path, TimeProvider.System);
        var session = new AppearanceSession(store);

        await session.InitializeAsync();
        Assert.Equal(AppearanceSessionLoadKind.Defaults, session.LastLoadKind);
        Assert.True(session.IsEditable);

        var settings = new AppearanceSettings(
            AppThemeMode.Dark,
            AppDensityMode.Compact,
            transparencyAmount: 45,
            UsageDisplayMode.Used,
            ResetTimeDisplayMode.Exact);
        AppearanceSessionSaveKind save = await session.SaveAsync(settings);
        Assert.Equal(AppearanceSessionSaveKind.Saved, save);
        Assert.Equal(AppThemeMode.Dark, session.Settings.Theme);

        var reloaded = new AppearanceSession(store);
        await reloaded.InitializeAsync();
        Assert.Equal(AppearanceSessionLoadKind.Loaded, reloaded.LastLoadKind);
        Assert.Equal(AppThemeMode.Dark, reloaded.Settings.Theme);
        Assert.Equal(AppDensityMode.Compact, reloaded.Settings.Density);
        Assert.Equal(45, reloaded.Settings.TransparencyAmount);
    }

    [Fact]
    public async Task AppearanceSurfaceOwnsBindableSelectionAndSerialSave()
    {
        using var folder = new TemporaryFolder();
        string path = Path.Combine(folder.Root, AppearanceSettingsStore.DefaultFileName);
        var session = new AppearanceSession(
            new AppearanceSettingsStore(path, TimeProvider.System));
        var surface = new AppearanceSurfaceViewModel(session, key => key);
        await surface.Initialization;

        // Dragging the transparency slider previews on every window; releasing it saves.
        surface.PreviewTransparencyAmount(70);
        Assert.Equal(70, surface.Settings.TransparencyAmount);
        Assert.False(surface.IsBusy);
        Assert.False(File.Exists(path));
        surface.TransparencyAmount = 70;
        surface.SelectedTheme = surface.ThemeOptions.Single(option =>
            option.Value == AppThemeMode.Light);
        Assert.True(surface.CanChangeTheme);
        surface.SelectedTheme = surface.ThemeOptions.Single(option =>
            option.Value == AppThemeMode.Dark);
        surface.SelectedDensity = surface.DensityOptions.Single(option =>
            option.Value == AppDensityMode.Compact);
        surface.SelectedDashboardVisualization = surface.DashboardVisualizationOptions.Single(
            option => option.Value == DashboardVisualizationMode.Heatmap);
        Assert.Equal(7, surface.SelectedDashboardPeriod.Value);
        surface.SelectedDashboardPeriod = surface.DashboardPeriodOptions.Single(option => option.Value == 30);
        Assert.Equal(30, surface.Settings.DashboardPeriodDays);
        surface.SelectedQuotaDisplay = surface.QuotaDisplayOptions.Single(option => option.Value == QuotaDisplayStyle.Numbers);
        surface.SelectedBackdropType = surface.BackdropOptions.Single(option => option.Value == BackdropType.MicaAlt);
        surface.SelectedTintSource = surface.TintSourceOptions.Single(option => option.Value == SurfaceTintSource.Custom);
        surface.CustomTintRgb = 0x204080;
        surface.TintStrength = 80;
        surface.PreviewTransparencyAmount(72);
        Assert.Equal(BackdropType.MicaAlt, surface.Settings.BackdropType);
        Assert.Equal(new SurfaceTintSettings(SurfaceTintSource.Custom, 80, 0x204080), surface.Settings.SurfaceTint);
        surface.TransparencyAmount = 70;
        surface.PreviewTint(55, 0x304060);
        Assert.Equal(55, surface.Settings.SurfaceTint.Strength);
        Assert.Equal(0x304060u, surface.Settings.SurfaceTint.CustomRgb);
        surface.CustomTintRgb = 0x304060;
        surface.TintStrength = 55;

        await surface.WaitForPendingSaveAsync();

        Assert.Equal(AppThemeMode.Dark, surface.Settings.Theme);
        Assert.Equal(AppDensityMode.Compact, surface.Settings.Density);
        Assert.Equal(
            DashboardVisualizationMode.Heatmap,
            surface.Settings.DashboardVisualization);
        Assert.Equal(QuotaDisplayStyle.Numbers, surface.Settings.QuotaDisplay);
        Assert.True(surface.IsEditable);
        var reloaded = new AppearanceSession(
            new AppearanceSettingsStore(path, TimeProvider.System));
        await reloaded.InitializeAsync();
        Assert.Equal(QuotaDisplayStyle.Numbers, reloaded.Settings.QuotaDisplay);
        Assert.Equal(30, reloaded.Settings.DashboardPeriodDays);
        Assert.Equal(BackdropType.MicaAlt, reloaded.Settings.BackdropType);
        Assert.Equal(new SurfaceTintSettings(SurfaceTintSource.Custom, 55, 0x304060), reloaded.Settings.SurfaceTint);
        Assert.Equal(70, reloaded.Settings.TransparencyAmount);
        Assert.Equal(AppThemeMode.Dark, reloaded.Settings.Theme);
        Assert.Equal(AppDensityMode.Compact, reloaded.Settings.Density);
        Assert.Equal(
            DashboardVisualizationMode.Heatmap,
            reloaded.Settings.DashboardVisualization);
    }

    [Fact]
    public void GeneralOptionsSurfaceOwnsSampleState()
    {
        var surface = new GeneralOptionsViewModel(key => key);
        int modeChanges = 0;
        int scenarioChanges = 0;
        surface.SampleModeChanged += (_, _) => modeChanges++;
        surface.SampleScenarioChanged += (_, _) => scenarioChanges++;

        surface.IsSampleModeEnabled = true;
        surface.SelectedSampleScenario = surface.SampleScenarios.Single(option =>
            option.Value == SampleScenario.Partial);

        Assert.True(surface.IsSampleScenarioEnabled);
        Assert.Equal(SampleScenario.Partial, surface.SelectedSampleScenario.Value);
        Assert.Equal(1, modeChanges);
        Assert.Equal(1, scenarioChanges);
    }

    [Fact]
    public async Task ClaudeRecoveryKeepsFinalResultAfterQueuedProgress()
    {
        var surface = new GeneralOptionsViewModel(key => key);
        var context = new QueuedProgressContext();
        int writes = 0;
        surface.BindClaudeActions(() => { }, () => Task.CompletedTask, (dryRun, progress, token) =>
        {
            if (!dryRun) writes++;
            progress.Report("2 added");
            return Task.FromResult(new ClaudeRecoveryResult(dryRun ? "Preview: 2 missing" : "2 added", 2, Completed: true));
        });
        Assert.False(surface.RecoverClaudeHistoryCommand.CanExecute(null));
        await surface.RecoverClaudeHistoryCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
        SynchronizationContext? previous = SynchronizationContext.Current;
        Task command;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            command = surface.PreviewClaudeRecoveryCommand.ExecuteAsync(null);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        await command;
        context.Drain();
        Assert.False(surface.IsRecoveringClaudeHistory);
        Assert.Equal("Preview: 2 missing", surface.ClaudeRecoveryStatus);
        Assert.Equal(0, writes);
        Assert.True(surface.RecoverClaudeHistoryCommand.CanExecute(null));
        await surface.RecoverClaudeHistoryCommand.ExecuteAsync(null);
        Assert.Equal(1, writes);
        Assert.False(surface.RecoverClaudeHistoryCommand.CanExecute(null));
    }

    [Fact]
    public async Task NotificationsOptionsPersistsQuotaAlertControlsWithoutChangingHealthKinds()
    {
        using var folder = new TemporaryFolder();
        string path = Path.Combine(folder.Root, AlertSettingsStore.DefaultFileName);
        var store = new AlertSettingsStore(path);
        await store.SaveAsync(new AlertSettings(
            enabled: false,
            quotaThresholdPercent: 20,
            quotaThresholdEnabled: true,
            exhaustionForecastEnabled: true,
            staleDataEnabled: false,
            credentialFailureEnabled: true));
        var surface = new NotificationsOptionsViewModel(store);
        await surface.Initialization;

        surface.AreAlertsEnabled = true;
        surface.QuotaAlertThresholdPercent = 15;
        surface.IsQuotaThresholdAlertEnabled = false;
        surface.IsExhaustionForecastAlertEnabled = false;
        surface.IsStaleDataAlertEnabled = true;
        surface.IsCredentialFailureAlertEnabled = false;
        await surface.WaitForPendingAlertSaveAsync();

        AlertSettings saved = await store.LoadAsync();
        Assert.True(saved.Enabled);
        Assert.Equal(15, saved.QuotaThresholdPercent);
        Assert.False(saved.QuotaThresholdEnabled);
        Assert.False(saved.ExhaustionForecastEnabled);
        Assert.True(saved.StaleDataEnabled);
        Assert.False(saved.CredentialFailureEnabled);
    }

    [Fact]
    public void ProviderStatusListsDetectedSourcesFirstAndFocusExpandsTheRest()
    {
        var surface = new ProviderStatusSurfaceViewModel(key => key);
        surface.Update(
            codexOutcome: null,
            hasPublishedDashboard: false,
            SampleDataState.Idle,
            [
                new ProviderStatusRow("amp", "Amp", "Not found", "Refresh", [], "ProviderStatus.amp")
                { StatusKind = ProviderStatusKind.Missing },
                new ProviderStatusRow("hermes", "Hermes", "Detected", "Refresh", [], "ProviderStatus.hermes")
                { StatusKind = ProviderStatusKind.Available },
            ]);

        Assert.Contains(surface.PrimaryProviders, provider => provider.ProviderId == "hermes");
        Assert.Equal(["amp"], surface.AdditionalProviders.Select(provider => provider.ProviderId));
        surface.FocusProvider("amp");

        Assert.Equal("amp", surface.FocusedProviderId);
        Assert.True(surface.IsAdditionalProvidersExpanded);
    }

    [Fact]
    public async Task FixIssuesRepairsHooksRecoversHistoryRefreshesAndReportsWhatIsLeft()
    {
        static string Text(string key) => key.EndsWith("Format", StringComparison.Ordinal) ? key + ":{0}" : key;
        var general = new GeneralOptionsViewModel(Text);
        int toAdd = 3;
        var recoveries = new List<bool>();
        general.BindClaudeActions(() => { }, () => Task.CompletedTask, (dryRun, _, _) =>
        {
            recoveries.Add(dryRun);
            return Task.FromResult(new ClaudeRecoveryResult(string.Empty, toAdd, Completed: true));
        });
        var surface = new ProviderStatusSurfaceViewModel(Text);
        var partial = new ProviderStatusRow("amp", "Amp", "Detected", "Refresh", [], "ProviderStatus.amp")
        {
            StatusKind = ProviderStatusKind.Partial,
        };
        ProviderStatusRow afterRefresh = partial with { StatusKind = ProviderStatusKind.Available };
        int refreshes = 0;
        surface.BindRefresh(() =>
        {
            refreshes++;
            surface.Update(null, true, SampleDataState.Fresh, [afterRefresh]);
            return Task.CompletedTask;
        });
        var missingHooks = new List<string> { "grok" };
        int installs = 0;
        surface.BindFixes(general, new ProviderHookRepair(() => missingHooks.ToArray(), ids =>
        {
            Assert.Equal(["grok"], ids);
            installs++;
            missingHooks.Clear();
        }));
        Assert.True(surface.ShowFixIssues);
        surface.Update(null, true, SampleDataState.Fresh, [partial]);

        await surface.FixIssuesCommand.ExecuteAsync(null);

        Assert.Equal([true, false], recoveries);
        Assert.Equal((1, 1), (installs, refreshes));
        Assert.Equal(
            "ProviderFixHooksFormat:LocalUsageAgentGrok ProviderFixHistoryFormat:3 ProviderFixRefreshedFormat:Amp",
            surface.FixStatus);
        Assert.False(surface.ShowFixIssues || surface.IsFixing);

        // With background collection off a missing hook is not an issue, and is reported, never written.
        // A failing step is shown on the status line instead of reaching the dispatcher.
        toAdd = 0;
        missingHooks.Add("claude");
        general.IsBackgroundCollectionEnabled = false;
        Assert.False(surface.ShowFixIssues);
        afterRefresh = partial;
        surface.Update(null, true, SampleDataState.Fresh, [partial]);
        await surface.FixIssuesCommand.ExecuteAsync(null);
        Assert.Equal(1, installs);
        Assert.Equal(
            "ProviderFixNeedsYouFormat:ProviderFixHooksOff; ProviderFixStillFormat:Amp",
            surface.FixStatus);
        surface.UnbindRefresh();
        surface.BindRefresh(() => throw new InvalidOperationException("Refresh failed."));
        await surface.FixIssuesCommand.ExecuteAsync(null);
        Assert.Equal("ProviderFixFailedFormat:Refresh failed.", surface.FixStatus);
        Assert.True(surface.ShowFixIssues);
    }

    [Fact]
    public void OptionsNavigationOwnsDepthAndCloseRequest()
    {
        var navigation = new OptionsNavigationViewModel();
        int closeRequests = 0;
        navigation.CloseRequested += (_, _) => closeRequests++;

        navigation.ShowProvidersCommand.Execute(null);
        navigation.ShowProviderStatusCommand.Execute(null);
        navigation.NavigateBackCommand.Execute(null);
        Assert.Equal(OptionsSection.Providers, navigation.ActiveSection);

        navigation.NavigateBackCommand.Execute(null);
        Assert.Equal(OptionsSection.Home, navigation.ActiveSection);
        navigation.NavigateBackCommand.Execute(null);
        Assert.Equal(1, closeRequests);
    }

    [Fact]
    public async Task PersonalizationSurfaceOwnsProjectionMutationAndUndo()
    {
        using var folder = new TemporaryFolder();
        var editor = new DashboardLayoutEditor(new DashboardLayoutStore(
            Path.Combine(folder.Root, DashboardLayoutStore.DefaultFileName),
            TimeProvider.System));
        var surface = new PersonalizationSurfaceViewModel(editor, key => key);
        await surface.Initialization;
        DashboardSnapshot dashboard = SampleDashboardCatalog.Create(
            SampleScenario.Normal,
            key => key);
        _ = surface.Apply(dashboard);
        surface.LayoutChanged += (_, _) => _ = surface.Apply(dashboard);

        await surface.SetProviderVisibleAsync("codex", isVisible: false);

        Assert.False(surface.Providers.Single(provider => provider.ProviderId == "codex").IsVisible);
        Assert.True(surface.CanUndo);
        await surface.UndoAsync();
        Assert.True(surface.Providers.Single(provider => provider.ProviderId == "codex").IsVisible);
    }

    [Fact]
    public async Task ProviderStatusSurfaceOwnsRowsAndRefreshCommand()
    {
        int refreshCalls = 0;
        var surface = new ProviderStatusSurfaceViewModel(key => key);
        surface.BindRefresh(
            () =>
            {
                refreshCalls++;
                return Task.CompletedTask;
            });
        var local = new ProviderStatusRow(
            "grok",
            "Grok",
            "Detected",
            "Refresh",
            [],
            "ProviderStatus.grok");
        var localCodex = new ProviderStatusRow(
            "codex",
            "Codex",
            "Detected",
            "Refresh",
            [
                new("Quota", "Unused", "ProviderStatus.codex.Quota"),
                new("Usage", "Complete", "ProviderStatus.codex.Usage"),
                new("Spend", "Estimated", "ProviderStatus.codex.Spend"),
                new("Coverage", "100%", "ProviderStatus.codex.Coverage"),
            ],
            "ProviderStatus.codex");

        surface.Update(
            codexOutcome: null,
            hasPublishedDashboard: false,
            SampleDataState.Idle,
            [localCodex, local]);
        await surface.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["codex", "grok"], surface.Providers.Select(provider => provider.ProviderId));
        Assert.Equal(
            ["codex", "grok"],
            surface.PrimaryProviders.Select(provider => provider.ProviderId));
        Assert.Empty(surface.AdditionalProviders);
        Assert.False(surface.HasAdditionalProviders);
        ProviderStatusRow codex = surface.Providers[0];
        Assert.Equal("Detected", codex.RootState);
        Assert.Equal(
            "ProviderStatusUnavailable",
            codex.Capabilities.Single(capability =>
                capability.AutomationId == "ProviderStatus.codex.Quota").Value);
        Assert.Equal(
            "Complete",
            codex.Capabilities.Single(capability =>
                capability.AutomationId == "ProviderStatus.codex.Usage").Value);
        Assert.Equal(1, refreshCalls);
    }

    [Fact]
    public async Task DashboardSurfaceOwnsSampleRefreshAndVisibleState()
    {
        using var folder = new TemporaryFolder();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero));
        var general = new GeneralOptionsViewModel(key => key);
        var appearance = new AppearanceSurfaceViewModel(
            new AppearanceSession(new AppearanceSettingsStore(
                Path.Combine(folder.Root, "appearance.json"),
                clock)),
            key => key);
        await appearance.Initialization;
        var personalization = new PersonalizationSurfaceViewModel(
            new DashboardLayoutEditor(new DashboardLayoutStore(
                Path.Combine(folder.Root, "layout.json"),
                clock)),
            key => key);
        await personalization.Initialization;
        var providerStatus = new ProviderStatusSurfaceViewModel(key => key);
        await using AppSessionHost appSession = CreateAppSession(folder.Root, clock);
        var live = new LiveDashboardSession(
            appSession,
            new LocalUsageCoordinator(
                Path.Combine(folder.Root, "usage.db"),
                new EmptyUsageSource(),
                clock));
        using var surface = new DashboardSurfaceViewModel(
            new SampleDashboardSession(new SampleRefreshCoordinator(
                Path.Combine(folder.Root, "sample"),
                clock,
                providerDelay: TimeSpan.Zero)),
            live,
            general,
            appearance,
            personalization,
            providerStatus,
            key => key,
            synchronizationContext: null);
        var published = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        surface.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(surface.ResultSurface)
                && surface.ResultSurface == FlyoutSurfaceState.Sample)
            {
                published.TrySetResult();
            }
        };

        general.IsSampleModeEnabled = true;
        await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await surface.StartAsync();

        Assert.Equal(FlyoutSurfaceState.Sample, surface.ResultSurface);
        Assert.NotNull(surface.ActiveSample);
        Assert.NotEmpty(surface.ProviderSummaries);
        Assert.False(surface.IsSessionRefreshing);

        DashboardProviderLayoutRow codex = personalization.Providers.Single(provider =>
            provider.ProviderId == "codex");
        foreach (DashboardMetricLayoutRow metric in codex.Metrics)
        {
            await personalization.SetMetricVisibleAsync("codex", metric.MetricId, false);
        }

        Assert.Empty(surface.ActiveSample.Providers.Single(provider =>
            provider.ProviderId == "codex").Windows);
        // Live quotas and the tray follow the layout: hidden bars leave them too.
        Assert.Empty(surface.GetProviderLimits("codex"));
        Assert.Empty(surface.GlobalCodexLimits);
    }

    [Fact]
    public async Task CompactProviderSummariesDistinguishMissingAndPartialData()
    {
        using var folder = new TemporaryFolder();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero));
        var general = new GeneralOptionsViewModel(key => key);
        var appearance = new AppearanceSurfaceViewModel(
            new AppearanceSession(new AppearanceSettingsStore(
                Path.Combine(folder.Root, "appearance.json"),
                clock)),
            key => key);
        await appearance.Initialization;
        var personalization = new PersonalizationSurfaceViewModel(
            new DashboardLayoutEditor(new DashboardLayoutStore(
                Path.Combine(folder.Root, "layout.json"),
                clock)),
            key => key);
        await personalization.Initialization;
        var providerStatus = new ProviderStatusSurfaceViewModel(key => key);
        await using AppSessionHost appSession = CreateAppSession(folder.Root, clock);
        var live = new LiveDashboardSession(
            appSession,
            new LocalUsageCoordinator(
                Path.Combine(folder.Root, "usage.db"),
                [
                    new LocalUsageSource(clock),
                    new EmptyRootDetectingUsageSource("opencode", isRootAvailable: true),
                    new EmptyRootDetectingUsageSource("grok", isRootAvailable: false),
                ],
                clock));
        using var surface = new DashboardSurfaceViewModel(
            new SampleDashboardSession(new SampleRefreshCoordinator(
                Path.Combine(folder.Root, "sample"),
                clock,
                providerDelay: TimeSpan.Zero)),
            live,
            general,
            appearance,
            personalization,
            providerStatus,
            key => key switch
            {
                "CodexUsageMissing" => "No data",
                "ProviderStatusNoData" => "No data yet",
                "UsageReportCoveragePartial" => "Partial read",
                "UsageReportCoverageUnpriced" => "Unpriced usage",
                _ => key,
            },
            synchronizationContext: null);

        UsageHeatmapModel previousHeatmap = surface.GlobalHeatmap;
        UsageReportTrendDataset previousTrend = surface.SelectedProviderTrend;
        surface.SetPanelVisible(false);
        await surface.RefreshCommand.ExecuteAsync(null);

        Assert.Same(previousHeatmap, surface.GlobalHeatmap);
        Assert.Same(previousTrend, surface.SelectedProviderTrend);
        // Background collection still publishes the summaries consumed by the tray.
        Assert.NotEmpty(surface.ProviderSummaries);
        surface.SetPanelVisible(true);
        Assert.NotSame(previousHeatmap, surface.GlobalHeatmap);

        DashboardProviderSummary codex = Assert.Single(
            surface.ProviderSummaries,
            summary => summary.ProviderId == "codex");
        Assert.True(codex.HasData);
        Assert.True(codex.IsPartial);
        Assert.True(codex.HasUnpricedData);
        Assert.NotEqual("No data", codex.CostText);

        DashboardProviderSummary openCode = Assert.Single(
            surface.ProviderSummaries,
            summary => summary.ProviderId == "opencode");
        Assert.False(openCode.HasData);
        Assert.Equal("No data", openCode.CostText);
        Assert.Equal("No data", openCode.TokensText);

        Assert.DoesNotContain(
            "grok",
            surface.ProviderSummaries.Select(summary => summary.ProviderId));

        surface.SelectProvider("opencode");
        Assert.False(surface.SelectedProviderHasData);
        Assert.StartsWith("No data yet.", surface.SelectedProviderCoverageHintText);
        Assert.Equal("No data", surface.SelectedProviderCostText);
        Assert.Empty(surface.SelectedProviderTrend.Days);
        Assert.Empty(surface.SelectedProviderTrend.Series);

        surface.SelectProvider("codex");
        Assert.Contains("Partial read", surface.SelectedProviderCoverageHintText);
        Assert.Contains("Unpriced usage", surface.SelectedProviderCoverageHintText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstInstallDistinguishesUnpricedUsageFromNoToolInstalled(bool hasDevin)
    {
        using var folder = new TemporaryFolder();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero));
        var general = new GeneralOptionsViewModel(key => key);
        var appearance = new AppearanceSurfaceViewModel(
            new AppearanceSession(new AppearanceSettingsStore(
                Path.Combine(folder.Root, "appearance.json"),
                clock)),
            key => key);
        await appearance.Initialization;
        var personalization = new PersonalizationSurfaceViewModel(
            new DashboardLayoutEditor(new DashboardLayoutStore(
                Path.Combine(folder.Root, "layout.json"),
                clock)),
            key => key);
        await personalization.Initialization;
        var providerStatus = new ProviderStatusSurfaceViewModel(key => key);
        await using AppSessionHost appSession = CreateAppSession(folder.Root, clock);
        var live = new LiveDashboardSession(
            appSession,
            new LocalUsageCoordinator(
                Path.Combine(folder.Root, "usage.db"),
                [
                    hasDevin
                        ? new LocalUsageSource(clock, "devin", unpricedOnly: true)
                        : new EmptyRootDetectingUsageSource("codex", isRootAvailable: false),
                    new EmptyRootDetectingUsageSource("opencode", isRootAvailable: false),
                ],
                clock));
        using var surface = new DashboardSurfaceViewModel(
            new SampleDashboardSession(new SampleRefreshCoordinator(
                Path.Combine(folder.Root, "sample"),
                clock,
                providerDelay: TimeSpan.Zero)),
            live,
            general,
            appearance,
            personalization,
            providerStatus,
            key => key,
            synchronizationContext: null);

        await surface.RefreshCommand.ExecuteAsync(null);

        Assert.True(surface.HasProviderDetection);
        if (hasDevin)
        {
            Assert.Equal(FlyoutSurfaceState.Sample, surface.ResultSurface);
            DashboardProviderSummary provider = Assert.Single(surface.ProviderSummaries);
            Assert.Equal("devin", provider.ProviderId);
            Assert.Equal(165, provider.TotalTokens);
            Assert.True(provider.HasUnpricedData);
            Assert.Empty(surface.GlobalSpendSlices);
            return;
        }

        Assert.True(surface.HasNoDetectedProviders);
        Assert.Empty(surface.ProviderSummaries);
        Assert.Equal("ProvidersUndetectedTitle", surface.UnavailableTitle);
        Assert.Equal("ProvidersUndetectedBody", surface.UnavailableBody);
    }

    [Fact]
    public async Task LiveDashboardPublishesOfficialCodexLimitsWithLocalUsage()
    {
        using var folder = new TemporaryFolder();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 8, 9, 18, 0, 0, TimeSpan.Zero));
        var general = new GeneralOptionsViewModel(key => key);
        var appearance = new AppearanceSurfaceViewModel(
            new AppearanceSession(new AppearanceSettingsStore(
                Path.Combine(folder.Root, "appearance.json"),
                clock)),
            key => key);
        await appearance.Initialization;
        var personalization = new PersonalizationSurfaceViewModel(
            new DashboardLayoutEditor(new DashboardLayoutStore(
                Path.Combine(folder.Root, "layout.json"),
                clock)),
            key => key);
        await personalization.Initialization;
        var providerStatus = new ProviderStatusSurfaceViewModel(key => key);
        var claude = new ClaudeLimitsProvider(clock);
        await using AppSessionHost appSession = CreateCodexAppSession(folder.Root, clock, claudeProvider: claude);
        var live = new LiveDashboardSession(
            appSession,
            new LocalUsageCoordinator(
                Path.Combine(folder.Root, "usage.db"),
                new LocalUsageSource(clock),
                clock));
        using var surface = new DashboardSurfaceViewModel(
            new SampleDashboardSession(new SampleRefreshCoordinator(
                Path.Combine(folder.Root, "sample"),
                clock,
                providerDelay: TimeSpan.Zero)),
            live,
            general,
            appearance,
            personalization,
            providerStatus,
            key => key == "AppearanceRemainingPercentFormat" ? "{0:0.#}% left" : key,
            synchronizationContext: null);

        await surface.RefreshCommand.ExecuteAsync(null);
        surface.SelectProvider("codex");

        Assert.Collection(
            surface.GlobalCodexLimits,
            weekly => Assert.Equal("SampleWindowWeekly", weekly.Title),
            additional => Assert.Equal("CodexWindowAdditionalPrimaryFormat", additional.Title));
        Assert.Equal(surface.GlobalCodexLimits, surface.SelectedProviderLimits);
        Assert.Same(surface.GlobalCodexLimits, surface.GetProviderLimits("codex"));
        Assert.True(surface.HasGlobalProviderLimits);
        Assert.True(surface.SelectedProviderHasLimits);
        Assert.Single(surface.GlobalClaudeLimits);
        // A Claude-only provider refresh must update the shared dashboard windows.
        claude.Windows = [
            new("five_hour", 23, clock.GetUtcNow().AddHours(3)),
            new("seven_day", 27, clock.GetUtcNow().AddDays(4))];
        await appSession.RefreshAsync(AppSessionRefreshReason.Manual, true, new ProviderId("claude"));
        await live.WaitForPendingUpdatesAsync();
        Assert.Equal(2, surface.GlobalClaudeLimits.Count);
        // Live bars follow the layout order, and the five-hour bar arrived after the weekly one.
        QuotaWindow FiveHour() => surface.GlobalClaudeLimits.Single(window =>
            window.AutomationName.StartsWith("ClaudeWindowFiveHour:", StringComparison.Ordinal));
        Assert.Equal(77d, FiveHour().ColorRemainingPercent);
        Assert.Equal("77% left", FiveHour().CompactRemainingText);
        Assert.StartsWith("ClaudeWindowFiveHour: 77% left.", FiveHour().AutomationName, StringComparison.Ordinal);
        claude.Windows = [
            new("five_hour", 38, clock.GetUtcNow().AddHours(3)),
            new("seven_day", 27, clock.GetUtcNow().AddDays(4))];
        await appSession.RefreshAsync(AppSessionRefreshReason.Manual, true, new ProviderId("claude"));
        await live.WaitForPendingUpdatesAsync();
        Assert.Equal(62d, FiveHour().ColorRemainingPercent);
        claude.Fail = true;
        await appSession.RefreshAsync(AppSessionRefreshReason.Manual, true, new ProviderId("claude"));
        await live.WaitForPendingUpdatesAsync();
        Assert.Equal(62d, FiveHour().ColorRemainingPercent);
        Assert.All(surface.GetProviderLimits("claude"), window =>
        {
            Assert.True(window.HasAttention);
            Assert.NotEmpty(window.Reading!.Status);
            Assert.Contains(window.Reading.Status, window.DisplayAutomationName, StringComparison.Ordinal);
        });
        claude.Fail = false;
        await surface.RefreshCommand.ExecuteAsync(null);
        Assert.All(surface.GetProviderLimits("claude"), window => Assert.False(window.HasAttention));
        clock.Advance(TimeSpan.FromMinutes(11));
        await surface.RefreshLocalQuotaAsync();
        Assert.All(surface.GetProviderLimits("claude"), window =>
        {
            Assert.True(window.HasAttention);
            Assert.Equal("CodexAccountStale", window.Reading!.Status);
        });

        // The refresh timer is async void: a damaged store must not throw out of it.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.WriteAllText(Path.Combine(folder.Root, "usage.db"), new string('x', 4096));
        await surface.RefreshLocalQuotaAsync();
        Assert.NotEmpty(surface.GetProviderLimits("claude"));
    }

    [Fact]
    public async Task LiveDashboardStartPublishesOfficialCodexLimitsWithoutManualRefresh()
    {
        using var folder = new TemporaryFolder();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 8, 9, 18, 0, 0, TimeSpan.Zero));
        var general = new GeneralOptionsViewModel(key => key);
        var appearance = new AppearanceSurfaceViewModel(
            new AppearanceSession(new AppearanceSettingsStore(
                Path.Combine(folder.Root, "appearance.json"),
                clock)),
            key => key);
        await appearance.Initialization;
        var personalization = new PersonalizationSurfaceViewModel(
            new DashboardLayoutEditor(new DashboardLayoutStore(
                Path.Combine(folder.Root, "layout.json"),
                clock)),
            key => key);
        await personalization.Initialization;
        var providerStatus = new ProviderStatusSurfaceViewModel(key => key);
        var codexProvider = new CodexLimitsProvider(clock, requireForceRefresh: true);
        await using AppSessionHost appSession = CreateCodexAppSession(
            folder.Root,
            clock,
            codexProvider);
        var live = new LiveDashboardSession(
            appSession,
            new LocalUsageCoordinator(
                Path.Combine(folder.Root, "usage.db"),
                new LocalUsageSource(clock),
                clock));
        using var surface = new DashboardSurfaceViewModel(
            new SampleDashboardSession(new SampleRefreshCoordinator(
                Path.Combine(folder.Root, "sample"),
                clock,
                providerDelay: TimeSpan.Zero)),
            live,
            general,
            appearance,
            personalization,
            providerStatus,
            key => key,
            synchronizationContext: null);

        await surface.StartAsync();
        await surface.StartAsync();
        surface.SelectProvider("codex");

        Assert.Collection(
            surface.GlobalCodexLimits,
            weekly => Assert.Equal("SampleWindowWeekly", weekly.Title),
            additional => Assert.Equal("CodexWindowAdditionalPrimaryFormat", additional.Title));
        Assert.True(surface.SelectedProviderHasLimits);
        Assert.True(codexProvider.SawForcedRefresh);
        Assert.Equal([false, true], codexProvider.ForceRefreshRequests.Take(2));
        Assert.Equal(1, codexProvider.ForceRefreshRequests.Count(force => force));
    }

    private static AppSessionHost CreateAppSession(string root, TimeProvider clock)
    {
        var provider = new EmptyProvider();
        var refresh = new ProviderRefreshHost(
        [
            new ProviderRefreshRegistration(
                provider,
                new SnapshotStore(Path.Combine(root, "provider-cache.json"), clock)),
        ], clock);
        var alerts = new AlertHost(
            new AlertDecisionStore(Path.Combine(root, "alert-decisions.json"), clock),
            new AlertSettingsStore(Path.Combine(root, "alert-settings.json"), clock));
        return new AppSessionHost(refresh, alerts, clock);
    }

    private static AppSessionHost CreateCodexAppSession(
        string root,
        TimeProvider clock,
        IProviderRuntime? provider = null,
        IProviderRuntime? claudeProvider = null)
    {
        var registrations = new List<ProviderRefreshRegistration>
        {
            new ProviderRefreshRegistration(
                provider ?? new CodexLimitsProvider(clock),
                new SnapshotStore(Path.Combine(root, "codex-cache.json"), clock)),
        };
        if (claudeProvider is not null)
            registrations.Add(new(claudeProvider, new SnapshotStore(Path.Combine(root, "claude-cache.json"), clock)));
        var refresh = new ProviderRefreshHost(registrations, clock);
        var alerts = new AlertHost(
            new AlertDecisionStore(Path.Combine(root, "codex-alert-decisions.json"), clock),
            new AlertSettingsStore(Path.Combine(root, "codex-alert-settings.json"), clock));
        return new AppSessionHost(refresh, alerts, clock);
    }

    private sealed class ClaudeLimitsProvider(TimeProvider clock) : IProviderRuntime
    {
        public ProviderDescriptor Descriptor { get; } = new(new ProviderId("claude"), "Claude");
        public IReadOnlyList<ClaudeRateLimitWindow> Windows { get; set; } =
            [new("seven_day", 27, clock.GetUtcNow().AddDays(4))];
        public bool Fail { get; set; }
        public Task<ProviderOutcome> RefreshAsync(RefreshContext context, CancellationToken cancellationToken) =>
            Task.FromResult<ProviderOutcome>(Fail
                ? new ProviderOutcome.TransientFailure(new ProviderError(ProviderErrorCode.TransientSourceFailure, "offline"), context.LastGood)
                : new ProviderOutcome.Success(ClaudeRateLimitSnapshotMapper.Map(
                    new(clock.GetUtcNow(), Windows), clock.GetUtcNow(), "UTC")!));
    }

    private sealed class EmptyProvider : IProviderRuntime
    {
        public ProviderDescriptor Descriptor { get; } =
            new(new ProviderId("empty"), "Empty");

        public Task<ProviderOutcome> RefreshAsync(
            RefreshContext context,
            CancellationToken cancellationToken) =>
            Task.FromResult<ProviderOutcome>(new ProviderOutcome.NotConfigured("empty"));
    }

    private sealed class CodexLimitsProvider(
        TimeProvider clock,
        bool requireForceRefresh = false) : IProviderRuntime
    {
        private static readonly DataProvenance Provenance = new(
            SourceKind.OfficialLocalApi,
            MeasurementKind.ProviderReported,
            "test-codex/1");

        public ProviderDescriptor Descriptor { get; } =
            new(new ProviderId("codex"), "Codex");

        public bool SawForcedRefresh { get; private set; }

        public List<bool> ForceRefreshRequests { get; } = [];

        public Task<ProviderOutcome> RefreshAsync(
            RefreshContext context,
            CancellationToken cancellationToken)
        {
            ForceRefreshRequests.Add(context.ForceRefresh);
            SawForcedRefresh |= context.ForceRefresh;
            if (requireForceRefresh && !context.ForceRefresh)
            {
                return Task.FromResult<ProviderOutcome>(
                    new ProviderOutcome.NotConfigured("Force refresh required by the test provider."));
            }

            DateTimeOffset now = clock.GetUtcNow();
            var snapshot = new ProviderSnapshot(
                new ProviderId("codex"),
                "Codex",
                "Pro",
                now,
                now,
                "UTC",
                [
                    new ProgressMetricSnapshot(
                        new MetricId("quota.primary"),
                        97m,
                        100m,
                        now.AddDays(6),
                        Provenance),
                    new ScalarMetricSnapshot(
                        new MetricId("quota.primary.window-minutes"),
                        10080m,
                        "minutes",
                        Provenance),
                    new ProgressMetricSnapshot(
                        new MetricId("quota.codex-bengalfox.primary"),
                        0m,
                        100m,
                        now.AddDays(7),
                        Provenance),
                    new ScalarMetricSnapshot(
                        new MetricId("quota.codex-bengalfox.primary.window-minutes"),
                        10080m,
                        "minutes",
                        Provenance),
                ],
                CoverageKind.Complete,
                1);
            return Task.FromResult<ProviderOutcome>(new ProviderOutcome.Success(snapshot));
        }
    }

    private sealed class EmptyUsageSource : IUsageEventSource
    {
        public AgentId AgentId { get; } = new("empty");

        public SourceKind SourceKind => SourceKind.Synthetic;

        public Task<UsageSourceReadResult> ReadAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData));
    }

    private sealed class LocalUsageSource(TimeProvider clock, string agentId = "codex", bool unpricedOnly = false) : IUsageEventSource
    {
        public AgentId AgentId { get; } = new(agentId);

        public SourceKind SourceKind => SourceKind.Synthetic;

        public Task<UsageSourceReadResult> ReadAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UsageSourceReadResult(
                [new UsageEvent(
                    new UsageEventKey(new string('a', 64)),
                    AgentId,
                    new ModelProviderId("openai"),
                    new ModelId("gpt-5"),
                    clock.GetUtcNow(),
                    "UTC",
                    new TokenBreakdown(100, 10, 0, 0, 0),
                    unpricedOnly ? CostObservation.Unavailable() : CostObservation.ProviderReported(1m),
                    "test-v1",
                    unpricedOnly ? CoverageKind.Unpriced : CoverageKind.Partial),
                new UsageEvent(
                    new UsageEventKey(new string('b', 64)),
                    AgentId,
                    new ModelProviderId("openai"),
                    new ModelId("gpt-5-mini"),
                    clock.GetUtcNow(),
                    "UTC",
                    new TokenBreakdown(50, 5, 0, 0, 0),
                    CostObservation.Unavailable(),
                    "test-v1",
                    CoverageKind.Unpriced)],
                UsageSourceReadStatus.Complete));
    }

    /// <summary>
    /// A configured source with no events. The root flag separates "installed and idle"
    /// from "not installed".
    /// </summary>
    private sealed class EmptyRootDetectingUsageSource(string agentId, bool isRootAvailable)
        : IRootDetectingUsageEventSource
    {
        public AgentId AgentId { get; } = new(agentId);

        public SourceKind SourceKind => SourceKind.Synthetic;

        public bool IsRootAvailable { get; } = isRootAvailable;

        public Task<UsageSourceReadResult> ReadAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData,
                IsRootAvailable
                    ? UsageSourceIssueKind.Empty
                    : UsageSourceIssueKind.RootUnavailable));
    }

    [Fact]
    public async Task DashboardLayoutEditorMutateAndUndoUsesEditorAsSolePath()
    {
        using var folder = new TemporaryFolder();
        string path = Path.Combine(folder.Root, DashboardLayoutStore.DefaultFileName);
        var store = new DashboardLayoutStore(path, TimeProvider.System);
        var editor = new DashboardLayoutEditor(store);

        await editor.InitializeAsync();
        Assert.Equal(DashboardLayoutEditorLoadKind.Empty, editor.LastLoadKind);

        DashboardLayout next = new(
        [
            new ProviderLayoutPreference(
                new ProviderId("codex"),
                isVisible: true,
                isHighlighted: false,
                metrics:
                [
                    new MetricLayoutPreference(
                        new MetricId("session"),
                        isVisible: true,
                        isHighlighted: false,
                        isOnDemand: false),
                ]),
        ]);
        DashboardLayoutEditorSaveKind save = await editor.MutateAsync(_ => next);
        Assert.Equal(DashboardLayoutEditorSaveKind.Saved, save);
        Assert.Single(editor.Layout.Providers);
        Assert.True(editor.CanUndo);

        DashboardLayoutEditorSaveKind undo = await editor.UndoAsync();
        Assert.Equal(DashboardLayoutEditorSaveKind.Saved, undo);
        Assert.Empty(editor.Layout.Providers);
    }

    [Fact]
    public async Task SampleDashboardSessionRunAsyncPublishesScenarioDashboard()
    {
        using var folder = new TemporaryFolder();
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 7, 22, 12, 0, 0, TimeSpan.Zero));
        var coordinator = new SampleRefreshCoordinator(
            folder.Root,
            clock,
            providerDelay: TimeSpan.Zero);
        var session = new SampleDashboardSession(coordinator);
        int changes = 0;
        await session.RunAsync(
            SampleScenario.Normal,
            forceRefresh: true,
            key => key,
            _ => changes++,
            CancellationToken.None);

        Assert.True(session.HasPublished);
        Assert.NotNull(session.LastDashboard);
        Assert.Equal(SampleScenario.Normal, session.ActiveScenario);
        Assert.True(changes > 0);
        Assert.NotEqual(SampleDataState.Idle, session.DataState);
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Root = Path.Combine(Path.GetTempPath(), "wou-session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private sealed class QueuedProgressContext : SynchronizationContext
    {
        private readonly Queue<Action> _callbacks = new();
        public override void Post(SendOrPostCallback callback, object? state) =>
            _callbacks.Enqueue(() => callback(state));
        public void Drain()
        {
            while (_callbacks.TryDequeue(out Action? callback)) callback();
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow.ToUniversalTime();

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan elapsed) => _utcNow += elapsed;
    }
}
