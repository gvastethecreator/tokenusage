using TokenUsage.App.ViewModels.Surfaces;
using TokenUsage.Runtime.Windows;
using TokenUsage.Runtime.Windows.Claude;
using TokenUsage.Runtime.Windows.Grok;

namespace TokenUsage.App.ViewModels;

public partial class FlyoutViewModel
{
    /// <summary>
    /// Options buttons refresh through the dashboard command. It cancels its own earlier run and
    /// absorbs that cancellation; awaiting the host directly let a superseded refresh crash the app.
    /// </summary>
    private Task RefreshDashboardAsync() =>
        !_disposed && Dashboard.RefreshCommand.CanExecute(null)
            ? Dashboard.RefreshCommand.ExecuteAsync(null)
            : Task.CompletedTask;

    private void OnBackgroundCollectionChanged(object? sender, EventArgs args) =>
        RefreshHookAutoSetup.EnsureInstalled(
            backgroundCollection: GeneralOptions.IsBackgroundCollectionEnabled);

    /// <summary>
    /// Gives Options › Providers its hook check and repair. Codex has no refresh hook, so Claude
    /// and Grok are the providers checked and repaired, with their own installers. Hooks are
    /// written only while background collection is on.
    /// </summary>
    private void ConfigureProviderFixes(ClaudeSettingsInstaller? claudeSettings)
    {
        ClaudeSettingsInstaller claude = claudeSettings ?? new ClaudeSettingsInstaller();
        ProviderStatus.BindFixes(GeneralOptions, new ProviderHookRepair(
            () =>
            {
                var missing = new List<string>();
                if (claude.IsProviderDetected && claude.GetHookStatus() != ClaudeIntegrationStatus.Installed)
                    missing.Add("claude");
                var grok = new GrokHookInstaller();
                if (grok.IsProviderDetected && grok.GetStatus() != GrokHookInstallationStatus.Installed)
                    missing.Add("grok");
                return missing;
            },
            missing =>
            {
                if (!GeneralOptions.IsBackgroundCollectionEnabled) return;
                // The check after the repair reports a hook that could not be written.
                if (missing.Contains("claude")) TryInstall(claude.InstallHook);
                if (missing.Contains("grok")) TryInstall(new GrokHookInstaller().Install);
            }));
    }

    private static void TryInstall(Action install)
    {
        try { install(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
        }
    }
}
