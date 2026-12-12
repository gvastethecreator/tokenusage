using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace TokenUsage.App.ViewModels.Surfaces;

/// <summary>One Claude history recovery or preview: the line it shows and the records it found to add.</summary>
public sealed record ClaudeRecoveryResult(string Status, int Added, bool Completed);

public sealed partial class GeneralOptionsViewModel
{
    private Func<bool, IProgress<string>, CancellationToken, Task<ClaudeRecoveryResult>>? _recoverClaudeHistory;
    private Func<Task>? _retryClaudeLimits;
    private Action? _openClaude;
    private CancellationTokenSource? _claudeRecoveryCancellation;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewClaudeRecoveryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecoverClaudeHistoryCommand))]
    public partial bool IsRecoveringClaudeHistory { get; private set; }

    [ObservableProperty]
    public partial string ClaudeRecoveryStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecoverClaudeHistoryCommand))]
    public partial bool HasClaudeRecoveryPreview { get; private set; }

    public bool CanRecoverClaudeHistory => _recoverClaudeHistory is not null && !IsRecoveringClaudeHistory;

    public void BindClaudeActions(Action open, Func<Task> retry,
        Func<bool, IProgress<string>, CancellationToken, Task<ClaudeRecoveryResult>> recover)
    {
        _openClaude = open;
        _retryClaudeLimits = retry;
        _recoverClaudeHistory = recover;
        PreviewClaudeRecoveryCommand.NotifyCanExecuteChanged();
        RecoverClaudeHistoryCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void OpenClaude()
    {
        try { _openClaude?.Invoke(); }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        { ClaudeLimitsStatus = _getString("ClaudeOpenFailed"); }
    }

    [RelayCommand(CanExecute = nameof(IsClaudeLimitsEnabled))]
    private async Task RetryClaudeLimitsAsync()
    {
        if (IsClaudeLimitsEnabled && _retryClaudeLimits is not null) await _retryClaudeLimits();
    }

    [RelayCommand(CanExecute = nameof(CanRecoverClaudeHistory))]
    private async Task PreviewClaudeRecoveryAsync() => await RunClaudeRecoveryAsync(true);

    [RelayCommand(CanExecute = nameof(HasClaudeRecoveryPreview))]
    private async Task RecoverClaudeHistoryAsync() => await RunClaudeRecoveryAsync(false);

    [RelayCommand]
    private void CancelClaudeRecovery() => _claudeRecoveryCancellation?.Cancel();

    /// <summary>
    /// Runs the recovery or its preview, as the Advanced options buttons do. Null when it could not
    /// start or did not finish; the status line then says why.
    /// </summary>
    public async Task<ClaudeRecoveryResult?> RunClaudeRecoveryAsync(bool dryRun)
    {
        if (_recoverClaudeHistory is null || IsRecoveringClaudeHistory || (!dryRun && !HasClaudeRecoveryPreview)) return null;
        HasClaudeRecoveryPreview = false;
        using var cancellation = new CancellationTokenSource();
        _claudeRecoveryCancellation = cancellation;
        IsRecoveringClaudeHistory = true;
        ClaudeRecoveryStatus = string.Empty;
        try
        {
            ClaudeRecoveryResult result = await _recoverClaudeHistory(dryRun,
                new Progress<string>(value =>
                {
                    if (ReferenceEquals(_claudeRecoveryCancellation, cancellation))
                        ClaudeRecoveryStatus = value;
                }), cancellation.Token);
            ClaudeRecoveryStatus = result.Status;
            HasClaudeRecoveryPreview = dryRun && result.Completed && result.Added > 0 && !cancellation.IsCancellationRequested;
            return result;
        }
        catch (OperationCanceledException) { ClaudeRecoveryStatus = _getString(dryRun ? "ClaudePreviewStopped" : "ClaudeRecoveryIncomplete"); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Text.Json.JsonException)
        { ClaudeRecoveryStatus = _getString(dryRun ? "ClaudePreviewStopped" : "ClaudeRecoveryFailed"); }
        finally
        {
            _claudeRecoveryCancellation = null;
            IsRecoveringClaudeHistory = false;
        }

        return null;
    }
}
