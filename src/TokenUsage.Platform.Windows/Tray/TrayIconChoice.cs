using TokenUsage.Platform.Windows.Native;

namespace TokenUsage.Platform.Windows.Tray;

/// <summary>The .ico file (dark or light taskbar art) and the pixel size the tray loads.</summary>
internal readonly record struct TrayIconChoice(string Path, int Size)
{
    internal const int DefaultSize = 16;
    internal const uint DefaultDpi = 96;

    /// <summary>Messages after which the taskbar DPI or theme may have changed.</summary>
    internal static bool ShouldReselect(uint message) => message is
        NativeMethods.WmDpiChanged
        or NativeMethods.WmSettingChange
        or NativeMethods.WmDisplayChange;
}
