using System.Globalization;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Codex;

namespace TokenUsage.App.ViewModels;

/// <summary>One switcher profile's quota: a code-swap Codex profile or a claude-swap Claude account.</summary>
public sealed record AccountQuota(string ProviderId, string Key, string Title, string Plan, QuotaReading Reading,
    IReadOnlyList<QuotaWindow> Windows)
{
    public string ProfileLabel { get; init; } = Title;
    public string ActiveSuffix { get; init; } = string.Empty;
    public string ProviderName => ProviderId == "claude" ? "Claude" : "Codex";
    public string AutomationId => "AccountQuota." + Key;

    /// <summary>Names the provider and account once, then the state and each window.</summary>
    public string AutomationName => TextParts.Sentences(
        new[] { ProviderName, Title, Plan, Reading.AutomationDescription }
            .Concat(Windows.Select(window => $"{window.Title}: {TextParts.Join(", ", window.RemainingText, TextParts.Continue(window.ResetText))}"))
            .Append(Windows.Count > 0 ? Windows[0].BankedResetsText : null));

    public QuotaDisplayStyle DisplayStyle { get; init; } = QuotaDisplayStyle.Rings;
    /// <summary>The switcher profile number, as code-swap or claude-swap lists it.</summary>
    public int Number { get; init; }
    public double IndicatorWidth => DisplayStyle == QuotaDisplayStyle.Rings ? 44 : 24;
    public IReadOnlyList<AccountWindowOption> WindowChoices { get; init; } = [];
    /// <summary>True when the user hid at least one bar and the account shows fewer bars, or none at all while healthy.</summary>
    public bool HasHiddenWindows { get; init; }
    public bool HasNoWindows => Windows.Count == 0 && !HasHiddenWindows;
    /// <summary>An account with every bar hidden leaves the list; one with no reading stays, so its state is visible.</summary>
    public bool IsShown => Windows.Count > 0 || HasNoWindows;
    public bool NeedsAttention => Reading.NeedsAttention;

    /// <summary>The account and plan, its reading state, then one aligned row per quota window.</summary>
    public TooltipContent Tooltip => new(TextParts.Join(" · ", Title, Plan))
    {
        IsStatusAttention = NeedsAttention,
        Rows = Reading.Rows.Concat(Windows.Select(window => new TooltipRow(window.Title, window.SummaryText))).ToArray(),
        Note = Windows.Count > 0 ? Windows[0].BankedResetsText : string.Empty,
    };

    public bool HasSameContent(AccountQuota other) => ProviderId == other.ProviderId && Key == other.Key
        && Title == other.Title && ActiveSuffix == other.ActiveSuffix
        && Plan == other.Plan && Reading == other.Reading && Number == other.Number
        && DisplayStyle == other.DisplayStyle && HasHiddenWindows == other.HasHiddenWindows && Windows.SequenceEqual(other.Windows)
        && WindowChoices.SequenceEqual(other.WindowChoices);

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
        string activeSuffix = hasMultipleProfiles && account.IsActive ? " · " + text("CodexAccountActive") : "";
        string title = name + activeSuffix;
        bool stale = snapshot is not null && (isClaude
            ? SnapshotFreshness.IsStale(snapshot, clock, ClaudeDashboardProjector.StaleAfter)
            : SnapshotFreshness.IsStale(snapshot, clock));
        bool failed = outcome is not null && outcome is not (ProviderOutcome.Success or ProviderOutcome.PartialSuccess);
        bool needsAttention = account.Status != ProviderAccountStatus.Available || failed || snapshot is null || stale;
        string status = text(account.Status switch
        {
            ProviderAccountStatus.LoginRequired when isClaude && snapshot is not null => "QuotaReadingFailed",
            ProviderAccountStatus.LoginRequired => "QuotaReadingSignIn",
            ProviderAccountStatus.IdentityChanged => "CodexAccountIdentityChanged",
            ProviderAccountStatus.Unavailable => "QuotaReadingUnavailable",
            _ when failed => "CodexAccountUpdateFailed",
            _ when snapshot is null => "CodexAccountNoReading",
            _ when stale => "CodexAccountStale",
            _ => "CodexAccountCurrent",
        });
        ProviderCard? card = snapshot is null ? null
            : isClaude ? ClaudeDashboardProjector.Create(snapshot, clock, text)
            : CodexDashboardProjector.Create(snapshot, clock, text).Providers.Single();
        QuotaReading reading = QuotaReading.Create(isClaude ? "claude-swap" : "code-swap",
            status, card?.ObservedValue ?? "", needsAttention, text);
        decimal? banked = snapshot?.Metrics.OfType<ScalarMetricSnapshot>()
            .FirstOrDefault(metric => metric.Id.Value == CodexRateLimitsSnapshotMapper.ResetCreditsAvailableMetricId)?.Value;
        string bankedText = banked is null ? "" : banked == 1m ? text("CodexAccountBankedResetOne")
            : string.Format(CultureInfo.CurrentCulture, text("CodexAccountBankedResetsFormat"), banked);
        HashSet<string> hiddenWindows = account.HiddenWindowIds.Count == 0
            ? []
            : account.HiddenWindowIds.ToHashSet(StringComparer.Ordinal);
        QuotaWindow[] windows = card is null ? [] : AppearanceDashboardProjector.TransformWindows(
                card.Windows.Concat(card.SecondaryWindowItems)
                    // claude-swap can hand back an old reading; a window past its reset no longer applies.
                    .Where(window => !isClaude
                        || window.ResetAtUtc is not DateTimeOffset reset || reset > clock.GetUtcNow())
                    .ToArray(),
                appearance, clock.GetUtcNow(), text);
        AccountWindowOption[] choices = windows.Where(window => window.LayoutMetricId.Length > 0)
            .Select(window => new AccountWindowOption(window.LayoutMetricId, window.Title, !hiddenWindows.Contains(window.LayoutMetricId)))
            .ToArray();
        string plan = card?.PlanLabel ?? "";
        QuotaWindow[] visible = windows
            .Where(window => window.LayoutMetricId.Length == 0 || !hiddenWindows.Contains(window.LayoutMetricId))
            .Select((window, index) => window with
            {
                AutomationName = TextParts.Sentences(providerName, title, plan, window.AutomationName, index == 0 ? bankedText : null),
                ProviderId = providerId, ProfileLabel = name, ActiveSuffix = activeSuffix, TooltipProfilePlan = plan,
                Reading = reading, BankedResetsText = index == 0 ? bankedText : "",
                PaceAutomationId = $"Account.{account.InstanceKey.AccountKey}.{window.LayoutMetricId}", UsedText = "",
            }).ToArray();
        return new(providerId, account.InstanceKey.AccountKey!, title, plan, reading, visible)
        {
            ProfileLabel = name,
            ActiveSuffix = activeSuffix,
            DisplayStyle = appearance.QuotaDisplay,
            Number = account.Number,
            WindowChoices = choices,
            // With no bar left to show, hidden bars keep a healthy account out of view;
            // one that needs attention stays, so its sign-in or failure is visible.
            HasHiddenWindows = visible.Length < windows.Length
                || (windows.Length == 0 && hiddenWindows.Count > 0 && !needsAttention),
        };
    }
}
