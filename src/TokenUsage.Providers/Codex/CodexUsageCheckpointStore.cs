using System.Text.Json;
using System.Text.Json.Serialization;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.LocalScan;

namespace TokenUsage.Providers.Codex;

internal sealed class CodexUsageCheckpointStore(string path, TimeProvider clock, UsageSourceInstanceId sourceAuthority,
    string timeZone) : AdmittedCheckpointStore<CodexUsageCheckpointState>(new(path, "TokenUsage.CodexUsageCheckpoint",
        clock, "Timed out while waiting for the Codex usage checkpoint lock."), "Codex")
{
    private const int SchemaVersion = 4;
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        MaxDepth = 16,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly UsageSourceInstanceId _sourceAuthority = sourceAuthority;
    private readonly string _timeZone = timeZone;

    protected override CodexUsageCheckpointState Load(UsageCheckpointDatabase database)
    {
        string? header = database.Read("meta", "header");
        if (header is null)
        {
            // v0.0.1-preview.6 introduced this database; an older JSON checkpoint is never read or changed.
            return DocumentExists
                ? throw new NotSupportedException(
                    "Codex checkpoint predates v0.0.1-preview.6 and cannot be upgraded; the original was preserved.")
                : new CodexUsageCheckpointState { SourceAuthority = _sourceAuthority };
        }

        DocumentV1 document = JsonSerializer.Deserialize<DocumentV1>(header, SerializerOptions)
            ?? throw new InvalidDataException("Codex checkpoint header is invalid.");
        document.Files.AddRange(database.ReadRecords("file").Select(row =>
            JsonSerializer.Deserialize<FileV1>(row.Value, SerializerOptions)
            ?? throw new InvalidDataException("Codex checkpoint file is invalid.")));
        CodexUsageCheckpointState state = LoadDocument(document);
        // Observations stay in the database; a scan reads them only to prune or replay.
        state.ObservationsPersisted = true;
        state.DatabasePath = DatabasePath;
        state.Progress = database.Read("meta", "progress");
        state.PrunedThrough = DateOnly.TryParse(database.Read("meta", "pruned"), out DateOnly day) ? day : null;
        if (document.TimeZone != _timeZone) state.PrunedThrough = null;
        state.Imported = true;
        return state;
    }

    private CodexUsageCheckpointState LoadDocument(DocumentV1 document)
    {
            if (document.SchemaVersion > SchemaVersion)
                throw new NotSupportedException("Codex checkpoint schema is newer than supported; the original was preserved.");
            if (document.SchemaVersion != SchemaVersion) return RejectInvalid();
            UsageSourceInstanceId? boundAuthority = document.SourceAuthority is { } authority
                ? new UsageSourceInstanceId(authority) : null;
            if (boundAuthority is not null && boundAuthority != _sourceAuthority)
                throw new InvalidDataException("The Codex checkpoint belongs to another profile; the original was preserved.");
            // Checkpoints imported from before profile binding stay unbound.
            var state = new CodexUsageCheckpointState { SourceAuthority = boundAuthority };
            foreach (FileV1 file in document.Files)
            {
                if (string.IsNullOrWhiteSpace(file.SessionIdentity)
                    || string.IsNullOrWhiteSpace(file.PathHash)
                    || file.Offset < 0
                    || file.PrefixLength is < 0 or > 64
                    || string.IsNullOrWhiteSpace(file.Model)
                    || file.Observations is null || file.Observations.Any(item => item.Tokens is null))
                {
                    return RejectInvalid();
                }

                var checkpoint = new CodexUsageFileCheckpoint(
                    file.PathHash,
                    file.Offset,
                    file.Model,
                    ToTokens(file.Previous),
                    file.SawSessionMeta,
                    file.ChildReplayPending,
                    file.ChildCreatedAtUnixSeconds);
                checkpoint.PreviousTimestamp = file.PreviousTimestamp;
                checkpoint.PreviousMeasured = file.PreviousMeasured;
                checkpoint.AuthorityPathHash = file.AuthorityPathHash ?? file.PathHash;
                checkpoint.ReplayThroughUtc = file.ReplayThroughUtc;
                checkpoint.ObservedModel = file.ObservedModel;
                checkpoint.Effort = file.Effort;
                checkpoint.Tier = file.Tier;
                checkpoint.NonStandardThreadTier = file.NonStandardThreadTier;
                checkpoint.PricingTierUnverified = file.PricingTierUnverified;
                checkpoint.PrefixLength = file.PrefixLength;
                checkpoint.PrefixHash = file.PrefixHash;
                checkpoint.BoundaryHash = file.BoundaryHash;
                if ((checkpoint.PreviousMeasured & ~CodexMeasuredComponents.All) != 0)
                    return RejectInvalid();

                state.Files[file.SessionIdentity] = checkpoint;
            }

            return state;
    }

    /// <summary>Reads one stored observation row, with the checks a full load applied.</summary>
    internal static CodexNumericObservation ParseObservation(string value)
    {
        ObservationV1 item = JsonSerializer.Deserialize<ObservationV1>(value, SerializerOptions)
            ?? throw new InvalidDataException("Codex checkpoint observation is invalid.");
        if (item.Tokens is null || (item.Measured & ~CodexMeasuredComponents.All) != 0
            || !Enum.IsDefined(item.RecordKind) || item.RepresentationRevision is <= 0)
            throw new InvalidDataException("Codex checkpoint is invalid; the original was preserved.");
        return new CodexNumericObservation(
            item.Key, item.Timestamp, item.Model, ToTokens(item.Tokens)!, item.Precision, item.IntervalStart, item.ObservedModel,
            item.Effort, item.Tier, item.Measured, item.RecordKind, item.RepresentationRevision, item.PricingTierUnverified);
    }

    protected override void Attach(CodexUsageCheckpointState state, UsageCheckpointDatabase database) =>
        state.Database = database;

    protected override void Detach(CodexUsageCheckpointState state) => state.Database = null;

    protected override void Write(UsageCheckpointDatabase database, CodexUsageCheckpointState state)
    {
        database.Commit(() =>
        {
            database.Write("meta", "header", JsonSerializer.Serialize(new DocumentV1
            { SchemaVersion = SchemaVersion, SourceAuthority = state.SourceAuthority?.Value,
                Parser = CodexUsageEventSource.ParserVersion, TimeZone = _timeZone }, SerializerOptions));
            database.Write("meta", "progress", state.Progress);
            database.Write("meta", "pruned", state.PrunedThrough?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            IEnumerable<string> dirty = state.Imported ? state.DirtyFiles : state.Files.Keys;
            foreach (string key in dirty)
            {
                CodexUsageFileCheckpoint file = state.Files[key];
                database.Write("file", key, JsonSerializer.Serialize(new FileV1
                {
                    SessionIdentity = key, PathHash = file.PathHash, AuthorityPathHash = file.AuthorityPathHash,
                    Offset = file.Offset, Model = file.Model, Previous = FromTokens(file.Previous),
                    SawSessionMeta = file.SawSessionMeta, ChildReplayPending = file.ChildReplayPending,
                    ChildCreatedAtUnixSeconds = file.ChildCreatedAtUnixSeconds, PreviousTimestamp = file.PreviousTimestamp,
                    PreviousMeasured = file.PreviousMeasured, ReplayThroughUtc = file.ReplayThroughUtc,
                    ObservedModel = file.ObservedModel, Effort = file.Effort, Tier = file.Tier,
                    NonStandardThreadTier = file.NonStandardThreadTier,
                    PricingTierUnverified = file.PricingTierUnverified,
                    PrefixLength = file.PrefixLength, PrefixHash = file.PrefixHash, BoundaryHash = file.BoundaryHash,
                }, SerializerOptions));
            }
            IEnumerable<(string Session, CodexNumericObservation Observation)> additions = state.Imported
                ? state.AddedObservations : state.Files.SelectMany(pair => pair.Value.Observations.Select(item => (pair.Key, item)));
            foreach (var (session, value) in additions)
                database.Write("observation", session + "\0" + value.Key, JsonSerializer.Serialize(new ObservationV1
                {
                    Key = value.Key, Timestamp = value.Timestamp, Model = value.Model,
                    Tokens = FromTokens(value.Tokens), Precision = value.Precision, IntervalStart = value.IntervalStart,
                    ObservedModel = value.ObservedModel, Effort = value.Effort, Tier = value.Tier, Measured = value.Measured,
                    RecordKind = value.RecordKind, RepresentationRevision = value.RepresentationRevision,
                    PricingTierUnverified = value.PricingTierUnverified,
                }, SerializerOptions));
            foreach (string key in state.RemovedObservations) database.Write("observation", key, null);
        });
        state.Imported = true;
        // Every observation is committed; drop the in-memory copies.
        foreach (CodexUsageFileCheckpoint file in state.Files.Values) file.Observations.Clear();
        state.ObservationsPersisted = true;
        state.DatabasePath = DatabasePath;
    }

    private static CodexUsageCheckpointState RejectInvalid() =>
        throw new InvalidDataException("Codex checkpoint is invalid; the original was preserved.");

    private static TokenBreakdown? ToTokens(TokensV1? value)
    {
        if (value is null)
        {
            return null;
        }

        return new TokenBreakdown(
            value.Input,
            value.Output,
            value.Reasoning,
            value.CacheRead,
            value.CacheWrite);
    }

    private static TokensV1? FromTokens(TokenBreakdown? value) => value is null
        ? null
        : new TokensV1
        {
            Input = value.Input,
            Output = value.Output,
            Reasoning = value.Reasoning,
            CacheRead = value.CacheRead,
            CacheWrite = value.CacheWrite,
        };

    private sealed class DocumentV1
    {
        public string? Parser { get; init; }
        public string? TimeZone { get; init; }
        public string? SourceAuthority { get; init; }
        public int SchemaVersion { get; init; }

        public List<FileV1> Files { get; init; } = [];
    }

    private sealed class FileV1
    {
        public int PrefixLength { get; init; }
        public string? PrefixHash { get; init; }
        public string? BoundaryHash { get; init; }
        public string SessionIdentity { get; init; } = string.Empty;

        public string PathHash { get; init; } = string.Empty;
        public string? AuthorityPathHash { get; init; }

        public long Offset { get; init; }

        public string Model { get; init; } = "unknown";

        public TokensV1? Previous { get; init; }

        public bool SawSessionMeta { get; init; }

        public bool ChildReplayPending { get; init; }

        public long? ChildCreatedAtUnixSeconds { get; init; }

        public string? ObservedModel { get; init; }
        public string? Effort { get; init; }
        public string? Tier { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool NonStandardThreadTier { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool PricingTierUnverified { get; init; }
        public DateTimeOffset? PreviousTimestamp { get; init; }
        public CodexMeasuredComponents PreviousMeasured { get; init; }
        public DateTimeOffset? ReplayThroughUtc { get; init; }

        public List<ObservationV1> Observations { get; init; } = [];

    }

    private sealed class ObservationV1
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool PricingTierUnverified { get; init; }
        public UsageRecordKind RecordKind { get; init; }
        public long? RepresentationRevision { get; init; }
        public CodexMeasuredComponents Measured { get; init; }
        public string Key { get; init; } = string.Empty;
        public DateTimeOffset Timestamp { get; init; }
        public string Model { get; init; } = "unknown";
        public TokensV1? Tokens { get; init; }
        public string? ObservedModel { get; init; }
        public string? Effort { get; init; }
        public string? Tier { get; init; }
        public UsageTimePrecision Precision { get; init; }
        public DateTimeOffset? IntervalStart { get; init; }
    }

    private sealed class TokensV1
    {
        public long Input { get; init; }

        public long Output { get; init; }

        public long Reasoning { get; init; }

        public long CacheRead { get; init; }

        public long CacheWrite { get; init; }
    }
}

internal sealed class CodexUsageCheckpointState : IAdmittedCheckpointState
{
    public bool Imported { get; set; }
    public bool ForceSnapshot { get; set; }
    public string? PreviousProgress { get; private set; }
    public string? Progress { get; set; }
    public DateOnly? PrunedThrough { get; set; }
    public HashSet<string> DirtyFiles { get; } = new(StringComparer.Ordinal);
    public List<(string Session, CodexNumericObservation Observation)> AddedObservations { get; } = [];
    public HashSet<string> RemovedObservations { get; } = new(StringComparer.Ordinal);
    public void BeginRead()
    {
        PreviousProgress = Progress;
        ForceSnapshot = Progress is null;
        DirtyFiles.Clear();
        AddedObservations.Clear();
        RemovedObservations.Clear();
    }

    public UsageSourceInstanceId? SourceAuthority { get; set; }
    public Dictionary<string, CodexUsageFileCheckpoint> Files { get; } =
        new(StringComparer.Ordinal);

    /// <summary>True when committed observations stay in the checkpoint database. Each file then
    /// holds only the observations this process read and has not committed.</summary>
    public bool ObservationsPersisted { get; set; }

    /// <summary>The checkpoint database while a read or a commit holds it open.</summary>
    public UsageCheckpointDatabase? Database { get; set; }

    /// <summary>The file that holds committed observations.</summary>
    public string? DatabasePath { get; set; }

    private const string ObservationKind = "observation";

    private UsageCheckpointDatabase Rows => Database
        ?? throw new InvalidOperationException("The Codex checkpoint database is not open for this read.");

    public bool HasObservations => Files.Values.Any(file => file.Observations.Count > 0)
        || ObservationsPersisted && Rows.HasRecordsOtherThan(ObservationKind, RemovedObservations);

    /// <summary>Committed observations whose stored timestamp text sorts below <paramref name="bound"/>.</summary>
    public IEnumerable<(string Identity, CodexNumericObservation Observation)> PersistedObservationsBelow(string bound)
    {
        if (!ObservationsPersisted) yield break;
        foreach ((string identity, string value) in Rows.ReadRecordsBelow(ObservationKind, "timestamp", bound).ToArray())
            yield return (identity, CodexUsageCheckpointStore.ParseObservation(value));
    }

    /// <summary>Every observation, for a full replay: committed rows first, then this read's.
    /// Committed rows are read through a connection of their own, so a replay can run while
    /// persistence holds the checkpoint or after the read returned.</summary>
    public IEnumerable<CodexNumericObservation> AllObservations()
    {
        if (ObservationsPersisted)
        {
            using var rows = new UsageCheckpointDatabase(DatabasePath
                ?? throw new InvalidOperationException("Persisted Codex observations need their checkpoint database."));
            foreach ((string identity, string value) in rows.ReadRecords(ObservationKind))
            {
                int separator = identity.IndexOf('\0');
                if (separator < 0 || !Files.ContainsKey(identity[..separator]))
                    throw new InvalidDataException("Codex checkpoint observation has no file.");
                if (!RemovedObservations.Contains(identity))
                    yield return CodexUsageCheckpointStore.ParseObservation(value);
            }
        }

        foreach (CodexUsageFileCheckpoint file in Files.Values)
            foreach (CodexNumericObservation observation in file.Observations)
                yield return observation;
    }
}

internal sealed class CodexUsageFileCheckpoint(
    string pathHash,
    long offset,
    string model,
    TokenBreakdown? previous,
    bool sawSessionMeta = false,
    bool childReplayPending = false,
    long? childCreatedAtUnixSeconds = null)
{
    public int PrefixLength { get; set; }
    public string? PrefixHash { get; set; }
    public string? BoundaryHash { get; set; }
    public string ObservationIdentity { get; set; } = string.Empty;
    public string? ObservedModel { get; set; }
    public string? Effort { get; set; }
    public string? Tier { get; set; }
    public bool NonStandardThreadTier { get; set; }
    public bool PricingTierUnverified { get; set; }
    public DateTimeOffset? PreviousTimestamp { get; set; }
    public CodexMeasuredComponents PreviousMeasured { get; set; }
    public DateTimeOffset? ReplayThroughUtc { get; set; }

    public List<CodexNumericObservation> Observations { get; } = [];

    public string PathHash { get; set; } = pathHash;
    public string AuthorityPathHash { get; set; } = pathHash;

    public long Offset { get; set; } = offset;

    public string Model { get; set; } = model;

    public TokenBreakdown? Previous { get; set; } = previous;

    public bool SawSessionMeta { get; set; } = sawSessionMeta;

    public bool ChildReplayPending { get; set; } = childReplayPending;

    public long? ChildCreatedAtUnixSeconds { get; set; } = childCreatedAtUnixSeconds;

}

internal sealed record CodexNumericObservation(string Key, DateTimeOffset Timestamp,
    string Model, TokenBreakdown Tokens, UsageTimePrecision Precision, DateTimeOffset? IntervalStart, string? ObservedModel, string? Effort, string? Tier,
    CodexMeasuredComponents Measured = CodexMeasuredComponents.None,
    UsageRecordKind RecordKind = UsageRecordKind.Unknown, long? RepresentationRevision = null,
    bool PricingTierUnverified = false);

[Flags]
internal enum CodexMeasuredComponents
{
    None = 0, Input = 1, Output = 2, Reasoning = 4, CacheRead = 8, CacheWrite = 16,
    All = Input | Output | Reasoning | CacheRead | CacheWrite,
}
