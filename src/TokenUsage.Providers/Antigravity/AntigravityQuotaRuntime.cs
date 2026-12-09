using System.Text;
using System.Text.Json;
using TokenUsage.Core.Providers;

namespace TokenUsage.Providers.Antigravity;

/// <summary>
/// Reads the plan's model-group limits from the official <c>agy usage --json</c> command
/// (Antigravity CLI 1.5.22 and later). The command prints the signed-in account's quota and
/// exits without starting a session or MCP servers. TokenUsage reads no Antigravity credential,
/// log or private endpoint. A fresh cached reading is reused until a forced refresh or the stale age.
/// </summary>
public sealed class AntigravityQuotaRuntime(string? executable, string timeZoneId, TimeSpan? timeout = null) : IProviderRuntime
{
    public const string MetricPrefix = "quota.antigravity.";
    public const string WindowMinutesSuffix = ".window-minutes";

    private static readonly DataProvenance Provenance = new(SourceKind.OfficialLocalApi,
        MeasurementKind.ProviderReported, "agy-usage-cli/1");
    // Keeps a refresh from updating the CLI in the background.
    private static readonly IReadOnlyDictionary<string, string> Environment =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true" };

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(30);

    public ProviderDescriptor Descriptor { get; } = new(new ProviderId("antigravity"), "Antigravity", isExperimental: true);

    /// <summary>The <c>agy</c> CLI on <c>PATH</c>, else its default per-user install.</summary>
    public static string? FindExecutable(string localAppData) =>
        CliCommand.Find("agy.exe", Path.Combine(localAppData, "agy", "bin", "agy.exe"));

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

        if (executable is null || !File.Exists(executable))
            return new ProviderOutcome.NotConfigured("The Antigravity CLI (agy) is not installed.");

        byte[] output;
        try
        {
            output = await CliCommand.RunAsync(executable, ["usage", "--json"], _timeout, cancellationToken, Environment)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            return Failure("The Antigravity CLI did not report usage in time.", context.LastGood);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            return Failure("The Antigravity CLI could not report usage. Run agy once to sign in, or update it to 1.5.22 or later.",
                context.LastGood);
        }

        IReadOnlyList<MetricSnapshot>? metrics = Parse(output);
        if (metrics is null)
            return Failure("The Antigravity CLI did not return a usable usage report.", context.LastGood);

