using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.Architecture.Tests;

public sealed class TooltipProjectionTests
{
    [Fact]
    public void TextPartsDropBlanksRepeatsAndDoubledPunctuation()
    {
        Assert.Equal(
            "Claude. Subscription. It could not refresh this reading",
            TextParts.Sentences("Claude", "Claude", " ", null, "Subscription.", "It could not refresh this reading.."));
        Assert.Equal("57% left · resets in 6 d 7 h", TextParts.Join(" · ", "57% left", "", TextParts.Continue("Resets in 6 d 7 h")));
        Assert.Equal("API key", TextParts.Continue("API key"));
    }

    [Fact]
    public void StaleSavedAccountReadsOnceAndShowsOneRowPerWindow()
    {
        QuotaWindow[] windows =
        [
            new("Weekly · all models", 57, "57% left", "Resets in 6 d 7 h", "Weekly · all models: 57% left. Resets in 6 d 7 h.", false),
            new("Weekly · Fable", 100, "100% left", "Resets in 6 d 7 h", "Weekly · Fable: 100% left. Resets in 6 d 7 h.", false),
        ];
        var reading = QuotaReading.Create("claude-swap", "Couldn't refresh", "12:44 PM", true, key => key switch
        {
            "ProviderSourceLabel" => "Source", "QuotaReadingStatusLabel" => "Status",
            "QuotaIconReadingLabel" => "Last reading", _ => key,
        });
        var account = new AccountQuota("claude", "key", "Claude", "Subscription", reading,
            windows.Select(window => window with { Reading = reading }).ToArray());

        Assert.Equal(
            "Claude. Subscription. Status: Couldn't refresh. Source: claude-swap. Last reading: 12:44 PM. "
            + "Weekly · all models: 57% left, resets in 6 d 7 h. Weekly · Fable: 100% left, resets in 6 d 7 h",
            account.AutomationName);

        TooltipContent tooltip = account.Tooltip;
        Assert.Equal("Claude · Subscription", tooltip.Title);
        Assert.False(tooltip.HasStatus);
        Assert.True(tooltip.IsStatusAttention);
        Assert.Equal(
            [new TooltipRow("Status", "Couldn't refresh", IsAttention: true), new TooltipRow("Source", "claude-swap"),
             new TooltipRow("Last reading", "12:44 PM"), new TooltipRow("Weekly · all models", "57% left · resets in 6 d 7 h"),
             new TooltipRow("Weekly · Fable", "100% left · resets in 6 d 7 h")],
            tooltip.Rows);
        Assert.False(tooltip.HasNote);
        var noWindows = account with { Windows = [] };
        var bars = noWindows with { DisplayStyle = TokenUsage.Core.Appearance.QuotaDisplayStyle.Bars };
        Assert.Equal((44d, 24d), (noWindows.IndicatorWidth, bars.IndicatorWidth));
        Assert.False(noWindows.HasSameContent(bars));
        Assert.All(account.Windows, window =>
        {
            Assert.True(window.HasAttention);
            Assert.Contains("Status: Couldn't refresh", window.DisplayAutomationName, StringComparison.Ordinal);
            Assert.Equal(reading.Rows, window.Tooltip.Rows.Take(reading.Rows.Count));
            Assert.True(window.Tooltip.Rows[0].IsAttention);
        });
    }
}
