using System.ComponentModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Alerts;
using TokenUsage.Core.Providers;
using TokenUsage.App.Composition;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.App.ViewModels.Tray;
using TokenUsage.Core.Session;
using TokenUsage.Platform.Windows.Display;
using TokenUsage.Platform.Windows.Placement;
using TokenUsage.Platform.Windows.Storage;
using TokenUsage.Platform.Windows.Tray;
using TokenUsage.Platform.Windows.Windowing;
using WinRT.Interop;
using Windows.Storage;

namespace TokenUsage.App;

public sealed partial class MainWindow : Window, IDisposable
{
    private readonly ResourceLoader _resources = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _activationGuardTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _systemVisualSettingsTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _traySummaryDismissTimer;
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly UISettings _uiSettings = new();
    private readonly nint _windowHandle;
    private readonly double? _preferredWidthDipsForTest;
    private double _preferredWidthDips;
    private double _appliedTextScale = double.NaN;
    private AppearanceSettings? _appliedAppearance;
    private TrayIconHost? _trayIcon;
    private TraySummaryWindow? _traySummaryWindow;
    private UsageReportWindow? _reportWindow;
    private bool _isFlyoutVisible;
    private bool _isTransparencyActive;
    private bool _suppressDeactivateHide;
    private bool _layoutAnimationPositionPending;
    private PlatformRect? _resizeTarget;
    private PlatformRect _resizeFrom;
    private long _resizeStarted;
    private uint _resizeDpi;
    private readonly bool _traySummaryPinnedForTest;
    private bool _disposed;
    private bool _lastHighContrast;
    private bool _lastAdvancedEffects;
    private Windows.UI.Color _lastSystemBackground;
    private Windows.UI.Color _lastSystemForeground;