        return new ProviderOutcome.Success(new ProviderSnapshot(Descriptor.Id, Descriptor.DisplayName,
            planLabel: null, now, now, timeZoneId, metrics, CoverageKind.Partial, 1));
    }

    /// <summary>
    /// One progress metric per bucket of <c>command.data.groups[].buckets[]</c>, with its window length.
    /// Null when the answer is not a successful usage report or holds no readable bucket.
    /// </summary>
    internal static IReadOnlyList<MetricSnapshot>? Parse(byte[] output)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(output);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || (root.TryGetProperty("status", out JsonElement status) && !status.ValueEquals("SUCCESS"))
                || !root.TryGetProperty("command", out JsonElement command) || command.ValueKind != JsonValueKind.Object
                || !command.TryGetProperty("name", out JsonElement name) || !name.ValueEquals("usage")
                || !command.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("groups", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var metrics = new List<MetricSnapshot>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object
                    || !group.TryGetProperty("buckets", out JsonElement buckets) || buckets.ValueKind != JsonValueKind.Array)
                    continue;
                string? groupName = Text(group, "name");
                foreach (JsonElement bucket in buckets.EnumerateArray())
                {
                    if (bucket.ValueKind != JsonValueKind.Object
                        || (bucket.TryGetProperty("disabled", out JsonElement disabled) && disabled.ValueKind == JsonValueKind.True)
                        || Text(bucket, "id") is not { } id
                        || Window(id, Text(bucket, "window")) is not { } window)
                        continue;
                    string family = Family(id, window.Suffix);
                    string metricId = $"{MetricPrefix}{family}.{window.Key}";
                    if (!seen.Add(metricId)) continue;
                    DateTimeOffset? reset = Reset(bucket);
                    if (UsedPercent(bucket, reset is not null) is not { } used) continue;
                    metrics.Add(new ProgressMetricSnapshot(new MetricId(metricId), used, 100m, reset, Provenance, "%",
                        window.Cadence, labelEvidence: new MetricLabelEvidence(Limit(id), Limit(family), Limit(groupName),
                            MetricLabelSource.Provider, MetricLabelConfidence.Exact)));
                    metrics.Add(new ScalarMetricSnapshot(new MetricId(metricId + WindowMinutesSuffix), window.Minutes,
                        "minutes", Provenance));
                }
            }

            return metrics.Count > 0 ? metrics : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Used percent of one bucket. Proto3 JSON omits a zero value, so an exhausted bucket can have
    /// no remaining fraction while it still names its reset time.
    /// </summary>
    private static decimal? UsedPercent(JsonElement bucket, bool hasReset)
    {
        if (Number(bucket, "remaining_fraction") is { } left) return Math.Round((1m - Math.Clamp(left, 0m, 1m)) * 100m, 1);
        if (Number(bucket, "used_fraction") is { } used) return Math.Round(Math.Clamp(used, 0m, 1m) * 100m, 1);
        if (Number(bucket, "remaining_percent") is { } leftPercent) return Math.Round(100m - Math.Clamp(leftPercent, 0m, 100m), 1);
        if (Number(bucket, "used_percent") is { } usedPercent) return Math.Round(Math.Clamp(usedPercent, 0m, 100m), 1);
        return hasReset ? 100m : null;
    }

    /// <summary>The bucket's reset; agy writes no time or the epoch for a window nothing has used yet.</summary>
    private static DateTimeOffset? Reset(JsonElement bucket) =>
        bucket.TryGetProperty("reset_time", out JsonElement value) && value.ValueKind == JsonValueKind.String
        && value.TryGetDateTimeOffset(out DateTimeOffset reset) && reset.ToUnixTimeSeconds() > 0
            ? reset.ToUniversalTime()
            : null;

    private static WindowShape? Window(string id, string? window)
    {
        string lower = id.ToLowerInvariant();
        if (window == "5h" || lower.EndsWith("-5h", StringComparison.Ordinal))
            return new("five-hour", "-5h", 300m, null);
        if (window == "weekly" || lower.EndsWith("-weekly", StringComparison.Ordinal))
            return new("weekly", "-weekly", 10080m, ProgressResetCadence.Weekly);
        if (lower.EndsWith("-7d", StringComparison.Ordinal))
            return new("weekly", "-7d", 10080m, ProgressResetCadence.Weekly);
        return null;
    }

    /// <summary>The bucket's model family (<c>gemini</c>, <c>3p</c>) as a stable ID part.</summary>
    private static string Family(string id, string suffix)
    {
        string family = id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? id[..^suffix.Length] : id;
        var builder = new StringBuilder(family.Length);
        foreach (char character in family.ToLowerInvariant())
            builder.Append(char.IsAsciiLetterOrDigit(character) ? character : '-');
        string stable = builder.ToString().Trim('-');
        return stable.Length is > 0 and <= 32 ? stable : "other";
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
        && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    private static decimal? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDecimal(out decimal number)
            ? number
            : null;

    private static string? Limit(string? text) =>
        text is null || text.Any(char.IsControl) ? null : text.Length <= 64 ? text : text[..64].TrimEnd();

    private static ProviderOutcome.TransientFailure Failure(string message, ProviderSnapshot? lastGood) =>
        new(new ProviderError(ProviderErrorCode.TransientSourceFailure, message), lastGood);

    private sealed record WindowShape(string Key, string Suffix, decimal Minutes, ProgressResetCadence? Cadence);
}
