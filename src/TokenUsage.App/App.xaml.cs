using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System.Globalization;
using TokenUsage.App.Localization;
using TokenUsage.App.Services;
using TokenUsage.Core.Alerts;

namespace TokenUsage.App;

public partial class App : Application
{
    private static readonly string[] SurfaceMaterials = ["Card", "CardHover", "Pill", "Subtle"];

    /// <summary>
    /// Moves the shared surface brushes from their opaque colors (amount 0) toward the
    /// translucent colors used over the acrylic backdrop. Every window reads the same brushes.
    /// </summary>
    internal static void ApplyCardMaterials(int transparencyAmount)
    {
        var themes = Current.Resources.ThemeDictionaries;
        foreach (string theme in (string[])["Light", "Dark"])
        {
            var resources = (ResourceDictionary)themes[theme];
            foreach (string material in SurfaceMaterials)
            {
                var brush = (Microsoft.UI.Xaml.Media.SolidColorBrush)resources[$"TokenUsage{material}Brush"];
                var color = Controls.TransparencyMaterial.CardColor(
                    (Windows.UI.Color)resources[$"TokenUsage{material}SolidColor"],
                    (Windows.UI.Color)resources[$"TokenUsage{material}GlassColor"],
                    transparencyAmount);
                if (brush.Color != color)
                    brush.Color = color;
            }
        }
    }

    /// <summary>The opaque shell color for <paramref name="theme"/>; shared images flatten onto it.</summary>
    internal static Windows.UI.Color GetShellColor(ElementTheme theme)
    {
        var resources = (ResourceDictionary)Current.Resources.ThemeDictionaries[
            theme == ElementTheme.Light ? "Light" : "Dark"];
        return (Windows.UI.Color)resources["TokenUsageShellColor"];
    }

    private static readonly object ActivationSync = new();
    private static bool _redirectedActivationPending;
    private static AlertActivationTarget? _pendingAlertActivation;
    private static IAlertNotificationSink _alertNotifications = NullAlertNotificationSink.Instance;

    public static Window Window { get; private set; } = null!;

    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    public static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(Window);

    internal static IAlertNotificationSink AlertNotifications => _alertNotifications;

    internal static void ConfigureAlertNotifications(IAlertNotificationSink notifications) =>
        _alertNotifications = notifications ?? throw new ArgumentNullException(nameof(notifications));

    internal static bool TryShowCaptureNotification(ShareCaptureResult capture) =>
        _alertNotifications is WindowsAlertNotificationService notifications && notifications.TryShowCapture(capture);

