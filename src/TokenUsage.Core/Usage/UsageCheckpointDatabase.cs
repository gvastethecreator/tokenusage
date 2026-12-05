using Microsoft.Data.Sqlite;

namespace TokenUsage.Core.Usage;

/// <summary>Incremental numeric checkpoint records. Providers own their records and migration.</summary>
public sealed class UsageCheckpointDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteCommand _read;
    private readonly SqliteCommand _write;
    private readonly SqliteCommand _delete;

    public UsageCheckpointDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connection = new(new SqliteConnectionStringBuilder
        { DataSource = path, Pooling = false }.ToString());
        _connection.Open();
        Execute("""
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = FULL;
            CREATE TABLE IF NOT EXISTS checkpoint_record (
                kind TEXT NOT NULL, identity TEXT NOT NULL, value TEXT NOT NULL,
                PRIMARY KEY(kind, identity));
            """);
        _read = _connection.CreateCommand();
        _read.CommandText = "SELECT value FROM checkpoint_record WHERE kind = $kind AND identity = $id;";
        _read.Parameters.AddWithValue("$kind", string.Empty);
        _read.Parameters.AddWithValue("$id", string.Empty);
        _read.Prepare();
        _write = _connection.CreateCommand();
        _write.CommandText = """
            INSERT INTO checkpoint_record VALUES ($kind, $id, $value)
            ON CONFLICT(kind, identity) DO UPDATE SET value = excluded.value
            WHERE checkpoint_record.value <> excluded.value;
            """;
        _write.Parameters.AddWithValue("$kind", string.Empty);
        _write.Parameters.AddWithValue("$id", string.Empty);
        _write.Parameters.AddWithValue("$value", string.Empty);
        _write.Prepare();
        _delete = _connection.CreateCommand();
        _delete.CommandText = "DELETE FROM checkpoint_record WHERE kind = $kind AND identity = $id;";
        _delete.Parameters.AddWithValue("$kind", string.Empty);
        _delete.Parameters.AddWithValue("$id", string.Empty);
        _delete.Prepare();
    }

    public string? Read(string kind, string identity)
    {
        _read.Parameters["$kind"].Value = kind;
        _read.Parameters["$id"].Value = identity;
        return _read.ExecuteScalar() as string;
    }

    public IEnumerable<(string Identity, string Value)> ReadRecords(string kind) => Query(
        "SELECT identity, value FROM checkpoint_record WHERE kind = $kind ORDER BY identity;", kind: kind);

    /// <summary>True when at least one record of <paramref name="kind"/> is not in <paramref name="excluded"/>.</summary>
    public bool HasRecordsOtherThan(string kind, IReadOnlySet<string> excluded)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT identity FROM checkpoint_record WHERE kind = $kind ORDER BY identity;";
        command.Parameters.AddWithValue("$kind", kind);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
            if (!excluded.Contains(reader.GetString(0))) return true;
        return false;
    }

    /// <summary>
    /// Records whose JSON text field sorts below <paramref name="bound"/>. The field is indexed on
    /// first use, so later calls read only the matching rows instead of every value.
    /// </summary>
    public IEnumerable<(string Identity, string Value)> ReadRecordsBelow(string kind, string jsonField, string bound)
    {
        // Partial indexes: other kinds may hold plain text, which json_extract cannot read.
        // INDEXED BY: without statistics the planner prefers the primary key and reads every row.
        string scope = $"kind = '{Name(kind)}'";
        string field = $"json_extract(value, '$.{Name(jsonField)}')";
        string index = $"ix_checkpoint_{kind}_by_{jsonField}";
        Execute($"CREATE INDEX IF NOT EXISTS {index} ON checkpoint_record({field}) WHERE {scope};");
        return Query($"SELECT identity, value FROM checkpoint_record INDEXED BY {index} WHERE {scope} AND {field} < $bound;", bound);
    }

    /// <summary>
    /// Records whose JSON boolean field is true. A partial index holds only those rows, so the
    /// lookup stays cheap when few records carry the flag.
    /// </summary>
    public IEnumerable<(string Identity, string Value)> ReadFlaggedRecords(string kind, string jsonField)
    {
        string scope = $"kind = '{Name(kind)}' AND json_extract(value, '$.{Name(jsonField)}') = 1";
        string index = $"ix_checkpoint_{kind}_flag_{jsonField}";
        Execute($"CREATE INDEX IF NOT EXISTS {index} ON checkpoint_record(identity) WHERE {scope};");
        return Query($"SELECT identity, value FROM checkpoint_record INDEXED BY {index} WHERE {scope};");
    }

    // Kinds and fields become SQL text so queries match their partial index; only plain names are accepted.
    private static string Name(string name) =>
        name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(char.IsAsciiLetterOrDigit)
            ? name
            : throw new ArgumentException("A checkpoint index needs a plain kind and JSON property name.", nameof(name));

    private IEnumerable<(string Identity, string Value)> Query(string sql, string? bound = null, string? kind = null)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = sql;
        if (kind is not null) command.Parameters.AddWithValue("$kind", kind);
        if (bound is not null) command.Parameters.AddWithValue("$bound", bound);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) yield return (reader.GetString(0), reader.GetString(1));
    }

    public void Write(string kind, string identity, string? value)
    {
        SqliteCommand command = value is null ? _delete : _write;
        command.Parameters["$kind"].Value = kind;
        command.Parameters["$id"].Value = identity;
        if (value is not null) command.Parameters["$value"].Value = value;
        command.ExecuteNonQuery();
    }

    public void Commit(Action write)
    {
        Execute("BEGIN IMMEDIATE;");
        try { write(); Execute("COMMIT;"); }
        catch { Execute("ROLLBACK;"); throw; }
    }

    private void Execute(string sql)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _read.Dispose();
        _write.Dispose();
        _delete.Dispose();
        _connection.Dispose();
    }
}
