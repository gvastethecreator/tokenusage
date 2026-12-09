using System.Diagnostics;
using TokenUsage.Core.Alerts;
using TokenUsage.Core.Cache;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;
using TokenUsage.Platform.Windows.Credentials;
using TokenUsage.Runtime.Windows.Codex;

namespace TokenUsage.Runtime.Windows.Accounts;

/// <summary>
/// One profile listed by an account switcher (code-swap for Codex, claude-swap for Claude).
/// Sensitive discovery fields stay in memory and never reach a snapshot or diagnostic.
/// </summary>
internal abstract class SwapAccount
{
    public required ProviderInstanceKey InstanceKey { get; init; }
    public required int Number { get; init; }
    public string? Alias { get; init; }
    /// <summary>Kept in memory for the settings list. Discovery never writes it to disk.</summary>
    public string? Email { get; init; }
    public bool IsActive { get; init; }
    public ProviderAccountStatus Status { get; init; }
    public required string Fingerprint { get; init; }
    public virtual bool HasSavedQuota => false;
}

/// <summary>Reads one switcher's inventory and turns one of its profiles into a quota reading.</summary>
internal interface ISwapAccountSource
{
    ProviderId Provider { get; }

    string DisplayName { get; }

    bool IsInstalled { get; }
    bool UsesStandardCliReading => false;
    Task<bool> IsAllowedAsync(CancellationToken token) => Task.FromResult(true);

    Task<IReadOnlyList<SwapAccount>> ReadAsync(IOpaqueKeyDeriver keys, CancellationToken token);
    Task<IReadOnlyList<SwapAccount>> ReadAsync(IOpaqueKeyDeriver keys, bool forceRefresh, CancellationToken token) =>
        ReadAsync(keys, token);

    Task<ProviderOutcome> RefreshAsync(SwapAccount account, Func<CancellationToken, Task<IReadOnlyList<SwapAccount>>> reread,
        RefreshContext context, CancellationToken token);
}

/// <summary>
/// Lets the user select switcher profiles and registers one quota reading per selected profile.
/// Local tokens and costs keep their shared accounting; profiles add quota observations only.
/// </summary>
internal sealed class SwapAccountService
{
    private readonly ISwapAccountSource _source;
    private readonly ProviderAccountSelectionStore _selection;
    private readonly TimeProvider _clock;
    private readonly AlertSettingsStore _alertSettings;
    private readonly ProviderOperationGate _gate = new();
    private readonly Dictionary<(string AccountKey, bool RequireSelection), IProviderRuntime> _runtimes = [];
    private readonly Func<bool, IOpaqueKeyDeriver> _getKeys;
    private ProviderAccountInfo[] _accounts = [];
    private ProviderAccountInfo[] _quotaAccounts = [];

    public SwapAccountService(string localState, TimeProvider clock, ISwapAccountSource source)
    {
        _source = source;
        _clock = clock;
        _selection = new ProviderAccountSelectionStore(localState, source.Provider, clock);
        _alertSettings = new AlertSettingsStore(Path.Combine(localState, AlertSettingsStore.DefaultFileName), clock);
        _getKeys = activated => new WindowsAccountSecretStore(new WindowsCredentialVault()).GetDeriver(activated);
    }

    public ProviderId Provider => _source.Provider;
    public bool WasActivated => _selection.WasActivated;
    public bool DiscoveryUnavailable { get; private set; }
    public IReadOnlyList<ProviderAccountInfo> Accounts => _accounts;
    public IReadOnlyList<ProviderAccountInfo> QuotaAccounts => _quotaAccounts;

    public Task<IReadOnlyList<ProviderAccountInfo>> DiscoverAsync(CancellationToken cancellationToken = default) =>
        DiscoverCoreAsync(forceRefresh: true, cancellationToken);

