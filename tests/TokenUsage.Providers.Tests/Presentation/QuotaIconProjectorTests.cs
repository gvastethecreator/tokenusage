using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Usage;

namespace TokenUsage.Providers.Tests.Presentation;

public sealed class QuotaIconProjectorTests
{
    [Fact]
    public void IconsPairLongAndSessionWithoutDroppingAccountsOrScopes()
    {
        var shortWindow = Window("Session", "quota.primary", 8, 8, QuotaIconWindowRole.Session);
        var weekly = Window("Weekly", "quota.secondary", 69, 69);
        var scoped = Window("Fable", "quota.scope", 100, 0);
        var stale = Window("Weekly", "grok", 0, 0) with { AttentionText = "Refresh required", Reading = QuotaReading.Create("", "Out of date", "10:40 PM", true, key => key) };
        IReadOnlyList<QuotaIconTile> tiles = QuotaIconProjector.Create(
        [
            new("codex", "a", "Codex", "Work", "Pro", QuotaReading.Create("", "", "Today", false, key => key), [shortWindow, weekly, scoped], AccountNumber: 1),
            new("codex", "b", "Codex", "Personal", "", null, [weekly], AccountNumber: 3),
            new("grok", "grok", "Grok Build", "", "", null, [stale]),
        ], key => key);

        Assert.Collection(tiles,
            tile =>
            {
                Assert.Equal(("69%", "8%"), (tile.WeeklyValue, tile.SessionValue));
                Assert.True(tile.HasWeekly && tile.HasSession);
                Assert.Equal("1", tile.Badge);
                Assert.Equal(("QuotaIconWeeklyLetter", "QuotaIconSessionLetter"), (tile.WeeklyLetter, tile.SessionLetter));
                Assert.Equal(QuotaUsageLevel.Warning, tile.SessionLevel);
                Assert.Contains(tile.Tooltip.Rows, row => row.Label == "Weekly");
                Assert.Contains(tile.Tooltip.Rows, row => row.Label == "Session");
                Assert.Contains("Work", tile.AutomationName);
            },
            tile =>
            {
                Assert.Equal(("100%", ""), (tile.WeeklyValue, tile.SessionValue));
                Assert.True(tile.IsDepleted);
                Assert.Equal("1", tile.Badge);
                Assert.Equal(("QuotaIconModelLetter", ""), (tile.WeeklyLetter, tile.SessionLetter));
                Assert.Contains("Fable", tile.Tooltip.Title);
            },
            tile =>
            {
                Assert.Equal(("69%", ""), (tile.WeeklyValue, tile.SessionValue));
                Assert.True(tile.HasWeekly);
                Assert.False(tile.HasSession);
                Assert.Equal("3", tile.Badge);
            },
            tile =>
            {
                Assert.Equal(("0%", ""), (tile.WeeklyValue, tile.SessionValue));
                Assert.True(tile.HasAttention);
                Assert.True(tile.IsDepleted);
                Assert.False(tile.HasBadge);
                Assert.Contains("Refresh required", tile.Tooltip.Note);
                Assert.Equal(new TooltipRow("QuotaReadingStatusLabel", "Out of date", IsAttention: true), tile.Tooltip.Rows[0]);
                Assert.Contains("10:40 PM", tile.AutomationName, StringComparison.Ordinal);
            });
    }

    private static QuotaWindow Window(string title, string id, double displayed, double remaining,
        QuotaIconWindowRole role = QuotaIconWindowRole.Weekly) =>
        new(title, displayed, $"{displayed:0}% left", "Resets in 2 h", "", remaining <= 15,
            LayoutMetricId: id, QuotaRemainingPercent: remaining) { IconRole = role };
}
