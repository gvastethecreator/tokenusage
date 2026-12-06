using TokenUsage.Core.Appearance;

namespace TokenUsage.Core.Tests.Appearance;

public sealed class SurfaceTintPolicyTests
{
    [Theory]
    [InlineData(true, 0x000000u, 0xF5F6F8u, 0x000000u)]
    [InlineData(false, 0xFFFF00u, 0x030303u, 0xFFFFFFu)]
    public void SaturatedTintIsLimitedForShellAndCards(bool light, uint chosen, uint neutral, uint cardRgb)
    {
        SurfaceColor[] cards = [SurfaceColor.Rgb(cardRgb, 20)];
        SurfaceTintResult result = SurfaceTintPolicy.Limit(light, chosen, 100, 100, SurfaceColor.Rgb(neutral), cards);
        Assert.InRange(result.Strength, 1, 99);
        Assert.InRange(result.Shell.A, 1, 254);
        foreach (uint background in new uint[] { 0, 0xFFFFFF })
        {
            SurfaceColor shell = result.Shell.Over(SurfaceColor.Rgb(background));
            Assert.True(SurfaceTintPolicy.BodyContrast(light, shell) >= SurfaceTintPolicy.MinimumContrast);
            SurfaceColor card = SurfaceTintPolicy.TintCard(cards[0], result.Shell, result.Strength).Over(shell);
            Assert.True(SurfaceTintPolicy.BodyContrast(light, card) >= SurfaceTintPolicy.MinimumContrast);
        }
    }

    [Theory]
    [InlineData(BackdropType.Acrylic, true, true, false, false, 60, true)]
    [InlineData(BackdropType.MicaAlt, false, true, false, true, 60, true)]
    [InlineData(BackdropType.AcrylicThin, true, false, false, true, 0, false)]
    [InlineData(BackdropType.Mica, false, false, true, true, 0, false)]
    [InlineData(BackdropType.Mica, true, true, false, false, 0, true)]
    public void MaterialSelectionHonorsWindowsAndSupport(BackdropType type, bool acrylic, bool effects,
        bool highContrast, bool mica, int effectiveAmount, bool tintAllowed)
    {
        var settings = new AppearanceSettings(AppThemeMode.Light, AppDensityMode.Regular, 60,
            UsageDisplayMode.Remaining, ResetTimeDisplayMode.Relative, backdropType: type);
        // Inputs deliberately include both unsupported kinds and Windows solid-mode fallbacks.
        EffectiveBackdrop material = EffectiveBackdrop.Select(settings, highContrast, effects, acrylic, mica);
        Assert.Equal(type, material.Type);
        Assert.Equal(effectiveAmount, material.Amount);
        Assert.Equal(tintAllowed, material.TintAllowed);
    }
}
