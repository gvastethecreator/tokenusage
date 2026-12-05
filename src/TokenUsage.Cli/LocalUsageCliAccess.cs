using TokenUsage.Core.Usage;
using TokenUsage.Runtime.Windows.Providers;

namespace TokenUsage.Cli;

public static class LocalUsageCliAccess
{
    // A running app answers within milliseconds; past this the hook refreshes on its own.
    private static readonly TimeSpan HandOffTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The hook's refresh. A running app takes the request and refreshes with its warm state;
    /// without one, or when it does not answer in time, this process refreshes as before.
    /// </summary>
    public static async Task<bool> RequestRefreshAsync(string dataDirectory, TimeProvider clock,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (await LocalUsageRefreshGate.TryHandOffAsync(
                DatabasePath(Path.GetFullPath(dataDirectory)), HandOffTimeout, cancellationToken)
            .ConfigureAwait(false))
        {
            return true;
        }

        return await CreateRefresh(dataDirectory, clock).TryRefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    public static Task<LocalUsageRefreshResult> RefreshAsync(
        string dataDirectory,
        TimeProvider clock,
        CancellationToken cancellationToken = default) =>
        CreateRefresh(dataDirectory, clock).RefreshAsync(cancellationToken);

    private static LocalUsageRefresh CreateRefresh(string dataDirectory, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(clock);
        string fullDataDirectory = Path.GetFullPath(dataDirectory);
        WindowsProviderComposition composition = WindowsProviderCatalog.CreateComposition(
            fullDataDirectory,
            clock);
        return new LocalUsageRefresh(
            DatabasePath(fullDataDirectory),
            composition.LocalUsageSources,
            clock);
    }

    private static string DatabasePath(string fullDataDirectory) =>
        Path.Combine(fullDataDirectory, "scanner", "usage.v1.db");
}
