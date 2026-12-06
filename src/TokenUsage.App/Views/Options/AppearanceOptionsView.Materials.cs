using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using TokenUsage.App.Controls;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.Views.Options;

public sealed partial class AppearanceOptionsView
{
    private bool _tintDragging;
    private bool _pickerOpen;

    private void InitializeTintControls()
    {
        TintStrengthSlider.AddHandler(PointerPressedEvent,
            new PointerEventHandler((_, _) => _tintDragging = true), true);
        TintStrengthSlider.AddHandler(PointerReleasedEvent,
            new PointerEventHandler((_, _) => CommitTintStrength()), true);
        TintStrengthSlider.AddHandler(PointerCaptureLostEvent,
            new PointerEventHandler((_, _) => CommitTintStrength()), true);
        ActualThemeChanged += (_, _) => UpdateTintReading();
    }

    public static string FormatColor(uint color) => "#" + color.ToString("X6", CultureInfo.InvariantCulture);

    public static SolidColorBrush ColorSwatch(uint color) => new(TransparencyMaterial.ToColor(SurfaceColor.Rgb(color)));

    internal void UpdateTintReading()
    {
        if (_viewModel is null) return;
        int requested = _viewModel.Settings.SurfaceTint.Strength;
        int effective = App.GetEffectiveTintStrength(ActualTheme);
        string key = requested > effective ? "SurfaceTintLimitedFormat" : "AppearanceTransparencyValueFormat";
        TintStrengthReading.Text = string.Format(CultureInfo.CurrentCulture, _resources.GetString(key), requested, effective);
        AutomationProperties.SetItemStatus(TintStrengthSlider, requested > effective
            ? string.Format(CultureInfo.CurrentCulture, _resources.GetString("SurfaceTintLimitedStatusFormat"), requested, effective)
            : string.Empty);
    }

    private void OnTintStrengthChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_viewModel is null) return;
        int value = (int)Math.Round(args.NewValue);
        if (_tintDragging) _viewModel.PreviewTint(value, _viewModel.CustomTintRgb);
        else _viewModel.TintStrength = value;
        UpdateTintReading();
    }

    private void CommitTintStrength()
    {
        if (!_tintDragging) return;
        _tintDragging = false;
        if (_viewModel is not null) _viewModel.TintStrength = (int)Math.Round(TintStrengthSlider.Value);
    }

    private void OnTintPickerOpening(object sender, object args)
    {
        if (_viewModel is null) return;
        TintPicker.Color = TransparencyMaterial.ToColor(SurfaceColor.Rgb(_viewModel.CustomTintRgb));
        _pickerOpen = true;
    }

    private void OnTintColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_pickerOpen && _viewModel is not null)
            _viewModel.PreviewTint(_viewModel.TintStrength, TransparencyMaterial.ToRgb(args.NewColor));
    }

    private void OnTintPickerClosed(object sender, object args)
    {
        if (!_pickerOpen) return;
        _pickerOpen = false;
        if (_viewModel is not null) _viewModel.CustomTintRgb = TransparencyMaterial.ToRgb(TintPicker.Color);
    }
}
