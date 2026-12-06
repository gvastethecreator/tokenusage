using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.ApplicationModel.Resources;
using TokenUsage.App.ViewModels.Surfaces;

namespace TokenUsage.App.Views.Options;

public sealed partial class AppearanceOptionsView : UserControl
{
    private readonly ResourceLoader _resources = new();
    private AppearanceSurfaceViewModel? _viewModel;
    private bool _isInitialized;
    private bool _isTransparencyDragging;

    public AppearanceOptionsView()
    {
        InitializeComponent();
        // The slider handles its own pointer events, so these listen to handled ones too.
        AppearanceTransparencySlider.AddHandler(
            PointerPressedEvent,
            new PointerEventHandler((_, _) => _isTransparencyDragging = true),
            handledEventsToo: true);
        AppearanceTransparencySlider.AddHandler(
            PointerReleasedEvent,
            new PointerEventHandler((_, _) => CommitTransparency()),
            handledEventsToo: true);
        AppearanceTransparencySlider.AddHandler(
            PointerCaptureLostEvent,
            new PointerEventHandler((_, _) => CommitTransparency()),
            handledEventsToo: true);
        InitializeTintControls();
        _isInitialized = true;
    }

    public AppearanceSurfaceViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            _viewModel = value ?? throw new ArgumentNullException(nameof(value));
            if (_isInitialized)
            {
                Bindings.Update();
            }
        }
    }

    public UIElement PrimaryAction => AppearanceThemeSelector;

    public static double AmountValue(int amount) => amount;

    public string FormatTransparency(double value)
    {
        int amount = (int)Math.Round(value);
        return amount <= 0
            ? _resources.GetString("AppearanceTransparencyOff")
            : string.Format(
                CultureInfo.CurrentCulture,
                _resources.GetString("AppearanceTransparencyValueFormat"),
                amount);
    }

    // A drag previews on every window and saves once on release; a key press saves each step.
    private void OnTransparencySliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        int amount = (int)Math.Round(e.NewValue);
        if (_isTransparencyDragging)
        {
            _viewModel.PreviewTransparencyAmount(amount);
        }
        else
        {
            _viewModel.TransparencyAmount = amount;
        }
    }

    private void CommitTransparency()
    {
        if (!_isTransparencyDragging)
        {
            return;
        }

        _isTransparencyDragging = false;
        if (_viewModel is not null)
        {
            _viewModel.TransparencyAmount = (int)Math.Round(AppearanceTransparencySlider.Value);
        }
    }
}
