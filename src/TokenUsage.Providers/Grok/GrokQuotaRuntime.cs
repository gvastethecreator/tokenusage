using System.Buffers;
using System.Text.Json;
using TokenUsage.Core.Providers;

namespace TokenUsage.Providers.Grok;

public sealed class GrokQuotaRuntime(string home, string timeZoneId) : IProviderRuntime
{
    public const string IncludedMetricId = "grok-included-quota";
    public const string PrepaidMetricId = "grok-prepaid-credit";

    private const int TailBytes = 1024 * 1024;
    private const int MaximumRecordBytes = 128 * 1024;
    private static readonly DataProvenance Provenance = new(SourceKind.LocalLog,
        MeasurementKind.ProviderReported, "grok-billing-log/1");

    public ProviderDescriptor Descriptor { get; } = new(new ProviderId("grok"), "Grok Build", isExperimental: true);

    public static string ResolveHome(string? configured, string userHome) =>
        ToolHomePath.Resolve(configured, userHome, Path.Combine(userHome, ".grok"));

    public Task<ProviderOutcome> RefreshAsync(RefreshContext context, CancellationToken cancellationToken) =>
        Task.Run(() => Read(context, cancellationToken), cancellationToken);

    private ProviderOutcome Read(RefreshContext context, CancellationToken cancellationToken)
    {
        string logs = Path.Combine(home, "logs");
        string path = Path.Combine(logs, "unified.jsonl");
        try
        {
            if (IsLinked(home) || IsLinked(logs) || IsLinked(path))
                return new ProviderOutcome.NotConfigured("The Grok Build log is in a linked location.");

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long size = stream.Length;
            int length = (int)Math.Min(size, TailBytes);
            long offset = size - length;
            stream.Position = offset;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                int read = stream.ReadAtLeast(buffer.AsSpan(0, length), length, false);
                DateTimeOffset now = context.Clock.GetUtcNow().ToUniversalTime();
                BillingReading? latest = FindLatest(buffer.AsMemory(0, read), offset > 0, now, cancellationToken);
                if (latest is null)
                    return new ProviderOutcome.NotConfigured("No Grok Build quota reading was found in the recent log.");

                if (context.LastGood is { } cached && cached.TimeZoneId == timeZoneId
                    && cached.SourceObservedAtUtc >= latest.ObservedAt && cached.SourceObservedAtUtc <= now)
                {
                    return new ProviderOutcome.Success(cached);
                }

                var metrics = new List<MetricSnapshot>
                {
                    new ProgressMetricSnapshot(new MetricId(IncludedMetricId), latest.UsedPercent, 100m,
                        latest.ResetsAt, Provenance, "%", latest.Cadence),
                };
                if (latest.PrepaidCents is { } cents)
                    metrics.Add(new ScalarMetricSnapshot(new MetricId(PrepaidMetricId), cents / 100m, "USD", Provenance));

                return new ProviderOutcome.Success(new ProviderSnapshot(Descriptor.Id, Descriptor.DisplayName,
                    planLabel: null, now, latest.ObservedAt, timeZoneId, metrics, CoverageKind.Partial, 1));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new ProviderOutcome.NotConfigured("The Grok Build log is unavailable.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ProviderOutcome.TransientFailure(new ProviderError(ProviderErrorCode.TransientSourceFailure,
                "The Grok Build quota log could not be read."), lastGood: null);
        }
    }

    private static bool IsLinked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static BillingReading? FindLatest(ReadOnlyMemory<byte> bytes, bool startsMidFile,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        BillingReading? latest = null;
        int end = bytes.Span.IndexOf((byte)'\n');
        while (end >= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlyMemory<byte> line = bytes[..end];
            bytes = bytes[(end + 1)..];
            if (!startsMidFile && line.Length <= MaximumRecordBytes
                && line.Span.IndexOf("\"billing: fetched credits config\""u8) >= 0
                && Parse(line, now) is { } reading
                && (latest is null || reading.ObservedAt >= latest.ObservedAt))
            {
                latest = reading;
            }

            startsMidFile = false;
            end = bytes.Span.IndexOf((byte)'\n');
        }

        return latest;
    }

    private static BillingReading? Parse(ReadOnlyMemory<byte> line, DateTimeOffset now)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("msg", out JsonElement message)
                || message.ValueKind != JsonValueKind.String
                || !message.ValueEquals("billing: fetched credits config")
                || !TryTimestamp(root, "ts", out DateTimeOffset observed) || observed > now
                || !TryObject(root, "ctx", out JsonElement context)
                || !TryObject(context, "config", out JsonElement config)
                || !config.TryGetProperty("creditUsagePercent", out JsonElement percent)
                || percent.ValueKind != JsonValueKind.Number || !percent.TryGetDecimal(out decimal used)
                || used is < 0m or > 100m
                || !TryObject(config, "currentPeriod", out JsonElement period)
                || !TryTimestamp(period, "start", out DateTimeOffset start)
                || !TryTimestamp(period, "end", out DateTimeOffset reset)
                || observed < start || observed >= reset
                || !period.TryGetProperty("type", out JsonElement kind) || kind.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            ProgressResetCadence? cadence = kind.GetString() switch
            {
                "USAGE_PERIOD_TYPE_WEEKLY" => ProgressResetCadence.Weekly,
                "USAGE_PERIOD_TYPE_MONTHLY" => ProgressResetCadence.Monthly,
                _ => null,
            };
            return cadence is { } cycle
                ? new BillingReading(observed, reset, used, cycle, ReadPrepaid(config))
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static long? ReadPrepaid(JsonElement config)
    {
        if (!TryObject(config, "prepaidBalance", out JsonElement balance)) return null;
        if (!balance.EnumerateObject().MoveNext()) return 0; // A zero-valued protobuf cents message is empty.
        return balance.TryGetProperty("val", out JsonElement value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long cents) && cents >= 0 ? cents : null;
    }

    private static bool TryObject(JsonElement parent, string name, out JsonElement value) =>
        parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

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

    private sealed record BillingReading(DateTimeOffset ObservedAt, DateTimeOffset ResetsAt, decimal UsedPercent,
        ProgressResetCadence Cadence, long? PrepaidCents);
}