    public MainWindow(
        bool showForTest = false,
        bool useSampleForTest = false,
        double? preferredWidthDipsForTest = null,
        bool showTraySummaryForTest = false,
        bool openReportForTest = false)
    {
        InitializeComponent();

        _preferredWidthDipsForTest = preferredWidthDipsForTest;
        _preferredWidthDips = preferredWidthDipsForTest ?? FlyoutSizePolicy.WidthDips;
        _traySummaryPinnedForTest = showTraySummaryForTest;

        _activationGuardTimer = DispatcherQueue.CreateTimer();
        _activationGuardTimer.Interval = TimeSpan.FromMilliseconds(500);
        _activationGuardTimer.IsRepeating = false;
        _activationGuardTimer.Tick += OnActivationGuardElapsed;

        _systemVisualSettingsTimer = DispatcherQueue.CreateTimer();
        _systemVisualSettingsTimer.Interval = TimeSpan.FromSeconds(1);
        _systemVisualSettingsTimer.IsRepeating = true;
        _systemVisualSettingsTimer.Tick += OnSystemVisualSettingsTimerElapsed;
        CaptureSystemVisualSettings();

        _traySummaryDismissTimer = DispatcherQueue.CreateTimer();
        _traySummaryDismissTimer.Interval = TimeSpan.FromMilliseconds(120);
        _traySummaryDismissTimer.IsRepeating = true;
        _traySummaryDismissTimer.Tick += OnTraySummaryDismissTimerElapsed;

        _windowHandle = WindowNative.GetWindowHandle(this);
        ConfigureFlyoutWindow();
        RootPage.ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ApplyAppearance();
        UpdateStatusText();
        RootPage.HideRequested += OnHideRequested;
        RootPage.UsageReportRequested += OnUsageReportRequested;
        RootPage.LayoutAnimationProgressed += OnLayoutAnimationProgressed;
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
        AppWindow.Closing += OnAppWindowClosing;
        if (RootPage.ViewModel.Options.Updates is { } updates) updates.ExitRequested += OnUpdateExitRequested;

        AppWindow.Hide();
        RootPage.ViewModel.SetPanelVisible(false);
        InstallTrayIcon();

        if (showTraySummaryForTest)
        {
            RootPage.ViewModel.IsSampleModeEnabled = useSampleForTest;
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(750);
                if (!_disposed
                    && _trayIcon is not null
                    && _trayIcon.TryGetIconBounds(out PlatformRect iconBounds))
                {
                    ShowTraySummary(iconBounds);
                }
            });
        }

        if (showForTest)
        {
            RootPage.ViewModel.CloseWhenInactive = false;
            RootPage.ViewModel.IsSampleModeEnabled = useSampleForTest;
            _ = DispatcherQueue.TryEnqueue(() => ShowFlyout(true));
        }

        if (openReportForTest)
        {
            RootPage.ViewModel.CloseWhenInactive = false;
            RootPage.ViewModel.IsSampleModeEnabled = useSampleForTest;
            _ = DispatcherQueue.TryEnqueue(OpenUsageReport);
        }
    }

    private void ConfigureFlyoutWindow()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            throw new InvalidOperationException("The default window presenter is unavailable.");
        }

        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = false;
        presenter.SetBorderAndTitleBar(false, false);

        ApplyBorderlessChrome();

        AppWindow.IsShownInSwitchers = false;
        AppWindow.Title = GetString("AppTitle");
        AppWindow.SetIcon(GetIconPath());
    }

    private void InstallTrayIcon()
    {
        _trayIcon = new TrayIconHost(
            _windowHandle,
            GetIconPath(),
            GetString("TrayTooltip"),
            new TrayMenuLabels(
                GetString("TrayMenuUpdate"),
                GetString("TrayMenuSettings"),
                GetString("TrayMenuExit")));

        _trayIcon.Activated += OnTrayActivated;
        _trayIcon.Hovered += OnTrayHovered;
        _trayIcon.ContextMenuOpening += OnTrayContextMenuOpening;
        _trayIcon.OptionInvoked += OnTrayOptionInvoked;
        _trayIcon.UpdateRequested += OnTrayUpdateRequested;
        _trayIcon.SettingsRequested += OnTraySettingsRequested;
        _trayIcon.ExitRequested += OnTrayExitRequested;
    }

    private void OnTrayActivated(object? sender, TrayActivatedEventArgs e)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            HideTraySummary(force: true);
            if (e.Kind == TrayActivationKind.Mouse && _isFlyoutVisible)
            {
                HideFlyout();
                return;
            }

            ShowFlyout(e.Kind == TrayActivationKind.Keyboard);
        });
    }

    private void OnTrayHovered(object? sender, TrayHoveredEventArgs e)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed
                || !RootPage.ViewModel.Appearance.TrayPopover.IsEnabled
                || _isFlyoutVisible
                || _traySummaryWindow?.IsVisible is true)
            {
                return;
            }

            ShowTraySummary(e.IconBounds);
        });
    }

    private void OnTrayContextMenuOpening(object? sender, EventArgs e)
    {
        // The native menu opens synchronously on this window's UI thread.
        HideTraySummary(force: true);
        if (_trayIcon is not null) _trayIcon.Options = BuildTrayOptions();
    }

    private void OnTrayUpdateRequested(object? sender, EventArgs e)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            HideTraySummary(force: true);
            _ = RefreshFromTrayAsync();
        });
    }

    private async Task RefreshFromTrayAsync()
    {
        ShowFlyout(false);
        await RootPage.SessionHost.RefreshAsync(
            AppSessionRefreshReason.Manual,
            forceRefresh: true);
    }

    private void OnTraySettingsRequested(object? sender, EventArgs e)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            HideTraySummary(force: true);
            RootPage.ViewModel.OpenOptionsCommand.Execute(null);
            ShowFlyout(true);
        });
    }

    private void OnTrayExitRequested(object? sender, EventArgs e)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            RequestGracefulExit();
        });
    }

    private void ShowFlyout(bool focusPrimaryAction)
    {
        HideTraySummary(force: true);
        BeginActivationGuard();
        ApplyAppearance();
        ApplyTextScale();
        PositionFlyout();
        _isFlyoutVisible = true;
        RootPage.ViewModel.SetPanelVisible(true);
        AppWindow.Show();
        ApplyBorderlessChrome();
        _systemVisualSettingsTimer.Start();
        Activate();
        _ = ForegroundWindowActivator.TryActivate(_windowHandle);

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isFlyoutVisible)
            {
                PositionFlyout();
            }

            if (focusPrimaryAction && _isFlyoutVisible)
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (_isFlyoutVisible)
                    {
                        RootPage.FocusPrimaryAction();
                    }
                });
            }
        });
    }

    internal void ShowFromExternalActivation()
    {
        if (!_disposed)
        {
            ShowFlyout(true);
        }
    }

    internal void ShowAlertActivation(AlertActivationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_disposed)
        {
            return;
        }

        if (target.Area == AlertActivationArea.QuotaReport)
        {
            OpenUsageReport();
            return;
        }

        RootPage.ViewModel.OpenOptionsCommand.Execute(null);
        RootPage.ViewModel.OptionsNavigation.ShowProvidersCommand.Execute(null);
        RootPage.ViewModel.OptionsNavigation.ShowProviderStatusCommand.Execute(null);
        ShowFlyout(false);
        RootPage.ViewModel.ProviderStatus.FocusProvider(target.ProviderId);
    }

    internal IDisposable SuppressDeactivateHide()
    {
        _suppressDeactivateHide = true;
        _activationGuardTimer.Stop();
        return new DeactivateHideLease(this);
    }

    private void PositionFlyout(bool animateLayout = false, bool animateNavigation = false)
    {
        if (_trayIcon is null)
        {
            throw new InvalidOperationException("The tray icon has not been initialized.");
        }

        PlatformRect? iconBounds = _trayIcon.TryGetIconBounds(out var iconRect)
            ? iconRect
            : null;
        var display = MonitorPlacementContextProvider.Resolve(iconBounds);
        var desiredHeightDips = MeasureDesiredHeightDips(_preferredWidthDips);

        var initialHeightDips = FlyoutSizePolicy.ClampHeightDips(
            desiredHeightDips,
            display.WorkArea,
            96);
        var initialPlacement = FlyoutPlacementCalculator.Calculate(
            iconBounds,
            display.WorkArea,
            _preferredWidthDips,
            initialHeightDips,
            96,
            display.FallbackAnchor);
        if (!animateLayout && !animateNavigation && _resizeTarget is null) MoveTo(initialPlacement.Bounds);

        var effectiveDpi = MonitorPlacementContextProvider.GetWindowDpi(_windowHandle);
        var finalWidthDips = FlyoutSizePolicy.ClampWidthDips(
            _preferredWidthDips,
            display.WorkArea,
            effectiveDpi);
        desiredHeightDips = MeasureDesiredHeightDips(finalWidthDips);
        var finalHeightDips = FlyoutSizePolicy.ClampHeightDips(
            desiredHeightDips,
            display.WorkArea,
            effectiveDpi);
        var finalPlacement = FlyoutPlacementCalculator.Calculate(
            iconBounds,
            display.WorkArea,
            finalWidthDips,
            finalHeightDips,
            effectiveDpi,
            display.FallbackAnchor);
        if ((animateNavigation || _resizeTarget is not null) && _isFlyoutVisible
            && Controls.MotionSettings.AreAnimationsEnabled())
        {
            AnimateWindowBounds(finalPlacement.Bounds, effectiveDpi);
        }
        else
        {
            StopWindowResize();
            ApplyWindowBounds(finalPlacement.Bounds, effectiveDpi);
        }
    }

    private double MeasureDesiredHeightDips(double widthDips)
    {
        RootPage.MeasureRoot.Height = double.NaN;
        RootPage.MeasureRoot.Width = widthDips;
        RootPage.MeasureRoot.InvalidateMeasure();
        RootPage.MeasureRoot.UpdateLayout();
        RootPage.MeasureRoot.Measure(
            new Windows.Foundation.Size(
                widthDips,
                double.PositiveInfinity));

        var desiredHeight = RootPage.MeasureRoot.DesiredSize.Height;
        return double.IsFinite(desiredHeight) && desiredHeight > 0
            ? desiredHeight
            : FlyoutSizePolicy.MinimumHeightDips;
    }

    private void MoveTo(PlatformRect bounds)
    {
        AppWindow.MoveAndResize(
            new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool appearanceChanged = string.Equals(
            e.PropertyName,
            nameof(RootPage.ViewModel.Appearance),
            StringComparison.Ordinal);
        bool surfaceChanged = string.Equals(
            e.PropertyName,
            nameof(RootPage.ViewModel.SurfaceState),
            StringComparison.Ordinal);
        bool optionsSectionChanged = string.Equals(
            e.PropertyName,
            nameof(RootPage.ViewModel.ActiveOptionsSection),
            StringComparison.Ordinal);
        bool refreshChanged = string.Equals(
            e.PropertyName,
            nameof(RootPage.ViewModel.IsRefreshing),
            StringComparison.Ordinal);
        bool layoutChanged = string.Equals(
            e.PropertyName,
            nameof(RootPage.ViewModel.LayoutRevision),
            StringComparison.Ordinal);
        if (appearanceChanged)
        {
            AppearanceSettings settings = RootPage.ViewModel.Appearance;
            bool shellAppearanceChanged = HasShellAppearanceChanged(
                _appliedAppearance,
                settings);
            _appliedAppearance = settings;
            _reportWindow?.ApplyAppearance(settings);
            if (shellAppearanceChanged)
            {
                ApplyAppearance();
                UpdateVisibleTraySummary();
                ApplyBorderlessChrome();
                if (_isFlyoutVisible)
                {
                    SchedulePositionAfterLayout();
                }
            }
        }

        if (!surfaceChanged && !refreshChanged && !optionsSectionChanged && !layoutChanged)
        {
            return;
        }

        if (surfaceChanged || refreshChanged)
        {
            UpdateStatusText();
        }

        if ((surfaceChanged || optionsSectionChanged || layoutChanged) && _isFlyoutVisible)
        {
            BeginActivationGuard();
            SchedulePositionAfterLayout(animateNavigation: surfaceChanged || optionsSectionChanged);
        }

        if (layoutChanged || refreshChanged)
        {
            UpdateVisibleTraySummary();
        }
    }

    private void ApplyAppearance()
    {
        AppearanceSettings settings = RootPage.ViewModel.Appearance;
        _appliedAppearance = settings;
        bool transparencyActive = settings.IncreaseTransparency
            && !_accessibilitySettings.HighContrast
            && _uiSettings.AdvancedEffectsEnabled
            && Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported();

        if (transparencyActive != _isTransparencyActive)
        {
            SystemBackdrop = transparencyActive
                ? new DesktopAcrylicBackdrop()
                : null;
            _isTransparencyActive = transparencyActive;
        }

        App.ApplyCardMaterials(transparencyActive);
        RootPage.ApplyAppearance(settings, transparencyActive);
    }

    private void ShowTraySummary(PlatformRect iconBounds)
    {
        _traySummaryWindow ??= new TraySummaryWindow();
        _traySummaryWindow.Show(
            CreateTrayProviderSummaries(),
            RootPage.ViewModel.Appearance,
            iconBounds,
            RootPage.ViewModel.Dashboard.AccountQuotas);
        _traySummaryDismissTimer.Start();
        _systemVisualSettingsTimer.Start();
    }

    private IReadOnlyList<TrayProviderSummary> CreateTrayProviderSummaries()
    {
        TrayProviderPreference[] preferences = RootPage.ViewModel.Personalization.Providers
            .Select(row => new TrayProviderPreference(
                row.ProviderId,
                row.Name,
                row.IsVisible,
                row.IsHighlighted))
            .ToArray();
        return TraySummaryProjector.Create(
            preferences,
            RootPage.ViewModel.Dashboard.ProviderSummaries,
            RootPage.ViewModel.Dashboard.GetProviderLimits,
            GetString,
            RootPage.ViewModel.Appearance.TrayPopover);
    }

    private void UpdateVisibleTraySummary()
    {
        if (!RootPage.ViewModel.Appearance.TrayPopover.IsEnabled)
        {
            HideTraySummary(force: true);
            return;
        }

        if (_traySummaryWindow?.IsVisible is not true
            || _trayIcon is null
            || !_trayIcon.TryGetIconBounds(out PlatformRect iconBounds))
        {
            return;
        }

        _traySummaryWindow.Show(
            CreateTrayProviderSummaries(),
            RootPage.ViewModel.Appearance,
            iconBounds,
            RootPage.ViewModel.Dashboard.AccountQuotas);
    }

    private void HideTraySummary(bool force = false)
    {
        if (_traySummaryPinnedForTest && !force)
        {
            return;
        }

        _traySummaryDismissTimer.Stop();
        _traySummaryWindow?.Hide(immediate: force);
        if (!_isFlyoutVisible)
        {
            _systemVisualSettingsTimer.Stop();
        }
    }

    private void OnTraySummaryDismissTimerElapsed(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender,
        object args)
    {
        if (_traySummaryPinnedForTest)
        {
            return;
        }

        if ((_trayIcon is null || !_trayIcon.IsPointerOverIcon())
            && _traySummaryWindow?.IsPointerOver is not true)
        {
            HideTraySummary();
        }
    }

    private static bool HasShellAppearanceChanged(
        AppearanceSettings? previous,
        AppearanceSettings current) => previous is null
        || previous.Theme != current.Theme
        || previous.Density != current.Density
        || previous.IncreaseTransparency != current.IncreaseTransparency
        || previous.TrayPopover != current.TrayPopover;

    private void UpdateStatusText()
    {
        string resourceKey;
        if (RootPage.ViewModel.IsRefreshing || RootPage.ViewModel.IsLoading)
        {
            resourceKey = RootPage.ViewModel.IsSampleModeEnabled
                ? "SampleStatusLoading"
                : "StatusLoading";
        }
        else if (RootPage.ViewModel.IsSample || RootPage.ViewModel.IsSampleUnavailable)
        {
            resourceKey = RootPage.ViewModel.IsSampleModeEnabled
                ? "SampleStatus"
                : "LiveDashboardHeading";
        }
        else
        {
            resourceKey = "StatusIdle";
        }

        RootPage.ViewModel.StatusText = GetString(resourceKey);
    }

    private void SchedulePositionAfterLayout(bool animateNavigation = false)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isFlyoutVisible)
            {
                return;
            }

            PositionFlyout(animateLayout: true, animateNavigation: animateNavigation);
        });
    }

    private void OnLayoutAnimationProgressed(object? sender, EventArgs e)
    {
        if (_disposed || !_isFlyoutVisible || _layoutAnimationPositionPending)
        {
            return;
        }

        _layoutAnimationPositionPending = true;
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            _layoutAnimationPositionPending = false;
            if (!_disposed && _isFlyoutVisible)
            {
                PositionFlyout(animateLayout: true);
            }
        });
    }

    private void OnHideRequested(object? sender, EventArgs e) => HideFlyout();

    private void OnUsageReportRequested(object? sender, EventArgs e) => OpenUsageReport();

    private void OpenUsageReport()
    {
        if (_reportWindow is null)
        {
            string localFolderPath = TokenUsageDataDirectory.Resolve(
                () => ApplicationData.Current.LocalFolder.Path);
            string databasePath = AppComposition.GetUsageDatabasePath(localFolderPath);
            string resetHistoryPath = AppComposition.GetQuotaResetHistoryPath(localFolderPath);
            PlatformRect? iconBounds = _trayIcon is not null
                && _trayIcon.TryGetIconBounds(out PlatformRect trayIconBounds)
                    ? trayIconBounds
                    : null;
            MonitorPlacementContext display = MonitorPlacementContextProvider.Resolve(iconBounds);
            uint reportDpi = MonitorPlacementContextProvider.GetWindowDpi(_windowHandle);
            _reportWindow = new UsageReportWindow(
                databasePath,
                RootPage.ViewModel.Appearance,
                () => GetReportQuotaSources(resetHistoryPath),
                display.WorkArea,
                reportDpi);
            _reportWindow.Closed += OnUsageReportWindowClosed;
            RootPage.ViewModel.Dashboard.PropertyChanged += OnDashboardChangedForReport;
        }
        _reportWindow.Activate();
        _systemVisualSettingsTimer.Start();
    }

    // The report reads quota windows from the panel's published snapshot; a newer snapshot
    // (for example Claude's status line reading) must reach an already open report.
    private void OnDashboardChangedForReport(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RootPage.ViewModel.Dashboard.ActiveSample)
            or nameof(RootPage.ViewModel.Dashboard.AccountQuotas)
            or nameof(RootPage.ViewModel.Dashboard.UsesCodexAccounts)) _reportWindow?.Reload();
    }

    // The panel's own history holds one reading per provider; a provider read through
    // code-swap or claude-swap accounts is shown per account instead. Local tokens cannot be
    // assigned to one account, so only the panel's own readings get tokens per quota point.
    private List<ReportQuotaSource> GetReportQuotaSources(string resetHistoryPath)
    {
        IProviderAccountService? accounts = RootPage.ViewModel.Accounts;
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
                ? string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    _resources.GetString("CodexAccountProfileFormat"), history.Account.Number)
                : null);
            string name = ReportProjection.AgentName(providerId);
            sources.Add(new ReportQuotaSource(profile is null ? name : $"{name} · {profile}", history.HistoryPath,
                history.Account.InstanceKey, new HashSet<string>(StringComparer.Ordinal) { providerId }, TokensAttributable: false));
        }
        return sources;
    }

    private void OnUsageReportWindowClosed(object sender, WindowEventArgs args)
    {
        RootPage.ViewModel.Dashboard.PropertyChanged -= OnDashboardChangedForReport;
        if (_reportWindow is not null)
        {
            _reportWindow.Closed -= OnUsageReportWindowClosed;
            _reportWindow = null;
        }
        if (!_isFlyoutVisible && _traySummaryWindow?.IsVisible is not true)
            _systemVisualSettingsTimer.Stop();
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        ApplyBorderlessChrome();

        if (_suppressDeactivateHide || !_isFlyoutVisible)
        {
            return;
        }

        if (args.WindowActivationState == WindowActivationState.Deactivated
            && RootPage.ViewModel.CloseWhenInactive)
        {
            HideFlyout();
        }
    }

    private void ApplyBorderlessChrome()
    {
        _ = _accessibilitySettings.HighContrast
            ? WindowBorderStyle.TryRestoreAccessibleFrame(_windowHandle)
            : WindowBorderStyle.TryRemoveNonClientFrame(_windowHandle);
        // DWM keeps the corner preference across moves and resizes, so it is set with the frame.
        _ = WindowBorderStyle.TryUseRoundedCorners(_windowHandle);
        UpdateSystemBorder();
    }

    private void UpdateSystemBorder()
    {
        if (!_accessibilitySettings.HighContrast)
        {
            _ = WindowBorderStyle.TryHideSystemBorder(_windowHandle);
            return;
        }

        Windows.UI.Color color = _uiSettings.GetColorValue(UIColorType.Foreground);

        _ = WindowBorderStyle.TryMatchSystemBorder(
            _windowHandle,
            color.R,
            color.G,
            color.B);
    }

    private void OnSystemVisualSettingsTimerElapsed(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender,
        object args)
    {
        if (ApplyTextScale() && _isFlyoutVisible)
        {
            PositionFlyout(animateLayout: true);
        }

        bool highContrast = _accessibilitySettings.HighContrast;
        bool advancedEffects = _uiSettings.AdvancedEffectsEnabled;
        Windows.UI.Color background = _uiSettings.GetColorValue(UIColorType.Background);
        Windows.UI.Color foreground = _uiSettings.GetColorValue(UIColorType.Foreground);
        if (highContrast == _lastHighContrast
            && advancedEffects == _lastAdvancedEffects
            && background == _lastSystemBackground
            && foreground == _lastSystemForeground)
        {
            return;
        }

        _lastHighContrast = highContrast;
        _lastAdvancedEffects = advancedEffects;
        _lastSystemBackground = background;
        _lastSystemForeground = foreground;
        ApplyAppearance();
        _reportWindow?.ApplyAppearance(RootPage.ViewModel.Appearance);
        UpdateVisibleTraySummary();
        ApplyBorderlessChrome();
    }

    /// <summary>
    /// Follows the Windows text size: the flyout widens with it and, past
    /// <see cref="FlyoutSizePolicy.LargeTextScale"/>, the views switch to their stacked layouts.
    /// Returns true when the scale changed since the last call.
    /// </summary>
    private bool ApplyTextScale()
    {
        double textScale = _uiSettings.TextScaleFactor;
        if (textScale == _appliedTextScale) return false;
        _appliedTextScale = textScale;
        _preferredWidthDips = _preferredWidthDipsForTest ?? FlyoutSizePolicy.WidthForTextScale(textScale);
        RootPage.ApplyTextScale(textScale >= FlyoutSizePolicy.LargeTextScale);
        return true;
    }

    private void CaptureSystemVisualSettings()
    {
        _lastHighContrast = _accessibilitySettings.HighContrast;
        _lastAdvancedEffects = _uiSettings.AdvancedEffectsEnabled;
        _lastSystemBackground = _uiSettings.GetColorValue(UIColorType.Background);
        _lastSystemForeground = _uiSettings.GetColorValue(UIColorType.Foreground);
    }

    private void HideFlyout()
    {
        if (!_isFlyoutVisible)
        {
            return;
        }

        StopWindowResize();
        AppWindow.Hide();
        _isFlyoutVisible = false;
        RootPage.ViewModel.SetPanelVisible(false);
        _activationGuardTimer.Stop();
        if (_reportWindow is null && _traySummaryWindow?.IsVisible is not true)
            _systemVisualSettingsTimer.Stop();
        _suppressDeactivateHide = false;
    }

    private void BeginActivationGuard()
    {
        _suppressDeactivateHide = true;
        _activationGuardTimer.Stop();
        _activationGuardTimer.Start();
    }

    private void OnActivationGuardElapsed(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender,
        object args)
    {
        UpdateSystemBorder();
        _suppressDeactivateHide = false;
        if (_isFlyoutVisible
            && RootPage.ViewModel.CloseWhenInactive
            && !ForegroundWindowInspector.IsForeground(_windowHandle))
        {
            HideFlyout();
        }
    }

    private sealed class DeactivateHideLease : IDisposable
    {
        private MainWindow? _owner;

        public DeactivateHideLease(MainWindow owner) => _owner = owner;

        public void Dispose()
        {
            MainWindow? owner = Interlocked.Exchange(ref _owner, null);
            if (owner is null || owner._disposed)
            {
                return;
            }

            owner.BeginActivationGuard();
            owner.Activate();
            _ = ForegroundWindowActivator.TryActivate(owner._windowHandle);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        AppWindow.Closing -= OnAppWindowClosing;
        if (RootPage.ViewModel.Options.Updates is { } updates) updates.ExitRequested -= OnUpdateExitRequested;
        _activationGuardTimer.Stop();
        _activationGuardTimer.Tick -= OnActivationGuardElapsed;
        _systemVisualSettingsTimer.Stop();
        _systemVisualSettingsTimer.Tick -= OnSystemVisualSettingsTimerElapsed;
        _traySummaryDismissTimer.Stop();
        _traySummaryDismissTimer.Tick -= OnTraySummaryDismissTimerElapsed;
        RootPage.ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        RootPage.HideRequested -= OnHideRequested;
        RootPage.UsageReportRequested -= OnUsageReportRequested;
        StopWindowResize();
        RootPage.LayoutAnimationProgressed -= OnLayoutAnimationProgressed;
        if (_reportWindow is not null)
        {
            _reportWindow.Closed -= OnUsageReportWindowClosed;
            RootPage.ViewModel.Dashboard.PropertyChanged -= OnDashboardChangedForReport;
            _reportWindow.Close();
            _reportWindow = null;
        }
        _traySummaryWindow?.Dispose();
        _traySummaryWindow = null;
        RootPage.Dispose();
        DisposeTrayIcon();
        GC.SuppressFinalize(this);
    }

    private async void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_disposed) return;
        RootPage.Dispose();
        await RootPage.SessionHost.DisposeAsync();
        Dispose();
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon is null)
        {
            return;
        }

        _trayIcon.Activated -= OnTrayActivated;
        _trayIcon.Hovered -= OnTrayHovered;
        _trayIcon.ContextMenuOpening -= OnTrayContextMenuOpening;
        _trayIcon.OptionInvoked -= OnTrayOptionInvoked;
        _trayIcon.UpdateRequested -= OnTrayUpdateRequested;
        _trayIcon.SettingsRequested -= OnTraySettingsRequested;
        _trayIcon.ExitRequested -= OnTrayExitRequested;
        _trayIcon.Dispose();
        _trayIcon = null;
    }

    internal static string GetIconPath()
    {
        var appLocalPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        if (File.Exists(appLocalPath))
        {
            return appLocalPath;
        }

        // WAP places app binaries in a child folder while package assets stay
        // at the package root.
        var packageRootPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "Assets", "AppIcon.ico"));
        return File.Exists(packageRootPath)
            ? packageRootPath
            : appLocalPath;
    }

    private string GetString(string key)
    {
        var value = _resources.GetString(key);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"The resource '{key}' is missing.")
            : value;
    }
}
