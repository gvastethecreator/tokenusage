using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TokenUsage.Core.Providers;

namespace TokenUsage.App.ViewModels.Dashboard;

/// <summary>One quota bar the user can keep or hide on an account that stays visible.</summary>
public sealed record AccountWindowOption(string Id, string Title, bool IsShown);

/// <summary>
/// Shows the first character and, for an address, the domain. The rest stays masked until the user asks.
/// </summary>
public static class AccountEmailMask
{
    public static string Hide(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        int at = email.IndexOf('@');
        if (at < 0)
        {
            return string.Concat(email.AsSpan(0, 1), "****");
        }

        if (at == 0 || at >= email.Length - 1)
        {
            return "****";
        }

        return string.Concat(email.AsSpan(0, 1), "****", email.AsSpan(at));
    }
}

/// <summary>The address or login an account is signed in with: masked by default, shown on request.</summary>
public sealed partial class AccountIdentity : ObservableObject
{
    private readonly string _value;

    public AccountIdentity(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value.Trim();
        Masked = AccountEmailMask.Hide(_value);
    }

    public string Masked { get; }
    public string Text => IsRevealed ? _value : Masked;

    [ObservableProperty] public partial bool IsRevealed { get; set; }

    partial void OnIsRevealedChanged(bool value)
    {
        OnPropertyChanged(nameof(Text));
    }

    [RelayCommand]
    private void Toggle() => IsRevealed = !IsRevealed;

    public bool Matches(string value) => string.Equals(_value, value?.Trim(), StringComparison.Ordinal);
}

/// <summary>One switcher account under its provider in Settings; checking it shows its quotas.</summary>
public sealed partial class ProviderAccountChoice : ObservableObject
{
    private readonly Action<ProviderAccountChoice>? _changed;
    private readonly IReadOnlyList<string> _savedHiddenWindows;
    private bool _applyingWindows;

    public ProviderAccountChoice(ProviderAccountInfo account, Func<string, string> text,
        Action<ProviderAccountChoice>? changed = null)
    {
        Key = account.InstanceKey.AccountKey!;
        ProviderId = account.InstanceKey.ProviderId.Value;
        Number = account.Number;
        NumberText = account.Number.ToString(CultureInfo.CurrentCulture);
        IsActive = account.IsActive;
        ActiveText = account.IsActive ? text("CodexAccountActive") : "";
        Label = account.Alias
            ?? string.Format(CultureInfo.CurrentCulture, text("CodexAccountProfileFormat"), account.Number);
        VisibilityAutomationName = string.Format(CultureInfo.CurrentCulture, text("DashboardAccountVisibilityAutomationNameFormat"), Label);
        IsSelected = account.IsSelected;
        CanSelect = account.CanReadQuota || account.IsSelected;
        Status = text(account.Status switch
        {
            ProviderAccountStatus.Available => "CodexAccountAvailable",
            ProviderAccountStatus.LoginRequired when account.HasSavedQuota => "ClaudeAccountSavedQuota",
            ProviderAccountStatus.LoginRequired => "CodexAccountLoginRequired",
            ProviderAccountStatus.IdentityChanged => "CodexAccountIdentityChanged",
            _ => "CodexAccountUnavailable",
        });
        Identity = string.IsNullOrWhiteSpace(account.Email) ? null : new AccountIdentity(account.Email);
        _savedHiddenWindows = account.HiddenWindowIds;
        _changed = changed;
    }

    public string Key { get; }
    public string ProviderId { get; }
    public int Number { get; }
    public string NumberText { get; }
    public bool IsActive { get; }
    public string ActiveText { get; }
    public string Label { get; }
    public string Status { get; }
    public bool CanSelect { get; }
    /// <summary>The address the account is signed in with, masked until the user reveals it.</summary>
    public AccountIdentity? Identity { get; }
    public bool HasIdentity => Identity is not null;
    public string AutomationId => "ProviderAccountChoice." + Key;
    public string VisibilityAutomationId => "DashboardLayout.Account." + Key + ".Visibility";
    public string VisibilityAutomationName { get; }
    public bool ShowWindows => IsSelected && Windows.Count > 0;
    /// <summary>Dims an account the layout hides, in the provider list.</summary>
    public double ListOpacity => IsSelected ? 1 : 0.55;

    /// <summary>Bars to hide. Until a reading lists them, the ids last saved for this account are kept.</summary>
    public IReadOnlyList<string> HiddenWindowIds => HasWindowCatalog
        ? Windows.Where(window => !window.IsShown).Select(window => window.Id).ToArray()
        : _savedHiddenWindows;

    public bool HasWindowCatalog { get; private set; }

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AccountWindowToggle> Windows { get; private set; } = [];

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowWindows));
        OnPropertyChanged(nameof(ListOpacity));
        _changed?.Invoke(this);
    }

    /// <summary>Writes the visibility the user just set. The binding alone does not write a nested toggle.</summary>
    public void CommitSelected(bool selected)
    {
        if (CanSelect && IsSelected != selected) IsSelected = selected;
    }

    public void SetWindows(IReadOnlyList<AccountWindowOption> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        // A refresh with no reading must not drop bars the user already chose.
        if (windows.Count == 0)
        {
            return;
        }

        // The same bars keep the checks the user set. A stale reading must not turn a hidden bar back on.
        if (HasWindowCatalog && Windows.Count == windows.Count
            && Windows.Zip(windows).All(pair => pair.First.Id == pair.Second.Id && pair.First.Title == pair.Second.Title))
        {
            return;
        }

        var shown = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (AccountWindowToggle current in Windows)
            shown[current.Id] = current.IsShown;
        _applyingWindows = true;
        Windows = windows.Select(window => new AccountWindowToggle(Key,
            shown.TryGetValue(window.Id, out bool kept) ? window with { IsShown = kept } : window,
            OnWindowChanged)).ToArray();
        HasWindowCatalog = true;
        _applyingWindows = false;
        OnPropertyChanged(nameof(ShowWindows));
        OnPropertyChanged(nameof(HiddenWindowIds));
    }

    private void OnWindowChanged()
    {
        if (_applyingWindows) return;
        OnPropertyChanged(nameof(HiddenWindowIds));
        _changed?.Invoke(this);
    }
}

/// <summary>A checkbox for one quota bar under its account.</summary>
public sealed partial class AccountWindowToggle : ObservableObject
{
    private readonly Action _changed;

    public AccountWindowToggle(string accountKey, AccountWindowOption window, Action changed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountKey);
        ArgumentNullException.ThrowIfNull(window);
        Id = window.Id;
        Title = window.Title;
        AutomationId = "ProviderAccountWindow." + accountKey + "." + window.Id;
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        IsShown = window.IsShown;
    }

    public string Id { get; }
    public string Title { get; }
    public string AutomationId { get; }
    [ObservableProperty] public partial bool IsShown { get; set; }

    /// <summary>Writes the checkbox the user just set. The binding alone was leaving the saved list empty.</summary>
    public void CommitShown(bool shown)
    {
        if (IsShown != shown) IsShown = shown;
    }

    partial void OnIsShownChanged(bool value) => _changed();
}
