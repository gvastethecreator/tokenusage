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

    public static SurfaceColor ToSurfaceColor(Color color) => new(color.A, color.R, color.G, color.B);
    public static Color ToColor(SurfaceColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);
    public static uint ToRgb(Color color) => ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    /// <summary>Sets the tint and luminosity of <paramref name="controller"/> for an amount above 0.</summary>
    public static void Tune(DesktopAcrylicController controller, int amount, bool light, BackdropType type)
    {
        ArgumentNullException.ThrowIfNull(controller);
        double progress = Math.Clamp(amount, 1, MaxAmount);
        (double tint, double luminosity) = light
            ? (Segment(progress, 0.82, 0.0, 0.0), Segment(progress, 0.98, 0.85, 0.52))
            : (Segment(progress, 0.86, 0.32, 0.06), Segment(progress, 0.99, 0.93, 0.72));
        if (type == BackdropType.AcrylicThin)
        {
            tint *= 0.68;
            luminosity = Math.Max(0.42, luminosity - 0.10);
        }
        Color color = light ? LightTint : DarkTint;
        controller.Kind = type == BackdropType.AcrylicThin ? DesktopAcrylicKind.Thin : DesktopAcrylicKind.Base;
        controller.TintColor = color;
        controller.FallbackColor = color;
        controller.TintOpacity = (float)tint;
        controller.LuminosityOpacity = (float)luminosity;
    }

    public static void Tune(MicaController controller, int amount, bool light, BackdropType type)
    {
        ArgumentNullException.ThrowIfNull(controller);
        Color color = light ? LightTint : DarkTint;
        controller.Kind = type == BackdropType.MicaAlt ? MicaKind.BaseAlt : MicaKind.Base;
        controller.TintColor = color;
        controller.FallbackColor = color;
        controller.TintOpacity = type == BackdropType.MicaAlt
            ? (float)Segment(amount, 0.90, 0.43, 0.08)
            : (float)Segment(amount, 0.96, 0.55, 0.12);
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
