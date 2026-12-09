using System.Globalization;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Dashboard;

/// <param name="AccountNumber">The switcher profile number; set only for account groups.</param>
public sealed record QuotaIconGroup(string ProviderId, string Key, string ProviderName,
    string Profile, string Plan, QuotaReading? Reading, IReadOnlyList<QuotaWindow> Windows,
    string Note = "", int? AccountNumber = null);

/// <param name="Badge">The account number, shown when a provider has more than one account.</param>
/// <param name="WeeklyLetter">S, W or M before the upper value, so session, weekly and model limits stay apart.</param>
public sealed record QuotaIconTile(string ProviderId, string RevealKey, string Badge,
    string WeeklyValue, string SessionValue, QuotaUsageLevel WeeklyLevel, QuotaUsageLevel SessionLevel,
    bool HasAttention, bool IsDepleted, string AutomationName, TooltipContent Tooltip,
    string WeeklyLetter = "", string SessionLetter = "")
{
    public bool HasWeekly => WeeklyValue.Length > 0;
    public bool HasSession => SessionValue.Length > 0;
    public bool HasBadge => Badge.Length > 0;
    public string AutomationId => "QuotaIcon." + RevealKey;
}

/// <summary>
/// Pairs one long window with one session; additional scopes keep their own icon. A number on the
/// mark names the account and a letter before each value names the window: session, weekly or model.
/// </summary>
public static class QuotaIconProjector
{
    public static IReadOnlyList<QuotaIconTile> Create(IEnumerable<QuotaIconGroup> groups, Func<string, string> text)
    {
        QuotaIconGroup[] all = groups.ToArray();
        HashSet<string> multiAccount = all.Where(g => g.AccountNumber is not null).GroupBy(g => g.ProviderId)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        string session = text("QuotaIconSessionLetter"), weekly = text("QuotaIconWeeklyLetter"),
            model = text("QuotaIconModelLetter");
        var tiles = new List<QuotaIconTile>();
        foreach (QuotaIconGroup group in all)
        {
            string badge = multiAccount.Contains(group.ProviderId)
                ? group.AccountNumber!.Value.ToString(CultureInfo.CurrentCulture) : "";
            QuotaWindow[] longWindows = group.Windows.Where(w => w.IconRole == QuotaIconWindowRole.Weekly).ToArray();
            QuotaWindow[] sessions = group.Windows.Where(w => w.IconRole == QuotaIconWindowRole.Session).ToArray();
            // Keep the primary pair together. Scoped weekly and additional short windows must not disappear.
            Add(longWindows.FirstOrDefault(), sessions.FirstOrDefault(), "", weekly, session);
            foreach (QuotaWindow extra in longWindows.Skip(1)) Add(extra, null, extra.Title, model, "");
            foreach (QuotaWindow extra in sessions.Skip(1)) Add(null, extra, extra.Title, "", model);

            void Add(QuotaWindow? left, QuotaWindow? right, string scope, string leftLetter, string rightLetter)
            {
                QuotaWindow[] windows = new[] { left, right }.OfType<QuotaWindow>().ToArray();
                string title = TextParts.Join(" · ", group.ProviderName,
                    group.Profile == group.ProviderName ? "" : group.Profile, scope);
                bool attention = group.Reading?.NeedsAttention == true || windows.Any(w => w.HasAttention);
                var rows = new[] { group.Reading }.Concat(windows.Select(w => w.Reading))
                    .OfType<QuotaReading>().SelectMany(reading => reading.Rows).Distinct().ToList();
                rows.AddRange(windows.Select(w => new TooltipRow(w.Title, w.SummaryText)));
                if (group.Plan.Length > 0) rows.Add(new(text("QuotaIconPlanLabel"), group.Plan));
                if (windows.Length == 0 && string.IsNullOrWhiteSpace(group.Reading?.Observed))
                    rows.Add(new(text("QuotaIconReadingLabel"), text("QuotaIconNoReading")));
                string note = TextParts.Lines(new[] { group.Note }.Concat(windows.SelectMany(w =>
                    new[] { w.AttentionText, w.BankedResetsText, w.UsedText, w.PaceText ?? "" }))
                    .Where(x => x.Length > 0).Distinct().ToArray());
                var tooltip = new TooltipContent(title)
                {
                    IsStatusAttention = attention, Rows = rows, Note = note,
                };
                string accessible = TextParts.Sentences(new[] { title }
                    .Concat(rows.Select(r => $"{r.Label}: {r.Value}")).Append(note));
                string key = $"{group.Key}|{left?.LayoutMetricId}|{right?.LayoutMetricId}|{scope}";
                tiles.Add(new(group.ProviderId, key, badge, Value(left), Value(right), Level(left), Level(right),
                    attention, windows.Any(w => w.IsDepleted), accessible, tooltip,
                    left is null ? "" : left.IconLetter ?? leftLetter,
                    right is null ? "" : right.IconLetter ?? rightLetter));
            }
        }
        return tiles;
    }

    private static string Value(QuotaWindow? window) => window is null ? ""
        : window.CompactRemainingLabel ?? window.RemainingPercent.ToString("0", CultureInfo.CurrentCulture) + "%";
    private static QuotaUsageLevel Level(QuotaWindow? window) => window is null || window.CompactRemainingLabel is not null
        ? QuotaUsageLevel.Healthy : QuotaUsageLevelPolicy.Evaluate((decimal)Math.Clamp(window.ColorRemainingPercent, 0, 100));
}
