using System.Text.Json;
using System.Text.Json.Serialization;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.LocalScan;

namespace TokenUsage.Providers.Devin;

/// <summary>One finished Devin request: a model name, timestamps and counters, without message content.</summary>
internal sealed record DevinRequest(
    string Model,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset? StartedAtUtc,
    TokenBreakdown Tokens,
    bool HasCacheRead,
    bool HasCacheWrite);

internal sealed class DevinCheckpointState : IAdmittedCheckpointState
{
    public string Parser { get; set; } = DevinUsageEventSource.ParserVersion;

    /// <summary>Identifies the database file that the row IDs belong to.</summary>
    public long DatabaseCreatedTicks { get; set; }

    public long LastRowId { get; set; }

    public HashSet<long> UnfinishedRows { get; set; } = [];

    public HashSet<long> UnreadableRows { get; set; } = [];

    public string? Progress { get; set; }

    [JsonIgnore] public string? PreviousProgress { get; private set; }

    [JsonIgnore] public Dictionary<string, DevinRequest> Requests { get; set; } = new(StringComparer.Ordinal);

    [JsonIgnore] public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);

    /// <summary>The stored requests belong to an earlier scan and are replaced on the next write.</summary>
    [JsonIgnore] public bool ReplacesStored { get; set; }

    public void BeginRead()
    {
        PreviousProgress = Progress;
        Changed.Clear();
    }

    public void Restart()
    {
        LastRowId = 0;
        UnfinishedRows.Clear();
        UnreadableRows.Clear();
        Requests.Clear();
        Changed.Clear();
        Progress = null;
        PreviousProgress = null;
        ReplacesStored = true;
    }

    public DevinCheckpointState Clone() => new()
    {
        Parser = Parser,
        DatabaseCreatedTicks = DatabaseCreatedTicks,
        LastRowId = LastRowId,
        UnfinishedRows = [.. UnfinishedRows],
        UnreadableRows = [.. UnreadableRows],
        Progress = Progress,
        Requests = new(Requests, StringComparer.Ordinal),
    };
}

internal sealed class DevinUsageCheckpointStore(string? path)
    : AdmittedCheckpointStore<DevinCheckpointState>(path is null ? null : new(path, "TokenUsage.DevinUsageCheckpoint",
        TimeProvider.System, "Timed out while waiting for the Devin usage checkpoint lock."), "Devin")
{
    protected override DevinCheckpointState CopyForMemoryRead(DevinCheckpointState? committed) =>
        committed?.Clone() ?? new();

    protected override DevinCheckpointState Load(UsageCheckpointDatabase database)
    {
        string? header = database.Read("meta", "header");
        if (header is null) return new();
        try
        {
            DevinCheckpointState? state = JsonSerializer.Deserialize<DevinCheckpointState>(header);
            if (state?.Parser == DevinUsageEventSource.ParserVersion)
            {
                foreach ((string identity, string value) in database.ReadRecords("request"))
                    state.Requests.Add(identity, JsonSerializer.Deserialize<DevinRequest>(value)
                        ?? throw new JsonException("Devin checkpoint request is empty."));
                return state;
            }
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            // Devin's own database still holds every request, so an unreadable checkpoint is scanned again.
        }

        return new() { ReplacesStored = true };
    }

    protected override void Write(UsageCheckpointDatabase database, DevinCheckpointState state)
    {
        database.Commit(() =>
        {
            if (state.ReplacesStored)
                foreach ((string identity, _) in database.ReadRecords("request").ToArray())
                    database.Write("request", identity, null);
            foreach (string key in state.ReplacesStored ? state.Requests.Keys : (IEnumerable<string>)state.Changed)
                database.Write("request", key, JsonSerializer.Serialize(state.Requests[key]));
            database.Write("meta", "header", JsonSerializer.Serialize(state));
        });
        state.ReplacesStored = false;
    }
}
