using System.Text.Json;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.LocalScan;

namespace TokenUsage.Providers.Claude;

public sealed record ClaudeUsageScanProgress(long BytesRead, long BytesAdvanced,
    int FilesRead, int PendingFiles, int ExcludedRecords, bool HasReadErrors)
{
    public int RetainedUnreadableRecords { get; init; }
    public int DirectoryListings { get; init; }
    public int DeferredFutureMessages { get; init; }
}

internal sealed class ClaudeUsageCheckpointStore(string? path, string timeZone)
    : AdmittedCheckpointStore<CheckpointState>(path is null ? null : new(path, "TokenUsage.ClaudeUsageCheckpoint",
        TimeProvider.System, "Timed out while waiting for the Claude usage checkpoint lock."), "Claude")
{
    private readonly string _timeZone = timeZone;

    protected override CheckpointState CopyForMemoryRead(CheckpointState? committed) =>
        committed?.Clone() ?? new() { TimeZone = _timeZone };

    protected override void Attach(CheckpointState state, UsageCheckpointDatabase database) =>
        state.Messages.Attach(database);

    protected override void Detach(CheckpointState state) => state.Messages.Detach();

    protected override CheckpointState Load(UsageCheckpointDatabase database)
    {
        CheckpointState? state;
        string? header = database.Read("meta", "header");
        if (header is not null)
        {
            state = JsonSerializer.Deserialize<CheckpointState>(header)
                ?? throw new InvalidDataException("Claude checkpoint is empty; the original was preserved.");
            foreach (var row in database.ReadRecords("file"))
                state.Files.Add(row.Identity, JsonSerializer.Deserialize<FileCheckpoint>(row.Value)
                    ?? throw new InvalidDataException("Claude checkpoint file is invalid."));
            // Messages stay in the database; each one is read and checked when a scan needs it.
            state.Messages = ClaudeMessageMap.Persisted();
            state.Progress = database.Read("meta", "progress");
            state.Imported = true;
        }
        else if (DocumentExists)
            throw new NotSupportedException(
                "Claude checkpoint predates v0.0.1-preview.6 and cannot be upgraded; the original was preserved.");
        else state = new() { TimeZone = _timeZone };
        if (state.SchemaVersion != 1)
            throw new NotSupportedException("Claude checkpoint schema is unsupported; the original was preserved.");
        if (state.Files is null
            || state.Files.Any(pair => !OpaqueAttributionKey.IsHexSha256(pair.Key) || pair.Value is null || pair.Value.Offset < 0
                || pair.Value.ObservedLength < 0 || pair.Value.LineNumber < 0 || pair.Value.UnreadableRecords < 0
                || pair.Value.PrefixLength is < 0 or > 64))
            throw new InvalidDataException("Claude checkpoint is invalid; the original was preserved.");
        if (state.Parser != ClaudeUsageEventSource.ParserVersion || state.TimeZone != _timeZone)
            return new() { TimeZone = _timeZone, ResetImported = state.Imported };
        state.Messages.Attach(database);
        try
        {
            foreach (var pair in state.Messages.AwaitingClock())
                state.AwaitingMessages.Add(pair.Key, pair.Value);
        }
        finally { state.Messages.Detach(); }
        return state;
    }

    protected override void Write(UsageCheckpointDatabase database, CheckpointState state)
    {
        database.Commit(() =>
        {
            if (state.ResetImported)
            {
                foreach (var row in database.ReadRecords("file").ToArray()) database.Write("file", row.Identity, null);
                foreach (var row in database.ReadRecords("message").ToArray()) database.Write("message", row.Identity, null);
            }
            database.Write("meta", "header", JsonSerializer.Serialize(new CheckpointState
            { TimeZone = state.TimeZone, NextFileHash = state.NextFileHash, PrunedThrough = state.PrunedThrough }));
            database.Write("meta", "progress", state.Progress);
            IEnumerable<string> files = state.Imported ? state.DirtyFiles : state.Files.Keys;
            foreach (string key in files)
                database.Write("file", key, JsonSerializer.Serialize(state.Files[key]));
            IEnumerable<string> messages = state.Imported ? state.DirtyMessages : state.Messages.UnpersistedKeys.ToArray();
            foreach (string key in messages)
                database.Write(ClaudeMessageMap.Kind, key, JsonSerializer.Serialize(state.Messages[key]));
            foreach (string key in state.RemovedMessages) database.Write(ClaudeMessageMap.Kind, key, null);
        });
        state.Imported = true;
        state.ResetImported = false;
        state.Messages.MarkPersisted();
    }
}
