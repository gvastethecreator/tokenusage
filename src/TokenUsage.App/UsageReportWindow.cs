using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using TokenUsage.App.Controls;
using Microsoft.UI.Xaml;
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
    private RectInt32[] _titleBarControlRects = [];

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
        // The header row is the title bar and draws its own caption buttons beside its controls;
        // the window keeps its system frame, menu (Alt+Space), snapping and resize borders.
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        SetTitleBar(_page.TitleBar);
        _page.CaptionButtons.Attach(this, GetString);
        _page.TitleBar.LayoutUpdated += (_, _) => UpdateTitleBarControls();
        Title = GetString("UsageReportWindowTitle");
        AppWindow.Title = Title;
        AppWindow.SetIcon(MainWindow.GetIconPath());
        ConfigureSize(workArea, dpi);
        ApplyAppearance(appearance);
        Closed += OnClosed;
    }

    // The header's controls take clicks instead of dragging the window. Layout passes run often;
    // the regions are sent only when a control moved, resized, showed or hid.
    private void UpdateTitleBarControls()
    {
        if (_disposed || _page.XamlRoot is not { } root) return;
        double scale = root.RasterizationScale;
        RectInt32[] rects = _page.TitleBarControls
            .Where(control => control.Visibility == Visibility.Visible && control.ActualWidth > 0)
            .Select(control =>
            {
                Windows.Foundation.Rect bounds = control.TransformToVisual(null).TransformBounds(
                    new Windows.Foundation.Rect(0, 0, control.ActualWidth, control.ActualHeight));
                return new RectInt32(
                    (int)Math.Floor(bounds.X * scale),
                    (int)Math.Floor(bounds.Y * scale),
                    (int)Math.Ceiling(bounds.Width * scale),
                    (int)Math.Ceiling(bounds.Height * scale));
            })
            .ToArray();
        if (rects.SequenceEqual(_titleBarControlRects)) return;
        _titleBarControlRects = rects;
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, rects);
    }

    public void ApplyAppearance(AppearanceSettings settings)
    {
        int amount = TransparencyMaterial.EffectiveAmount(
            settings, _accessibilitySettings.HighContrast, _uiSettings.AdvancedEffectsEnabled);
        if (amount == 0)
            SystemBackdrop = null;
        else if (SystemBackdrop is TunableAcrylicBackdrop backdrop)
            backdrop.Amount = amount;
        else
            SystemBackdrop = new TunableAcrylicBackdrop(amount);
        _page.ApplyAppearance(settings, amount > 0);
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
