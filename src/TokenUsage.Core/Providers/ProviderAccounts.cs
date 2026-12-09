namespace TokenUsage.Core.Providers;

public enum ProviderAccountStatus { Available, LoginRequired, IdentityChanged, Unavailable }

public sealed record ProviderAccountInfo(
    ProviderInstanceKey InstanceKey,
    int Number,
    string? Alias,
    bool IsActive,
    bool IsSelected,
    ProviderAccountStatus Status)
{
    public bool HasSavedQuota { get; init; }
    public bool CanReadQuota => Status == ProviderAccountStatus.Available || HasSavedQuota;
    /// <summary>Shown only in provider settings. It is not written to a snapshot, alert, or selection file.</summary>
    public string? Email { get; init; }
    /// <summary>Quota window ids the user hid while keeping the rest of this account.</summary>
    public IReadOnlyList<string> HiddenWindowIds { get; init; } = NoHiddenWindows;

    private static readonly IReadOnlyList<string> NoHiddenWindows = [];
}

/// <summary>Where a selected account keeps its own quota reset history.</summary>
public sealed record ProviderAccountHistory(ProviderAccountInfo Account, string HistoryPath);

public interface IProviderAccountService
{
    bool WasActivated { get; }
    bool IsActivated(string providerId);
    IReadOnlyList<ProviderAccountInfo> Accounts { get; }
    IReadOnlyList<ProviderAccountInfo> QuotaAccounts => Accounts.Where(account => account.IsSelected).ToArray();
    bool DiscoveryUnavailable { get; }
    Task<IReadOnlyList<ProviderAccountInfo>> DiscoverAsync(CancellationToken cancellationToken = default);
    Task SaveSelectionAsync(IReadOnlyCollection<string> accountKeys,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? hiddenWindows = null,
        CancellationToken cancellationToken = default);
    IReadOnlyList<ProviderAccountHistory> SelectedHistories();
}
