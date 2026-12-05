using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using TokenUsage.Core.Usage;
using Candidate = TokenUsage.Providers.Claude.ClaudeUsageEventSource.Candidate;

namespace TokenUsage.Providers.Claude;

/// <summary>
/// The Claude messages a checkpoint has seen, keyed by event identity. Persisted messages stay in
/// the checkpoint database and load one identity at a time while a read or a commit holds it open;
/// only the messages this process read or changed stay in memory.
/// </summary>
internal sealed class ClaudeMessageMap
{
    internal const string Kind = "message";

    // A null value means absent: never stored, or removed since the last commit.
    private readonly Dictionary<string, Candidate?> _known;
    private UsageCheckpointDatabase? _rows;

    private ClaudeMessageMap(Dictionary<string, Candidate?> known, bool persisted)
    {
        _known = known;
        IsPersisted = persisted;
    }

    /// <summary>True when the checkpoint database holds this map's committed messages.</summary>
    public bool IsPersisted { get; private set; }

    public static ClaudeMessageMap Empty() => new(new(StringComparer.Ordinal), persisted: false);

    public static ClaudeMessageMap InMemory(IEnumerable<KeyValuePair<string, Candidate>> messages) =>
        new(messages.ToDictionary(pair => pair.Key, pair => (Candidate?)pair.Value, StringComparer.Ordinal), persisted: false);

    public static ClaudeMessageMap Persisted() => new(new(StringComparer.Ordinal), persisted: true);

    public ClaudeMessageMap Clone() => IsPersisted
        ? throw new InvalidOperationException("A persisted Claude message map is not cloned.")
        : new(new(_known, StringComparer.Ordinal), persisted: false);

    public void Attach(UsageCheckpointDatabase rows) => _rows = rows;

    public void Detach() => _rows = null;

    /// <summary>Every message is now committed; drop the in-memory copies.</summary>
    public void MarkPersisted()
    {
        _known.Clear();
        IsPersisted = true;
    }

    public Candidate this[string identity]
    {
        get => TryGetValue(identity, out Candidate? candidate)
            ? candidate
            : throw new KeyNotFoundException("The Claude message is not in the checkpoint.");
        set => _known[identity] = value;
    }

    public bool TryGetValue(string identity, [NotNullWhen(true)] out Candidate? candidate)
    {
        if (!_known.TryGetValue(identity, out candidate) && IsPersisted)
        {
            string? value = Rows.Read(Kind, identity);
            candidate = value is null ? null : Parse(identity, value);
            _known[identity] = candidate;
        }

        return candidate is not null;
    }

    public void Remove(string identity) => _known[identity] = null;

    /// <summary>Messages held only in memory. A persisted map lists its rows through <see cref="Values"/>.</summary>
    public IEnumerable<string> UnpersistedKeys => IsPersisted
        ? throw new InvalidOperationException("A persisted Claude message map has no complete in-memory key list.")
        : _known.Where(pair => pair.Value is not null).Select(pair => pair.Key);

    public bool IsEmpty
    {
        get
        {
            if (_known.Values.Any(candidate => candidate is not null)) return false;
            if (!IsPersisted) return true;
            var absent = _known.Keys.ToHashSet(StringComparer.Ordinal);
            return !Rows.HasRecordsOtherThan(Kind, absent);
        }
    }

    /// <summary>Messages that occurred before <paramref name="cutoffUtc"/>.</summary>
    public IReadOnlyList<string> KeysBefore(DateTimeOffset cutoffUtc)
    {
        var keys = _known.Where(pair => pair.Value is { } candidate && candidate.OccurredAtUtc < cutoffUtc)
            .Select(pair => pair.Key).ToList();
        if (IsPersisted)
        {
            // The stored text keeps each message's offset, so a wider text bound covers every
            // offset; the exact comparison below decides.
            string bound = cutoffUtc.UtcDateTime.AddDays(2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            foreach ((string identity, string value) in Rows.ReadRecordsBelow(Kind, "OccurredAtUtc", bound))
                if (!_known.ContainsKey(identity) && Parse(identity, value).OccurredAtUtc < cutoffUtc)
                    keys.Add(identity);
        }

        return keys;
    }

    /// <summary>Messages dated after the clock when they were read.</summary>
    public IEnumerable<KeyValuePair<string, Candidate>> AwaitingClock()
    {
        foreach (var pair in _known)
            if (pair.Value is { AwaitingClock: true } candidate) yield return new(pair.Key, candidate);
        if (!IsPersisted) yield break;
        foreach ((string identity, string value) in Rows.ReadFlaggedRecords(Kind, "AwaitingClock").ToArray())
            if (!_known.ContainsKey(identity) && Parse(identity, value) is { AwaitingClock: true } candidate)
                yield return new(identity, candidate);
    }

    /// <summary>Every message, for a full replay. A persisted map streams its rows.</summary>
    public IEnumerable<Candidate> Values
    {
        get
        {
            foreach (Candidate? candidate in _known.Values)
                if (candidate is not null) yield return candidate;
            if (!IsPersisted) yield break;
            foreach ((string identity, string value) in Rows.ReadRecords(Kind))
                if (!_known.ContainsKey(identity)) yield return Parse(identity, value);
        }
    }

    public static bool IsValid(string identity, Candidate? candidate) =>
        IsHash(identity) && candidate is not null && candidate.EventIdentity == identity && candidate.MessageId is null;

    private UsageCheckpointDatabase Rows => _rows
        ?? throw new InvalidOperationException("The Claude checkpoint database is not open for this read.");

    private static Candidate Parse(string identity, string value)
    {
        Candidate? candidate = JsonSerializer.Deserialize<Candidate>(value);
        return IsValid(identity, candidate)
            ? candidate!
            : throw new InvalidDataException("Claude checkpoint message is invalid.");
    }

    private static bool IsHash(string value) => value.Length == 64
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
