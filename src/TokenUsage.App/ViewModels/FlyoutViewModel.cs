using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Windows.ApplicationModel.Resources;
using TokenUsage.App.Localization;
using TokenUsage.App.Services;
using TokenUsage.App.ViewModels.Surfaces;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Alerts;
using TokenUsage.Core.Layout;
using Microsoft.UI.Dispatching;
using TokenUsage.Core.Session;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Claude;
using TokenUsage.Runtime.Windows;
using TokenUsage.Runtime.Windows.Claude;

namespace TokenUsage.App.ViewModels;

public partial class FlyoutViewModel : ObservableObject, IDisposable
{
    private readonly ResourceLoader _resources = new();
    private FlyoutSurfaceState _resultSurface = FlyoutSurfaceState.Loading;
    private bool _disposed;
    private readonly Func<CancellationToken, Task<bool>>? _clearClaudeLimitsCache;

    public FlyoutViewModel(
        SampleRefreshCoordinator? sampleRefreshCoordinator,
        AppSessionHost appSessionHost,
        LocalUsageCoordinator localUsageCoordinator,
        DashboardLayoutStore dashboardLayoutStore,
        AppearanceSettingsStore appearanceSettingsStore,
        QuotaResetHistoryStore quotaResetHistory,
        DataCollectionSettingsStore? dataCollectionSettings = null,
        AlertSettingsStore? alertSettings = null,
        IAlertNotificationSink? alertNotifications = null,
        UpdateOptionsViewModel? updates = null,
        ClaudeRateLimitStore? claudeRateLimits = null,
        ClaudeSettingsInstaller? claudeSettings = null,
        Func<CancellationToken, Task<bool>>? clearClaudeLimitsCache = null,
        IProviderAccountService? accounts = null,
        string? dataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(appSessionHost);
        ArgumentNullException.ThrowIfNull(localUsageCoordinator);
        ArgumentNullException.ThrowIfNull(dashboardLayoutStore);
        ArgumentNullException.ThrowIfNull(appearanceSettingsStore);
        ArgumentNullException.ThrowIfNull(quotaResetHistory);
        _clearClaudeLimitsCache = clearClaudeLimitsCache;

        OptionsNavigation = new OptionsNavigationViewModel();
        OptionsNavigation.PropertyChanged += OnOptionsNavigationPropertyChanged;
        OptionsNavigation.CloseRequested += OnOptionsNavigationCloseRequested;
        Personalization = new PersonalizationSurfaceViewModel(
            new DashboardLayoutEditor(dashboardLayoutStore),
            GetString);
        AppearanceOptions = new AppearanceSurfaceViewModel(
            new AppearanceSession(appearanceSettingsStore),
            GetString);
        AppearanceOptions.SettingsChanged += OnAppearanceSettingsChanged;
        GeneralOptions = new GeneralOptionsViewModel(
            GetString,
            dataCollectionSettings);
        GeneralOptions.BackgroundCollectionChanged += OnBackgroundCollectionChanged;
        GeneralOptions.DataCollectionRefreshChanged += OnDataCollectionRefreshChanged;
        ConfigureClaude(claudeRateLimits, claudeSettings, dataDirectory, appSessionHost);

        Accounts = accounts;
        ProviderStatus = new ProviderStatusSurfaceViewModel(
            GetString,
            accounts,
            () => appSessionHost.RefreshAsync(AppSessionRefreshReason.Manual, forceRefresh: true));
        Options = new OptionsSurfaceViewModel(
            OptionsNavigation,
            GeneralOptions,
            AppearanceOptions,
            Personalization,
            ProviderStatus,
            new NotificationsOptionsViewModel(alertSettings),
            updates);
        Dashboard = new DashboardSurfaceViewModel(
            sampleRefreshCoordinator is null ? null : new SampleDashboardSession(sampleRefreshCoordinator),
            new LiveDashboardSession(
                appSessionHost,
                localUsageCoordinator,
                quotaResetHistory,
                accounts),
            GeneralOptions,
            AppearanceOptions,
            Personalization,
            ProviderStatus,
            GetString,
            SynchronizationContext.Current,
            alertNotifications);
        Dashboard.PropertyChanged += OnDashboardPropertyChanged;
        _resultSurface = Dashboard.ResultSurface;
        _openRefreshTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _openRefreshTimer.Tick += (_, _) =>
        {
            if (!_disposed)
            {
                Dashboard.RefreshCommand.Execute(null);
            }
        };
        ApplyOpenRefreshInterval(GeneralOptions.SelectedDataCollectionRefresh?.Minutes ?? 0);
        if (dataDirectory is not null)
        {
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
            _hookRefreshes = new CoalescingRefreshRequests(RefreshForHookAsync, HookRefreshDebounce, TimeProvider.System);
            _hookRequests = LocalUsageRefreshGate.ListenForRequests(
                Composition.AppComposition.GetUsageDatabasePath(dataDirectory),
                _hookRefreshes.Request);
        }
    }

