using TokenUsage.Core.Usage;
using TokenUsage.Providers.LocalScan;

namespace TokenUsage.Providers.Claude;

internal sealed class CheckpointState : IAdmittedCheckpointState
{
    [System.Text.Json.Serialization.JsonIgnore] public bool Imported { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool ResetImported { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Progress { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? PreviousProgress { get; private set; }
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<string> DirtyFiles { get; } = new(StringComparer.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<string> DirtyMessages { get; } = new(StringComparer.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<string> RemovedMessages { get; } = new(StringComparer.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore] public Dictionary<string, Candidate> AwaitingMessages { get; } = new(StringComparer.Ordinal);
    public DateOnly? PrunedThrough { get; set; }
    public void BeginRead()
    {
        PreviousProgress = Progress;
        DirtyFiles.Clear();
        DirtyMessages.Clear();
        RemovedMessages.Clear();
    }
    public CheckpointState Clone()
    {
        var copy = new CheckpointState
        {
            SchemaVersion = SchemaVersion, Parser = Parser, TimeZone = TimeZone, NextFileHash = NextFileHash,
            Progress = Progress, PrunedThrough = PrunedThrough,
            Files = Files.ToDictionary(pair => pair.Key, pair => pair.Value with { }, StringComparer.Ordinal),
            Messages = Messages.Clone(),
        };
        foreach (var pair in AwaitingMessages) copy.AwaitingMessages.Add(pair.Key, pair.Value);
        return copy;
    }
    public CheckpointState() { }
    public int SchemaVersion { get; set; } = 1;
    public string Parser { get; set; } = ClaudeUsageEventSource.ParserVersion;
    public string TimeZone { get; set; } = string.Empty;
    public string? NextFileHash { get; set; }
    public Dictionary<string, FileCheckpoint> Files { get; set; } = new(StringComparer.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore] public ClaudeMessageMap Messages { get; set; } = ClaudeMessageMap.Empty();
}

internal sealed record FileCheckpoint
{
    public FileCheckpoint() { }
    public long CreationTicks { get; set; }
    public long LastWriteTicks { get; set; }
    public long Offset { get; set; }
    public long ObservedLength { get; set; }
    public bool ReadToEnd { get; set; }
    public int PrefixLength { get; set; }
    public string? PrefixHash { get; set; }
    public int UnreadableRecords { get; set; }
    public int LineNumber { get; set; }
    public bool SkippingLongLine { get; set; }
    public string? BoundaryHash { get; set; }
}

internal sealed record Candidate(
    DateTimeOffset OccurredAtUtc,
    string Model,
    TokenBreakdown Tokens,
    long CacheWrite5Minutes,
    long CacheWrite1Hour,
    string? MessageId,
    bool IsSidechain,
    decimal? ReportedCostUsd,
    bool IsFast,
    string SourceOrdinal,
    UsageDetailMetadata? DetailMetadata = null)
{
    public string? EventIdentity { get; init; }
    public bool AwaitingClock { get; init; }
}