    private async Task<IReadOnlyList<ProviderAccountInfo>> DiscoverCoreAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        ProviderAccountPreferences preferences = await _selection.LoadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IReadOnlyList<SwapAccount> discovered = await _source.ReadAsync(_getKeys(WasActivated), forceRefresh, cancellationToken).ConfigureAwait(false);
            _accounts = discovered.Select(account => new ProviderAccountInfo(account.InstanceKey,
                account.Number, account.Alias, account.IsActive,
                preferences.HiddenAccounts.All(item => item.AccountKey != account.InstanceKey.AccountKey), account.Status)
                {
                    HasSavedQuota = account.HasSavedQuota,
                    Email = account.Email,
                    HiddenWindowIds = preferences.HiddenWindows.TryGetValue(account.InstanceKey.AccountKey!, out IReadOnlyList<string>? hidden)
                        ? hidden : [],
                })
                .OrderBy(item => item.Number).ToArray();
            DiscoveryUnavailable = false;
        }
        catch (Exception exception) when (IsSourceFailure(exception))
        {
            _accounts = [];
            DiscoveryUnavailable = true;
        }
        return _accounts;
    }

    /// <summary>Shows <paramref name="accountKeys"/> and hides every other discovered account.</summary>
    public async Task SaveSelectionAsync(IReadOnlyCollection<string> accountKeys,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? hiddenWindows = null,
        CancellationToken cancellationToken = default)
    {
        await using IAsyncDisposable lease = await _gate.EnterAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ProviderAccountInfo> discovered = await DiscoverAsync(cancellationToken).ConfigureAwait(false);
        if (DiscoveryUnavailable || accountKeys.Any(key => discovered.All(item => item.InstanceKey.AccountKey != key)))
            throw new IOException("The account selection contains an unavailable or changed account.");
        ProviderAccountSelection[] hidden = discovered.Where(item => !accountKeys.Contains(item.InstanceKey.AccountKey!))
            .Select(item => new ProviderAccountSelection(item.InstanceKey.AccountKey!, item.Number, item.Alias)).ToArray();
        if (hiddenWindows is null)
            await _selection.SaveHiddenAsync(hidden, cancellationToken).ConfigureAwait(false);
        else
        {
            var owned = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach ((string key, IReadOnlyCollection<string> windows) in hiddenWindows)
            {
                if (discovered.Any(item => item.InstanceKey.AccountKey == key))
                    owned[key] = windows.ToArray();
            }

            await _selection.SaveAsync(hidden, owned, cancellationToken).ConfigureAwait(false);
        }

        _accounts = _accounts.Select(Apply).ToArray();
        // Quota rows are a separate copy. Leaving it stale put every bar back on the next refresh.
        _quotaAccounts = _quotaAccounts.Select(Apply).ToArray();

        ProviderAccountInfo Apply(ProviderAccountInfo item) => item with
        {
            IsSelected = accountKeys.Contains(item.InstanceKey.AccountKey!),
            HiddenWindowIds = hiddenWindows is null ? item.HiddenWindowIds
                : hiddenWindows.TryGetValue(item.InstanceKey.AccountKey!, out IReadOnlyCollection<string>? ids) ? ids.ToArray() : [],
        };
    }

    public async Task<IReadOnlyList<ProviderRefreshRegistration>> ResolveAsync(
        IReadOnlyList<ProviderRefreshRegistration> registrations, bool activeAccountOnly, bool forceRefresh, CancellationToken token)
    {
        _quotaAccounts = [];
        if (activeAccountOnly && (!WasActivated || _source.UsesStandardCliReading)) return registrations;
        try
        {
            if (!_source.IsInstalled || !await _source.IsAllowedAsync(token).ConfigureAwait(false)) return registrations;
            await DiscoverCoreAsync(forceRefresh, token).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsSourceFailure(exception))
        {
            DiscoveryUnavailable = true;
            return registrations;
        }
        bool requireSelection = !activeAccountOnly;
        _quotaAccounts = _accounts.Where(item => item.CanReadQuota && (requireSelection ? item.IsSelected : item.IsActive)).ToArray();
        if (_quotaAccounts.Length == 0) return registrations;

        var resolved = registrations.Where(item => item.InstanceKey.ProviderId != Provider).ToList();
        foreach (ProviderAccountInfo account in _quotaAccounts)
        {
            string key = account.InstanceKey.AccountKey!;
            string directory = _selection.AccountDirectory(key);
            var runtimeKey = (key, requireSelection);
            if (!_runtimes.TryGetValue(runtimeKey, out IProviderRuntime? runtime))
            {
                runtime = new ResilientProviderRuntime(new AccountRuntime(this, account.InstanceKey, requireSelection));
                _runtimes.Add(runtimeKey, runtime);
            }
            var history = new QuotaResetHistoryStore(Path.Combine(directory, QuotaResetHistoryStore.DefaultFileName),
                _clock, account.InstanceKey);
            resolved.Add(new ProviderRefreshRegistration(runtime,
                new SnapshotStore(Path.Combine(directory, SnapshotStore.DefaultFileName), _clock, account.InstanceKey),
                _gate, new AlertHost(new AlertDecisionStore(Path.Combine(directory, AlertDecisionStore.DefaultFileName),
                    _clock, account.InstanceKey), _alertSettings),
                async (snapshot, cancellation) =>
                {
                    try { await history.ObserveAsync(snapshot, cancellation).ConfigureAwait(false); }
                    catch (Microsoft.Data.Sqlite.SqliteException)
                    { throw new IOException("The account quota history could not be saved."); }
                }, account));
        }
        return resolved;
    }

    public IReadOnlyList<ProviderAccountHistory> SelectedHistories() => _quotaAccounts
        .Select(item => new ProviderAccountHistory(item, Path.Combine(
            _selection.AccountDirectory(item.InstanceKey.AccountKey!), QuotaResetHistoryStore.DefaultFileName))).ToArray();

    private Task<IReadOnlyList<SwapAccount>> ReadInventoryAsync(CancellationToken token) =>
        _source.ReadAsync(_getKeys(WasActivated), token);

    internal static bool IsSourceFailure(Exception exception) => exception is IOException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException or TimeoutException
        or System.Runtime.InteropServices.COMException or System.Security.SecurityException;

    private sealed class AccountRuntime(SwapAccountService service, ProviderInstanceKey identity, bool requireSelection) : IProviderRuntime
    {
        public ProviderDescriptor Descriptor { get; } = new(identity.ProviderId, service._source.DisplayName);

        public async Task<ProviderOutcome> RefreshAsync(RefreshContext context, CancellationToken cancellationToken)
        {
            try
            {
                if (requireSelection && (await service._selection.LoadHiddenAsync(cancellationToken).ConfigureAwait(false))
                    .Any(item => item.AccountKey == identity.AccountKey)) return Failure(context);
                IReadOnlyList<SwapAccount> before = await service.ReadInventoryAsync(cancellationToken).ConfigureAwait(false);
                SwapAccount? account = before.SingleOrDefault(item => item.InstanceKey == identity);
                if (account is null || (!requireSelection && !account.IsActive)
                    || (account.Status != ProviderAccountStatus.Available && !account.HasSavedQuota))
                    return Failure(context);
                ProviderOutcome outcome = await service._source.RefreshAsync(account, service.ReadInventoryAsync,
                    context, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return outcome is ProviderOutcome.Success success
                    ? new ProviderOutcome.Success(success.Snapshot.ForAccount(identity.AccountKey!))
                    : outcome;
            }
            catch (Exception exception) when (IsSourceFailure(exception)) { return Failure(context); }
        }

        private static ProviderOutcome.TransientFailure Failure(RefreshContext context) => new(
            new ProviderError(ProviderErrorCode.TransientSourceFailure,
                "The account is unavailable or its identity could not be verified."), context.LastGood);
    }
}

