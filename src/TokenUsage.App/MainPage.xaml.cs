using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Input;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Storage;
using Windows.System;
using Windows.UI.ViewManagement;
using Windows.UI.Core;
using TokenUsage.App.Composition;
using TokenUsage.App.Controls;
using TokenUsage.App.Localization;
using TokenUsage.App.Services;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Layout;
using TokenUsage.Core.Session;
using TokenUsage.Platform.Windows.Storage;

namespace TokenUsage.App;

public sealed partial class MainPage : Page, IDisposable
{
    private readonly ResourceLoader _resources = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _relativeTimeTimer;
    // The first data the flyout shows arrives in a staggered reveal; later refreshes do not.
    private bool _revealPending = true;
    private FlyoutSurfaceState _lastSurfaceState;
    private OptionsSection _lastOptionsSection;
    private bool _disposed;
    private bool _motionAttached;
    private int _shareStatusToken;

    public MainPage()
    {
        TimeProvider clock = TimeProvider.System;
        string localFolderPath = TokenUsageDataDirectory.Resolve(
            () => ApplicationData.Current.LocalFolder.Path);
        var options = new AppCompositionOptions(
            DashboardLayoutPath: GetDashboardLayoutPath(localFolderPath),
            AppearanceSettingsPath: GetAppearanceSettingsPath(localFolderPath));
        ViewModel = AppComposition.CreateFlyoutViewModel(
            localFolderPath,
            clock,
            options,
            App.AlertNotifications);
        SessionHost = ViewModel.SessionHost;
        InitializeComponent();
        _lastSurfaceState = ViewModel.SurfaceState;
        _lastOptionsSection = ViewModel.ActiveOptionsSection;
        ApplyBodyScrollMode();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        KeyDown += OnKeyDown;
        Loaded += OnLoaded;
        ContentMotion.ActiveChanged += OnMotionActiveChanged;
        _relativeTimeTimer = DispatcherQueue.CreateTimer();
        _relativeTimeTimer.Interval = TimeSpan.FromSeconds(30);
        _relativeTimeTimer.Tick += OnRelativeTimeTimerElapsed;
        _relativeTimeTimer.Start();
        // Start after the window finishes constructing, so its launch options (such as sample
        // mode for captures) apply before the first pass reads any local usage.
        _ = DispatcherQueue.TryEnqueue(() => _ = ViewModel.StartAsync());
    }

    public event EventHandler? HideRequested;

    private readonly TokenUsage.App.Controls.ThemeSwitchTransition _themeSwitch = new();

    /// <summary>Hides an element while a condition holds, such as the refresh icon while its ring spins.</summary>
    public static Visibility CollapsedWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    // The relative age is read when the tooltip opens, so it never shows a stale "min ago".
    private void OnRefreshToolTipOpened(object sender, RoutedEventArgs e) =>
        HeaderRefreshToolTip.Content = ViewModel.Dashboard.LastUpdatedText;

    private void OnThemeLogoClick(object sender, RoutedEventArgs e)
    {
        var appearance = ViewModel.Options.Appearance;
        if (!appearance.CanChangeTheme) return;
        var theme = ActualTheme == ElementTheme.Light ? AppThemeMode.Dark : AppThemeMode.Light;
        appearance.SelectedTheme = appearance.ThemeOptions.Single(option => option.Value == theme);
    }

    public event EventHandler? UsageReportRequested;

    public event EventHandler? LayoutAnimationProgressed;

    public FlyoutViewModel ViewModel { get; }

    public AppSessionHost SessionHost { get; }

