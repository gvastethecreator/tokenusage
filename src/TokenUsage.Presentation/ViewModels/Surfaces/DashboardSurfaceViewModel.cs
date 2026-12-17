using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TokenUsage.App.Services;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.App.ViewModels.Sample;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Alerts;
using TokenUsage.Core.Cache;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Session;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Surfaces;

public sealed partial class DashboardSurfaceViewModel : ObservableObject, IDisposable
{
    // Sample data is a local development aid; release builds pass no sample session.
    private readonly SampleDashboardSession? _sampleSession;
    private readonly LiveDashboardSession _liveSession;
    private readonly GeneralOptionsViewModel _general;
    private readonly AppearanceSurfaceViewModel _appearance;
    private readonly PersonalizationSurfaceViewModel _personalization;
    private readonly ProviderStatusSurfaceViewModel _providerStatus;
    private readonly Func<string, string> _getString;
    private readonly AlertNotificationDispatcher _alertNotifications;
    private AppearanceSettings _lastAppearanceSettings;
    private CancellationTokenSource? _refreshCancellation;
    private Task _sessionRefresh = Task.CompletedTask;
    private int _projectionBatchDepth;
    private bool _compactProjectionIsStale;
    private bool _compactVisualizationsAreStale;
    private bool _applyingCompactProjection;
    private bool _isPanelVisible = true;
    private SampleScenario? _activeScenario;
    private bool _hasPublishedDashboard;
    private DateTimeOffset? _publishedObservedAtUtc;
    private DateTimeOffset? _retryAtUtc;
    private bool _hasLocalUsage;
    private LocalUsageCard? _rawLocalUsage;
    private IReadOnlyList<DailyUsageRollup> _localUsageRollups = [];
    private readonly Lock _providerLimitsGate = new();
    private readonly Dictionary<string, IReadOnlyList<QuotaWindow>> _providerLimitsById =
        new(StringComparer.Ordinal);
    private ProviderOutcome? _lastCodexOutcome;
    private DashboardSnapshot? _rawDashboard;
    private DashboardSnapshot? _appearanceDashboard;
    // The same dashboard after the layout: live quotas and the tray leave out the bars and providers it hides.
    private DashboardSnapshot? _layoutDashboard;
    private DateTimeOffset? _lastRefreshedAtUtc;
    private bool _disposed;

