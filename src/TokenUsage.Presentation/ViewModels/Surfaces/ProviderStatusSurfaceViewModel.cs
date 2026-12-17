using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
using TokenUsage.App.Localization;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Surfaces;

public sealed partial class ProviderStatusSurfaceViewModel : ObservableObject
{
    private static readonly string[] PrimaryProviderIds =
    [
        "codex",
        "claude",
        "grok",
        "opencode",
        "antigravity",
        "cursor",
        "copilot",
        "devin",
        "zcode",
    ];

    private readonly Func<string, string> _getString;
    private Func<Task>? _refresh;
    private ProviderOutcome? _codexOutcome;
    private bool _hasPublishedDashboard;
    private bool _hasUpdated;
    private SampleDataState _dataState;
    private IReadOnlyList<ProviderStatusRow> _localProviders = [];
    private ProviderSnapshot? _claudeQuota;
    private ProviderOutcome? _claudeOutcome;
    private GrokQuotaCard? _grokQuota;
    private IReadOnlyDictionary<string, ProviderQuotaState> _cliQuotas = new Dictionary<string, ProviderQuotaState>();
    private GeneralOptionsViewModel? _general;
    private ProviderHookRepair? _hooks;
    private IReadOnlyList<string> _missingHooks = [];

    private readonly Func<IReadOnlyDictionary<string, string>>? _readIdentities;
    private readonly Dictionary<string, AccountIdentity> _identities = new(StringComparer.Ordinal);

