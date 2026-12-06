using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using TokenUsage.Platform.Windows.Native;
using TokenUsage.Platform.Windows.Placement;

namespace TokenUsage.Platform.Windows.Tray;

public sealed class TrayIconHost : IDisposable
{
    private const uint CallbackMessage = NativeMethods.WmApp + 0x31;
    private const uint IconId = 1;
    private const nuint SubclassId = 0x574F5553;
    private const int MaxTooltipLength = 127;

    private readonly nint _windowHandle;
    private readonly uint _windowThreadId;
    private readonly uint _taskbarCreatedMessage;
    private readonly string _tooltip;
    private readonly TrayMenuLabels _menuLabels;
    private readonly NativeMethods.SubclassProcedure _subclassProcedure;
    private readonly string _darkTaskbarIconPath;
    private readonly string _lightTaskbarIconPath;
    private nint _iconHandle;
    private TrayIconChoice _loadedIcon;
    private bool _iconAdded;
    private bool _subclassInstalled;
    private bool _disposed;
    private long _lastMouseActivationTick = long.MinValue;

    public TrayIconHost(
        nint windowHandle,
        string darkTaskbarIconPath,
        string lightTaskbarIconPath,
        string tooltip,
        TrayMenuLabels menuLabels)
    {
        if (windowHandle == 0)
        {
            throw new ArgumentException("A valid window handle is required.", nameof(windowHandle));
        }

        var windowThreadId = NativeMethods.GetWindowThreadProcessId(windowHandle, out _);
        if (windowThreadId == 0)
        {
            throw CreateWin32Exception("The tray host window handle is invalid.");
        }

        if (windowThreadId != NativeMethods.GetCurrentThreadId())
        {
            throw new InvalidOperationException(
                "The tray host must be created on the window's owning thread.");
        }

        ValidateIconPath(darkTaskbarIconPath, nameof(darkTaskbarIconPath));
        ValidateIconPath(lightTaskbarIconPath, nameof(lightTaskbarIconPath));
        ArgumentException.ThrowIfNullOrWhiteSpace(tooltip);
        ArgumentNullException.ThrowIfNull(menuLabels);
        ValidateLabels(menuLabels);

        if (tooltip.Length > MaxTooltipLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tooltip),
                tooltip.Length,
                $"The tooltip cannot exceed {MaxTooltipLength} characters.");
        }

        _windowHandle = windowHandle;
        _windowThreadId = windowThreadId;
        _tooltip = tooltip;
        _menuLabels = menuLabels;
        _darkTaskbarIconPath = darkTaskbarIconPath;
        _lightTaskbarIconPath = lightTaskbarIconPath;
        _subclassProcedure = WindowSubclassProcedure;

        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        if (_taskbarCreatedMessage == 0)
        {
            throw CreateWin32Exception("The Explorer restart message could not be registered.");
        }

        try
        {
            Install(tooltip);
        }
        catch
        {
            ReleaseNativeResources();
            throw;
        }
    }

    public event EventHandler<TrayActivatedEventArgs>? Activated;

    public event EventHandler<TrayHoveredEventArgs>? Hovered;

    public event EventHandler? ContextMenuOpening;

    public IReadOnlyList<TrayMenuOption> Options { get; set; } = [];

    public event EventHandler<TrayOptionInvokedEventArgs>? OptionInvoked;

    public event EventHandler? UpdateRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? ExitRequested;

    public bool TryGetIconBounds(out PlatformRect bounds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var identifier = new NativeMethods.NotifyIconIdentifier
        {
            Size = checked((uint)Marshal.SizeOf<NativeMethods.NotifyIconIdentifier>()),
            Window = _windowHandle,
            Id = IconId,
            ItemGuid = Guid.Empty,
        };

        if (NativeMethods.Shell_NotifyIconGetRect(ref identifier, out var nativeRect) != 0)
        {
            bounds = default;
            return false;
        }

        bounds = new PlatformRect(
            nativeRect.Left,
            nativeRect.Top,
            nativeRect.Right,
            nativeRect.Bottom);
        return true;
    }

    public bool IsPointerOverIcon(int paddingPixels = 4)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(paddingPixels);
        return TryGetIconBounds(out PlatformRect bounds)
            && NativeMethods.GetCursorPos(out NativeMethods.NativePoint pointer)
            && TrayHoverPolicy.IsPointerWithin(
                new PlatformPoint(pointer.X, pointer.Y),
                bounds,
                paddingPixels);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_windowThreadId != NativeMethods.GetCurrentThreadId())
        {
            throw new InvalidOperationException(
                "The tray host must be disposed on the window's owning thread.");
        }

        _disposed = true;
        ReleaseNativeResources();
    }

    private void Install(string tooltip)
    {
        _loadedIcon = SelectIcon();
        _iconHandle = LoadIcon(_loadedIcon);
        if (_iconHandle == 0)
        {
            throw CreateWin32Exception("The tray icon could not be loaded.");
        }

        if (!NativeMethods.SetWindowSubclass(
                _windowHandle,
                _subclassProcedure,
                SubclassId,
                0))
        {
            throw CreateWin32Exception("The tray message handler could not be installed.");
        }

        _subclassInstalled = true;

        AddIcon(tooltip);

        // The first load used the window DPI; now that the icon has a place on the
        // taskbar, switch to that monitor's DPI if it differs.
        RefreshIcon();
    }

    private void AddIcon(string tooltip)
    {
        var data = CreateNotifyIconData(tooltip);
        if (!NativeMethods.Shell_NotifyIcon(NativeMethods.NimAdd, ref data))
        {
            _iconAdded = false;
            throw CreateWin32Exception("The tray icon could not be added.");
        }

        _iconAdded = true;
        data.TimeoutOrVersion = NativeMethods.NotifyIconVersion4;
        if (!NativeMethods.Shell_NotifyIcon(NativeMethods.NimSetVersion, ref data))
        {
            throw CreateWin32Exception("The tray icon version could not be set.");
        }
    }

    private NativeMethods.NotifyIconData CreateNotifyIconData(string tooltip)
    {
        return new NativeMethods.NotifyIconData
        {
            Size = checked((uint)Marshal.SizeOf<NativeMethods.NotifyIconData>()),
            Window = _windowHandle,
            Id = IconId,
            Flags = NativeMethods.NifMessage
                | NativeMethods.NifIcon
                | NativeMethods.NifTip,
            CallbackMessage = CallbackMessage,
            Icon = _iconHandle,
            Tip = tooltip,
            Info = string.Empty,
            InfoTitle = string.Empty,
        };
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Exceptions cannot cross the unmanaged window callback boundary.")]
    private nint WindowSubclassProcedure(
        nint window,
        uint message,
        nuint wParam,
        nint lParam,
        nuint subclassId,
        nuint referenceData)
    {
        try
        {
            if (message == CallbackMessage)
            {
                HandleTrayMessage(wParam, lParam);
                return 0;
            }

            if (TrayIconRecoveryPolicy.ShouldRecover(
                    message,
                    _taskbarCreatedMessage,
                    _disposed))
            {
                RecoverIcon();
                return 0;
            }

            if (!_disposed && TrayIconChoice.ShouldReselect(message))
            {
                RefreshIcon();
            }
        }
        catch (Exception)
        {
            // Native callbacks must return control to Windows even if app code fails.
        }

        return NativeMethods.DefSubclassProc(window, message, wParam, lParam);
    }

    private void RecoverIcon()
    {
        // Explorer discarded its notification area state before broadcasting
        // TaskbarCreated. Keep the loaded icon and subclass, then rebuild only
        // the missing notification entry.
        _iconAdded = false;
        AddIcon(_tooltip);
        RefreshIcon();
    }

    private TrayIconChoice SelectIcon()
    {
        string path = TaskbarUsesLightTheme() ? _lightTaskbarIconPath : _darkTaskbarIconPath;
        int size = NativeMethods.GetSystemMetricsForDpi(NativeMethods.SmCxSmallIcon, GetTaskbarDpi());
        return new TrayIconChoice(path, size > 0 ? size : TrayIconChoice.DefaultSize);
    }

    private uint GetTaskbarDpi()
    {
        // The shell draws the icon at the DPI of the monitor that shows it, which
        // can differ from the DPI of the (often hidden) main window.
        if (_iconAdded && TryGetIconBounds(out PlatformRect bounds))
        {
            var rect = new NativeMethods.NativeRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            nint monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MonitorDefaultToNearest);
            if (monitor != 0
                && NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MonitorDpiTypeEffective, out uint dpi, out _) == 0
                && dpi > 0)
            {
                return dpi;
            }
        }

        uint windowDpi = NativeMethods.GetDpiForWindow(_windowHandle);
        return windowDpi > 0 ? windowDpi : TrayIconChoice.DefaultDpi;
    }

    private static bool TaskbarUsesLightTheme()
    {
        // The taskbar follows the Windows mode, not the app theme.
        return Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme",
            0) is int value && value != 0;
    }

    private static nint LoadIcon(TrayIconChoice choice)
    {
        return NativeMethods.LoadImage(
            0,
            choice.Path,
            NativeMethods.ImageIcon,
            choice.Size,
            choice.Size,
            NativeMethods.LrLoadFromFile);
    }

    private void RefreshIcon()
    {
        TrayIconChoice choice = SelectIcon();
        if (choice == _loadedIcon)
        {
            return;
        }

        nint icon = LoadIcon(choice);
        if (icon == 0)
        {
            // Keep showing the current icon if the new size or theme cannot be loaded.
            return;
        }

        nint previous = _iconHandle;
        _iconHandle = icon;
        _loadedIcon = choice;
        if (_iconAdded)
        {
            var data = CreateNotifyIconData(_tooltip);
            _ = NativeMethods.Shell_NotifyIcon(NativeMethods.NimModify, ref data);
        }

        _ = NativeMethods.DestroyIcon(previous);
    }

    private void HandleTrayMessage(nuint wParam, nint lParam)
    {
        var packedMessage = unchecked((nuint)lParam);
        var eventCode = LowWord(packedMessage);

        if (!TrayMessageRoutingPolicy.IsForIcon(wParam, packedMessage, IconId))
        {
            return;
        }

        switch (TrayMessageClassifier.Classify(eventCode))
        {
            case TrayMessageAction.ActivateWithMouse:
                long currentTick = Environment.TickCount64;
                if (!TrayMessageRoutingPolicy.ShouldDispatchMouseActivation(
                        _lastMouseActivationTick,
                        currentTick))
                {
                    break;
                }

                _lastMouseActivationTick = currentTick;
                Activated?.Invoke(this, new TrayActivatedEventArgs(TrayActivationKind.Mouse));
                break;
            case TrayMessageAction.ActivateWithKeyboard:
                Activated?.Invoke(this, new TrayActivatedEventArgs(TrayActivationKind.Keyboard));
                break;
            case TrayMessageAction.PointerMoved:
                if (TryGetIconBounds(out PlatformRect iconBounds))
                {
                    Hovered?.Invoke(this, new TrayHoveredEventArgs(iconBounds));
                }

                break;
            case TrayMessageAction.ShowContextMenu:
                ContextMenuOpening?.Invoke(this, EventArgs.Empty);
                ShowContextMenu(GetContextMenuPoint(wParam));
                break;
        }
    }

    private PlatformPoint GetContextMenuPoint(nuint packedPoint)
    {
        var x = SignedLowWord(packedPoint);
        var y = SignedHighWord(packedPoint);
        if (x != -1 || y != -1)
        {
            return new PlatformPoint(x, y);
        }

        if (NativeMethods.GetCursorPos(out var cursor))
        {
            return new PlatformPoint(cursor.X, cursor.Y);
        }

        if (TryGetIconBounds(out var iconBounds))
        {
            return new PlatformPoint(iconBounds.Right, iconBounds.Top);
        }

        return default;
    }

    private void ShowContextMenu(PlatformPoint point)
    {
        var menu = NativeMethods.CreatePopupMenu();
        if (menu == 0)
        {
            throw CreateWin32Exception("The tray menu could not be created.");
        }

        try
        {
            AppendMenuItem(menu, TrayMenuCommand.Update, _menuLabels.Update);
            AppendMenuItem(menu, TrayMenuCommand.Settings, _menuLabels.Settings);
            var optionsByCommand = new Dictionary<uint, TrayMenuOption>();
            if (Options.Count > 0)
            {
                AppendSeparator(menu);
                AppendOptions(menu, Options, optionsByCommand);
            }
            if (!NativeMethods.AppendMenu(menu, NativeMethods.MfSeparator, 0, null))
            {
                throw CreateWin32Exception("The tray menu separator could not be added.");
            }

            AppendMenuItem(menu, TrayMenuCommand.Exit, _menuLabels.Exit);
            _ = NativeMethods.SetForegroundWindow(_windowHandle);

            var selected = (TrayMenuCommand)NativeMethods.TrackPopupMenuEx(
                menu,
                NativeMethods.TpmRightButton | NativeMethods.TpmReturnCmd,
                point.X,
                point.Y,
                _windowHandle,
                0);

            if (optionsByCommand.TryGetValue((uint)selected, out var option))
            {
                if (option.IsEnabled)
                    OptionInvoked?.Invoke(this, new TrayOptionInvokedEventArgs(option.Id));
            }
            else
            {
                DispatchMenuCommand(selected);
            }
            _ = NativeMethods.PostMessage(_windowHandle, NativeMethods.WmNull, 0, 0);
        }
        finally
        {
            _ = NativeMethods.DestroyMenu(menu);
        }
    }

    private static void ValidateIconPath(string path, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("The tray icon path must be fully qualified.", parameterName);
        }
    }

    private static void ValidateLabels(TrayMenuLabels labels)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(labels.Update);
        ArgumentException.ThrowIfNullOrWhiteSpace(labels.Settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(labels.Exit);
    }

    private static void AppendSeparator(nint menu)
    {
        if (!NativeMethods.AppendMenu(menu, NativeMethods.MfSeparator, 0, null))
            throw CreateWin32Exception("The tray menu separator could not be added.");
    }

    private static void AppendOptions(nint menu, IReadOnlyList<TrayMenuOption> options,
        Dictionary<uint, TrayMenuOption> optionsByCommand)
    {
        foreach (var option in options)
        {
            // Provider/model names can contain ampersands; do not turn those into access keys.
            string label = option.Label.Replace("&", "&&", StringComparison.Ordinal);
            uint flags = option.IsEnabled ? NativeMethods.MfString : NativeMethods.MfGrayed;
            if (option.Children is { } children)
            {
                nint submenu = NativeMethods.CreatePopupMenu();
                if (submenu == 0) throw CreateWin32Exception("The tray submenu could not be created.");
                bool attached = false;
                try
                {
                    AppendOptions(submenu, children, optionsByCommand);
                    attached = NativeMethods.AppendMenu(menu, flags | NativeMethods.MfPopup,
                        (nuint)submenu, label);
                    if (!attached) throw CreateWin32Exception("The tray submenu could not be added.");
                }
                finally
                {
                    // Attached submenus belong to the root and are destroyed with it.
                    if (!attached) _ = NativeMethods.DestroyMenu(submenu);
                }
            }
            else
            {
                uint command = checked((uint)optionsByCommand.Count + 100);
                optionsByCommand.Add(command, option);
                if (option.IsChecked) flags |= NativeMethods.MfChecked;
                if (!NativeMethods.AppendMenu(menu, flags, command, label))
                    throw CreateWin32Exception("The tray option could not be added.");
            }
        }
    }

    private static void AppendMenuItem(nint menu, TrayMenuCommand command, string label)
    {
        if (!NativeMethods.AppendMenu(menu, NativeMethods.MfString, (nuint)command, label))
        {
            throw CreateWin32Exception($"The '{command}' tray menu item could not be added.");
        }
    }

    private void DispatchMenuCommand(TrayMenuCommand command)
    {
        switch (command)
        {
            case TrayMenuCommand.Update:
                UpdateRequested?.Invoke(this, EventArgs.Empty);
                break;
            case TrayMenuCommand.Settings:
                SettingsRequested?.Invoke(this, EventArgs.Empty);
                break;
            case TrayMenuCommand.Exit:
                ExitRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void ReleaseNativeResources()
    {
        if (_iconAdded)
        {
            var data = CreateNotifyIconData(string.Empty);
            _ = NativeMethods.Shell_NotifyIcon(NativeMethods.NimDelete, ref data);
            _iconAdded = false;
        }

        if (_subclassInstalled)
        {
            _ = NativeMethods.RemoveWindowSubclass(
                _windowHandle,
                _subclassProcedure,
                SubclassId);
            _subclassInstalled = false;
        }

        if (_iconHandle != 0)
        {
            _ = NativeMethods.DestroyIcon(_iconHandle);
            _iconHandle = 0;
        }
    }

    private static Win32Exception CreateWin32Exception(string message)
    {
        return new Win32Exception(Marshal.GetLastPInvokeError(), message);
    }

    private static uint LowWord(nuint value) => unchecked((uint)(value & 0xFFFF));

    private static int SignedLowWord(nuint value) => unchecked((short)(value & 0xFFFF));

    private static int SignedHighWord(nuint value) => unchecked((short)((value >> 16) & 0xFFFF));
}
