using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.ViewModels.Surfaces;

public sealed partial class DashboardSurfaceViewModel
{
    private IReadOnlyList<QuotaIconTile> _quotaIconTiles = [];

    public bool IsIconsQuotaMode => _appearance.Settings.QuotaDisplay == QuotaDisplayStyle.Icons;
    public bool IsDetailedQuotaMode => !IsIconsQuotaMode;

    public IReadOnlyList<QuotaIconTile> GlobalQuotaIconTiles
    {
        get
        {
            if (!IsIconsQuotaMode) return [];
            var groups = new List<QuotaIconGroup>();
            foreach (AccountQuota account in AccountQuotas)
                groups.Add(new(account.ProviderId, account.Key, account.ProviderName, account.Title,
                    account.Plan, account.StatusDetail, "", account.Windows, account.NeedsAttention));

            AddProvider("codex", GlobalCodexLimits, CodexLimitsNotice);
            AddProvider("claude", GlobalClaudeLimits, ClaudeLimitsNotice);
            AddProvider("zcode", GlobalZcodeLimits, "");
            if (GrokQuota is { } grok)
            {
                var snapshot = _liveSession.GetQuota("grok").Snapshot;
                groups.Add(new("grok", "grok", grok.Window.ProfileLabel, "", snapshot?.PlanLabel ?? "",
                    grok.Window.ReadingNotice, snapshot is null || grok.Window.HasReadingNotice ? "" : UsageValueFormatter.ShortDateTime(snapshot.SourceObservedAtUtc, _liveSession.Clock.GetUtcNow()), [grok.Window], grok.IsStale,
                    grok.PayAsYouGo is { } spend ? $"{_getString("QuotaIconPayAsYouGoLabel")}: {spend}" : ""));
            }
            IReadOnlyList<QuotaIconTile> next = QuotaIconProjector.Create(groups, _getString);
            if (!_quotaIconTiles.SequenceEqual(next)) _quotaIconTiles = next;
            return _quotaIconTiles;

            void AddProvider(string id, IReadOnlyList<QuotaWindow> windows, string notice)
            {
                if (windows.Count == 0) return;
                ProviderCard? card = (_appearanceDashboard ?? ActiveSample).Providers.FirstOrDefault(p => p.ProviderId == id);
                groups.Add(new(id, id, card?.Name ?? windows[0].ProfileLabel, "", card?.PlanLabel ?? "",
                    notice, card?.ObservedValue ?? "", windows, notice.Length > 0));
            }
        }
    }
}