    public App()
    {
        AppLanguageRuntime.Initialize();
        InitializeComponent();
#if DEBUG || UI_TEST_FIXTURES
        string[] launchArguments = Environment.GetCommandLineArgs()[1..];
        if (launchArguments.Contains("--theme=light", StringComparer.OrdinalIgnoreCase))
        {
            RequestedTheme = ApplicationTheme.Light;
        }
        else if (launchArguments.Contains("--theme=dark", StringComparer.OrdinalIgnoreCase))
        {
            RequestedTheme = ApplicationTheme.Dark;
        }
#endif
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
#if DEBUG || UI_TEST_FIXTURES
        string[] launchArguments = Environment.GetCommandLineArgs()[1..];
        string? claudeConfigForTest = launchArguments.FirstOrDefault(argument =>
            argument.StartsWith("--test-claude-config=", StringComparison.OrdinalIgnoreCase));
        if (claudeConfigForTest is not null)
        {
            Environment.SetEnvironmentVariable(
                "CLAUDE_CONFIG_DIR",
                claudeConfigForTest[(claudeConfigForTest.IndexOf('=') + 1)..]);
        }

        string? grokHomeForTest = launchArguments.FirstOrDefault(argument =>
            argument.StartsWith("--test-grok-home=", StringComparison.OrdinalIgnoreCase));
        if (grokHomeForTest is not null)
        {
            Environment.SetEnvironmentVariable(
                "GROK_HOME",
                grokHomeForTest[(grokHomeForTest.IndexOf('=') + 1)..]);
        }

        string? openCodeDataForTest = launchArguments.FirstOrDefault(argument =>
            argument.StartsWith("--test-opencode-data=", StringComparison.OrdinalIgnoreCase));
        if (openCodeDataForTest is not null)
        {
            Environment.SetEnvironmentVariable(
                "OPENCODE_DATA_DIR",
                openCodeDataForTest[(openCodeDataForTest.IndexOf('=') + 1)..]);
        }

        bool showForTest = launchArguments.Contains(
            "--test-show-flyout",
            StringComparer.OrdinalIgnoreCase);
        bool useSampleForTest = launchArguments.Contains(
            "--test-use-sample",
            StringComparer.OrdinalIgnoreCase);
        bool showTraySummaryForTest = launchArguments.Contains(
            "--test-show-tray-summary",
            StringComparer.OrdinalIgnoreCase);
        bool openReportForTest = launchArguments.Contains(
            "--test-open-report",
            StringComparer.OrdinalIgnoreCase);
        double? flyoutWidthForTest = GetFlyoutWidthForTest(launchArguments);
#else
        const bool showForTest = false;
        const bool useSampleForTest = false;
        const bool showTraySummaryForTest = false;
        const bool openReportForTest = false;
        double? flyoutWidthForTest = null;
#endif
        Window = new MainWindow(
            showForTest,
            useSampleForTest,
            flyoutWidthForTest,
            showTraySummaryForTest,
            openReportForTest);
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        bool showRedirectedActivation;
        AlertActivationTarget? alertActivation;
        lock (ActivationSync)
        {
            showRedirectedActivation = _redirectedActivationPending;
            _redirectedActivationPending = false;
            alertActivation = _pendingAlertActivation;
            _pendingAlertActivation = null;
        }

        if (alertActivation is not null)
        {
            _ = DispatcherQueue.TryEnqueue(
                () => ((MainWindow)Window).ShowAlertActivation(alertActivation));
        }
        else if (showRedirectedActivation)
        {
            _ = DispatcherQueue.TryEnqueue(
                () => ((MainWindow)Window).ShowFromExternalActivation());
        }
    }

    internal static void OnRedirectedActivation(
        object? sender,
        AppActivationArguments args)
    {
        _ = WindowsAlertNotificationService.TryParse(args, out AlertActivationTarget? alertTarget);
        Microsoft.UI.Dispatching.DispatcherQueue? dispatcherQueue;
        lock (ActivationSync)
        {
            if (Window is null || DispatcherQueue is null)
            {
                if (alertTarget is not null)
                {
                    _pendingAlertActivation = alertTarget;
                }
                else
                {
                    _redirectedActivationPending = true;
                }

                return;
            }

            dispatcherQueue = DispatcherQueue;
        }

        _ = dispatcherQueue.TryEnqueue(() =>
        {
            if (alertTarget is not null)
            {
                ((MainWindow)Window).ShowAlertActivation(alertTarget);
            }
            else
            {
                ((MainWindow)Window).ShowFromExternalActivation();
            }
        });
    }

    internal static void OnAlertNotificationActivation(
        object? sender,
        AlertActivationRequestedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Microsoft.UI.Dispatching.DispatcherQueue? dispatcherQueue;
        lock (ActivationSync)
        {
            if (Window is null || DispatcherQueue is null)
            {
                _pendingAlertActivation = args.Target;
                return;
            }

            dispatcherQueue = DispatcherQueue;
        }

        _ = dispatcherQueue.TryEnqueue(
            () => ((MainWindow)Window).ShowAlertActivation(args.Target));
    }

#if DEBUG || UI_TEST_FIXTURES
    private static double? GetFlyoutWidthForTest(IEnumerable<string> launchArguments)
    {
        const string prefix = "--test-flyout-width=";
        string? argument = launchArguments.FirstOrDefault(value =>
            value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (argument is null)
        {
            return null;
        }

        return double.TryParse(
            argument[prefix.Length..],
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double width)
            && double.IsFinite(width)
            && width >= 240d
            && width <= 800d
                ? width
                : null;
    }
#endif
}
