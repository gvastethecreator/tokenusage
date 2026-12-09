using System.ComponentModel;
using System.Diagnostics;

namespace TokenUsage.Providers;

/// <summary>
/// Runs a provider's own command line tool without a shell or input, with bounded output, and
/// kills it with its children on timeout. Provider quota readers share it.
/// </summary>
public static class CliCommand
{
    public const int DefaultMaximumOutputBytes = 64 * 1024;

    /// <summary>
    /// Set by the Windows host: held while a tool runs, so the tool, or an app it wakes, cannot
    /// pull the foreground away from TokenUsage.
    /// </summary>
    public static Func<IDisposable>? ForegroundGuard { get; set; }

    /// <summary>
    /// The tool's standard output after a zero exit code.
    /// </summary>
    /// <exception cref="TimeoutException">The tool did not finish within <paramref name="timeout"/>.</exception>
    /// <exception cref="IOException">The tool failed, exited with an error or wrote too much.</exception>
    public static async Task<byte[]> RunAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? environment = null,
        int maximumOutputBytes = DefaultMaximumOutputBytes)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        if (environment is not null)
        {
            foreach ((string key, string value) in environment) start.Environment[key] = value;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var process = new Process { StartInfo = start };
        using IDisposable? foreground = ForegroundGuard?.Invoke();
        bool started = false;
        try
        {
            try
            {
                if (!process.Start()) throw new IOException("The tool could not be started.");
            }
            catch (Win32Exception exception)
            {
                throw new IOException("The tool could not be started.", exception);
            }

            started = true;
            process.StandardInput.Close();
            Task<byte[]> output = ReadBoundedAsync(process.StandardOutput.BaseStream, maximumOutputBytes, limit.Token);
            Task<byte[]> errors = ReadBoundedAsync(process.StandardError.BaseStream, maximumOutputBytes, limit.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("The tool reported a failure.");
            return await output.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The tool did not answer in time.");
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

    /// <summary>
    /// The first <c>name.exe</c> on <c>PATH</c>, then the given install locations; null when none exists.
    /// </summary>
    public static string? Find(string fileName, params string?[] fallbacks)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        foreach (string folder in (path ?? string.Empty).Split(Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(folder, fileName);
                if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
            }
        }

        return fallbacks.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate));
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maximumBytes, CancellationToken cancellationToken)
    {
        using var result = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (result.Length + count > maximumBytes)
                throw new IOException("The tool's output exceeded its limit.");
            result.Write(buffer, 0, count);
        }

        return result.ToArray();
    }
}
