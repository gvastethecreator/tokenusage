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
        var account = new AccountQuota("claude", "key", "Claude", "Subscription", "Saved by claude-swap · couldn't refresh",
            "Last reading 12:44 PM", windows, NeedsAttention: true);

        Assert.Equal(
            "Claude. Subscription. Saved by claude-swap · couldn't refresh · last reading 12:44 PM. "
            + "Weekly · all models: 57% left, resets in 6 d 7 h. Weekly · Fable: 100% left, resets in 6 d 7 h",
            account.AutomationName);

        TooltipContent tooltip = account.Tooltip;
        Assert.Equal("Claude · Subscription", tooltip.Title);
        Assert.Equal("Saved by claude-swap · couldn't refresh · last reading 12:44 PM", tooltip.Status);
        Assert.True(tooltip.IsStatusAttention);
        Assert.Equal(
            [new TooltipRow("Weekly · all models", "57% left · resets in 6 d 7 h"), new TooltipRow("Weekly · Fable", "100% left · resets in 6 d 7 h")],
            tooltip.Rows);
        Assert.False(tooltip.HasNote);
    }
}