/// <summary>The Codex (code-swap) and Claude (claude-swap) account lists as one selection surface.</summary>
public sealed class ProviderAccountServices : IProviderAccountService
{
    private readonly SwapAccountService[] _services;

    internal ProviderAccountServices(params SwapAccountService[] services) => _services = services;

    public bool WasActivated => _services.Any(service => service.WasActivated);

    public bool IsActivated(string providerId) =>
        _services.Any(service => service.QuotaAccounts.Count > 0 && service.Provider.Value == providerId);

    public IReadOnlyList<ProviderAccountInfo> Accounts => _services.SelectMany(service => service.Accounts).ToArray();
    public IReadOnlyList<ProviderAccountInfo> QuotaAccounts => _services.SelectMany(service => service.QuotaAccounts).ToArray();

    public bool DiscoveryUnavailable => _services.All(service => service.DiscoveryUnavailable);

    public async Task<IReadOnlyList<ProviderAccountInfo>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        foreach (SwapAccountService service in _services)
            await service.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        return Accounts;
    }

    public async Task SaveSelectionAsync(IReadOnlyCollection<string> accountKeys,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? hiddenWindows = null,
        CancellationToken cancellationToken = default)
    {
        foreach (SwapAccountService service in _services)
        {
            if (service.Accounts.Count == 0) continue;
            string[] owned = accountKeys.Where(key => service.Accounts.Any(item => item.InstanceKey.AccountKey == key)).ToArray();
            await service.SaveSelectionAsync(owned, hiddenWindows, cancellationToken).ConfigureAwait(false);
        }
    }

    public IReadOnlyList<ProviderAccountHistory> SelectedHistories() =>
        _services.SelectMany(service => service.SelectedHistories()).ToArray();

    internal async Task<IReadOnlyList<ProviderRefreshRegistration>> ResolveAsync(
        IReadOnlyList<ProviderRefreshRegistration> registrations, bool activeAccountOnly, bool forceRefresh, CancellationToken token)
    {
        foreach (SwapAccountService service in _services)
            registrations = await service.ResolveAsync(registrations, activeAccountOnly, forceRefresh, token).ConfigureAwait(false);
        return registrations;
    }
}

