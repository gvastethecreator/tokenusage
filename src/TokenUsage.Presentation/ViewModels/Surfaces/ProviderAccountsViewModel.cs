using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Providers;

namespace TokenUsage.App.ViewModels.Surfaces;

/// <summary>
/// Lists the claude-swap and code-swap accounts under their providers. Every readable account is shown
/// until the user clears it; each change is saved at once.
/// </summary>
public sealed partial class ProviderAccountsViewModel(
    IProviderAccountService? service, Func<string, string> text, Func<Task>? refresh) : ObservableObject
{
    private bool _savePending;

    public bool IsAvailable => service is not null;
    [ObservableProperty] public partial IReadOnlyList<ProviderAccountChoice> Choices { get; private set; } = [];
    /// <summary>Empty unless discovery or saving failed.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasStatusText))]
    public partial string StatusText { get; private set; } = "";
    public bool HasStatusText => StatusText.Length > 0;
    [ObservableProperty] public partial bool IsBusy { get; private set; }
    [ObservableProperty] public partial bool HasLoaded { get; private set; }

    public IReadOnlyList<ProviderAccountChoice> For(string providerId) =>
        Choices.Where(choice => choice.ProviderId == providerId).ToArray();

    /// <summary>Lists each account's quota bars from the latest reading, so a bar can be hidden on its own.</summary>
    public void SetWindows(IReadOnlyList<AccountQuota> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (Choices.Count == 0) return;
        foreach (ProviderAccountChoice choice in Choices)
        {
            choice.SetWindows(accounts.FirstOrDefault(account => account.Key == choice.Key)?.WindowChoices ?? []);
        }
    }

    [RelayCommand]
    private async Task DiscoverAsync(CancellationToken token)
    {
        if (service is null || IsBusy) return;
        IsBusy = true;
        try
        {
            IReadOnlyList<ProviderAccountInfo> accounts = await service.DiscoverAsync(token);
            Choices = accounts.Select(account => new ProviderAccountChoice(account, text, OnChoiceChanged)).ToArray();
            StatusText = service.DiscoveryUnavailable ? text("CodexAccountsDiscoveryFailed") : "";
            HasLoaded = true;
        }
        catch (OperationCanceledException) { StatusText = text("CodexAccountsUpdateInterrupted"); }
        catch (Exception exception) when (IsExpectedFailure(exception)) { StatusText = text("CodexAccountsDiscoveryFailed"); }
        finally { IsBusy = false; }
    }

    private void OnChoiceChanged(ProviderAccountChoice choice) => _ = SaveAsync();

    private async Task SaveAsync()
    {
        if (service is null || !HasLoaded) return;
        if (IsBusy) { _savePending = true; return; }
        IsBusy = true;
        try
        {
            do
            {
                _savePending = false;
                var hiddenWindows = Choices.ToDictionary(
                    choice => choice.Key,
                    choice => (IReadOnlyCollection<string>)choice.HiddenWindowIds,
                    StringComparer.Ordinal);
                await service.SaveSelectionAsync(
                    Choices.Where(choice => choice.IsSelected).Select(choice => choice.Key).ToArray(),
                    hiddenWindows);
            }
            while (_savePending);
            StatusText = "";
            if (refresh is not null) await refresh();
        }
        catch (OperationCanceledException) { StatusText = text("CodexAccountsUpdateInterrupted"); }
        catch (Exception exception) when (IsExpectedFailure(exception)) { StatusText = text("CodexAccountsSaveFailed"); }
        finally { IsBusy = false; }
    }

    private static bool IsExpectedFailure(Exception exception) => exception is IOException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException or TimeoutException;
}
