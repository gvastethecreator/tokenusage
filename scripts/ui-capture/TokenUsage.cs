// This file is compiled only by the offscreen fixture. A preview must never
// install or remove refresh hooks in another application's configuration.
global using RefreshHookAutoSetup = WinUIProof.DisabledHooks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App;
using TokenUsage.App.Controls;
using TokenUsage.Core.Appearance;
using TokenUsage.Platform.Windows.Storage;

namespace WinUIProof
{
    internal static class DisabledHooks
    {
        internal static void EnsureInstalled(bool backgroundCollection) { }
    }

    internal sealed partial class CaptureApp : App
    {
        static partial void Configure()
        {
            Environment.SetEnvironmentVariable(TokenUsageDataDirectory.EnvironmentVariableName, DataDirectory);
            Environment.SetEnvironmentVariable("CODEX_HOME", Path.Combine(DataDirectory, "codex"));
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(DataDirectory, "claude"));
        }

        private MainPage CreateView()
        {
            var mode = Scenario switch
            {
                "default" or "list" => DashboardVisualizationMode.List,
                "calendar" => DashboardVisualizationMode.Heatmap,
                "spending" => DashboardVisualizationMode.Donut,
                _ => throw new ArgumentException("Use list, calendar or spending.")
            };
            AttachProofWindow(HostWindow);
            MotionSettings.IsCapturing = true;
            var theme = RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
            var page = new MainPage { Background = new SolidColorBrush(GetShellColor(theme)) };
            page.ViewModel.IsSampleModeEnabled = true;
            MeasureRoot = page.MeasureRoot;
            PrepareAsync = async () =>
            {
                page.ViewModel.SetPanelVisible(true);
                await page.ViewModel.StartAsync();
                if (!page.ViewModel.IsSample) throw new InvalidOperationException(page.ViewModel.SurfaceState.ToString());
                page.ViewModel.Dashboard.EnsureVisualizationsCurrent();
                page.ViewModel.Dashboard.SetVisualization(mode);
                page.ApplyProofBindings();
                // Provider marks decode their SVGs asynchronously after the first layout.
                page.UpdateLayout();
                await Task.Delay(250);
                page.ApplyProofBindings();
            };
            return page;
        }
    }
}

namespace TokenUsage.App
{
    public partial class App
    {
        internal static void AttachProofWindow(Window window)
        {
            Window = window;
            DispatcherQueue = window.DispatcherQueue;
        }
    }

    public sealed partial class MainPage
    {
        internal void ApplyProofBindings()
        {
            Bindings.Update();
            DashboardSurfaceView.ApplyProofBindings();
            ContentMotion.Settle(DashboardSurfaceView);
            DashboardSurfaceView.SettleForCapture();
        }
    }
}

namespace TokenUsage.App.Views.Dashboard
{
    public sealed partial class CompactUsageDashboard
    {
        internal void ApplyProofBindings() => Bindings.Update();
    }
}
