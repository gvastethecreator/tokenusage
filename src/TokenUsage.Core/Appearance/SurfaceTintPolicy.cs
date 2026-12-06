namespace TokenUsage.Core.Appearance;

/// <summary>RGB channels plus alpha as used by the shared XAML shell and card brushes.</summary>
public readonly record struct SurfaceColor(byte A, byte R, byte G, byte B)
{
    public static SurfaceColor Rgb(uint value, byte alpha = 255) =>
        new(alpha, (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    public SurfaceColor Mix(SurfaceColor other, double amount)
    {
        byte Blend(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return new(A, Blend(R, other.R), Blend(G, other.G), Blend(B, other.B));
    }

    public SurfaceColor Over(SurfaceColor background) =>
        (background.Mix(this, A / 255d)) with { A = 255 };

    public double Luminance => 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);

    private static double Linear(byte channel)
    {
        double s = channel / 255d;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}

public readonly record struct SurfaceTintResult(SurfaceColor Shell, int Strength);

/// <summary>
/// Limits a tint using WCAG AA body-text contrast on the shell and the actual card layers.
/// Black and white bound all possible backdrop pixels channel by channel, so the restriction
/// also holds over a busy or unknown wallpaper. The tinted layer preserves some translucency.
/// </summary>
public static class SurfaceTintPolicy
{
    public const double MinimumContrast = 4.5;

    public static SurfaceTintResult Limit(bool light, uint color, int strength, int amount,
        SurfaceColor neutral, IReadOnlyList<SurfaceColor> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        byte coverage = amount == 0 ? (byte)255 : (byte)Math.Round(236 - 0.22 * amount);
        SurfaceColor chosen = SurfaceColor.Rgb(color);
        for (int candidate = strength; candidate >= 0; candidate--)
        {
            SurfaceColor shell = neutral.Mix(chosen, candidate / 100d) with { A = coverage };
            if (Safe(shell, candidate)) return new(shell, candidate);
        }

        // A fully opaque neutral is only needed if the underlying base isn't safe enough.
        return new(neutral with { A = 255 }, 0);

        bool Safe(SurfaceColor shell, int candidate)
        {
            foreach (uint pixel in new uint[] { 0, 0xFFFFFF })
            {
                SurfaceColor background = shell.Over(SurfaceColor.Rgb(pixel));
                if (BodyContrast(light, background) < MinimumContrast) return false;
                foreach (SurfaceColor card in cards)
                    if (BodyContrast(light, TintCard(card, shell, candidate).Over(background)) < MinimumContrast)
                        return false;
            }
            return true;
        }
    }

    public static SurfaceColor TintCard(SurfaceColor card, SurfaceColor shell, int strength) =>
        card.Mix(shell, strength / 1000d);

    // Check both WinUI primary and secondary body text against the composited SDR surface.
    public static double BodyContrast(bool light, SurfaceColor background)
    {
        uint textRgb = light ? 0u : 0xFFFFFFu;
        return Math.Min(Contrast(light ? (byte)228 : (byte)255),
            Contrast(light ? (byte)158 : (byte)197));

        double Contrast(byte alpha)
        {
            double first = SurfaceColor.Rgb(textRgb, alpha).Over(background).Luminance;
            double second = background.Luminance;
            return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        }
    }
}