/// <summary>Runs a switcher's <c>list --json</c> with a bounded output and timeout.</summary>
internal static class SwapCli
{
    internal const int MaximumOutputBytes = 1024 * 1024;

    public static string? FindExecutable(string fileName, params string[] fallbacks)
    {
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            string candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return fallbacks.FirstOrDefault(File.Exists);
    }

    public static async Task<byte[]> ListJsonAsync(string executable, string toolName, CancellationToken token)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        start.ArgumentList.Add("list");
        start.ArgumentList.Add("--json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var process = new Process { StartInfo = start };
        bool started = false;
        try
        {
            if (!process.Start()) throw new IOException($"{toolName} could not be started.");
            started = true;
            var budget = new System.Runtime.CompilerServices.StrongBox<int>();
            Task<byte[]> output = ReadBoundedAsync(process.StandardOutput.BaseStream, budget, toolName, timeout.Token);
            Task<byte[]> errors = ReadBoundedAsync(process.StandardError.BaseStream, budget, toolName, timeout.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException($"{toolName} discovery failed.");
            return await output.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException($"{toolName} discovery timed out.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new IOException($"{toolName} could not be started.");
        }
        finally
        {
            if (started && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await process.WaitForExitAsync(shutdown.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream,
        System.Runtime.CompilerServices.StrongBox<int> budget, string toolName, CancellationToken token)
    {
        using var result = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (Interlocked.Add(ref budget.Value, count) > MaximumOutputBytes)
                throw new IOException($"{toolName} output exceeded its limit.");
            result.Write(buffer, 0, count);
        }
        return result.ToArray();
    }
}
