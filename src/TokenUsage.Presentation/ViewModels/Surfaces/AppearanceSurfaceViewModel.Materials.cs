using CommunityToolkit.Mvvm.ComponentModel;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.ViewModels.Surfaces;

public sealed partial class AppearanceSurfaceViewModel
{
    public IReadOnlyList<AppearanceOption<BackdropType>> BackdropOptions { get; private set; } = [];
    public IReadOnlyList<AppearanceOption<SurfaceTintSource>> TintSourceOptions { get; private set; } = [];

    [ObservableProperty]
    public partial AppearanceOption<BackdropType> SelectedBackdropType { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTint))]
    [NotifyPropertyChangedFor(nameof(IsCustomTint))]
    public partial AppearanceOption<SurfaceTintSource> SelectedTintSource { get; set; }

    [ObservableProperty]
    public partial int TintStrength { get; set; }

    [ObservableProperty]
    public partial uint CustomTintRgb { get; set; }

    public bool HasTint => SelectedTintSource?.Value is not (null or SurfaceTintSource.Off);
    public bool IsCustomTint => SelectedTintSource?.Value == SurfaceTintSource.Custom;

    private void InitializeMaterialOptions()
    {
        BackdropOptions = Enum.GetValues<BackdropType>().Select(value =>
            new AppearanceOption<BackdropType>(value, _getString("BackdropType" + value))).ToArray();
        TintSourceOptions = Enum.GetValues<SurfaceTintSource>().Select(value =>
            new AppearanceOption<SurfaceTintSource>(value, _getString("SurfaceTintSource" + value))).ToArray();
        ApplyMaterialSettings(AppearanceSettings.Default);
    }

    private void ApplyMaterialSettings(AppearanceSettings settings)
    {
        SelectedBackdropType = BackdropOptions.Single(option => option.Value == settings.BackdropType);
        SelectedTintSource = TintSourceOptions.Single(option => option.Value == settings.SurfaceTint.Source);
        TintStrength = settings.SurfaceTint.Strength;
        CustomTintRgb = settings.SurfaceTint.CustomRgb;
    }

    partial void OnSelectedBackdropTypeChanged(AppearanceOption<BackdropType> value) => QueueSave();
    partial void OnSelectedTintSourceChanged(AppearanceOption<SurfaceTintSource> value) => QueueSave();
    partial void OnTintStrengthChanged(int value) => QueueSave();
    partial void OnCustomTintRgbChanged(uint value) => QueueSave();

    public void PreviewTint(int strength, uint color)
    {
        if (_isApplyingSettings || _session.IsReadOnly) return;
        AppearanceSettings current = Settings;
        var tint = new SurfaceTintSettings(current.SurfaceTint.Source, strength, color);
        if (current.SurfaceTint == tint) return;
        Settings = new AppearanceSettings(current.Theme, current.Density, current.TransparencyAmount,
            current.UsageDisplay, current.ResetTimeDisplay, current.DashboardVisualization,
            current.TrayPopover, current.QuotaDisplay, current.BackdropType, tint, current.DashboardPeriodDays);
        SettingsChanged?.Invoke(this, Settings);
    }
}
