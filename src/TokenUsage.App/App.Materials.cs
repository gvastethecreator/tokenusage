using Microsoft.UI.Xaml;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App.Controls;
using TokenUsage.Core.Appearance;
using Windows.UI;

namespace TokenUsage.App;

public partial class App
{
    private static readonly string[] SurfaceMaterials = ["Card", "CardHover", "Pill", "Subtle"];
    private static (EffectiveBackdrop Material, SurfaceTintSettings Tint, uint Accent)? _lastMaterials;
    private static int _lightTintStrength;
    private static int _darkTintStrength;

    internal static int GetEffectiveTintStrength(ElementTheme theme) =>
        theme == ElementTheme.Light ? _lightTintStrength : _darkTintStrength;

    /// <summary>One material and card application path for all windows.</summary>
    internal static EffectiveBackdrop ApplyWindowMaterial(Window window, AppearanceSettings settings,
        bool highContrast, bool advancedEffects, Color accent, bool forceInputActive = false)
    {
        EffectiveBackdrop effective = EffectiveBackdrop.Select(settings, highContrast, advancedEffects,
            DesktopAcrylicController.IsSupported(), MicaController.IsSupported());
        if (effective.Amount == 0)
        {
            if (window.SystemBackdrop is not null) window.SystemBackdrop = null;
        }
        else if (window.SystemBackdrop is TunableMaterialBackdrop current && current.Type == effective.Type)
            current.Amount = effective.Amount;
        else
            window.SystemBackdrop = new TunableMaterialBackdrop(effective.Type, effective.Amount, forceInputActive);
        ApplyCardMaterials(effective, settings.SurfaceTint, accent);
        return effective;
    }

    /// <summary>All windows read the same theme dictionaries, including the contrast-limited shell.</summary>
    internal static void ApplyCardMaterials(EffectiveBackdrop material, SurfaceTintSettings tint, Color accent)
    {
        uint accentRgb = TransparencyMaterial.ToRgb(accent);
        var key = (material, tint, tint.Source == SurfaceTintSource.Accent ? accentRgb : 0);
        if (_lastMaterials == key) return;
        _lastMaterials = key;
        var themes = Current.Resources.ThemeDictionaries;
        foreach (string theme in (string[])["Light", "Dark"])
        {
            bool light = theme == "Light";
            var resources = (ResourceDictionary)themes[theme];
            SurfaceColor[] colors = SurfaceMaterials.Select(name => TransparencyMaterial.ToSurfaceColor(
                TransparencyMaterial.CardColor((Color)resources[$"TokenUsage{name}SolidColor"],
                    (Color)resources[$"TokenUsage{name}GlassColor"], material.Amount))).ToArray();
            SurfaceColor neutral = TransparencyMaterial.ToSurfaceColor((Color)resources["TokenUsageShellColor"]);
            bool tintEnabled = material.TintAllowed && tint.Source != SurfaceTintSource.Off && tint.Strength > 0;
            SurfaceTintResult effective = tintEnabled
                ? SurfaceTintPolicy.Limit(light, tint.ResolveRgb(accentRgb), tint.Strength, material.Amount, neutral, colors)
                : new(neutral with { A = material.Amount > 0 ? (byte)0 : (byte)255 }, 0);
            if (light) _lightTintStrength = effective.Strength;
            else _darkTintStrength = effective.Strength;
            SetColor((SolidColorBrush)resources["TokenUsageBackdropBrush"], effective.Shell);
            for (int index = 0; index < SurfaceMaterials.Length; index++)
                SetColor((SolidColorBrush)resources[$"TokenUsage{SurfaceMaterials[index]}Brush"],
                    SurfaceTintPolicy.TintCard(colors[index], effective.Shell, effective.Strength));
        }
    }

    private static void SetColor(SolidColorBrush brush, SurfaceColor color)
    {
        Color next = TransparencyMaterial.ToColor(color);
        if (brush.Color != next) brush.Color = next;
    }
}
