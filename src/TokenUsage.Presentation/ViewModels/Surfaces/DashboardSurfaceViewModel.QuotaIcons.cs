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
            // An account whose bars are all hidden leaves the icons too, as it leaves the list.
            foreach (AccountQuota account in AccountQuotas.Where(account => account.IsShown))
                groups.Add(new(account.ProviderId, account.Key, account.ProviderName, account.Title,
                    account.Plan, account.Reading, account.Windows, AccountNumber: account.Number));

            AddProvider("codex", GlobalCodexLimits);
            AddProvider("claude", GlobalClaudeLimits);
            foreach (string id in CompactDashboardProjector.OtherLimitProviderIds)
                AddProvider(id, GlobalOtherLimits.Where(window => window.ProviderId == id).ToArray());
            if (GrokQuota is { } grok)
            {
                var snapshot = _liveSession.GetQuota("grok").Snapshot;
                groups.Add(new("grok", "grok", grok.Window.ProfileLabel, "", snapshot?.PlanLabel ?? "",
                    grok.Window.Reading, [grok.Window],
                    grok.PayAsYouGo is { } spend ? $"{_getString("QuotaIconPayAsYouGoLabel")}: {spend}" : ""));
            }
            IReadOnlyList<QuotaIconTile> next = QuotaIconProjector.Create(groups, _getString);
            if (!_quotaIconTiles.SequenceEqual(next)) _quotaIconTiles = next;
            return _quotaIconTiles;

            void AddProvider(string id, IReadOnlyList<QuotaWindow> windows)
            {
                if (windows.Count == 0) return;
                ProviderCard? card = (_appearanceDashboard ?? ActiveSample).Providers.FirstOrDefault(p => p.ProviderId == id);
                groups.Add(new(id, id, card?.Name ?? windows[0].ProfileLabel, "", card?.PlanLabel ?? "",
                    windows[0].Reading, windows));
            }
        }
    }
}
