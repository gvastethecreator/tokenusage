using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

/// <summary>
/// The window's own minimize, maximize or restore, and close buttons, for a window whose system
/// caption buttons are hidden (<see cref="TitleBarHeightOption.Collapsed"/>). Call
/// <see cref="Attach"/> once with the window; the maximize glyph then follows the window state and
/// the glyphs dim while the window is inactive. The buttons are ordinary XAML buttons: Tab and
/// Enter reach them, and each has a name and a tooltip with its keyboard shortcut.
/// </summary>
public sealed partial class CaptionButtons : UserControl
{
    private const string MaximizeGlyphCode = "\uE922";
    private const string RestoreGlyphCode = "\uE923";
    private Window? _window;
    private Func<string, string> _getString = key => key;
    private bool? _shownMaximized;

    public CaptionButtons() => InitializeComponent();

    /// <summary>The buttons, for a window that marks them as interactive inside its drag area.</summary>
    public IEnumerable<FrameworkElement> Buttons => [MinimizeButton, MaximizeButton, CloseButton];

    public void Attach(Window window, Func<string, string> getString)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(getString);
        if (_window is not null) throw new InvalidOperationException("The caption buttons already belong to a window.");
        _window = window;
        _getString = getString;
        Describe(MinimizeButton, "CaptionMinimize", "CaptionMinimizeShortcut");
        Describe(CloseButton, "CaptionClose", "CaptionCloseShortcut");
        UpdateMaximizeButton();
        window.Activated += OnWindowActivated;
        window.AppWindow.Changed += OnAppWindowChanged;
        window.Closed += OnWindowClosed;
    }

    private OverlappedPresenter? Presenter => _window?.AppWindow.Presenter as OverlappedPresenter;

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => Presenter?.Minimize();

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (Presenter is not { } presenter) return;
        if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
        else presenter.Maximize();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _window?.Close();

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange || args.DidSizeChange) UpdateMaximizeButton();
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args) =>
        VisualStateManager.GoToState(
            this,
            args.WindowActivationState == WindowActivationState.Deactivated ? "WindowInactive" : "WindowActive",
            useTransitions: false);

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_window is not { } window) return;
        window.Activated -= OnWindowActivated;
        window.AppWindow.Changed -= OnAppWindowChanged;
        window.Closed -= OnWindowClosed;
        _window = null;
    }

    private void UpdateMaximizeButton()
    {
        bool maximized = Presenter?.State == OverlappedPresenterState.Maximized;
        if (_shownMaximized == maximized) return;
        _shownMaximized = maximized;
        MaximizeGlyph.Glyph = maximized ? RestoreGlyphCode : MaximizeGlyphCode;
        Describe(
            MaximizeButton,
            maximized ? "CaptionRestore" : "CaptionMaximize",
            maximized ? "CaptionRestoreShortcut" : "CaptionMaximizeShortcut");
    }

    private void Describe(Button button, string nameKey, string shortcutKey)
    {
        string name = _getString(nameKey);
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAcceleratorKey(button, _getString(shortcutKey));
        ToolTipService.SetToolTip(button, InfoTooltip.CreateToolTip(new TooltipContent(name)
        {
            Rows = [new TooltipRow(_getString("CaptionShortcutLabel"), _getString(shortcutKey))],
        }));
    }
}
