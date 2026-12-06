namespace TokenUsage.Core.Appearance;

public enum BackdropType
{
    Acrylic,
    AcrylicThin,
    Mica,
    MicaAlt,
}

public enum SurfaceTintSource
{
    Off,
    Accent,
    Slate,
    Ocean,
    Sage,
    Rose,
    Amber,
    Violet,
    Custom,
}

public sealed record SurfaceTintSettings
{
    public static SurfaceTintSettings Default { get; } = new(SurfaceTintSource.Off, 30, 0x4676A5);

    public SurfaceTintSettings(SurfaceTintSource source, int strength, uint customRgb)
    {
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
        if (strength is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(strength));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(customRgb, 0xFFFFFFu);
        Source = source;
        Strength = strength;
        CustomRgb = customRgb;
    }

    public SurfaceTintSource Source { get; }
    public int Strength { get; }
    public uint CustomRgb { get; }

    public uint ResolveRgb(uint accentRgb) => Source switch
    {
        SurfaceTintSource.Accent => accentRgb,
        SurfaceTintSource.Slate => 0x718096,
        SurfaceTintSource.Ocean => 0x307B9F,
        SurfaceTintSource.Sage => 0x568873,
        SurfaceTintSource.Rose => 0xB66C84,
        SurfaceTintSource.Amber => 0xC68E48,
        SurfaceTintSource.Violet => 0x8B71B4,
        SurfaceTintSource.Custom => CustomRgb,
        _ => 0,
    };
}

public readonly record struct EffectiveBackdrop(BackdropType Type, int Amount, bool TintAllowed)
{
    public static EffectiveBackdrop Select(AppearanceSettings settings, bool highContrast,
        bool advancedEffects, bool acrylicSupported, bool micaSupported)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool allowed = !highContrast && advancedEffects;
        bool supported = settings.BackdropType is BackdropType.Acrylic or BackdropType.AcrylicThin
            ? acrylicSupported : micaSupported;
        return new(settings.BackdropType, allowed && supported ? settings.TransparencyAmount : 0, allowed);
    }
}
