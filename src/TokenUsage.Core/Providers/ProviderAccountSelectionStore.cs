using System.Text.Json;
using TokenUsage.Core.Storage;

namespace TokenUsage.Core.Providers;

public sealed record ProviderAccountSelection(string AccountKey, int Number, string? Alias);

/// <summary>Accounts the user hid, and the quota bars hidden on accounts that stay visible.</summary>
public sealed record ProviderAccountPreferences(
    IReadOnlyList<ProviderAccountSelection> HiddenAccounts,
    IReadOnlyDictionary<string, IReadOnlyList<string>> HiddenWindows);

/// <summary>
/// The switcher accounts the user hid, and the quota bars hidden inside accounts that stay
/// visible. Every other readable account is shown, so new profiles appear without a manual step.
/// Only opaque identities, window ids, and user-facing labels belong in this document.
/// </summary>
public sealed class ProviderAccountSelectionStore
{
    private const int MaximumBytes = 64 * 1024;
    private readonly ProviderId _provider;
    private readonly VersionedDocumentFile _document;

    public ProviderAccountSelectionStore(string localState, ProviderId provider, TimeProvider? clock = null)
    {
        _provider = provider;
        Root = Path.Combine(Path.GetFullPath(localState), "accounts", provider.Value);
        _document = new VersionedDocumentFile(Path.Combine(Root, "hidden.v1.json"),
            "TokenUsage.HiddenAccounts", clock ?? TimeProvider.System);
    }

    public string Root { get; }

    // Once this namespace exists, missing settings must never reactivate the legacy writer.
    public bool WasActivated
    {
        get
        {
            try { _ = File.GetAttributes(Root); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or System.Security.SecurityException) { return true; }
        }
    }

    public string AccountDirectory(string key) => Path.Combine(Root, new ProviderInstanceKey(_provider, key).AccountKey!);

    public Task<ProviderAccountPreferences> LoadAsync(CancellationToken token = default) =>
        _document.RunLockedAsync(LoadCore, token);

    public Task<IReadOnlyList<ProviderAccountSelection>> LoadHiddenAsync(CancellationToken token = default) =>
        _document.RunLockedAsync(() => LoadCore().HiddenAccounts, token);

    public Task SaveHiddenAsync(IReadOnlyList<ProviderAccountSelection> selection, CancellationToken token = default) =>
        _document.RunLockedAsync(() =>
        {
            ProviderAccountPreferences existing = LoadCore(); // An unreadable document cannot be overwritten.
            Write(selection, existing.HiddenWindows);
            return true;
        }, token);

    public Task SaveAsync(IReadOnlyList<ProviderAccountSelection> hidden,
        IReadOnlyDictionary<string, IReadOnlyList<string>> hiddenWindows, CancellationToken token = default) =>
        _document.RunLockedAsync(() =>
        {
            _ = LoadCore();
            Write(hidden, hiddenWindows);
            return true;
        }, token);

    private void Write(IReadOnlyList<ProviderAccountSelection> hidden,
        IReadOnlyDictionary<string, IReadOnlyList<string>> hiddenWindows)
    {
        Validate(hidden);
        ValidateWindows(hiddenWindows);
        _document.WriteAtomically(JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            providerId = _provider.Value,
            accounts = hidden.Select(item => new { accountKey = item.AccountKey, number = item.Number, alias = item.Alias }),
            windowHides = hiddenWindows
                .OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => new { accountKey = item.Key, windows = item.Value }),
        }), MaximumBytes);
    }

    private ProviderAccountPreferences LoadCore()
    {
        if (!_document.ExistsStrict) return new([], new Dictionary<string, IReadOnlyList<string>>());
        try
        {
            using JsonDocument document = JsonDocument.Parse(_document.ReadBoundedBytes(MaximumBytes),
                new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement root = document.RootElement;
            if (root.GetProperty("schemaVersion").GetInt32() != 1
                || root.GetProperty("providerId").GetString() != _provider.Value)
                throw new IOException("Account selection has an unsupported identity or version.");
            ProviderAccountSelection[] selection = root.GetProperty("accounts").EnumerateArray()
                .Select(item => new ProviderAccountSelection(item.GetProperty("accountKey").GetString()!,
                    item.GetProperty("number").GetInt32(), item.GetProperty("alias").GetString())).ToArray();
            var windows = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            if (root.TryGetProperty("windowHides", out JsonElement hides))
            {
                foreach (JsonElement item in hides.EnumerateArray())
                {
                    string key = item.GetProperty("accountKey").GetString()!;
                    string[] ids = item.GetProperty("windows").EnumerateArray()
                        .Select(window => window.GetString()!).ToArray();
                    windows.Add(key, ids);
                }
            }

            Validate(selection);
            ValidateWindows(windows);
            return new(selection, windows);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException
            or KeyNotFoundException or ArgumentException or VersionedDocumentFormatException)
        {
            throw new IOException("Account selection is unreadable; the original file was preserved.");
        }
    }

    private void Validate(IReadOnlyList<ProviderAccountSelection> selection)
    {
        if (selection.Count > 64 || selection.Select(item => item.AccountKey).Distinct(StringComparer.Ordinal).Count() != selection.Count)
            throw new ArgumentException("Account selection contains too many or duplicate accounts.");
        foreach (ProviderAccountSelection item in selection)
        {
            ArgumentException.ThrowIfNullOrEmpty(item.AccountKey);
            _ = new ProviderInstanceKey(_provider, item.AccountKey);
            if (item.Number < 1 || item.Alias is { Length: > 80 }
                || item.Alias?.Any(char.IsControl) is true)
                throw new ArgumentException("Account labels are invalid.");
        }
    }

    private void ValidateWindows(IReadOnlyDictionary<string, IReadOnlyList<string>> hiddenWindows)
    {
        ArgumentNullException.ThrowIfNull(hiddenWindows);
        if (hiddenWindows.Count > 64)
            throw new ArgumentException("Account selection hides bars on too many accounts.");
        foreach ((string key, IReadOnlyList<string> windows) in hiddenWindows)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            _ = new ProviderInstanceKey(_provider, key);
            if (windows is null || windows.Count > 24
                || windows.Distinct(StringComparer.Ordinal).Count() != windows.Count)
                throw new ArgumentException("Account selection hides too many or duplicate bars.");
            foreach (string window in windows)
            {
                if (string.IsNullOrWhiteSpace(window) || window.Length > 160 || window.Any(char.IsControl))
                    throw new ArgumentException("A hidden quota bar id is invalid.");
            }
        }
    }
}