    public DashboardSurfaceViewModel(
        SampleDashboardSession? sampleSession,
        LiveDashboardSession liveSession,
        GeneralOptionsViewModel general,
        AppearanceSurfaceViewModel appearance,
        PersonalizationSurfaceViewModel personalization,
        ProviderStatusSurfaceViewModel providerStatus,
        Func<string, string> getString,
        SynchronizationContext? synchronizationContext,
        IAlertNotificationSink? alertNotifications = null)
    {
        _sampleSession = sampleSession;
        _liveSession = liveSession ?? throw new ArgumentNullException(nameof(liveSession));
        _general = general ?? throw new ArgumentNullException(nameof(general));
        _appearance = appearance ?? throw new ArgumentNullException(nameof(appearance));
        _personalization = personalization
            ?? throw new ArgumentNullException(nameof(personalization));
        _providerStatus = providerStatus ?? throw new ArgumentNullException(nameof(providerStatus));
        _getString = getString ?? throw new ArgumentNullException(nameof(getString));
        _alertNotifications = new AlertNotificationDispatcher(
            alertNotifications ?? NullAlertNotificationSink.Instance,
            _getString);
        _lastAppearanceSettings = _appearance.Settings;
        _compactPeriodDays = _lastAppearanceSettings.DashboardPeriodDays;
        _liveSession.Appearance = _appearance.Settings;
        _providerStatus.BindRefresh(() => RunRefreshAsync(scenario: null, forceRefresh: true));
        _personalization.BindAccounts(_providerStatus.Accounts);
        _general.SampleModeChanged += OnSampleModeChanged;
        _general.SampleScenarioChanged += OnSampleScenarioChanged;
        _appearance.SettingsChanged += OnAppearanceChanged;
        _personalization.LayoutChanged += OnLayoutChanged;
        _personalization.PropertyChanged += OnPersonalizationPropertyChanged;
        _liveSession.Bind(
            _getString,
            ApplyProviderUpdateAsync,
            OnLiveSessionChanged,
            synchronizationContext);
        _liveSession.LocalScanProgressChanged += OnLocalScanProgressChanged;
        UnavailableTitle = _getString("CodexUnavailableTitle");
        UnavailableBody = _getString("CodexUnavailableBody");
        RetryButtonText = _getString("SampleRetry");
        RetryAutomationName = _getString("CodexRetry");
        // Start empty: the panel shows its loading state until live data arrives, and nothing
        // (tray, report limits) can read sample windows as if they were real.
        PublishActiveDashboard(LiveDashboardComposer.Create(
            [], null, _getString("LiveDashboardPeriod"), _personalization.SummarizeSpend));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    [NotifyPropertyChangedFor(nameof(HasScanStatus))]
    [NotifyPropertyChangedFor(nameof(IsSampleUnavailable))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial FlyoutSurfaceState ResultSurface { get; private set; } =
        FlyoutSurfaceState.Loading;

    [ObservableProperty]
    public partial DashboardSnapshot ActiveSample { get; private set; } = null!;

    [ObservableProperty]
    public partial LocalUsageCard LocalUsage { get; private set; } = new(
        "",
        "",
        "",
        "",
        [],
        [],
        new("", "", "", "", [], []),
        []);

    [ObservableProperty]
    public partial int RevealToken { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(IsRefreshing))]
    public partial bool IsSessionRefreshing { get; private set; }

    [ObservableProperty]
    public partial SampleDataState DataState { get; private set; } = SampleDataState.Idle;

    [ObservableProperty]
    public partial string UnavailableTitle { get; private set; }

    [ObservableProperty]
    public partial string UnavailableBody { get; private set; }

    [ObservableProperty]
    public partial string RetryButtonText { get; private set; }

    [ObservableProperty]
    public partial string RetryAutomationName { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGlobalScope))]
    [NotifyPropertyChangedFor(nameof(IsProviderScope))]
    public partial DashboardScopeMode Scope { get; private set; } = DashboardScopeMode.Global;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedProviderSummary))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderName))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCostText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderTokensText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderHasLimits))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderHasCoverageHint))]
    [NotifyPropertyChangedFor(nameof(SelectedAccountQuotas))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCoverageHintText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCoverageTooltip))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderPeriodText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCostCaption))]
    public partial DashboardProviderOption? SelectedProvider { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DashboardProviderOption> ProviderOptions { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<DashboardProviderSummary> ProviderSummaries { get; private set; } = [];

    /// <summary>Provider totals for the selected period; the provider detail follows them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedProviderSummary))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCostText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderTokensText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderPeriodText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCostCaption))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderHasData))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderIsPartial))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderHasUnpricedData))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCoverageGlyph))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCoverageHintText))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderCoverageTooltip))]
    [NotifyPropertyChangedFor(nameof(UnpricedCaption))]
    public partial IReadOnlyList<DashboardProviderSummary> PeriodProviderSummaries { get; private set; } = [];

    /// <summary>Why the selected period shows zero while older usage exists, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmptyPeriodText))]
    public partial string EmptyPeriodText { get; private set; } = string.Empty;

    public bool HasEmptyPeriodText => EmptyPeriodText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasObservedProviders))]
    public partial IReadOnlyList<DashboardProviderSummary> ObservedProviders { get; private set; } = [];

    public bool HasObservedProviders => ObservedProviders.Count > 0;

    [ObservableProperty]
    public partial IReadOnlyList<DashboardProviderSummary> SpendProviders { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SpendSlice> GlobalSpendSlices { get; private set; } = [];

    [ObservableProperty]
    public partial UsageHeatmapModel GlobalHeatmap { get; private set; } = UsageHeatmapModel.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<DashboardActivitySummary> GlobalActivity { get; private set; } = [];

    private int _compactPeriodDays;

    public int CompactPeriodDays => IsSampleModeEnabled ? UsagePeriodPolicy.RollingDisplayDays : _compactPeriodDays;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGlobalProviderLimits))]
    [NotifyPropertyChangedFor(nameof(HasGlobalCodexLimits))]
    [NotifyPropertyChangedFor(nameof(GlobalQuotaIconTiles))]
    public partial IReadOnlyList<QuotaWindow> GlobalCodexLimits { get; private set; } = [];


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccountQuotas))]
    [NotifyPropertyChangedFor(nameof(HasGlobalProviderLimits))]
    [NotifyPropertyChangedFor(nameof(SelectedProviderHasLimits))]
    [NotifyPropertyChangedFor(nameof(SelectedAccountQuotas))]
    [NotifyPropertyChangedFor(nameof(GlobalQuotaIconTiles))]
    public partial IReadOnlyList<AccountQuota> AccountQuotas { get; private set; } = [];

    public bool HasAccountQuotas => AccountQuotas.Count > 0;
    public bool UsesCodexAccounts => _liveSession.UsesCodexAccounts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGlobalProviderLimits))]
    [NotifyPropertyChangedFor(nameof(HasGlobalClaudeLimits))]
    [NotifyPropertyChangedFor(nameof(GlobalQuotaIconTiles))]
    public partial IReadOnlyList<QuotaWindow> GlobalClaudeLimits { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGlobalProviderLimits))]
    [NotifyPropertyChangedFor(nameof(HasGlobalOtherLimits))]
    [NotifyPropertyChangedFor(nameof(GlobalQuotaIconTiles))]
    public partial IReadOnlyList<QuotaWindow> GlobalOtherLimits { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGrokQuota))]
    [NotifyPropertyChangedFor(nameof(HasGlobalProviderLimits))]
    [NotifyPropertyChangedFor(nameof(GlobalQuotaIconTiles))]
    public partial GrokQuotaCard? GrokQuota { get; private set; }

    [ObservableProperty]
    public partial UsageHeatmapModel SelectedProviderHeatmap { get; private set; } = UsageHeatmapModel.Empty;

    [ObservableProperty]
    public partial UsageReportTrendDataset SelectedProviderTrend { get; private set; } = UsageReportTrendDataset.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedProviderHasLimits))]
    public partial IReadOnlyList<QuotaWindow> SelectedProviderLimits { get; private set; } = [];


    [ObservableProperty]
    public partial string GlobalCostText { get; private set; } = "$0";

    [ObservableProperty]
    public partial string GlobalDonutCenterText { get; private set; } = "$0";

    [ObservableProperty]
    public partial string GlobalFooterText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string GlobalTokensText { get; private set; } = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverageHintText))]
    [NotifyPropertyChangedFor(nameof(CoverageTooltip))]
    public partial string? GlobalCostBreakdownText { get; private set; }

    public bool IsLoading => ResultSurface == FlyoutSurfaceState.Loading;

    public AppSessionHost Host => _liveSession.Host;

    public bool IsSampleUnavailable => ResultSurface == FlyoutSurfaceState.SampleUnavailable;

    public bool IsSampleModeEnabled => _general.IsSampleModeEnabled;

    public bool IsSampleContext => IsSampleModeEnabled;

    public bool IsLiveLoading => IsLoading && !IsSampleModeEnabled;

    public bool IsSampleLoading => IsLoading && IsSampleModeEnabled;

    public bool IsRefreshing => IsSessionRefreshing;

    /// <summary>The refresh button's tooltip: when usage was last refreshed, read when shown.</summary>
    public string LastUpdatedText
    {
        get
        {
            if (IsRefreshing) return _getString("RefreshToolTipInProgress");
            if (_lastRefreshedAtUtc is not DateTimeOffset refreshedAt) return _getString("RefreshToolTipNever");
            DateTimeOffset now = _liveSession.Clock.GetUtcNow();
            TimeSpan age = now - refreshedAt;
            return age < TimeSpan.FromMinutes(1) ? _getString("RefreshToolTipJustNow")
                : age < TimeSpan.FromHours(1) ? Format("RefreshToolTipMinutesFormat", (int)age.TotalMinutes)
                : age < TimeSpan.FromDays(1) ? Format("RefreshToolTipHoursFormat", (int)age.TotalHours)
                : Format("RefreshToolTipDateFormat", UsageValueFormatter.ShortDateTime(refreshedAt, now));
        }
    }

    /// <summary>What the running local scan is doing, as far as the scan reports it.</summary>
    public string LoadingStepText => _liveSession.LocalScanProgress switch
    {
        { IsRebuildingHistory: true } => _getString("LoadingRebuildingHistory"),
        { SourcesRead: > 0 } progress when progress.SourcesRead < progress.SourceCount =>
            Format("LoadingSourcesReadFormat", progress.SourcesRead, progress.SourceCount),
        { SourcesRead: > 0 } => _getString("LoadingSavingUsage"),
        _ => _getString("LoadingLocalUsage"),
    };

    /// <summary>
    /// A scan the dashboard cannot show yet: the first one, or a one-time history rebuild.
    /// Routine refreshes stay quiet.
    /// </summary>
    public bool HasScanStatus => !IsLoading && !IsSampleModeEnabled
        && _liveSession.LocalScanProgress is { } progress && (progress.IsRebuildingHistory || !_hasLocalUsage);

    private string Format(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, _getString(key), values);

    public bool IsGlobalScope => Scope == DashboardScopeMode.Global;

    public bool IsProviderScope => Scope == DashboardScopeMode.Provider;

    public DashboardVisualizationMode Visualization =>
        _appearance.Settings.DashboardVisualization;


    public string VisualizationToggleIcon => Visualization switch
    {
        DashboardVisualizationMode.List => "chart-donut",
        DashboardVisualizationMode.Donut => "calendar-stats",
        _ => "list",
    };

    public string VisualizationToggleText => _getString(Visualization switch
    {
        DashboardVisualizationMode.List => "HeaderVisualizationToDonut",
        DashboardVisualizationMode.Donut => "HeaderVisualizationToHeatmap",
        _ => "HeaderVisualizationToList",
    });

    // The reported/estimated split lives in the hint so the headline stays one number.
    public string CoverageHintText => string.Join(
        Environment.NewLine + Environment.NewLine,
        new[] { GlobalCostBreakdownText, LocalUsage.NoticeText }
            .Where(text => !string.IsNullOrWhiteSpace(text)));

    public DashboardProviderSummary? SelectedProviderSummary => SelectedProvider is null
        ? null
        : PeriodProviderSummaries.FirstOrDefault(summary => string.Equals(
            summary.ProviderId,
            SelectedProvider.ProviderId,
            StringComparison.Ordinal));

    public string SelectedProviderName => SelectedProvider?.Name ?? string.Empty;

    // A provider with stored usage but none in the selected period reads as a measured zero.
    private bool SelectedProviderIsQuiet => SelectedProviderSummary is { HasData: false }
        && ProviderSummaries.Any(summary => summary.HasData && summary.ProviderId == SelectedProvider?.ProviderId);

    public string SelectedProviderCostText => SelectedProviderIsQuiet
        ? UsageValueFormatter.Usd(0m, _getString)
        : SelectedProviderSummary is { HasData: true, HasCostData: false }
        ? _getString("CompactCostUnavailable")
        : SelectedProviderSummary?.CostText ?? _getString("CodexUsageMissing");

    public string SelectedProviderTokensText => SelectedProviderIsQuiet
        ? $"{UsageValueFormatter.CompactTokens(0)} {_getString("CompactActivityTokens")}"
        : SelectedProviderSummary?.TokensText ?? _getString("CodexUsageMissing");

    public bool SelectedProviderHasData => SelectedProviderSummary?.HasData ?? false;

    public bool SelectedProviderIsPartial => SelectedProviderSummary?.IsPartial ?? false;

    public bool SelectedProviderHasUnpricedData =>
        SelectedProviderSummary?.HasUnpricedData ?? false;

    public IReadOnlyList<AccountQuota> SelectedAccountQuotas => SelectedProvider is { } provider
        ? AccountQuotas.Where(account => account.ProviderId == provider.ProviderId).ToArray()
        : [];

    public bool SelectedProviderHasLimits => SelectedProviderLimits.Count > 0 || SelectedAccountQuotas.Count > 0;

    public bool HasGlobalProviderLimits => HasAccountQuotas || HasGlobalCodexLimits || HasGlobalClaudeLimits
        || HasGlobalOtherLimits || HasGrokQuota;

    public bool HasGrokQuota => GrokQuota is not null;

    public bool HasGlobalCodexLimits => GlobalCodexLimits.Count > 0;

    public bool HasGlobalClaudeLimits => GlobalClaudeLimits.Count > 0;

    public bool HasGlobalOtherLimits => GlobalOtherLimits.Count > 0;

    public bool SelectedProviderHasCoverageHint => SelectedProvider is not null;

    public string SelectedProviderCoverageGlyph => !SelectedProviderHasData
        ? "\uE783"
        : SelectedProviderIsPartial || SelectedProviderHasUnpricedData
            ? "\uE7BA"
            : "\uE946";

    private string SelectedProviderCoverageDetail => SelectedProvider?.ProviderId switch
    {
        "codex" => _getString("CompactProviderCodexCoverageHint"),
        "cursor" => _getString("CompactProviderCursorCoverageHint"),
        "copilot" => _getString("CompactProviderCopilotCoverageHint"),
        "grok" => _getString("CompactProviderGrokCoverageHint"),
        "opencode" => _getString("CompactProviderOpenCodeCoverageHint"),
        "antigravity" => _getString("CompactProviderAntigravityCoverageHint"),
        "claude" => _getString("CompactProviderClaudeCoverageHint"),
        "devin" => _getString("CompactProviderDevinCoverageHint"),
        "amp" => _getString("CompactProviderAmpCoverageHint"),
        "mux" => _getString("CompactProviderMuxCoverageHint"),
        "goose" => _getString("CompactProviderGooseCoverageHint"),
        "hermes" => _getString("CompactProviderHermesCoverageHint"),
        "zcode" => _getString("CompactProviderZcodeCoverageHint"),
        _ => string.Empty,
    };

    private string[] SelectedProviderCoverageStatuses => !SelectedProviderHasData
        ? [_getString("ProviderStatusNoData")]
        : [
            .. SelectedProviderIsPartial
                ? [_getString("UsageReportCoveragePartial")]
                : Array.Empty<string>(),
            .. SelectedProviderHasUnpricedData
                ? [_getString("UsageReportCoverageUnpriced")]
                : Array.Empty<string>(),
        ];

    /// <summary>The coverage state, then how this provider's numbers are measured.</summary>
    public string SelectedProviderCoverageHintText => TextParts.Sentences(
        SelectedProviderCoverageStatuses.Append(SelectedProviderCoverageDetail));

    public TooltipContent SelectedProviderCoverageTooltip
    {
        get
        {
            string[] statuses = SelectedProviderCoverageStatuses;
            return new TooltipContent(Format("CompactCoverageTitleFormat", SelectedProviderName))
            {
                Status = TextParts.Join(" · ", statuses),
                IsStatusAttention = statuses.Length > 0,
                Summary = SelectedProviderCoverageDetail,
            };
        }
    }

    /// <summary>What the observed cost covers, for the hero total.</summary>
    public TooltipContent CoverageTooltip => new(_getString("CompactGlobalSummaryLabel")) { Summary = CoverageHintText };

    public string CompactPeriodText => _getString(CompactPeriodDays switch
    {
        1 => "CompactActivityToday",
        7 => "LocalUsagePeriod7Days",
        _ => "CompactPeriod30Days",
    });

    public string SelectedProviderPeriodText => CompactPeriodText;

    public string SelectedProviderCostCaption => SelectedProviderSummary is { UnpricedTokens: > 0 } summary
        ? FormatUnpriced(summary.UnpricedTokens) : CompactPeriodText;

    public string UnpricedCaption => FormatUnpriced(PeriodProviderSummaries.Sum(summary => summary.UnpricedTokens));

    private string FormatUnpriced(long count) => count > 0
        ? Format("CompactUnpricedFormat", UsageValueFormatter.CompactTokens(count)) : string.Empty;

    public bool AreAllProvidersHidden => _personalization.AreAllProvidersHidden;

    /// <summary>
    /// True once a presence probe or a scan has answered for every configured provider.
    /// </summary>
    public bool HasProviderDetection => _rawLocalUsage is not null;

    /// <summary>
    /// True when detection ran and found no installed tool. This is a real state, not a
    /// provider failure, so it deserves its own message.
    /// </summary>
    public bool HasNoDetectedProviders => !IsSampleModeEnabled
        && HasProviderDetection
        && DetectedProviderIds.Length == 0
        && _localUsageRollups.Count == 0;

    /// <summary>
    /// Providers whose local root was found. A missing root means the tool is not installed,
    /// so it must not appear in the dashboard list or the tray popover.
    /// </summary>
    private string[] DetectedProviderIds => _rawLocalUsage is null
        ? []
        : _rawLocalUsage.ProviderStatuses
            .Where(status => status.StatusKind != ProviderStatusKind.Missing)
            .Select(status => status.ProviderId)
            .ToArray();

    /// <summary>
    /// Whether the panel is on screen. A hidden panel keeps watching for a due retry, and stops
    /// reprojecting the dashboard on every tick, because nobody can read the result.
    /// </summary>
    public void SetPanelVisible(bool isVisible)
    {
        if (_isPanelVisible == isVisible)
        {
            return;
        }

        _isPanelVisible = isVisible;
        if (isVisible)
        {
            RefreshRelativeTime();
            EnsureVisualizationsCurrent();
        }
    }

    /// <summary>Materializes deferred charts for a visible panel or an explicit capture.</summary>
    public void EnsureVisualizationsCurrent()
    {
        if (_compactVisualizationsAreStale)
        {
            RebuildCompactProjectionCore(includeVisualizations: true);
        }
    }

    public void RefreshRelativeTime()
    {
        if (IsSampleModeEnabled)
        {
            return;
        }

        // Only the reset and reading ages move between refreshes. A hidden panel skips them:
        // republishing rebuilt the hidden account rows on every tick. Showing the panel or the
        // tray popover reads them again.
        if (_isPanelVisible && (UsesCodexAccounts || _liveSession.UsesClaudeAccounts))
        {
            _liveSession.RefreshAccountQuotas();
            AccountQuotas = StyleAccounts(_liveSession.AccountQuotas);
        }

        if (_isPanelVisible && GrokQuota is not null)
        {
            GrokQuota = GrokQuotaCard.Create(_liveSession.GetQuota("grok"), _liveSession.Clock, _getString, _appearance.Settings);
        }

        if (_retryAtUtc is DateTimeOffset retryAtUtc
            && retryAtUtc <= _liveSession.Clock.GetUtcNow().ToUniversalTime()
            && !IsSessionRefreshing)
        {
            _retryAtUtc = null;
            _ = RunRefreshAsync(scenario: null, forceRefresh: false);
            return;
        }

        if (_isPanelVisible
            && _rawDashboard is not null
            && _appearance.Settings.ResetTimeDisplay == ResetTimeDisplayMode.Relative)
        {
            PublishActiveDashboard(_rawDashboard);
        }
    }

    /// <summary>
    /// Account rows with current reset ages for the tray popover. A hidden panel does not
    /// republish them on its timer, so they are read here without touching the panel.
    /// </summary>
    public IReadOnlyList<AccountQuota> GetCurrentAccountQuotas()
    {
        if (_isPanelVisible || IsSampleModeEnabled || !(UsesCodexAccounts || _liveSession.UsesClaudeAccounts))
        {
            return AccountQuotas;
        }

        _liveSession.RefreshAccountQuotas();
        return StyleAccounts(_liveSession.AccountQuotas);
    }

    public Task RefreshLocalQuotaAsync() => _disposed || IsSampleModeEnabled || IsSessionRefreshing
        ? Task.CompletedTask : _liveSession.RefreshLocalQuotaAsync();

    /// <summary>
    /// The local scan a provider hook asked for. A full refresh in flight may have scanned
    /// before the hook's turn ended, so this waits for it and then scans once more.
    /// </summary>
    public async Task RefreshLocalUsageAsync()
    {
        while (!_disposed && IsSessionRefreshing)
        {
            await _sessionRefresh.ConfigureAwait(true);
        }

        if (!_disposed && !IsSampleModeEnabled)
        {
            await _liveSession.RefreshLocalUsageAsync().ConfigureAwait(true);
            _lastRefreshedAtUtc = _liveSession.Clock.GetUtcNow();
        }
    }

    private void OnLocalScanProgressChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(LoadingStepText));
        OnPropertyChanged(nameof(HasScanStatus));
    }

    public void ShowGlobal() => Scope = DashboardScopeMode.Global;

    public void SelectCompactPeriod(int days)
    {
        if (IsSampleModeEnabled || days == _compactPeriodDays
            || days is not (1 or 7 or UsagePeriodPolicy.RollingDisplayDays))
        {
            return;
        }

        _compactPeriodDays = days;
        NotifyCompactPeriodChanged();
        RebuildCompactProjection();
    }

    private void NotifyCompactPeriodChanged()
    {
        OnPropertyChanged(nameof(CompactPeriodDays));
        OnPropertyChanged(nameof(CompactPeriodText));
        OnPropertyChanged(nameof(SelectedProviderPeriodText));
    }

    public void SelectProvider(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        DashboardProviderOption? option = ProviderOptions.FirstOrDefault(candidate =>
            string.Equals(candidate.ProviderId, providerId, StringComparison.Ordinal));
        if (option is null)
        {
            return;
        }

        SelectedProvider = option;
        Scope = DashboardScopeMode.Provider;
    }

    public void SetVisualization(DashboardVisualizationMode visualization)
    {
        AppearanceOption<DashboardVisualizationMode>? option =
            _appearance.DashboardVisualizationOptions.FirstOrDefault(candidate =>
                candidate.Value == visualization);
        if (option is not null)
        {
            _appearance.SelectedDashboardVisualization = option;
        }
    }

    /// <summary>
    /// Quota windows for one provider, taken from the projection the panel is already showing.
    /// The tray asks this once per provider it displays, and each call used to reproject the
    /// whole dashboard; reading the published projection also guarantees the tray and the panel
    /// never disagree.
    /// </summary>
    public IReadOnlyList<QuotaWindow> GetProviderLimits(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (providerId == "grok" && GrokQuota is { } grok) return [grok.Window];
        lock (_providerLimitsGate)
        {
            if (_providerLimitsById.TryGetValue(providerId, out IReadOnlyList<QuotaWindow>? cachedLimits))
            {
                return cachedLimits;
            }

            DashboardSnapshot source = _layoutDashboard ?? ActiveSample;
            ProviderCard? providerCard = source.Providers.FirstOrDefault(card =>
                string.Equals(card.ProviderId, providerId, StringComparison.Ordinal));
            QuotaReading? reading = providerCard is null ? null
                : !IsSampleModeEnabled && _liveSession.GetQuota(providerId) is { Snapshot: { } snapshot } quota
                    ? ProviderQuotaState.Reading(snapshot, quota.Outcome, _liveSession.Clock,
                        providerId == "claude" ? ClaudeDashboardProjector.StaleAfter : SnapshotFreshness.DefaultMaxAge, _getString)
                    : QuotaReading.Create("", providerCard.NoticeText ?? "", providerCard.ObservedValue,
                        providerCard.HasNotice, _getString);
            if (reading is { NeedsAttention: false } && providerCard?.NoticeText is { Length: > 0 } notice)
                reading = reading with { Status = notice.TrimEnd('.'), NeedsAttention = true };
            IReadOnlyList<QuotaWindow> limits = providerCard is null
                ? []
                : providerCard.Windows.Concat(providerCard.SecondaryWindowItems).Select(window => window with
                {
                    ProviderId = providerId,
                    ProfileLabel = providerCard.Name,
                    TooltipProfilePlan = providerCard.PlanLabel,
                    Reading = reading,
                }).ToArray();
            _providerLimitsById.Add(providerId, limits);
            return limits;
        }
    }

    public async Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await RunRefreshAsync(
            IsSampleModeEnabled ? _general.SelectedSampleScenario.Value : null,
            forceRefresh: false).ConfigureAwait(true);
        if (!_disposed && !IsSampleModeEnabled && !HasGlobalProviderLimits && !HasRequestedForcedRefresh)
        {
            // One live pass per process when the cache-first snapshot has no official
            // Codex quota windows. The first panel open must not start a second pass.
            await RunRefreshAsync(scenario: null, forceRefresh: true).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// True once this process has asked for a live refresh. Startup uses this so the first
    /// panel open cannot start a second live pass.
    /// </summary>
    public bool HasRequestedForcedRefresh { get; private set; }

    public Task RefreshLiveAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return RunRefreshAsync(scenario: null, forceRefresh: true);
    }

    public void Cancel()
    {
        _sampleSession?.Cancel();
        _liveSession.Cancel();
        _refreshCancellation?.Cancel();
        _refreshCancellation = null;
        IsSessionRefreshing = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
        _general.SampleModeChanged -= OnSampleModeChanged;
        _general.SampleScenarioChanged -= OnSampleScenarioChanged;
        _appearance.SettingsChanged -= OnAppearanceChanged;
        _liveSession.LocalScanProgressChanged -= OnLocalScanProgressChanged;
        _personalization.LayoutChanged -= OnLayoutChanged;
        _personalization.PropertyChanged -= OnPersonalizationPropertyChanged;
        _providerStatus.UnbindRefresh();
        _liveSession.Dispose();
        RefreshCommand.NotifyCanExecuteChanged();
        GC.SuppressFinalize(this);
    }

    partial void OnSelectedProviderChanged(DashboardProviderOption? value)
    {
        if (value is null)
        {
            return;
        }

        ProviderOptions = ProviderOptions
            .Select(option => option with
            {
                IsSelected = string.Equals(
                    option.ProviderId,
                    value.ProviderId,
                    StringComparison.Ordinal),
            })
            .ToArray();
        if (_applyingCompactProjection) return;
        if (!_isPanelVisible)
        {
            _compactVisualizationsAreStale = true;
            return;
        }
        ApplySelectedProviderProjection(CompactDashboardProjector.CreateSelectedProvider(
            value.ProviderId,
            IsSampleModeEnabled ? [] : _localUsageRollups,
            DateOnly.FromDateTime(_liveSession.Clock.GetLocalNow().DateTime),
            _getString,
            GetProviderLimits,
            CompactPeriodDays));
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => RunRefreshAsync(
        IsSampleModeEnabled ? _general.SelectedSampleScenario.Value : null,
        forceRefresh: true);

    private bool CanRefresh() => !_disposed && !IsLoading && !IsRefreshing;

    private async Task RunRefreshAsync(SampleScenario? scenario, bool forceRefresh)
    {
        if (forceRefresh)
        {
            HasRequestedForcedRefresh = true;
        }

        _refreshCancellation?.Cancel();
        _sampleSession?.Cancel();
        _liveSession.Cancel();
        var cancellation = new CancellationTokenSource();
        _refreshCancellation = cancellation;
        IsSessionRefreshing = true;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sessionRefresh = finished.Task;

        if (!_hasPublishedDashboard)
        {
            ResultSurface = FlyoutSurfaceState.Loading;
        }

        try
        {
            if (scenario is SampleScenario sampleScenario && _sampleSession is not null)
            {
                await _sampleSession.RunAsync(
                    sampleScenario,
                    forceRefresh,
                    _getString,
                    OnSampleSessionChanged,
                    cancellation.Token).ConfigureAwait(true);
            }
            else
            {
                await _liveSession.RunAsync(
                    forceRefresh,
                    cancellation.Token).ConfigureAwait(true);
            }

            if (!cancellation.IsCancellationRequested)
            {
                _lastRefreshedAtUtc = GetClock(scenario).GetUtcNow();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_refreshCancellation, cancellation))
            {
                IsSessionRefreshing = false;
                _refreshCancellation = null;
            }

            cancellation.Dispose();
            finished.TrySetResult();
        }
    }

    private void OnSampleSessionChanged(SampleDashboardSession session)
    {
        _activeScenario = session.ActiveScenario;
        _publishedObservedAtUtc = session.PublishedObservedAtUtc;
        _retryAtUtc = session.RetryAtUtc;
        SetDataState(session.DataState);
        if (session.LastDashboard is not null)
        {
            PublishActiveDashboard(session.LastDashboard);
            _hasPublishedDashboard = true;
            ResultSurface = FlyoutSurfaceState.Sample;
            RevealToken++;
        }
        else if (!session.HasPublished)
        {
            PublishUnavailable(outcome: null);
        }
    }

    private void OnLiveSessionChanged(LiveDashboardSession session) =>
        InOnePass(() => ApplyLiveSessionChange(session));

    private void ApplyLiveSessionChange(LiveDashboardSession session)
    {
        if (IsSampleModeEnabled)
        {
            return;
        }

        AccountQuotas = StyleAccounts(session.AccountQuotas);
        OnPropertyChanged(nameof(UsesCodexAccounts));
        _lastCodexOutcome = session.GetQuota("codex").Outcome;
        GrokQuota = GrokQuotaCard.Create(session.GetQuota("grok"), session.Clock, _getString, _appearance.Settings);
        _publishedObservedAtUtc = session.PublishedObservedAtUtc;
        _retryAtUtc = session.RetryAtUtc;
        SetDataState(session.DataState);
        if (session.RawLocalUsage is not null)
        {
            _rawLocalUsage = session.RawLocalUsage;
            _localUsageRollups = session.LocalUsageRollups;
            LocalUsage = _personalization.Apply(session.RawLocalUsage);
            _hasLocalUsage = session.HasLocalUsage;
            OnPropertyChanged(nameof(HasScanStatus));
            RebuildProviderStatuses();
            OnPropertyChanged(nameof(HasProviderDetection));
            OnPropertyChanged(nameof(HasNoDetectedProviders));
            RebuildCompactProjection();
        }

        if (!HasGrokQuota && session.GetQuota("codex").Snapshot is null
            && session.AccountQuotas.Count == 0
            && session.GetQuota("claude").Snapshot is null
            && CliQuotaDashboardProjector.ProviderIds.All(id => session.GetQuota(id).Snapshot is null)
            && session.HasLocalUsage
            && (session.RawLocalUsage is null
                || session.RawLocalUsage.SpendBreakdown.AgentSlices.Count == 0))
        {
            if (!session.HasPublished && _lastCodexOutcome is not null)
            {
                PublishUnavailable(_lastCodexOutcome);
            }

            return;
        }

        if (PublishCombinedLiveDashboard(reveal: true))
        {
            _hasPublishedDashboard = true;
            ResultSurface = FlyoutSurfaceState.Sample;
        }
        else if (session.GetQuota("codex") is { Outcome: { } outcome, Snapshot: null })
        {
            PublishUnavailable(outcome);
        }
    }

    private Task ApplyProviderUpdateAsync(AppSessionUpdateEventArgs update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return _alertNotifications.DeliverAsync(update.Alerts);
    }

    private bool PublishCombinedLiveDashboard(bool reveal)
    {
        var providers = new List<ProviderCard>();
        if (_liveSession.GetQuota("codex") is { Snapshot: { } codexSnapshot } codex)
        {
            providers.AddRange(CodexDashboardProjector.Create(
                codexSnapshot,
                _liveSession.Clock,
                _getString,
                codex.WindowUsedTokens).Providers);
        }

        if (_liveSession.GetQuota("claude") is { Snapshot: { } claudeSnapshot } claude)
        {
            providers.Add(ClaudeDashboardProjector.Create(
                claudeSnapshot,
                _liveSession.Clock,
                _getString,
                claude.WindowUsedTokens,
                claude.Outcome));
        }

        foreach (string providerId in CliQuotaDashboardProjector.ProviderIds)
        {
            if (_liveSession.GetQuota(providerId) is { Snapshot: { } snapshot } quota)
                providers.Add(CliQuotaDashboardProjector.Create(snapshot, _liveSession.Clock, _getString, quota.Outcome));
        }

        IReadOnlyList<SpendSlice> spendSlices = _hasLocalUsage && _rawLocalUsage is not null
            ? _rawLocalUsage.SpendBreakdown.AgentSlices
            : [];
        if (providers.Count == 0 && spendSlices.Count == 0 && AccountQuotas.Count == 0 && !HasGrokQuota)
        {
            return false;
        }

        PublishActiveDashboard(LiveDashboardComposer.Create(
            providers,
            _hasLocalUsage ? _rawLocalUsage : null,
            _getString("LiveDashboardPeriod"),
            _personalization.SummarizeSpend));
        _activeScenario = null;
        _hasPublishedDashboard = true;
        ResultSurface = FlyoutSurfaceState.Sample;
        if (reveal)
        {
            RevealToken++;
        }

        return true;
    }

    private void PublishUnavailable(ProviderOutcome? outcome)
    {
        if (!IsSampleModeEnabled)
        {
            _lastCodexOutcome = outcome;
        }

        _hasPublishedDashboard = false;
        if (!IsSampleModeEnabled
            && _hasLocalUsage
            && _rawLocalUsage?.SpendBreakdown.AgentSlices.Count > 0)
        {
            _ = PublishCombinedLiveDashboard(reveal: true);
            return;
        }

        ResultSurface = FlyoutSurfaceState.SampleUnavailable;
        DataState = outcome switch
        {
            ProviderOutcome.Throttled => SampleDataState.Throttled,
            ProviderOutcome.UnsupportedAccount or ProviderOutcome.PolicyBlocked
                or ProviderOutcome.NotConfigured => SampleDataState.Unavailable,
            _ => SampleDataState.Error,
        };
        RebuildProviderStatuses();
        if (IsSampleModeEnabled)
        {
            UnavailableTitle = _getString("SampleUnavailableTitle");
            UnavailableBody = _getString("SampleUnavailableBody");
            RetryButtonText = _getString("SampleRetry");
            RetryAutomationName = _getString("SampleRetry");
        }
        else if (HasNoDetectedProviders)
        {
            UnavailableTitle = _getString("ProvidersUndetectedTitle");
            UnavailableBody = _getString("ProvidersUndetectedBody");
            RetryButtonText = _getString("SampleRetry");
            RetryAutomationName = _getString("CodexRetry");
        }
        else
        {
            UnavailableTitle = _getString("CodexUnavailableTitle");
            UnavailableBody = _getString("CodexUnavailableBody");
            RetryButtonText = _getString("SampleRetry");
            RetryAutomationName = _getString("CodexRetry");
        }
    }

    private void SetDataState(SampleDataState state)
    {
        DataState = state;
        RebuildProviderStatuses();
    }

    private void RebuildProviderStatuses()
    {
        ProviderQuotaState claude = _liveSession.GetQuota("claude");
        _providerStatus.Update(
            _lastCodexOutcome,
            _hasPublishedDashboard,
            DataState,
            LocalUsage.ProviderStatuses,
            claude.Snapshot,
            claude.Outcome,
            GrokQuota,
            IsSampleModeEnabled ? null : CliQuotaDashboardProjector.ProviderIds.ToDictionary(id => id, _liveSession.GetQuota));
    }

    private void RebuildSamplePreview() => InOnePass(() =>
    {
        PublishActiveDashboard(SampleDashboardCatalog.Create(
            _general.SelectedSampleScenario.Value,
            _getString));
        DataState = SampleDataState.Idle;
        RebuildCompactProjection();
    });

    private void PublishActiveDashboard(DashboardSnapshot dashboard)
    {
        _rawDashboard = dashboard;
        DashboardSnapshot appearanceDashboard = AppearanceDashboardProjector.Apply(
            dashboard,
            _appearance.Settings,
            GetClock(IsSampleModeEnabled ? _activeScenario : null).GetUtcNow(),
            _getString);
        DashboardSnapshot layoutDashboard = _personalization.Apply(appearanceDashboard);
        lock (_providerLimitsGate)
        {
            _appearanceDashboard = appearanceDashboard;
            _layoutDashboard = layoutDashboard;
            _providerLimitsById.Clear();
        }
        ActiveSample = layoutDashboard;
        RebuildCompactProjection();
        if (_rawLocalUsage is not null)
        {
            LocalUsage = _personalization.Apply(_rawLocalUsage);
        }

        OnPropertyChanged(nameof(AreAllProvidersHidden));
    }

    private void OnSampleModeChanged(object? sender, EventArgs e)
    {
        GrokQuota = null;
        OnPropertyChanged(nameof(IsSampleModeEnabled));
        NotifyCompactPeriodChanged();
        OnPropertyChanged(nameof(IsSampleContext));
        OnPropertyChanged(nameof(IsLiveLoading));
        OnPropertyChanged(nameof(IsSampleLoading));
        Cancel();
        _hasPublishedDashboard = false;
        _activeScenario = null;
        ResultSurface = FlyoutSurfaceState.Loading;
        if (IsSampleModeEnabled && _sampleSession is not null)
        {
            RebuildSamplePreview();
        }

        _ = RunRefreshAsync(
            IsSampleModeEnabled ? _general.SelectedSampleScenario.Value : null,
            forceRefresh: false);
    }

    private void OnSampleScenarioChanged(object? sender, EventArgs e)
    {
        if (IsSampleModeEnabled)
        {
            _ = RunRefreshAsync(_general.SelectedSampleScenario.Value, forceRefresh: true);
        }
    }

    private void OnAppearanceChanged(object? sender, AppearanceSettings settings)
    {
        AppearanceSettings previous = _lastAppearanceSettings;
        _lastAppearanceSettings = settings;
        if (previous.DashboardPeriodDays != settings.DashboardPeriodDays)
        {
            _compactPeriodDays = settings.DashboardPeriodDays;
            NotifyCompactPeriodChanged();
            if (!IsSampleModeEnabled) RebuildCompactProjection();
        }

        OnPropertyChanged(nameof(Visualization));
        OnPropertyChanged(nameof(VisualizationToggleIcon));
        OnPropertyChanged(nameof(VisualizationToggleText));
        _liveSession.Appearance = settings;
        bool dashboardProjectionChanged = previous.UsageDisplay != settings.UsageDisplay
            || previous.ResetTimeDisplay != settings.ResetTimeDisplay;
        if (dashboardProjectionChanged && !IsSampleModeEnabled)
        {
            _liveSession.RefreshAccountQuotas();
        }

        if (previous.QuotaDisplay != settings.QuotaDisplay || dashboardProjectionChanged)
        {
            AccountQuotas = StyleAccounts(IsSampleModeEnabled ? AccountQuotas : _liveSession.AccountQuotas);
            if (GrokQuota is not null)
            {
                GrokQuota = GrokQuotaCard.Create(_liveSession.GetQuota("grok"), _liveSession.Clock, _getString, settings);
            }
        }

        if (previous.QuotaDisplay != settings.QuotaDisplay)
        {
            OnPropertyChanged(nameof(IsIconsQuotaMode));
            OnPropertyChanged(nameof(IsDetailedQuotaMode));
            RebuildCompactProjection();
            OnPropertyChanged(nameof(GlobalQuotaIconTiles));
        }

        if (dashboardProjectionChanged && _rawDashboard is not null)
        {
            PublishActiveDashboard(_rawDashboard);
        }
    }

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        if (_rawDashboard is not null)
        {
            PublishActiveDashboard(_rawDashboard);
        }

        // Account rows follow their provider's place and visibility in the layout.
        if (!IsSampleModeEnabled)
        {
            AccountQuotas = StyleAccounts(_liveSession.AccountQuotas);
        }
    }

    private void OnPersonalizationPropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (string.Equals(
                e.PropertyName,
                nameof(_personalization.Providers),
                StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(AreAllProvidersHidden));
        }
    }

    private TimeProvider GetClock(SampleScenario? scenario) =>
        scenario is null || _sampleSession is null ? _liveSession.Clock : _sampleSession.Clock;

    /// <summary>
    /// Groups updates that each ask for the compact projection, and rebuilds it once when the
    /// group ends. One session update used to rebuild it twice: once for the local usage rows
    /// and again for the composed dashboard, and the first result was thrown away unseen.
    /// </summary>
    private void InOnePass(Action apply)
    {
        _projectionBatchDepth++;
        try
        {
            apply();
        }
        finally
        {
            _projectionBatchDepth--;
            if (_projectionBatchDepth == 0 && _compactProjectionIsStale)
            {
                _compactProjectionIsStale = false;
                RebuildCompactProjectionCore();
            }
        }
    }

    private void RebuildCompactProjection()
    {
        if (_projectionBatchDepth > 0)
        {
            _compactProjectionIsStale = true;
            return;
        }

        RebuildCompactProjectionCore();
    }

    private void RebuildCompactProjectionCore(bool? includeVisualizations = null)
    {
        bool materializeVisualizations = includeVisualizations ?? _isPanelVisible;
        CompactDashboardProjection projection = CompactDashboardProjector.Create(
            DateOnly.FromDateTime(_liveSession.Clock.GetLocalNow().DateTime),
            _localUsageRollups,
            DetectedProviderIds,
            IsSampleModeEnabled,
            ActiveSample,
            LocalUsage,
            SelectedProvider?.ProviderId,
            _getString,
            GetProviderLimits,
            includeVisualizations: materializeVisualizations,
            periodDays: CompactPeriodDays);
        ProviderSummaries = projection.ProviderSummaries;
        PeriodProviderSummaries = projection.PeriodProviderSummaries;
        EmptyPeriodText = projection.EmptyPeriodText;
        ObservedProviders = projection.PeriodProviderSummaries.Where(summary => summary.HasData).ToArray();
        SpendProviders = projection.PeriodProviderSummaries.Where(summary => summary.CostUsd > 0).ToArray();
        ProviderOptions = projection.ProviderOptions;
        GlobalSpendSlices = projection.GlobalSpendSlices;
        GlobalCostText = projection.GlobalCostText;
        GlobalDonutCenterText = projection.GlobalDonutCenterText;
        GlobalFooterText = projection.GlobalFooterText;
        GlobalTokensText = projection.GlobalTokensText;
        GlobalCostBreakdownText = projection.GlobalCostBreakdownText;
        if (materializeVisualizations) GlobalHeatmap = projection.GlobalHeatmap;
        if (!GlobalActivity.SequenceEqual(projection.GlobalActivity))
        {
            GlobalActivity = projection.GlobalActivity;
        }
        GlobalCodexLimits = KeepIfUnchanged(GlobalCodexLimits, StyleWindows(projection.GlobalCodexLimits));
        GlobalClaudeLimits = KeepIfUnchanged(GlobalClaudeLimits, StyleWindows(projection.GlobalClaudeLimits));
        GlobalOtherLimits = KeepIfUnchanged(GlobalOtherLimits, StyleWindows(projection.GlobalOtherLimits));
        // Plan and observed-time text can change even when the windows themselves have not.
        if (IsIconsQuotaMode) OnPropertyChanged(nameof(GlobalQuotaIconTiles));

        DashboardProviderOption? nextSelection = ProviderOptions.FirstOrDefault(option =>
            string.Equals(option.ProviderId, projection.SelectedProviderId, StringComparison.Ordinal))
            ?? (ProviderOptions.Count == 0 ? null : ProviderOptions[0]);
        if (!Equals(SelectedProvider, nextSelection))
        {
            _applyingCompactProjection = true;
            try { SelectedProvider = nextSelection; }
            finally { _applyingCompactProjection = false; }
        }
        if (materializeVisualizations)
        {
            ApplySelectedProviderProjection(new CompactSelectedProviderProjection(
                projection.SelectedProviderHeatmap,
                projection.SelectedProviderTrend,
                projection.SelectedProviderLimits));
        }
        else
        {
            SelectedProviderLimits = KeepIfUnchanged(SelectedProviderLimits, StyleWindows(projection.SelectedProviderLimits));
        }
        _compactVisualizationsAreStale = !materializeVisualizations;

        OnPropertyChanged(nameof(CoverageHintText));
        OnPropertyChanged(nameof(CoverageTooltip));
    }

    // A new list makes the repeaters rebuild every quota element, so an unchanged reading keeps its list.
    // The tray reads the same instance through GetProviderLimits, so its cache follows the kept list.
    private IReadOnlyList<QuotaWindow> KeepIfUnchanged(IReadOnlyList<QuotaWindow> current, IReadOnlyList<QuotaWindow> next)
    {
        if (ReferenceEquals(current, next) || !current.SequenceEqual(next)) return next;
        lock (_providerLimitsGate)
        {
            foreach (string providerId in _providerLimitsById.Keys.ToArray())
                if (ReferenceEquals(_providerLimitsById[providerId], next)) _providerLimitsById[providerId] = current;
        }

        return current;
    }

    private IReadOnlyList<QuotaWindow> StyleWindows(IReadOnlyList<QuotaWindow> windows)
    {
        QuotaDisplayStyle style = _appearance.Settings.QuotaDisplay;
        return windows.All(window => window.DisplayStyle == style) ? windows
            : windows.Select(window => window with { DisplayStyle = style }).ToArray();
    }

    private IReadOnlyList<AccountQuota> StyleAccounts(IReadOnlyList<AccountQuota> accounts)
    {
        IReadOnlyList<AccountQuota> styled = accounts.All(account => account.DisplayStyle == _appearance.Settings.QuotaDisplay
            && account.Windows.All(window => window.DisplayStyle == _appearance.Settings.QuotaDisplay)) ? accounts
            : accounts.Select(account => account with
            { Windows = StyleWindows(account.Windows), DisplayStyle = _appearance.Settings.QuotaDisplay }).ToArray();
        _providerStatus.Accounts.SetWindows(styled);
        return _personalization.Apply(styled);
    }

    private void ApplySelectedProviderProjection(CompactSelectedProviderProjection projection)
    {
        SelectedProviderHeatmap = projection.Heatmap;
        SelectedProviderTrend = projection.Trend;
        SelectedProviderLimits = KeepIfUnchanged(SelectedProviderLimits, StyleWindows(projection.Limits));
        OnPropertyChanged(nameof(SelectedProviderSummary));
        OnPropertyChanged(nameof(SelectedProviderName));
        OnPropertyChanged(nameof(SelectedProviderCostText));
        OnPropertyChanged(nameof(SelectedProviderCostCaption));
        OnPropertyChanged(nameof(SelectedProviderTokensText));
        OnPropertyChanged(nameof(SelectedProviderHasData));
        OnPropertyChanged(nameof(SelectedProviderIsPartial));
        OnPropertyChanged(nameof(SelectedProviderHasUnpricedData));
        OnPropertyChanged(nameof(SelectedProviderCoverageGlyph));
        OnPropertyChanged(nameof(SelectedProviderCoverageHintText));
        OnPropertyChanged(nameof(SelectedProviderCoverageTooltip));
        OnPropertyChanged(nameof(SelectedProviderHasLimits));
    }
}
