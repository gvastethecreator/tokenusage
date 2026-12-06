using System.Globalization;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Dashboard;

public sealed record QuotaIconGroup(string ProviderId, string Key, string ProviderName,
    string Profile, string Plan, string Status, string Observed, IReadOnlyList<QuotaWindow> Windows,
    bool NeedsAttention = false, string Note = "");

public sealed record QuotaIconTile(string ProviderId, string RevealKey, string Badge,
    string LeftValue, string RightValue, QuotaUsageLevel LeftLevel, QuotaUsageLevel RightLevel,
    bool HasAttention, bool IsDepleted, string AutomationName, TooltipContent Tooltip)
{
    public bool HasBadge => Badge.Length > 0;
    public string AutomationId => "QuotaIcon." + RevealKey;
}

/// <summary>Pairs one long window with one session; additional scopes keep their own icon.</summary>
public static class QuotaIconProjector
{
    public static IReadOnlyList<QuotaIconTile> Create(IEnumerable<QuotaIconGroup> groups, Func<string, string> text)
    {
        var tiles = new List<QuotaIconTile>();
        foreach (QuotaIconGroup group in groups)
        {
            QuotaWindow[] longWindows = group.Windows.Where(w => w.IconRole == QuotaIconWindowRole.Weekly).ToArray();
            QuotaWindow[] sessions = group.Windows.Where(w => w.IconRole == QuotaIconWindowRole.Session).ToArray();
            // Keep the primary pair together. Scoped weekly and additional short windows must not disappear.
            Add(longWindows.FirstOrDefault(), sessions.FirstOrDefault(), "");
            foreach (QuotaWindow extra in longWindows.Skip(1)) Add(extra, null, extra.Title);
            foreach (QuotaWindow extra in sessions.Skip(1)) Add(null, extra, extra.Title);

            void Add(QuotaWindow? left, QuotaWindow? right, string scope)
            {
                QuotaWindow[] windows = new[] { left, right }.OfType<QuotaWindow>().ToArray();
                string title = TextParts.Join(" · ", group.ProviderName,
                    group.Profile == group.ProviderName ? "" : group.Profile, scope);
                bool attention = group.NeedsAttention || windows.Any(w => w.HasAttention || w.HasReadingNotice);
                var rows = windows.Select(w => new TooltipRow(w.Title, w.SummaryText)).ToList();
                if (group.Plan.Length > 0) rows.Add(new(text("QuotaIconPlanLabel"), group.Plan));
                if (group.Observed.Length > 0) rows.Add(new(text("QuotaIconReadingLabel"), group.Observed));
                if (windows.Length == 0) rows.Add(new(text("QuotaIconReadingLabel"), text("QuotaIconNoReading")));
                string status = TextParts.Lines(new[] { group.Status }
                    .Concat(windows.Select(w => w.ReadingNotice)).Where(x => x.Length > 0).Distinct().ToArray());
                string note = TextParts.Lines(new[] { group.Note }.Concat(windows.SelectMany(w =>
                    new[] { w.AttentionText, w.BankedResetsText, w.UsedText, w.PaceText ?? "" }))
                    .Where(x => x.Length > 0).Distinct().ToArray());
                var tooltip = new TooltipContent(title)
                {
                    Status = status, IsStatusAttention = attention, Rows = rows, Note = note,
                };
                string accessible = TextParts.Sentences(new[] { title, status }
                    .Concat(rows.Select(r => $"{r.Label}: {r.Value}")).Append(note));
                string key = $"{group.Key}|{left?.LayoutMetricId}|{right?.LayoutMetricId}|{scope}";
                tiles.Add(new(group.ProviderId, key, "", Value(left), Value(right), Level(left), Level(right),
                    attention, windows.Any(w => w.CompactRemainingLabel is null && w.ColorRemainingPercent <= 0),
                    accessible, tooltip));
            }
        }

        // A visible ordinal distinguishes every repeated mark, including accounts and scoped weekly windows.
        foreach (var group in tiles.Select((tile, index) => (tile, index)).GroupBy(t => t.tile.ProviderId))
        {
            if (group.Count() < 2) continue;
            int ordinal = 0;
            foreach (var item in group)
                tiles[item.index] = item.tile with { Badge = (++ordinal).ToString(CultureInfo.CurrentCulture) };
        }
        return tiles;
    }

    private static string Value(QuotaWindow? window) => window is null ? ""
        : window.CompactRemainingLabel ?? window.RemainingPercent.ToString("0", CultureInfo.CurrentCulture) + "%";
    private static QuotaUsageLevel Level(QuotaWindow? window) => window is null || window.CompactRemainingLabel is not null
        ? QuotaUsageLevel.Healthy : QuotaUsageLevelPolicy.Evaluate((decimal)Math.Clamp(window.ColorRemainingPercent, 0, 100));
}
