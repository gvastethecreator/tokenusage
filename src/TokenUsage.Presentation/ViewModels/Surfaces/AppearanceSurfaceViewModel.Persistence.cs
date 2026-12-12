using System.Globalization;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.ViewModels.Surfaces;

public sealed partial class AppearanceSurfaceViewModel
{
    private void QueueSave()
    {
        if (_isApplyingSettings
            || _session.IsReadOnly
            || SelectedBackdropType is null || SelectedTintSource is null
            || SelectedQuotaDisplay is null
            || SelectedTheme is null
            || SelectedDensity is null
            || SelectedUsageDisplay is null
            || SelectedResetTimeDisplay is null
            || SelectedDashboardVisualization is null
            || SelectedDashboardPeriod is null
            || SelectedTrayPopoverPrimary is null
            || SelectedTrayPopoverSecondary is null
            || SelectedTrayPopoverProviderCount is null
            || SelectedTrayPopoverHoverDelay is null)
        {
            return;
        }

        var settings = new AppearanceSettings(
            SelectedTheme.Value,
            SelectedDensity.Value,
            TransparencyAmount,
            SelectedUsageDisplay.Value,
            SelectedResetTimeDisplay.Value,
            SelectedDashboardVisualization.Value,
            new TrayPopoverSettings(
                SelectedTrayPopoverPrimary.Value,
                SelectedTrayPopoverSecondary.Value,
                SelectedTrayPopoverProviderCount.Value,
                ShowTrayPopoverProviderName,
                ShowTrayPopover,
                SelectedTrayPopoverHoverDelay.Value),
            SelectedQuotaDisplay.Value, SelectedBackdropType.Value,
            new SurfaceTintSettings(SelectedTintSource.Value, TintStrength, CustomTintRgb),
            SelectedDashboardPeriod.Value);
        Settings = settings;
        SettingsChanged?.Invoke(this, settings);
        IsBusy = true;
        int version = ++_saveVersion;
        lock (_saveSync)
        {
            _pendingSave = SaveAfterAsync(_pendingSave, settings, version);
        }
    }

    private async Task SaveAfterAsync(
        Task previous,
        AppearanceSettings settings,
        int version)
    {
        await previous.ConfigureAwait(true);
        await Initialization.ConfigureAwait(true);
        AppearanceSessionSaveKind kind = await _session
            .SaveAsync(settings)
            .ConfigureAwait(true);
        StatusText = kind switch
        {
            AppearanceSessionSaveKind.RefusedUnsupportedVersion
                when _session.UnsupportedSchemaVersion is int schemaVersion =>
                string.Format(
                    CultureInfo.CurrentCulture,
                    _getString("AppearanceNewerVersionFormat"),
                    schemaVersion),
            AppearanceSessionSaveKind.Failed => _getString("AppearanceSaveFailed"),
            _ => string.Empty,
        };
        if (version == _saveVersion)
        {
            IsBusy = false;
            OnPropertyChanged(nameof(IsEditable));
        }
    }
}
