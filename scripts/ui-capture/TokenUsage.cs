// This file is compiled only by the offscreen fixture. A preview must never
// install or remove refresh hooks in another application's configuration.
global using RefreshHookAutoSetup = WinUIProof.DisabledHooks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App;
using TokenUsage.App.Controls;
using TokenUsage.App.ViewModels;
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

        private FrameworkElement CreateView()
        {
            AttachProofWindow(HostWindow);
            MotionSettings.IsCapturing = true;
            if (Scenario == "tray" || Scenario.StartsWith("report-", StringComparison.Ordinal))
                return CreateReportOrTray();

            var mode = Scenario switch
            {
                "default" or "list" or "loading" or "empty" or "unavailable" or
                "general" or "notifications" or "appearance" or "providers" or "advanced" or "personalization" => DashboardVisualizationMode.List,
                "calendar" => DashboardVisualizationMode.Heatmap,
                "spending" => DashboardVisualizationMode.Donut,
                _ when Scenario.StartsWith("provider-", StringComparison.Ordinal) => DashboardVisualizationMode.List,
                _ => throw new ArgumentException($"Unknown scenario: {Scenario}")
            };
            var theme = RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
            var page = new MainPage { Background = new SolidColorBrush(GetShellColor(theme)) };
            page.IsolateProof();
            page.ViewModel.IsSampleModeEnabled = true;
            if (Scenario == "spending") BeginMotion = page.PlayProofMotion;
            MeasureRoot = page.MeasureRoot;
            PrepareAsync = async () =>
            {
                page.ViewModel.SetPanelVisible(true);
                await page.ViewModel.StartAsync();
                if (!page.ViewModel.IsSample) throw new InvalidOperationException(page.ViewModel.SurfaceState.ToString());
                page.ViewModel.Dashboard.EnsureVisualizationsCurrent();
                page.ViewModel.Dashboard.SetVisualization(mode);
                PopulateDashboard(page);
                page.SelectProof(Scenario);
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
        internal void IsolateProof()
        {
            // Switching surfaces normally queues keyboard focus. Never request it offscreen.
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            OptionsSurfaceView.IsolateProof();
        }

        internal void PlayProofMotion()
        {
            MotionSettings.IsCapturing = false;
            ContentMotion.SetActive(true);
            DashboardSurfaceView.PlayProofMotion();
        }

        internal void SelectProof(string scenario)
        {
            OptionsSection? section = scenario switch
            {
                "general" => OptionsSection.General,
                "notifications" => OptionsSection.Notifications,
                "appearance" => OptionsSection.Appearance,
                "providers" => OptionsSection.ProviderStatus,
                "advanced" or "personalization" => OptionsSection.Personalization,
                _ => null
            };
            if (section.HasValue)
            {
                ViewModel.OpenOptionsCommand.Execute(null);
                Bindings.Update();
                OptionsSurfaceView.GetPrimaryAction(section.Value);
                if (scenario == "personalization") OptionsSurfaceView.ExpandLayout();
                ContentMotion.Settle(OptionsSurfaceView);
            }
            else if (scenario.StartsWith("provider-", StringComparison.Ordinal))
            {
                var id = scenario["provider-".Length..];
                if (!ViewModel.Dashboard.ProviderSummaries.Any(row => row.ProviderId == id))
                    throw new ArgumentException($"Unknown sample provider: {id}");
                ViewModel.Dashboard.SelectProvider(id);
            }
            else if (scenario is "empty" or "loading" or "unavailable")
            {
                ViewModel.SurfaceState = scenario switch
                {
                    "empty" => FlyoutSurfaceState.Empty,
                    "loading" => FlyoutSurfaceState.Loading,
                    _ => FlyoutSurfaceState.SampleUnavailable
                };
                ContentMotion.Settle(CardSurface);
            }
        }

        internal void ApplyProofBindings()
        {
            Bindings.Update();
            if (ViewModel.IsOptions) OptionsSurfaceView.MeasureFullPanel();
            if (!ViewModel.IsSample) return;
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
        internal void PlayProofMotion() => GlobalSpendDonut.PlayReveal(TimeSpan.FromMilliseconds(200));
    }
}


namespace TokenUsage.App.Views.Options
{
    public sealed partial class OptionsView
    {
        internal void IsolateProof() => AdvancedView.IsolateProof();
        internal void ExpandLayout() => AdvancedView.ExpandLayout();

        // Capture the full tab, including the content normally reached by scrolling.
        internal void MeasureFullPanel()
        {
            if (ActualWidth <= 0) return;
            var content = (FrameworkElement)Panels[_selectedTab].Content;
            content.Measure(new Windows.Foundation.Size(ActualWidth, double.PositiveInfinity));
            // Loaded and SizeChanged normally clamp the viewport to 540 DIPs.
            OptionsContentHost.MinHeight = Math.Ceiling(content.DesiredSize.Height);
            OptionsContentHost.Height = OptionsContentHost.MinHeight;
            Panels[_selectedTab].CanContentRenderOutsideBounds = true;
            OptionsContentHost.Clip = null;
        }
    }

    public sealed partial class AdvancedOptionsView
    {
        internal void ExpandLayout() => PersonalizationView.ExpandLayout();

        internal void IsolateProof()
        {
            Loaded -= OnLoaded;
            ShareCaptureFolderPath.Text = @"C:\Demo\Pictures";
            PersonalizationView.IsolateProof();
        }
    }

    public sealed partial class PersonalizationOptionsView
    {
        internal void ExpandLayout()
        {
            DashboardLayoutExpander.IsExpanded = true;
            DashboardLayoutExpander.UpdateLayout();
            // The unactivated host can capture the slide at its first keyframe.
            var root = (FrameworkElement)VisualTreeHelper.GetChild(DashboardLayoutExpander, 0);
            foreach (var group in VisualStateManager.GetVisualStateGroups(root))
                if (group.CurrentState?.Name == "ExpandDown")
                    group.CurrentState.Storyboard?.SkipToFill();
        }
        internal void IsolateProof() => Loaded -= OnLoaded;
    }
}