    public FrameworkElement MeasureRoot => FlyoutChrome;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _themeSwitch.Stop();
        _relativeTimeTimer.Stop();
        _relativeTimeTimer.Tick -= OnRelativeTimeTimerElapsed;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        KeyDown -= OnKeyDown;
        Loaded -= OnLoaded;
        ContentMotion.ActiveChanged -= OnMotionActiveChanged;
        _shareStatusToken++;
        ViewModel.Dispose();
        GC.SuppressFinalize(this);
    }

    private async void OnRelativeTimeTimerElapsed(
        Microsoft.UI.Dispatching.DispatcherQueueTimer sender,
        object args)
    {
        await ViewModel.Dashboard.RefreshLocalQuotaAsync();
        ViewModel.RefreshRelativeTime();
    }

    private void OnUsageReportButtonClick(object sender, RoutedEventArgs e) =>
        UsageReportRequested?.Invoke(this, EventArgs.Empty);

    private void OnVisualizationToggleClick(object sender, RoutedEventArgs e) =>
        DashboardSurfaceView.CycleVisualizationWithTransition();

    private async void OnShareCaptureClick(object sender, RoutedEventArgs e)
    {
        if (MotionSettings.IsCapturing) return;
        ViewModel.Dashboard.EnsureVisualizationsCurrent();
        Control? source = sender as Control;
        double actionButtonsOpacity = HeaderActionButtons.Opacity;
        bool actionButtonsHitTest = HeaderActionButtons.IsHitTestVisible;
        try
        {
            MotionSettings.IsCapturing = true;
            DataReveal.CompleteAll(XamlRoot);
            foreach (UIElement view in new UIElement[] { CardSurface, OptionsSurfaceView, DashboardSurfaceView })
            {
                ContentMotion.Settle(view);
            }

            DashboardSurfaceView.SettleForCapture();
            if (source is not null)
            {
                source.IsEnabled = false;
            }

            HeaderActionButtons.Opacity = 0;
            HeaderActionButtons.IsHitTestVisible = false;
            FlyoutChrome.UpdateLayout();
            await Task.Yield();
            ShareCaptureResult result = await ShareCaptureService.CaptureAsync(
                FlyoutChrome,
                "compact",
                App.GetShellColor(FlyoutChrome.ActualTheme));
            if (App.TryShowCaptureNotification(result))
            {
                _shareStatusToken++;
                ShareStatusInfoBar.IsOpen = false;
            }
            else ShowShareStatus(
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    GetString(result.CopiedToClipboard ? "ShareCaptureSuccessFormat" : "ShareCaptureSavedFormat"),
                    result.FilePath),
                result.CopiedToClipboard ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            ShowShareStatus(GetString("ShareCaptureError"), InfoBarSeverity.Error);
        }
        finally
        {
            MotionSettings.IsCapturing = false;
            HeaderActionButtons.Opacity = actionButtonsOpacity;
            HeaderActionButtons.IsHitTestVisible = actionButtonsHitTest;
            FlyoutChrome.UpdateLayout();
            if (source is not null)
            {
                source.IsEnabled = true;
            }
        }
    }

    private void OnDashboardReportRequested(object? sender, EventArgs e) =>
        UsageReportRequested?.Invoke(this, e);

    private void OnDashboardLayoutAnimationProgressed(object? sender, EventArgs e) =>
        LayoutAnimationProgressed?.Invoke(sender, EventArgs.Empty);

    public void ApplyAppearance(
        AppearanceSettings settings,
        bool transparencyActive)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _themeSwitch.Apply(this, HeaderThemeLogo, settings.Theme switch
        {
            AppThemeMode.Light => ElementTheme.Light,
            AppThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        });
        OpaqueSurface.Visibility = transparencyActive
            ? Visibility.Collapsed
            : Visibility.Visible;
        _ = VisualStateManager.GoToState(
            this,
            settings.Density == AppDensityMode.Compact
                ? "CompactDensity"
                : "RegularDensity",
            useTransitions: false);
        OptionsSurfaceView.ApplyAppearance(settings);
        DashboardSurfaceView.ApplyAppearance(settings);
    }

    /// <summary>
    /// Gives rows that appear, leave or move their shared motion. It runs once, after the
    /// flyout first lays out, so nothing is attached on the startup path.
    /// </summary>
    public void EnsureMotionAttached()
    {
        if (_motionAttached)
        {
            return;
        }

        _motionAttached = true;
        ContentMotion.AttachReveal(HeaderBar, includeHide: false);
        ContentMotion.AttachReveal(HeaderScanStatus, includeHide: true);
        // Views leave on their own exit while the next one arrives over them: the dashboard
        // drifts left toward the options it opens, options drift right back to the dashboard.
        ContentMotion.SetViewExit(HeaderBar, 0);
        ContentMotion.SetViewExit(CardSurface, 0);
        ContentMotion.SetViewExit(DashboardSurfaceView, -1);
        ContentMotion.SetViewExit(OptionsSurfaceView, 1);
        OptionsSurfaceView.AttachMotion();
        DashboardSurfaceView.AttachMotion();
    }

    /// <summary>Switches the panel views to their stacked layouts for a large Windows text size.</summary>
    public void ApplyTextScale(bool isLargeText) => DashboardSurfaceView.ApplyTextScale(isLargeText);

    public void FocusPrimaryAction() => FocusPrimaryAction(remainingAttempts: 2, animatePanel: false);

    private void FocusPrimaryAction(int remainingAttempts, bool animatePanel)
    {
        UIElement target = ViewModel.SurfaceState switch
        {
            FlyoutSurfaceState.Options => OptionsSurfaceView.GetPrimaryAction(
                ViewModel.ActiveOptionsSection,
                animatePanel),
            FlyoutSurfaceState.Loading => HeaderRefreshButton,
            FlyoutSurfaceState.Sample => HeaderRefreshButton,
            FlyoutSurfaceState.SampleUnavailable => SampleRetryButton,
            _ => EmptyOpenOptionsButton,
        };

        if (!target.Focus(FocusState.Programmatic) && remainingAttempts > 0)
        {
            _ = DispatcherQueue.TryEnqueue(
                () => FocusPrimaryAction(remainingAttempts - 1, animatePanel: false));
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool isControlDown = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        object? focusedElement = FocusManager.GetFocusedElement(XamlRoot);
        bool isEditingText = focusedElement is TextBox or PasswordBox or RichEditBox;
        if (e.Key == VirtualKey.Z
            && isControlDown
            && ViewModel.IsOptions
            && ViewModel.Personalization.CanUndo
            && !isEditingText)
        {
            _ = ViewModel.Personalization.UndoAsync();
            e.Handled = true;
            return;
        }

        if (e.Key != VirtualKey.Escape)
        {
            return;
        }

        if (ViewModel.IsOptions)
        {
            ViewModel.OptionsNavigation.NavigateBackCommand.Execute(null);
        }
        else
        {
            HideRequested?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool surfaceChanged = string.Equals(
            e.PropertyName,
            nameof(ViewModel.SurfaceState),
            StringComparison.Ordinal);
        bool optionsSectionChanged = string.Equals(
            e.PropertyName,
            nameof(ViewModel.ActiveOptionsSection),
            StringComparison.Ordinal);
        if (surfaceChanged || optionsSectionChanged)
        {
            ContentMotion.SuspendHide(DispatcherQueue);
            FlyoutSurfaceState previousSurface = _lastSurfaceState;
            OptionsSection previousSection = _lastOptionsSection;
            FlyoutSurfaceState nextSurface = ViewModel.SurfaceState;
            OptionsSection nextSection = ViewModel.ActiveOptionsSection;
            _lastSurfaceState = nextSurface;
            _lastOptionsSection = nextSection;
            ApplyBodyScrollMode();
            bool surfaceNavigation = surfaceChanged
                && (previousSurface == FlyoutSurfaceState.Options
                    || nextSurface == FlyoutSurfaceState.Options);
            bool isNavigationChange = optionsSectionChanged || surfaceNavigation;
            if (surfaceNavigation)
            {
                // The next view slides in over the one leaving, in the direction of travel.
                float offset = (float)GetViewTransitionOffset(
                    previousSurface,
                    previousSection,
                    nextSurface,
                    nextSection);
                ContentMotion.SetViewEntrance(GetSurfaceView(nextSurface), new System.Numerics.Vector2(offset, 0));
            }
            else if (surfaceChanged && nextSurface == FlyoutSurfaceState.Sample && _revealPending)
            {
                // Data arrived: the card fades on its exit while the data reveals over it.
                ContentMotion.SetViewEntrance(DashboardSurfaceView, null);
                QueueDataReveal();
            }
            else if (surfaceChanged)
            {
                // Loading, empty and unavailable swap in place: rise in gently.
                ContentMotion.SetViewEntrance(GetSurfaceView(nextSurface), new System.Numerics.Vector2(0, 10));
            }

            // A section change inside options switches its tab with the tab's own crossfade.
            bool animatePanel = optionsSectionChanged && !surfaceChanged;
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                BodyScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
                if (isNavigationChange)
                {
                    FocusPrimaryAction(remainingAttempts: 2, animatePanel);
                }
            });

            if (surfaceChanged && ViewModel.IsSample)
            {
                ScheduleSampleReveal();
            }

            return;
        }

        if (string.Equals(e.PropertyName, nameof(ViewModel.SampleRevealToken), StringComparison.Ordinal)
            && ViewModel.IsSample)
        {
            ScheduleSampleReveal();
        }
    }

    private UIElement GetSurfaceView(FlyoutSurfaceState surface) => surface switch
    {
        FlyoutSurfaceState.Options => OptionsSurfaceView,
        FlyoutSurfaceState.Sample => DashboardSurfaceView,
        _ => CardSurface,
    };

    private void OnLoaded(object sender, RoutedEventArgs e) => ContentMotion.RegisterFlyoutRoot(XamlRoot);

    // The flyout is about to show: data it has not revealed yet reveals with its first frame.
    // A flyout hidden first shows its dashboard as it is.
    private void OnMotionActiveChanged(object? sender, EventArgs e)
    {
        if (ContentMotion.IsActive && _revealPending && ViewModel.IsSample)
        {
            QueueDataReveal();
        }
    }

    /// <summary>
    /// Starts the first data reveal. It only starts compositor animations, so the window's
    /// first frame is not delayed and already draws the data in place, faint. A hidden flyout
    /// keeps the reveal for its next open.
    /// </summary>
    private void QueueDataReveal()
    {
        if (XamlRoot is null)
        {
            return;
        }

        ContentMotion.RegisterFlyoutRoot(XamlRoot);
        if (DashboardSurfaceView.PlayDataReveal())
        {
            _revealPending = false;
        }
    }

    private void ApplyBodyScrollMode()
    {
        bool allowScrolling = !ViewModel.IsSample;
        BodyScrollViewer.VerticalScrollMode = allowScrolling
            ? ScrollMode.Enabled
            : ScrollMode.Disabled;
        BodyScrollViewer.VerticalScrollBarVisibility = allowScrolling
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;
    }

    private static double GetViewTransitionOffset(
        FlyoutSurfaceState previousSurface,
        OptionsSection previousSection,
        FlyoutSurfaceState nextSurface,
        OptionsSection nextSection)
    {
        const double offset = MotionSettings.ViewTransitionOffset;
        if (previousSurface != nextSurface)
        {
            return nextSurface == FlyoutSurfaceState.Options ? offset : -offset;
        }

        return GetOptionsDepth(nextSection) >= GetOptionsDepth(previousSection) ? offset : -offset;
    }

    private static int GetOptionsDepth(OptionsSection section) => section switch
    {
        OptionsSection.Home => 0,
        OptionsSection.ProviderStatus => 2,
        _ => 1,
    };

    private static string GetDashboardLayoutPath(string localFolderPath)
    {
#if DEBUG || UI_TEST_FIXTURES
        string? overrideArgument = Environment.GetCommandLineArgs().FirstOrDefault(argument =>
            argument.StartsWith("--test-layout-path=", StringComparison.OrdinalIgnoreCase));
        if (overrideArgument is not null)
        {
            return overrideArgument[(overrideArgument.IndexOf('=') + 1)..];
        }
#endif
        return Path.Combine(localFolderPath, DashboardLayoutStore.DefaultFileName);
    }

    private static string GetAppearanceSettingsPath(string localFolderPath)
    {
#if DEBUG || UI_TEST_FIXTURES
        string? overrideArgument = Environment.GetCommandLineArgs().FirstOrDefault(argument =>
            argument.StartsWith("--test-appearance-path=", StringComparison.OrdinalIgnoreCase));
        if (overrideArgument is not null)
        {
            return overrideArgument[(overrideArgument.IndexOf('=') + 1)..];
        }
#endif
        return Path.Combine(localFolderPath, AppearanceSettingsStore.DefaultFileName);
    }

    private void ScheduleSampleReveal()
        => DashboardSurfaceView.ScheduleReveal();

    private async void ShowShareStatus(string message, InfoBarSeverity severity)
    {
        int token = ++_shareStatusToken;
        ShareStatusInfoBar.Message = message;
        ShareStatusInfoBar.Severity = severity;
        ShareStatusInfoBar.IsOpen = true;
        // Queued, so it runs after a capture has ended and motion is allowed again.
        _ = DispatcherQueue.TryEnqueue(() => ContentMotion.PlayEntrance(
            ShareStatusInfoBar,
            new System.Numerics.Vector2(0, -8)));
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (token == _shareStatusToken)
        {
            ShareStatusInfoBar.IsOpen = false;
        }
    }

    private string GetString(string key)
    {
        string value = _resources.GetString(key);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"The resource '{key}' is missing.")
            : value;
    }
}