    // A burst of agent turns ending together causes one refresh.
    private static readonly TimeSpan HookRefreshDebounce = TimeSpan.FromSeconds(3);
    private readonly DispatcherQueueTimer _openRefreshTimer;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly CoalescingRefreshRequests? _hookRefreshes;
    private readonly IDisposable? _hookRequests;

    /// <summary>Runs a hook's local refresh on the UI thread, where the dashboard lives.</summary>
    private Task RefreshForHookAsync(CancellationToken cancellationToken)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.IsCancellationRequested
            || _dispatcherQueue?.TryEnqueue(async () =>
            {
                try
                {
                    await Dashboard.RefreshLocalUsageAsync();
                }
                finally
                {
                    finished.TrySetResult();
                }
            }) != true)
        {
            finished.TrySetResult();
        }

        return finished.Task;
    }

    private void StopHookRequests()
    {
        _hookRequests?.Dispose();
        _hookRefreshes?.Dispose();
    }

    private void OnBackgroundCollectionChanged(object? sender, EventArgs args) =>
        RefreshHookAutoSetup.EnsureInstalled(
            backgroundCollection: GeneralOptions.IsBackgroundCollectionEnabled);

    private async void OnClaudeLimitsChanged(object? sender, EventArgs args)
    {
        if (!_disposed && !GeneralOptions.IsClaudeLimitsEnabled && _clearClaudeLimitsCache is not null)
            await _clearClaudeLimitsCache(CancellationToken.None);
        if (!_disposed)
        {
            Dashboard.RefreshCommand.Execute(null);
        }
    }

    private void OnDataCollectionRefreshChanged(object? sender, EventArgs args) =>
        ApplyOpenRefreshInterval(GeneralOptions.SelectedDataCollectionRefresh?.Minutes ?? 0);

    private void ApplyOpenRefreshInterval(int minutes)
    {
        if (minutes <= 0)
        {
            _openRefreshTimer.Stop();
            return;
        }

        _openRefreshTimer.Interval = TimeSpan.FromMinutes(minutes);
        _openRefreshTimer.Start();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsOptions))]
    [NotifyPropertyChangedFor(nameof(IsSample))]
    [NotifyPropertyChangedFor(nameof(IsSampleUnavailable))]
    [NotifyPropertyChangedFor(nameof(IsCardSurface))]
    [NotifyPropertyChangedFor(nameof(IsUsageSurface))]
    [NotifyCanExecuteChangedFor(nameof(OpenOptionsCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseOptionsCommand))]
    public partial FlyoutSurfaceState SurfaceState { get; set; } = FlyoutSurfaceState.Empty;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int LayoutRevision { get; private set; }

    public OptionsNavigationViewModel OptionsNavigation { get; }

    public GeneralOptionsViewModel GeneralOptions { get; }

    public AppearanceSurfaceViewModel AppearanceOptions { get; }

    public PersonalizationSurfaceViewModel Personalization { get; }

    public ProviderStatusSurfaceViewModel ProviderStatus { get; }

    public DashboardSurfaceViewModel Dashboard { get; }

    public OptionsSurfaceViewModel Options { get; }

    /// <summary>code-swap and claude-swap accounts; the report reads their quota histories.</summary>
    public IProviderAccountService? Accounts { get; }

    public AppearanceSettings Appearance => AppearanceOptions.Settings;

    public AppSessionHost SessionHost => Dashboard.Host;

    public OptionsSection ActiveOptionsSection => OptionsNavigation.ActiveSection;

    public bool CloseWhenInactive
    {
        get => GeneralOptions.CloseWhenInactive;
        set => GeneralOptions.CloseWhenInactive = value;
    }

    public bool IsSampleModeEnabled
    {
        get => GeneralOptions.IsSampleModeEnabled;
        set => GeneralOptions.IsSampleModeEnabled = value;
    }

    public bool IsLoading => SurfaceState == FlyoutSurfaceState.Loading;

    public bool IsEmpty => SurfaceState == FlyoutSurfaceState.Empty;

    public bool IsOptions => SurfaceState == FlyoutSurfaceState.Options;

    public bool IsSample => SurfaceState == FlyoutSurfaceState.Sample;

    public bool IsSampleUnavailable => SurfaceState == FlyoutSurfaceState.SampleUnavailable;

    public bool IsCardSurface => !IsSample && !IsOptions;

    public bool IsUsageSurface => !IsOptions;

    public bool IsSampleContext => IsSampleModeEnabled && !IsOptions;

    public bool IsLiveLoading => IsLoading && !IsSampleModeEnabled;

    public bool IsSampleLoading => IsLoading && IsSampleModeEnabled;

    public bool IsRefreshing => Dashboard.IsRefreshing;

    public int SampleRevealToken => Dashboard.RevealToken;

    public string UnavailableTitle => Dashboard.UnavailableTitle;

    public string UnavailableBody => Dashboard.UnavailableBody;

    public string RetryButtonText => Dashboard.RetryButtonText;

    public string RetryAutomationName => Dashboard.RetryAutomationName;

    public IAsyncRelayCommand RefreshCommand => Dashboard.RefreshCommand;

    public async Task StartAsync()
    {
        await Dashboard.StartAsync().ConfigureAwait(true);
    }

    public void RefreshRelativeTime() => Dashboard.RefreshRelativeTime();

    public void SetPanelVisible(bool isVisible) => Dashboard.SetPanelVisible(isVisible);

    internal void StopSessionForExit()
    {
        _openRefreshTimer.Stop();
        StopHookRequests();
        Dashboard.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _openRefreshTimer.Stop();
        StopHookRequests();
        GeneralOptions.BackgroundCollectionChanged -= OnBackgroundCollectionChanged;
        GeneralOptions.DataCollectionRefreshChanged -= OnDataCollectionRefreshChanged;
        GeneralOptions.ClaudeLimitsChanged -= OnClaudeLimitsChanged;
        Options.Updates?.Dispose();
        OptionsNavigation.PropertyChanged -= OnOptionsNavigationPropertyChanged;
        OptionsNavigation.CloseRequested -= OnOptionsNavigationCloseRequested;
        AppearanceOptions.SettingsChanged -= OnAppearanceSettingsChanged;
        Dashboard.PropertyChanged -= OnDashboardPropertyChanged;
        Dashboard.Dispose();
        GC.SuppressFinalize(this);
    }

    [RelayCommand(CanExecute = nameof(CanOpenOptions))]
    private void OpenOptions()
    {
        OptionsNavigation.Open();
        SurfaceState = FlyoutSurfaceState.Options;
    }

    private bool CanOpenOptions() => !IsOptions;

    [RelayCommand(CanExecute = nameof(CanCloseOptions))]
    private void CloseOptions() => SurfaceState = _resultSurface;

    private bool CanCloseOptions() => IsOptions;

    private void OnOptionsNavigationCloseRequested(object? sender, EventArgs e) =>
        CloseOptions();

    private void OnOptionsNavigationPropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (string.Equals(
                e.PropertyName,
                nameof(OptionsNavigation.ActiveSection),
                StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(ActiveOptionsSection));
        }
    }

    private void OnAppearanceSettingsChanged(
        object? sender,
        AppearanceSettings settings) =>
        OnPropertyChanged(nameof(Appearance));

    private string GetString(string key)
    {
        string value = _resources.GetString(key);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"The resource '{key}' is missing.")
            : value;
    }
}
