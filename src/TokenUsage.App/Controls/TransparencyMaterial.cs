using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TokenUsage.Core.Appearance;
using Windows.UI;

namespace TokenUsage.App.Controls;

/// <summary>
/// Maps the appearance transparency amount (0 off, 1-100 on) to the acrylic backdrop and the
/// shared card brushes. Up to <see cref="AppearanceSettings.DefaultTransparencyAmount"/> the
/// panel moves from the opaque shell to the classic acrylic look; above it the backdrop and
/// the cards thin out further, while the luminosity layer keeps text contrast.
/// </summary>
internal static class TransparencyMaterial
{
    private const double ClassicAmount = AppearanceSettings.DefaultTransparencyAmount;
    private const double MaxAmount = AppearanceSettings.MaxTransparencyAmount;

    // Card alpha at the maximum amount, as a share of the classic glass alpha.
    private const double MaxCardAlphaShare = 0.7;

    private static readonly Color LightTint = Color.FromArgb(255, 0xF5, 0xF6, 0xF8);
    private static readonly Color DarkTint = Color.FromArgb(255, 0x1A, 0x1B, 0x1F);

    /// <summary>
    /// The amount a window shows: 0 when the user turned transparency off, Windows
    /// transparency effects are off, high contrast is on, or acrylic is unsupported.
    /// </summary>
    public static int EffectiveAmount(AppearanceSettings settings, bool highContrast, bool advancedEffects) =>
        settings.TransparencyAmount > 0
        && !highContrast
        && advancedEffects
        && DesktopAcrylicController.IsSupported()
            ? settings.TransparencyAmount
            : 0;

    /// <summary>Sets the tint and luminosity of <paramref name="controller"/> for an amount above 0.</summary>
    public static void Tune(DesktopAcrylicController controller, int amount, bool light)
    {
        ArgumentNullException.ThrowIfNull(controller);
        double progress = Math.Clamp(amount, 1, MaxAmount);
        (double tint, double luminosity) = light
            ? (Segment(progress, 0.82, 0.0, 0.0), Segment(progress, 0.98, 0.85, 0.52))
            : (Segment(progress, 0.86, 0.32, 0.06), Segment(progress, 0.99, 0.93, 0.72));
        Color color = light ? LightTint : DarkTint;
        controller.Kind = DesktopAcrylicKind.Base;
        controller.TintColor = color;
        controller.FallbackColor = color;
        controller.TintOpacity = (float)tint;
        controller.LuminosityOpacity = (float)luminosity;
    }

    /// <summary>
    /// The card color for <paramref name="amount"/>: the opaque color at 0, the classic glass
    /// color at the default amount, and thinner glass at the maximum. Colors blend with
    /// premultiplied alpha, so a dark card never passes through gray.
    /// </summary>
    public static Color CardColor(Color solid, Color glass, int amount)
    {
        if (amount <= 0)
        {
            return solid;
        }

        if (amount <= ClassicAmount)
        {
            return Blend(solid, glass, amount / ClassicAmount);
        }

        double share = 1 - (1 - MaxCardAlphaShare) * (Math.Min(amount, MaxAmount) - ClassicAmount) / (MaxAmount - ClassicAmount);
        return Color.FromArgb((byte)Math.Round(glass.A * share), glass.R, glass.G, glass.B);
    }

    // From the opaque end (amount 1) to the classic value, then on to the maximum value.
    private static double Segment(double amount, double opaque, double classic, double maximum) =>
        amount <= ClassicAmount
            ? opaque + (classic - opaque) * amount / ClassicAmount
            : classic + (maximum - classic) * (amount - ClassicAmount) / (MaxAmount - ClassicAmount);

    private static Color Blend(Color from, Color to, double progress)
    {
        double fromAlpha = from.A / 255d;
        double toAlpha = to.A / 255d;
        double alpha = fromAlpha + (toAlpha - fromAlpha) * progress;
        byte Channel(byte a, byte b)
        {
            double premultiplied = a * fromAlpha + (b * toAlpha - a * fromAlpha) * progress;
            return alpha <= 0 ? (byte)0 : (byte)Math.Clamp(Math.Round(premultiplied / alpha), 0, 255);
        }

        return Color.FromArgb(
            (byte)Math.Round(alpha * 255),
            Channel(from.R, to.R),
            Channel(from.G, to.G),
            Channel(from.B, to.B));
    }
}

/// <summary>
/// Desktop acrylic whose tint and luminosity follow <see cref="Amount"/>. It tracks the
/// window's activation and theme through the default backdrop configuration.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The controller is disposed when the window disconnects this backdrop.")]
internal sealed partial class TunableAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private int _amount;

    public TunableAcrylicBackdrop(int amount) => _amount = amount;

    public int Amount
    {
        get => _amount;
        set
        {
            if (_amount == value)
            {
                return;
            }

            _amount = value;
            Tune();
        }
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (_controller is not null)
        {
            throw new InvalidOperationException("A tunable acrylic backdrop serves one window.");
        }

        _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        _controller = new DesktopAcrylicController();
        Tune();
        _controller.AddSystemBackdropTarget(connectedTarget);
        _controller.SetSystemBackdropConfiguration(_configuration);
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target,
        XamlRoot xamlRoot)
    {
        if (target is not null)
        {
            base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
        }

        // The tint follows the window theme, which this configuration tracks.
        Tune();
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        _controller?.RemoveSystemBackdropTarget(disconnectedTarget);
        _controller?.Dispose();
        _controller = null;
        _configuration = null;
    }

    private void Tune()
    {
        if (_controller is null || _configuration is null)
        {
            return;
        }

        bool light = _configuration.Theme switch
        {
            SystemBackdropTheme.Light => true,
            SystemBackdropTheme.Dark => false,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Light,
        };
        TransparencyMaterial.Tune(_controller, _amount, light);
    }
}
