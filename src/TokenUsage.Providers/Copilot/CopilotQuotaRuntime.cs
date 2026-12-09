using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TokenUsage.Core.Providers;

namespace TokenUsage.Providers.Copilot;

/// <summary>
/// Reads the account's monthly Copilot quotas from GitHub's Copilot user endpoint, the one Copilot
/// editors read. The GitHub sign-in comes from the GitHub CLI (<c>gh auth token</c>) and stays in
/// memory for the request; TokenUsage never stores or copies it. A fresh cached reading is reused
/// until a forced refresh or the stale age.
/// </summary>
public sealed class CopilotQuotaRuntime : IProviderRuntime
{
    public const string PremiumMetricId = "quota.copilot.premium";
    public const string ChatMetricId = "quota.copilot.chat";
    public const string CompletionsMetricId = "quota.copilot.completions";
    public const string WindowMinutesSuffix = ".window-minutes";

    private const int MaximumResponseBytes = 256 * 1024;
    private static readonly Uri Endpoint = new("https://api.github.com/copilot_internal/user");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MinimumRequestInterval = TimeSpan.FromSeconds(30);
    private static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    }) { Timeout = RequestTimeout };
    private static readonly DataProvenance Provenance = new(SourceKind.PrivateRemoteApi,
        MeasurementKind.ProviderReported, "copilot-user-api/1");

    private static readonly (string Key, string MetricId)[] Pools =
    [
        ("premium_interactions", PremiumMetricId),
        ("chat", ChatMetricId),
        ("completions", CompletionsMetricId),
    ];

    private readonly Func<CancellationToken, Task<string?>> _readToken;
    private readonly HttpClient _client;
    private readonly string _timeZoneId;
    private DateTimeOffset _retryNotBeforeUtc;

    public CopilotQuotaRuntime(Func<CancellationToken, Task<string?>> readToken, string timeZoneId, HttpClient? client = null)
    {
        _readToken = readToken ?? throw new ArgumentNullException(nameof(readToken));
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZoneId);
        _timeZoneId = timeZoneId;
        _client = client ?? SharedClient;
    }

    public ProviderDescriptor Descriptor { get; } = new(new ProviderId("copilot"), "GitHub Copilot", isExperimental: true);

    /// <summary>
    /// The GitHub CLI's sign-in for github.com, or null when the CLI is missing or signed out.
    /// </summary>
    public static Func<CancellationToken, Task<string?>> GitHubCliToken(string? executable) => async cancellationToken =>
    {
        if (executable is null || !File.Exists(executable)) return null;
        try
        {
            byte[] output = await CliCommand.RunAsync(executable, ["auth", "token", "--hostname", "github.com"],
                TimeSpan.FromSeconds(10), cancellationToken, maximumOutputBytes: 4096).ConfigureAwait(false);
            string token = Encoding.UTF8.GetString(output).Trim();
            return token.Length is > 0 and <= 1024 && !token.Any(char.IsWhiteSpace) ? token : null;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or InvalidOperationException)
        {
            return null;
        }
    };

    /// <summary>The GitHub CLI on <c>PATH</c>, else its default machine-wide install.</summary>
    public static string? FindGitHubCli(string programFiles) =>
        CliCommand.Find("gh.exe", Path.Combine(programFiles, "GitHub CLI", "gh.exe"));

    public async Task<ProviderOutcome> RefreshAsync(RefreshContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = context.Clock.GetUtcNow().ToUniversalTime();
        if (!context.ForceRefresh && context.LastGood is { } cached && cached.TimeZoneId == _timeZoneId
            && cached.SourceObservedAtUtc <= now && !SnapshotFreshness.IsStale(cached, context.Clock, context.StaleAfter))
        {
            return new ProviderOutcome.Success(cached);
        }

        string? token = await _readToken(cancellationToken).ConfigureAwait(false);
        if (token is null)
            return new ProviderOutcome.NotConfigured("Sign in with the GitHub CLI (gh auth login) to read Copilot limits.");

        // A manual refresh bypasses freshness, not the endpoint's request budget.
        if (now < _retryNotBeforeUtc)
            return new ProviderOutcome.Throttled(_retryNotBeforeUtc, context.LastGood);
        _retryNotBeforeUtc = now + MinimumRequestInterval;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("token", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("TokenUsage", "1.0"));
            request.Headers.Add("X-GitHub-Api-Version", "2025-04-01");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using HttpResponseMessage response = await _client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return Failure("GitHub rejected the GitHub CLI sign-in. Run gh auth login, then refresh.", context.LastGood);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                return new ProviderOutcome.UnsupportedAccount("This GitHub account has no Copilot plan.");
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                DateTimeOffset retryAt = response.Headers.RetryAfter?.Date
                    ?? (response.Headers.RetryAfter?.Delta is { } delay ? now + delay : now.AddMinutes(5));
                if (retryAt > _retryNotBeforeUtc) _retryNotBeforeUtc = retryAt.ToUniversalTime();
                return new ProviderOutcome.Throttled(_retryNotBeforeUtc, context.LastGood);
            }

            if (!response.IsSuccessStatusCode)
                return Failure("GitHub could not report Copilot limits.", context.LastGood);

            await response.Content.LoadIntoBufferAsync(MaximumResponseBytes, timeout.Token).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(
                await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
            if (Map(document.RootElement) is not { } reading)
                return new ProviderOutcome.UnsupportedAccount("Copilot reported no limit for this plan.");

            return new ProviderOutcome.Success(new ProviderSnapshot(Descriptor.Id, Descriptor.DisplayName,
                reading.Plan, now, now, _timeZoneId, reading.Metrics, CoverageKind.Partial, 1));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (JsonException)
        {
            return new ProviderOutcome.ContractFailure(new ProviderError(ProviderErrorCode.ContractViolation,
                "GitHub returned an unreadable Copilot response."), context.LastGood);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            return Failure("GitHub could not report Copilot limits. The last reading is retained.", context.LastGood);
        }
    }

    /// <summary>
    /// Premium requests, chat and completions as monthly quotas. Unlimited and empty pools are left out.
    /// Free plans report what is left of the monthly totals instead of snapshots.
    /// </summary>
    internal static CopilotReading? Map(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return null;
        DateTimeOffset? reset = Reset(body, "quota_reset_date_utc") ?? Reset(body, "quota_reset_date")
            ?? Reset(body, "limited_user_reset_date");
        var used = new List<(string MetricId, decimal UsedPercent)>();
        if (body.TryGetProperty("quota_snapshots", out JsonElement snapshots) && snapshots.ValueKind == JsonValueKind.Object)
        {
            foreach ((string key, string metricId) in Pools)
            {
                if (snapshots.TryGetProperty(key, out JsonElement snapshot) && SnapshotUsedPercent(snapshot) is { } percent)
                    used.Add((metricId, percent));
            }
        }

        if (used.Count == 0
            && body.TryGetProperty("monthly_quotas", out JsonElement totals) && totals.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("limited_user_quotas", out JsonElement left) && left.ValueKind == JsonValueKind.Object)
        {
            foreach ((string key, string metricId) in Pools.Skip(1))
            {
                if (Number(totals, key) is { } total and > 0m && Number(left, key) is { } remaining)
                    used.Add((metricId, Math.Clamp((total - remaining) / total * 100m, 0m, 100m)));
            }
        }

        if (used.Count == 0) return null;
        decimal? minutes = reset is { } end ? (decimal)(end - end.AddMonths(-1)).TotalMinutes : null;
        var metrics = new List<MetricSnapshot>();
        foreach ((string metricId, decimal percent) in used)
        {
            metrics.Add(new ProgressMetricSnapshot(new MetricId(metricId), Math.Round(percent, 1), 100m, reset,
                Provenance, "%", ProgressResetCadence.Monthly));
            if (minutes is { } length)
                metrics.Add(new ScalarMetricSnapshot(new MetricId(metricId + WindowMinutesSuffix), length, "minutes", Provenance));
        }

        return new CopilotReading(Plan(body), metrics);
    }

    private static decimal? SnapshotUsedPercent(JsonElement snapshot)
    {
        if (snapshot.ValueKind != JsonValueKind.Object
            || (snapshot.TryGetProperty("unlimited", out JsonElement unlimited) && unlimited.ValueKind == JsonValueKind.True))
            return null;
        decimal? entitlement = Number(snapshot, "entitlement");
        decimal? remaining = Number(snapshot, "remaining");
        if (entitlement is -1m or 0m || remaining == -1m) return null;
        if (Number(snapshot, "percent_remaining") is { } left) return Math.Clamp(100m - left, 0m, 100m);
        return entitlement is > 0m && remaining is { } rest ? Math.Clamp(100m - (rest / entitlement.Value * 100m), 0m, 100m) : null;
    }

    /// <summary>The reset day (<c>2027-01-01</c>) or timestamp, in UTC.</summary>
    private static DateTimeOffset? Reset(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { Length: > 0 } text)
            return null;
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
            return new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at)
            ? at.ToUniversalTime()
            : null;
    }

    /// <summary><c>individual_pro</c> reads as "Individual Pro".</summary>
    private static string? Plan(JsonElement body)
    {
        if (!body.TryGetProperty("copilot_plan", out JsonElement value) || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { } plan || string.IsNullOrWhiteSpace(plan))
            return null;
        string label = string.Join(' ', plan.Split(['_', '-', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
        return label.Length is > 0 and <= 64 ? label : null;
    }

    private static decimal? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDecimal(out decimal number)
            ? number
            : null;

    private static ProviderOutcome.TransientFailure Failure(string message, ProviderSnapshot? lastGood) =>
        new(new ProviderError(ProviderErrorCode.TransientSourceFailure, message), lastGood);

    internal sealed record CopilotReading(string? Plan, IReadOnlyList<MetricSnapshot> Metrics);
}
