using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using TokenUsage.App.Controls;
using TokenUsage.App.ViewModels.Tray;
using TokenUsage.App.ViewModels;
using TokenUsage.Core.Appearance;
using TokenUsage.Platform.Windows.Display;
using TokenUsage.Platform.Windows.Placement;
using TokenUsage.Platform.Windows.Windowing;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using WinRT;
using WinRT.Interop;

namespace TokenUsage.App;

public sealed partial class TraySummaryWindow : Window, IDisposable
{
    private const double HorizontalChromeDips = 20d;
    private const double VerticalChromeDips = 18d;
    private const double IconGapDips = 5d;

    private readonly nint _windowHandle;
    private readonly AccessibilitySettings _accessibility = new();
    private readonly UISettings _systemSettings = new();
    private DesktopAcrylicController? _acrylic;
    private SystemBackdropConfiguration? _backdropConfiguration;
    private Storyboard? _visibilityTransition;
    private bool _disposed;
    private bool _contentInitialized;
    private PlatformRect _iconBounds;

    public TraySummaryWindow()
    {
        InitializeComponent();
        SummaryView.PointerEntered += (_, _) => IsPointerOver = true;
        SummaryView.PointerExited += (_, _) => IsPointerOver = false;
        SummaryView.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (IsVisible && !_disposed)
            {
                SummaryView.MeasureContent();
                PositionAndShow(_iconBounds);
            }
        });
        _windowHandle = WindowNative.GetWindowHandle(this);
        ConfigureWindow();
        AppWindow.Hide();
    }

    public bool IsVisible { get; private set; }
    public bool IsPointerOver { get; private set; }

    public void Show(
        IReadOnlyList<TrayProviderSummary> items,
        AppearanceSettings appearance,
        PlatformRect iconBounds,
        IReadOnlyList<AccountQuota>? accounts = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(appearance);
        if (iconBounds.Width <= 0 || iconBounds.Height <= 0)
        {
            throw new ArgumentException("The tray icon bounds must have positive size.", nameof(iconBounds));
        }

        bool entering = !IsVisible;
        double initialOpacity = _visibilityTransition is null ? 0 : SummaryView.Opacity;
        _iconBounds = iconBounds;
        SummaryView.Apply(items, appearance, accounts);
        ApplyBackdrop(appearance);
        if (entering)
        {
            StopTransition();
            SummaryView.Opacity = MotionSettings.AreAnimationsEnabled() ? initialOpacity : 1;
        }
        IsVisible = true;
        PositionAndShow(iconBounds);
        if (entering && SummaryView.Opacity < 1)
            AnimateOpacity(1);
    }

    public void Refresh(
        IReadOnlyList<TrayProviderSummary> items,
        AppearanceSettings appearance)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(appearance);
        SummaryView.Apply(items, appearance);
        ApplyBackdrop(appearance);
    }

    public void Hide(bool immediate = false)
    {
        if (_disposed || (!IsVisible && (!immediate || _visibilityTransition is null)))
        {
            return;
        }

        IsVisible = false;
        IsPointerOver = false;
        if (immediate || !MotionSettings.AreAnimationsEnabled())
            FinishHide();
        else
            AnimateOpacity(0);
    }

    private void ApplyBackdrop(AppearanceSettings appearance)
    {
        int amount = TransparencyMaterial.EffectiveAmount(
            appearance, _accessibility.HighContrast, _systemSettings.AdvancedEffectsEnabled);
        if (amount == 0)
        {
            _acrylic?.Dispose();
            _acrylic = null;
            _backdropConfiguration = null;
            SummaryView.SetTransparency(false);
            return;
        }

        // The preview tracks the pointer without taking activation from the foreground app.
        _backdropConfiguration ??= new SystemBackdropConfiguration { IsInputActive = true };
        bool light = SummaryView.ActualTheme == ElementTheme.Light;
        _backdropConfiguration.Theme = light ? SystemBackdropTheme.Light : SystemBackdropTheme.Dark;
        if (_acrylic is null)
        {
            _acrylic = new DesktopAcrylicController();
            TransparencyMaterial.Tune(_acrylic, amount, light);
            _acrylic.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>());
            _acrylic.SetSystemBackdropConfiguration(_backdropConfiguration);
        }
        else
        {
            TransparencyMaterial.Tune(_acrylic, amount, light);
        }
        SummaryView.SetTransparency(true);
    }

    private void AnimateOpacity(double target)
    {
        double initial = SummaryView.Opacity;
        StopTransition();
        var animation = new DoubleAnimation
        {
            From = initial,
            To = target,
            Duration = new Duration(TimeSpan.FromMilliseconds(target == 0 ? 120 : 160)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, SummaryView);
        Storyboard.SetTargetProperty(animation, nameof(UIElement.Opacity));
        var transition = new Storyboard();
        transition.Children.Add(animation);
        transition.Completed += (_, _) =>
        {
            if (_disposed || _visibilityTransition != transition)
                return;
            if (IsVisible)
            {
                StopTransition();
                SummaryView.Opacity = 1;
            }
            else
                FinishHide();
        };
        _visibilityTransition = transition;
        transition.Begin();
    }

    private void StopTransition()
    {
        _visibilityTransition?.Stop();
        _visibilityTransition = null;
    }

    private void FinishHide()
    {
        StopTransition();
        AppWindow.Hide();
        SummaryView.Opacity = 1;
    }

    private void ConfigureWindow()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            throw new InvalidOperationException("The tray preview presenter is unavailable.");
        }

        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(false, false);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Title = "TokenUsage";
        _ = WindowBorderStyle.TryRemoveNonClientFrame(_windowHandle);
        _ = WindowBorderStyle.TryHideSystemBorder(_windowHandle);
        _ = WindowBorderStyle.TryUseRoundedCorners(_windowHandle);
        _ = NonActivatingWindowStyle.TryApply(_windowHandle);
    }

    private void PositionAndShow(PlatformRect iconBounds)
    {
        MonitorPlacementContext display = MonitorPlacementContextProvider.Resolve(iconBounds);
        double widthDips = SummaryView.ContentWidthDips + HorizontalChromeDips;
        double heightDips = SummaryView.ContentHeightDips + VerticalChromeDips;
        FlyoutPlacementResult initial = FlyoutPlacementCalculator.Calculate(
            iconBounds,
            display.WorkArea,
            widthDips,
            heightDips,
            96,
            display.FallbackAnchor);
        PlatformRect initialBounds = TrayPopoverPlacement.MoveNextToIcon(
            initial.Bounds,
            iconBounds,
            initial.AnchorEdge,
            FlyoutPlacementCalculator.DipsToPixels(IconGapDips, 96));
        AppWindow.MoveAndResize(new RectInt32(
            initialBounds.Left,
            initialBounds.Top,
            initialBounds.Width,
            initialBounds.Height));

        uint dpi = MonitorPlacementContextProvider.GetWindowDpi(_windowHandle);
        FlyoutPlacementResult final = FlyoutPlacementCalculator.Calculate(
            iconBounds,
            display.WorkArea,
            widthDips,
            heightDips,
            dpi,
            display.FallbackAnchor);
        PlatformRect finalBounds = TrayPopoverPlacement.MoveNextToIcon(
            final.Bounds,
            iconBounds,
            final.AnchorEdge,
            FlyoutPlacementCalculator.DipsToPixels(IconGapDips, dpi));
        if (!_contentInitialized)
        {
            // WinUI must activate the XAML window once to connect its content tree.
            // Preserve the foreground window when initializing this hover preview.
            nint foreground = ForegroundWindowInspector.Current;
            Activate();
            _contentInitialized = true;
            if (ForegroundWindowInspector.IsForeground(_windowHandle))
                _ = ForegroundWindowActivator.TryActivate(foreground);
        }
        AppWindow.Show(activateWindow: false);
        if (!NonActivatingWindowStyle.TryShowAt(_windowHandle, finalBounds))
        {
            AppWindow.MoveAndResize(new RectInt32(
                finalBounds.Left,
                finalBounds.Top,
                finalBounds.Width,
                finalBounds.Height));
            AppWindow.Show();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IsVisible = false;
        StopTransition();
        _acrylic?.Dispose();
        Close();
        GC.SuppressFinalize(this);
    }
}