    public ProviderStatusSurfaceViewModel(
        Func<string, string> getString,
        IProviderAccountService? accounts = null,
        Func<Task>? refreshAccounts = null,
        Func<IReadOnlyDictionary<string, string>>? readIdentities = null)
    {
        _getString = getString ?? throw new ArgumentNullException(nameof(getString));
        _readIdentities = readIdentities;
        Accounts = new ProviderAccountsViewModel(accounts, getString, refreshAccounts);
        Accounts.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ProviderAccountsViewModel.Choices) && _hasUpdated) Project();
        };
    }

    public ProviderAccountsViewModel Accounts { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ProviderStatusRow> Providers { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ProviderStatusRow> PrimaryProviders { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ProviderStatusRow> AdditionalProviders { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsAdditionalProvidersExpanded { get; set; }

    [ObservableProperty]
    public partial string? FocusedProviderId { get; private set; }

    public bool HasAdditionalProviders => AdditionalProviders.Count > 0;

    public string AdditionalProvidersToggleLabel => string.Format(
        CultureInfo.CurrentCulture,
        _getString(IsAdditionalProvidersExpanded
            ? "ProviderStatusShowLessFormat"
            : "ProviderStatusShowMoreFormat"),
        AdditionalProviders.Count);

    public string AdditionalProvidersToggleGlyph =>
        IsAdditionalProvidersExpanded ? "\uE738" : "\uE710";

    public void Update(
        ProviderOutcome? codexOutcome,
        bool hasPublishedDashboard,
        SampleDataState dataState,
        IReadOnlyList<ProviderStatusRow> localProviders,
        ProviderSnapshot? claudeQuota = null,
        ProviderOutcome? claudeOutcome = null,
        GrokQuotaCard? grokQuota = null,
        IReadOnlyDictionary<string, ProviderQuotaState>? cliQuotas = null)
    {
        ArgumentNullException.ThrowIfNull(localProviders);
        _claudeQuota = claudeQuota;
        _claudeOutcome = claudeOutcome;
        _grokQuota = grokQuota;
        _cliQuotas = cliQuotas ?? new Dictionary<string, ProviderQuotaState>();
        _codexOutcome = codexOutcome;
        _hasPublishedDashboard = hasPublishedDashboard;
        _dataState = dataState;
        _localProviders = localProviders;
        _hasUpdated = true;
        Project();
    }

    private void Project()
    {
        ProviderOutcome? codexOutcome = _codexOutcome;
        bool hasPublishedDashboard = _hasPublishedDashboard;
        SampleDataState dataState = _dataState;
        IReadOnlyList<ProviderStatusRow> localProviders = _localProviders;
        ProviderStatusRow codex = CreateCodex(
            codexOutcome,
            hasPublishedDashboard,
            dataState);
        ProviderStatusRow? localCodex = localProviders.FirstOrDefault(row => string.Equals(
            row.ProviderId,
            "codex",
            StringComparison.Ordinal));
        if (localCodex is not null)
        {
            codex = MergeCodex(codex, localCodex);
        }

        var providers = new List<ProviderStatusRow> { codex };
        providers.AddRange(localProviders
            .Where(row => !string.Equals(
                row.ProviderId,
                "codex",
                StringComparison.Ordinal))
            .Select(row => row.ProviderId switch
            {
                "claude" => WithClaudeQuota(row),
                "grok" when _grokQuota is { } reading =>
                    WithQuota(row, reading.Window.Reading?.AutomationDescription ?? string.Empty),
                _ when _cliQuotas.TryGetValue(row.ProviderId, out ProviderQuotaState? quota)
                    && CliQuotaStatus(quota) is { } status => WithQuota(row, status),
                _ => row,
            }));
        for (int index = 0; index < providers.Count; index++)
        {
            ProviderStatusRow row = providers[index];
            IReadOnlyList<ProviderAccountChoice> choices = Accounts.For(row.ProviderId);
            providers[index] = row with
            {
                Accounts = choices,
                AccountsSummary = choices.Count > 1
                    ? string.Format(CultureInfo.CurrentCulture, _getString("ProviderStatusAccountsFormat"), choices.Count)
                    : "",
                Identity = choices.Count == 0 && _identities.TryGetValue(row.ProviderId, out AccountIdentity? identity)
                    ? identity : null,
            };
        }

        Providers = providers;
        // Detected sources come first, in the usual order; the ones not found wait behind "Not detected".
        int Rank(ProviderStatusRow row) => Array.IndexOf(PrimaryProviderIds, row.ProviderId) is var index and >= 0
            ? index : PrimaryProviderIds.Length;
        PrimaryProviders = providers
            .Where(provider => provider.StatusKind != ProviderStatusKind.Missing)
            .Select((provider, order) => (provider, order))
            .OrderBy(item => Rank(item.provider))
            .ThenBy(item => item.order)
            .Select(item => item.provider)
            .ToArray();
        AdditionalProviders = providers
            .Where(provider => provider.StatusKind == ProviderStatusKind.Missing)
            .ToArray();
        UpdateIssues();
    }

    /// <summary>
    /// Reads the address or login each tool is signed in with, off the UI thread. A reveal the user
    /// already made stays while the address is unchanged.
    /// </summary>
    public async Task LoadIdentitiesAsync()
    {
        if (_readIdentities is null) return;
        IReadOnlyDictionary<string, string> read;
        try { read = await Task.Run(_readIdentities); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return; }

        bool changed = false;
        foreach (string id in _identities.Keys.Except(read.Keys).ToArray())
            changed |= _identities.Remove(id);
        foreach ((string id, string value) in read)
        {
            if (_identities.TryGetValue(id, out AccountIdentity? current) && current.Matches(value)) continue;
            _identities[id] = new AccountIdentity(value);
            changed = true;
        }

        if (changed && _hasUpdated) Project();
    }

    public void BindRefresh(Func<Task> refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        if (_refresh is not null)
        {
            throw new InvalidOperationException("Provider status refresh is already bound.");
        }

        _refresh = refresh;
    }

    public void UnbindRefresh() => _refresh = null;

    public void FocusProvider(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (AdditionalProviders.Any(provider => string.Equals(
            provider.ProviderId,
            providerId,
            StringComparison.Ordinal)))
        {
            IsAdditionalProvidersExpanded = true;
        }

        FocusedProviderId = null;
        FocusedProviderId = providerId;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        CheckHooks();
        await LoadIdentitiesAsync();
        if (Accounts.IsAvailable) await Accounts.DiscoverCommand.ExecuteAsync(null);
        if (_refresh is not null) await _refresh();
    }

    /// <summary>Shows Fix issues for anomalies it can act on. Background collection decides whether hooks count.</summary>
    public void BindFixes(GeneralOptionsViewModel general, ProviderHookRepair hooks)
    {
        _general = general ?? throw new ArgumentNullException(nameof(general));
        _hooks = hooks ?? throw new ArgumentNullException(nameof(hooks));
        general.BackgroundCollectionChanged += (_, _) => CheckHooks();
        CheckHooks();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFixIssues))]
    public partial bool HasIssues { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFixIssues))]
    [NotifyCanExecuteChangedFor(nameof(FixIssuesCommand))]
    public partial bool IsFixing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFixStatus))]
    public partial string FixStatus { get; private set; } = string.Empty;

    public bool ShowFixIssues => HasIssues || IsFixing;

    public bool HasFixStatus => FixStatus.Length > 0;

    private string[] IncompleteProviders => Providers
        .Where(row => row.StatusKind is ProviderStatusKind.Partial or ProviderStatusKind.Blocked || row.IsLastReliable)
        .Select(row => row.Name)
        .ToArray();

    private void UpdateIssues() => HasIssues = _general is not null
        && (IncompleteProviders.Length > 0 || (_general.IsBackgroundCollectionEnabled && _missingHooks.Count > 0));

    private void CheckHooks()
    {
        if (_hooks is null) return;
        try { _missingHooks = _hooks.FindMissing(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        { _missingHooks = []; }
        UpdateIssues();
    }

    /// <summary>
    /// Repairs hooks, recovers missing Claude history, then refreshes through the dashboard path,
    /// and ends with one line: what was fixed and what still needs the user. Nothing it calls may
    /// throw to the dispatcher.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFixIssues))]
    private async Task FixIssuesAsync()
    {
        if (_general is not { } general || _hooks is not { } hooks) return;
        IsFixing = true;
        var done = new List<string>();
        var needsYou = new List<string>();
        try
        {
            CheckHooks();
            if (_missingHooks.Count > 0 && !general.IsBackgroundCollectionEnabled)
            {
                needsYou.Add(_getString("ProviderFixHooksOff"));
            }
            else if (_missingHooks.Count > 0)
            {
                IReadOnlyList<string> missing = _missingHooks;
                FixStatus = _getString("ProviderFixHooksRunning");
                await Task.Run(() => hooks.Install(missing));
                CheckHooks();
                if (missing.Except(_missingHooks).ToArray() is { Length: > 0 } installed)
                    done.Add(Format("ProviderFixHooksFormat", ProviderNames(installed)));
                if (_missingHooks.Count > 0)
                    needsYou.Add(Format("ProviderFixHooksFailedFormat", ProviderNames(_missingHooks)));
            }

            // The preview reads all Claude history, so it runs only here, and recovery only when it finds records to add.
            if (general.CanRecoverClaudeHistory)
            {
                FixStatus = _getString("ProviderFixHistoryChecking");
                ClaudeRecoveryResult? preview = await general.RunClaudeRecoveryAsync(dryRun: true);
                ClaudeRecoveryResult? recovery = null;
                if (preview is { Completed: true, Added: > 0 })
                {
                    FixStatus = _getString("ProviderFixHistoryRunning");
                    recovery = await general.RunClaudeRecoveryAsync(dryRun: false);
                }

                if (recovery is { Completed: true, Added: > 0 })
                {
                    done.Add(Format("ProviderFixHistoryFormat", recovery.Added));
                }
                else if (preview is not { Completed: true } || (preview.Added > 0 && recovery is not { Completed: true }))
                {
                    needsYou.Add(_getString("ProviderFixHistoryIncomplete"));
                }
            }

            string[] incomplete = IncompleteProviders;
            if (_refresh is not null)
            {
                FixStatus = _getString("ProviderFixRefreshing");
                await _refresh();
                string[] still = IncompleteProviders;
                if (incomplete.Except(still).ToArray() is { Length: > 0 } refreshed)
                    done.Add(Format("ProviderFixRefreshedFormat", string.Join(", ", refreshed)));
                if (still.Length > 0)
                    needsYou.Add(Format("ProviderFixStillFormat", string.Join(", ", still)));
            }

            if (needsYou.Count > 0)
                done.Add(Format("ProviderFixNeedsYouFormat", string.Join("; ", needsYou)));
            FixStatus = done.Count > 0 ? string.Join(" ", done) : _getString("ProviderFixNothing");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            FixStatus = Format("ProviderFixFailedFormat", exception.Message);
        }
        finally
        {
            IsFixing = false;
            UpdateIssues();
        }
    }

    private bool CanFixIssues() => !IsFixing;

    private string ProviderNames(IEnumerable<string> providerIds) =>
        string.Join(", ", providerIds.Select(id => ProviderDisplayName.Resolve(id, _getString)));

    private string Format(string key, object value) =>
        string.Format(CultureInfo.CurrentCulture, _getString(key), value);

    partial void OnAdditionalProvidersChanged(IReadOnlyList<ProviderStatusRow> value)
    {
        if (value.Count == 0)
        {
            IsAdditionalProvidersExpanded = false;
        }

        OnPropertyChanged(nameof(HasAdditionalProviders));
        OnPropertyChanged(nameof(AdditionalProvidersToggleLabel));
    }

    partial void OnIsAdditionalProvidersExpandedChanged(bool value) =>
        NotifyAdditionalProvidersExpansionChanged();

    private void NotifyAdditionalProvidersExpansionChanged()
    {
        OnPropertyChanged(nameof(AdditionalProvidersToggleLabel));
        OnPropertyChanged(nameof(AdditionalProvidersToggleGlyph));
    }

    private ProviderStatusRow CreateCodex(
        ProviderOutcome? outcome,
        bool hasPublishedDashboard,
        SampleDataState dataState) =>
        new(
            "codex",
            _getString("LocalUsageAgentCodex"),
            outcome is ProviderOutcome.NotConfigured
                ? _getString("ProviderStatusRootMissing")
                : outcome is null && !hasPublishedDashboard
                    ? _getString("ProviderStatusRootPending")
                    : _getString("ProviderStatusRootDetected"),
            _getString(outcome switch
            {
                ProviderOutcome.NotConfigured => "ProviderStatusRecoveryOpenTool",
                ProviderOutcome.UnsupportedAccount or ProviderOutcome.PolicyBlocked =>
                    "ProviderStatusRecoveryUnavailable",
                ProviderOutcome.ContractFailure => "ProviderStatusRecoveryUpdate",
                ProviderOutcome.Throttled or ProviderOutcome.TransientFailure =>
                    "ProviderStatusRecoveryRetry",
                _ => "ProviderStatusRecoveryRefresh",
            }),
            [
                new(
                    _getString("ProviderStatusQuota"),
                    GetQuotaStatus(outcome, dataState),
                    "ProviderStatus.codex.Quota"),
                new(
                    _getString("ProviderStatusUsage"),
                    _getString("ProviderStatusUnavailable"),
                    "ProviderStatus.codex.Usage"),
                new(
                    _getString("ProviderStatusSpend"),
                    _getString("ProviderStatusUnavailable"),
                    "ProviderStatus.codex.Spend"),
                new(
                    _getString("ProviderStatusCoverage"),
                    _getString("CodexUsageMissing"),
                    "ProviderStatus.codex.Coverage"),
            ],
            "ProviderStatus.codex")
        {
            StatusKind = GetCodexStatusKind(outcome, hasPublishedDashboard, dataState),
            CompactState = GetCompactState(
                GetCodexStatusKind(outcome, hasPublishedDashboard, dataState)),
        };

    /// <summary>
    /// Claude's account quota refresh is separate from its local token log scan.
    /// </summary>
    private ProviderStatusRow WithClaudeQuota(ProviderStatusRow row)
    {
        string quota = _claudeOutcome is not null
            ? GetQuotaStatus(_claudeOutcome, _dataState)
            : _claudeQuota is null
            ? _getString("ProviderStatusClaudeQuotaSetup")
            : _getString("ProviderStatusAvailable");
        return row with
        {
            Capabilities = row.Capabilities
                .Select(capability => string.Equals(
                    capability.AutomationId,
                    "ProviderStatus.claude.Quota",
                    StringComparison.Ordinal)
                    ? capability with { Value = quota }
                    : capability)
                .ToArray(),
        };
    }

    private static ProviderStatusRow WithQuota(ProviderStatusRow row, string value) => row with
    {
        Capabilities = row.Capabilities.Select(capability => capability.AutomationId == $"ProviderStatus.{row.ProviderId}.Quota"
            ? capability with { Value = value }
            : capability).ToArray(),
    };

    /// <summary>A quota read through the provider's CLI or sign-in: why it failed, else whether a reading exists.</summary>
    private string? CliQuotaStatus(ProviderQuotaState quota) => quota.Outcome switch
    {
        null or ProviderOutcome.Success or ProviderOutcome.PartialSuccess => quota.Snapshot is null
            ? null
            : _getString("ProviderStatusAvailable"),
        { } outcome => GetQuotaStatus(outcome, _dataState),
    };

    private string GetQuotaStatus(ProviderOutcome? outcome, SampleDataState dataState) =>
        outcome switch
        {
            ProviderOutcome.NotConfigured => _getString("ProviderStatusNotConfigured"),
            ProviderOutcome.UnsupportedAccount => _getString("ProviderStatusUnsupported"),
            ProviderOutcome.PolicyBlocked => _getString("ProviderStatusBlocked"),
            ProviderOutcome.ContractFailure => _getString("ProviderStatusContractChanged"),
            ProviderOutcome.Throttled or ProviderOutcome.TransientFailure =>
                _getString("ProviderStatusPartial"),
            _ => dataState switch
            {
                SampleDataState.Partial => _getString("ProviderStatusPartial"),
                SampleDataState.Fresh or SampleDataState.CacheRefreshing
                    or SampleDataState.StaleCacheRefreshing or SampleDataState.Stale
                    or SampleDataState.NotSaved => _getString("ProviderStatusAvailable"),
                _ => _getString("ProviderStatusUnavailable"),
            },
        };

    private static ProviderStatusKind GetCodexStatusKind(
        ProviderOutcome? outcome,
        bool hasPublishedDashboard,
        SampleDataState dataState) =>
        outcome switch
        {
            ProviderOutcome.NotConfigured => ProviderStatusKind.Missing,
            ProviderOutcome.UnsupportedAccount or ProviderOutcome.PolicyBlocked =>
                ProviderStatusKind.Blocked,
            ProviderOutcome.ContractFailure or ProviderOutcome.Throttled
                or ProviderOutcome.TransientFailure => ProviderStatusKind.Partial,
            null when !hasPublishedDashboard => ProviderStatusKind.Pending,
            _ when dataState == SampleDataState.Partial => ProviderStatusKind.Partial,
            _ => ProviderStatusKind.Available,
        };

    private string GetCompactState(ProviderStatusKind kind) =>
        _getString(ProviderStatusPolicy.CompactStateKey(kind));

    private static ProviderStatusRow MergeCodex(
        ProviderStatusRow quotaStatus,
        ProviderStatusRow localStatus)
    {
        ProviderCapabilityRow quota = quotaStatus.Capabilities.Single(capability =>
            string.Equals(
                capability.AutomationId,
                "ProviderStatus.codex.Quota",
                StringComparison.Ordinal));
        ProviderCapabilityRow[] localCapabilities = localStatus.Capabilities
            .Where(capability => !string.Equals(
                capability.AutomationId,
                "ProviderStatus.codex.Quota",
                StringComparison.Ordinal))
            .ToArray();
        return quotaStatus with
        {
            RootState = localStatus.RootState,
            RecoveryText = localStatus.RecoveryText,
            Capabilities = new[] { quota }.Concat(localCapabilities).ToArray(),
            StatusKind = localStatus.StatusKind,
            CompactState = localStatus.CompactState,
            IsLastReliable = localStatus.IsLastReliable,
        };
    }
}

/// <summary>
/// The refresh-hook check and repair the app binds: the IDs of detected providers whose hook is
/// missing or unreadable, and the installer that writes the hooks of the given IDs.
/// </summary>
public sealed record ProviderHookRepair(Func<IReadOnlyList<string>> FindMissing, Action<IReadOnlyList<string>> Install);
