using Microsoft.UI.Windowing;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.App.Views.Reports;
using TokenUsage.Core.Appearance;
using TokenUsage.Platform.Windows.Display;
using TokenUsage.Platform.Windows.Placement;

namespace TokenUsage.App;

public sealed class UsageReportWindow : Window, IDisposable
{
    private readonly ResourceLoader _resources = new();
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly UISettings _uiSettings = new();
    private readonly ReportViewModel _viewModel;
    private readonly ReportPage _page;
    private bool _disposed;
    private bool _reloadQueued;
    private bool _isTransparencyActive;

    public UsageReportWindow(
        string databasePath,
        AppearanceSettings appearance,
        Func<IReadOnlyList<ReportQuotaSource>> getQuotaSources,
        PlatformRect workArea,
        uint dpi)
    {
        _viewModel = new ReportViewModel(databasePath, getQuotaSources, GetString);
        _page = new ReportPage(_viewModel);
        Content = _page;
        ExtendsContentIntoTitleBar = true;
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        }

        SetTitleBar(_page.DragRegion);
        _page.Loaded += (_, _) => UpdateCaptionInset();
        _page.SizeChanged += (_, _) => UpdateCaptionInset();
        Title = GetString("UsageReportWindowTitle");
        AppWindow.Title = Title;
        AppWindow.SetIcon(MainWindow.GetIconPath());
        ConfigureSize(workArea, dpi);
        ApplyAppearance(appearance);
        Closed += OnClosed;
    }

    private void UpdateCaptionInset() =>
        _page.SetCaptionInset(AppWindow.TitleBar.RightInset / (_page.XamlRoot?.RasterizationScale ?? 1));

    public void ApplyAppearance(AppearanceSettings settings)
    {
        bool transparencyActive = settings.IncreaseTransparency && !_accessibilitySettings.HighContrast
            && _uiSettings.AdvancedEffectsEnabled && DesktopAcrylicController.IsSupported();
        if (transparencyActive != _isTransparencyActive)
        {
            SystemBackdrop = transparencyActive ? new DesktopAcrylicBackdrop() : null;
            _isTransparencyActive = transparencyActive;
        }
        _page.ApplyAppearance(settings, transparencyActive);
        ApplyTitleBarAppearance(settings);
    }

    /// <summary>Reads usage and quota histories again after the main panel published new ones.</summary>
    public void Reload()
    {
        if (_disposed || _reloadQueued) return;
        _reloadQueued = _page.DispatcherQueue.TryEnqueue(() =>
        {
            _reloadQueued = false;
            if (!_disposed) _ = _viewModel.LoadAsync();
        });
    }

    private void ConfigureSize(PlatformRect workArea, uint dpi)
    {
        PlatformRect bounds = ReportWindowPlacementPolicy.Calculate(workArea, dpi);
        AppWindow.MoveAndResize(
            new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
        }
    }

    private void ApplyTitleBarAppearance(AppearanceSettings settings)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        bool highContrast = _accessibilitySettings.HighContrast;
        bool dark = settings.Theme switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
        };
        Windows.UI.Color background = highContrast
            ? _uiSettings.GetColorValue(UIColorType.Background)
            : App.GetShellColor(dark ? ElementTheme.Dark : ElementTheme.Light);
        Windows.UI.Color foreground = highContrast
            ? _uiSettings.GetColorValue(UIColorType.Foreground)
            : dark
                ? Microsoft.UI.Colors.White
                : Microsoft.UI.Colors.Black;

        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        titleBar.BackgroundColor = _isTransparencyActive ? Microsoft.UI.Colors.Transparent : background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = titleBar.BackgroundColor;
        titleBar.InactiveForegroundColor = foreground;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = highContrast ? foreground : WithAlpha(foreground, 0x17);
        titleBar.ButtonHoverForegroundColor = highContrast ? background : foreground;
        titleBar.ButtonPressedBackgroundColor = highContrast ? foreground : WithAlpha(foreground, 0x0F);
        titleBar.ButtonPressedForegroundColor = highContrast ? background : foreground;

        static Windows.UI.Color WithAlpha(Windows.UI.Color color, byte alpha) =>
            Windows.UI.Color.FromArgb(alpha, color.R, color.G, color.B);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.Dispose();
        Closed -= OnClosed;
        GC.SuppressFinalize(this);
    }

    private string GetString(string key)
    {
        string value = _resources.GetString(key);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"The resource '{key}' is missing.")
            : value;
    }
}
