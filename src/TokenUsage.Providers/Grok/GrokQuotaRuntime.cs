using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using TokenUsage.Core.Providers;

namespace TokenUsage.Providers.Grok;

/// <summary>
/// Reads the plan's usage limit from the official <c>grok usage --json</c> command in the Grok
/// home's <c>bin</c> folder. The command needs Grok's background service and takes a few
/// seconds, so a fresh cached reading is reused until a forced refresh or the stale age.
/// It reads no Grok credential or log file.
/// </summary>
public sealed class GrokQuotaRuntime(string home, string timeZoneId, TimeSpan? timeout = null) : IProviderRuntime
{
    public const string IncludedMetricId = "grok-included-quota";
    public const string PayAsYouGoMetricId = "grok-pay-as-you-go";

    private const int MaximumOutputBytes = 64 * 1024;
    private static readonly DataProvenance Provenance = new(SourceKind.OfficialLocalApi,
        MeasurementKind.ProviderReported, "grok-usage-cli/1");

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(30);

    public ProviderDescriptor Descriptor { get; } = new(new ProviderId("grok"), "Grok Build", isExperimental: true);

    public static string ResolveHome(string? configured, string userHome) =>
        ToolHomePath.Resolve(configured, userHome, Path.Combine(userHome, ".grok"));

    public async Task<ProviderOutcome> RefreshAsync(RefreshContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = context.Clock.GetUtcNow().ToUniversalTime();
        if (!context.ForceRefresh && context.LastGood is { } cached && cached.TimeZoneId == timeZoneId
            && cached.SourceObservedAtUtc <= now && !SnapshotFreshness.IsStale(cached, context.Clock, context.StaleAfter))
        {
            return new ProviderOutcome.Success(cached);
        }

        string executable = Path.Combine(home, "bin", "grok.exe");
        if (!File.Exists(executable))
            return new ProviderOutcome.NotConfigured("Grok Build is not installed in its home folder.");

        byte[] output;
        try
        {
            output = await RunUsageAsync(executable, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            return Failure("Grok Build did not report usage in time.", context.LastGood);
        }
        catch (Exception exception) when (exception is IOException or Win32Exception or InvalidOperationException)
        {
            return Failure("Grok Build could not report usage.", context.LastGood);
        }

        if (Parse(output) is not { } reading)
            return Failure("Grok Build did not return a usable usage report.", context.LastGood);

        var metrics = new List<MetricSnapshot>
        {
            new ProgressMetricSnapshot(new MetricId(IncludedMetricId), reading.UsedPercent, 100m,
                reading.ResetsAt, Provenance, "%", reading.Cadence),
        };
        if (reading.PayAsYouGoCents is { } cents)
            metrics.Add(new ScalarMetricSnapshot(new MetricId(PayAsYouGoMetricId), cents / 100m, "USD", Provenance));

        return new ProviderOutcome.Success(new ProviderSnapshot(Descriptor.Id, Descriptor.DisplayName,
            planLabel: null, now, now, timeZoneId, metrics, CoverageKind.Partial, 1));
    }

    /// <summary>
    /// Runs the CLI without a shell or input, with bounded output, and kills it on timeout.
    /// </summary>
    private async Task<byte[]> RunUsageAsync(string executable, CancellationToken cancellationToken)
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
        start.ArgumentList.Add("usage");
        start.ArgumentList.Add("--json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        using var process = new Process { StartInfo = start };
        bool started = false;
        try
        {
            if (!process.Start()) throw new IOException("Grok Build could not be started.");
            started = true;
            process.StandardInput.Close();
            Task<byte[]> output = ReadBoundedAsync(process.StandardOutput.BaseStream, limit.Token);
            Task<byte[]> errors = ReadBoundedAsync(process.StandardError.BaseStream, limit.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("Grok Build reported a usage failure.");
            return await output.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Grok Build did not report usage in time.");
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

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var result = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (result.Length + count > MaximumOutputBytes)
                throw new IOException("Grok Build usage output exceeded its limit.");
            result.Write(buffer, 0, count);
        }

        return result.ToArray();
    }

    private static UsageReading? Parse(byte[] output)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(output);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("status", out JsonElement status) || !status.ValueEquals("ok")
                || !root.TryGetProperty("usedPercent", out JsonElement percent)
                || percent.ValueKind != JsonValueKind.Number || !percent.TryGetDecimal(out decimal used)
                || used is < 0m or > 100m
                || !TryTimestamp(root, "resetsAt", out DateTimeOffset reset)
                || !root.TryGetProperty("period", out JsonElement period) || period.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            ProgressResetCadence? cadence = period.GetString() switch
            {
                "weekly" => ProgressResetCadence.Weekly,
                "monthly" => ProgressResetCadence.Monthly,
                _ => null,
            };
            return cadence is { } cycle ? new UsageReading(reset, used, cycle, ReadPayAsYouGo(root)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static long? ReadPayAsYouGo(JsonElement root) =>
        root.TryGetProperty("payAsYouGo", out JsonElement payAsYouGo) && payAsYouGo.ValueKind == JsonValueKind.Object
        && payAsYouGo.TryGetProperty("usedCents", out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long cents) && cents >= 0
            ? cents
            : null;

    private static bool TryTimestamp(JsonElement parent, string name, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { Length: >= 20 } text
            || !(text.EndsWith('Z') || text[^6] is '+' or '-') || !value.TryGetDateTimeOffset(out timestamp))
            return false;

        timestamp = timestamp.ToUniversalTime();
        return true;
    }

    private static ProviderOutcome.TransientFailure Failure(string message, ProviderSnapshot? lastGood) =>
        new(new ProviderError(ProviderErrorCode.TransientSourceFailure, message), lastGood);

    private sealed record UsageReading(DateTimeOffset ResetsAt, decimal UsedPercent,
        ProgressResetCadence Cadence, long? PayAsYouGoCents);
}
