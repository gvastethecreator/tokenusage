using System.Globalization;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Codex;

namespace TokenUsage.App.ViewModels;

/// <summary>One switcher profile's quota: a code-swap Codex profile or a claude-swap Claude account.</summary>
public sealed record AccountQuota(string ProviderId, string Key, string Title, string Plan, string Status,
    string Observed, IReadOnlyList<QuotaWindow> Windows, bool NeedsAttention)
{
    public string ProviderName => ProviderId == "claude" ? "Claude" : "Codex";
    public string AutomationId => "AccountQuota." + Key;

    /// <summary>Names the provider and account once, then the state and each window.</summary>
    public string AutomationName => TextParts.Sentences(
        new[] { ProviderName, Title, Plan, StatusDetail }
            .Concat(Windows.Select(window => $"{window.Title}: {TextParts.Join(", ", window.RemainingText, TextParts.Continue(window.ResetText))}"))
            .Append(Windows.Count > 0 ? Windows[0].BankedResetsText : null));

    /// <summary>"Saved by claude-swap · couldn't refresh · last reading 12:44 PM".</summary>
    public string StatusDetail => TextParts.Join(" · ", Status, TextParts.Continue(Observed));
    public bool HasNoWindows => Windows.Count == 0;
    public bool ShowStatus => NeedsAttention;

    /// <summary>The account and plan, its reading state, then one aligned row per quota window.</summary>
    public TooltipContent Tooltip => new(TextParts.Join(" · ", Title, Plan))
    {
        Status = StatusDetail,
        IsStatusAttention = NeedsAttention,
        Rows = Windows.Select(window => new TooltipRow(window.Title, window.SummaryText)).ToArray(),
        Note = Windows.Count > 0 ? Windows[0].BankedResetsText : string.Empty,
    };

    public bool HasSameContent(AccountQuota other) => ProviderId == other.ProviderId && Key == other.Key
        && Title == other.Title && Plan == other.Plan && Status == other.Status && Observed == other.Observed
        && NeedsAttention == other.NeedsAttention && Windows.SequenceEqual(other.Windows);

    public static AccountQuota Create(ProviderAccountInfo account, ProviderSnapshot? snapshot,
        ProviderOutcome? outcome, TimeProvider clock, Func<string, string> text, bool hasMultipleProfiles,
        AppearanceSettings appearance)
    {
        string providerId = account.InstanceKey.ProviderId.Value;
        bool isClaude = providerId == "claude";
        string providerName = isClaude ? "Claude" : "Codex";
        string name = account.Alias ?? (hasMultipleProfiles
            ? string.Format(CultureInfo.CurrentCulture, text("CodexAccountProfileFormat"), account.Number)
            : providerName);
        string title = name + (hasMultipleProfiles && account.IsActive ? " · " + text("CodexAccountActive") : "");
        bool stale = snapshot is not null && (isClaude
            ? SnapshotFreshness.IsStale(snapshot, clock, ClaudeDashboardProjector.StaleAfter)
            : SnapshotFreshness.IsStale(snapshot, clock));
        bool failed = outcome is not null && outcome is not (ProviderOutcome.Success or ProviderOutcome.PartialSuccess);
        bool needsAttention = account.Status != ProviderAccountStatus.Available || failed || snapshot is null || stale;
        string status = text(account.Status switch
        {
            ProviderAccountStatus.LoginRequired when isClaude && snapshot is not null => "ClaudeAccountSavedQuota",
            ProviderAccountStatus.LoginRequired => "CodexAccountLoginRequired",
            ProviderAccountStatus.IdentityChanged => "CodexAccountIdentityChanged",
            ProviderAccountStatus.Unavailable => "CodexAccountUnavailable",
            _ when failed => "CodexAccountUpdateFailed",
            _ when snapshot is null => "CodexAccountNoReading",
            _ when stale => "CodexAccountStale",
            _ => "CodexAccountCurrent",
        });
        ProviderCard? card = snapshot is null ? null
            : isClaude ? ClaudeDashboardProjector.Create(snapshot, clock, text)
            : CodexDashboardProjector.Create(snapshot, clock, text).Providers.Single();
        decimal? banked = snapshot?.Metrics.OfType<ScalarMetricSnapshot>()
            .FirstOrDefault(metric => metric.Id.Value == CodexRateLimitsSnapshotMapper.ResetCreditsAvailableMetricId)?.Value;
        string bankedText = banked is null ? "" : banked == 1m ? text("CodexAccountBankedResetOne")
            : string.Format(CultureInfo.CurrentCulture, text("CodexAccountBankedResetsFormat"), banked);
        QuotaWindow[] windows = card is null ? [] : AppearanceDashboardProjector.TransformWindows(
                card.Windows.Concat(card.SecondaryWindowItems)
                    .Where(window => !isClaude || account.Status == ProviderAccountStatus.Available
                        || window.ResetAtUtc is not DateTimeOffset reset || reset > clock.GetUtcNow())
                    .ToArray(),
                appearance, clock.GetUtcNow(), text)
            .Select((window, index) => window with { AutomationName = TextParts.Sentences(providerName, title, window.AutomationName, index == 0 ? bankedText : null),
                ProviderId = providerId, ProfileLabel = title, BankedResetsText = index == 0 ? bankedText : "",
                PaceAutomationId = $"Account.{account.InstanceKey.AccountKey}.{window.LayoutMetricId}", UsedText = "" }).ToArray();
        string observed = string.IsNullOrEmpty(card?.ObservedValue) ? ""
            : string.Format(CultureInfo.CurrentCulture, text("AccountQuotaObservedFormat"), card.ObservedValue);
        return new(providerId, account.InstanceKey.AccountKey!, title, card?.PlanLabel ?? "", status,
            observed, windows, needsAttention);
    }
}
