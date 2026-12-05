using Microsoft.Data.Sqlite;
using TokenUsage.Providers.LocalScan;

namespace TokenUsage.Providers.Codex;

public sealed partial class CodexUsageEventSource
{
    public bool IsRootAvailable => SessionRoots().Any(Directory.Exists);

    private SessionFile[] FindSessionFiles(
        string[] roots,
        LocalScanState state,
        CancellationToken cancellationToken)
    {
        SessionFile[]? indexed = ReadStateIndex(roots, state, cancellationToken);
        var bySession = new Dictionary<string, SessionFile>(StringComparer.OrdinalIgnoreCase);
        if (indexed is { Length: > 0 })
        {
            foreach (SessionFile file in indexed)
            {
                AddSessionFile(bySession, file);
            }
        }

        foreach (string root in roots)
        {
            foreach (string path in EnumerateJsonlFiles(root, state, cancellationToken))
            {
                AddSessionFile(bySession, new SessionFile(
                    path,
                    SessionIdentity(path),
                    Model: null));
            }
        }

        return bySession.Values
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private SessionFile[]? ReadStateIndex(
        string[] roots,
        LocalScanState state,
        CancellationToken cancellationToken)
    {
        string databasePath = Path.Combine(_codexHome, "state_5.sqlite");
        if (!File.Exists(databasePath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(databasePath);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                state.MarkPartial();
                return null;
            }

            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
            };
            using var connection = new SqliteConnection(builder.ToString());
            connection.Open();
            LocalUsageSqlite.ExecuteControl(connection, "PRAGMA busy_timeout=250", cancellationToken);
            LocalUsageSqlite.ExecuteControl(connection, "PRAGMA query_only=ON", cancellationToken);

            HashSet<string> columns = LocalUsageSqlite.GetColumns(connection, "threads", cancellationToken);
            if (!columns.Contains("rollout_path") || !columns.Contains("model"))
            {
                state.UnsupportedSchema = true;
                state.MarkPartial();
                return null;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "SELECT rollout_path, model FROM threads "
                + "WHERE rollout_path IS NOT NULL AND rollout_path <> '' "
                + "ORDER BY rollout_path LIMIT $limit;";
            command.Parameters.AddWithValue("$limit", checked(_budget.MaximumFiles + 1L));
            using CancellationTokenRegistration registration = cancellationToken.Register(command.Cancel);
            using SqliteDataReader reader = command.ExecuteReader();
            var bySession = new Dictionary<string, SessionFile>(StringComparer.OrdinalIgnoreCase);
            int rowsRead = 0;
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++rowsRead > _budget.MaximumFiles)
                {
                    state.MarkPartial();
                    break;
                }

                string? path = NormalizeIndexedRollout(reader.GetString(0));
                if (path is null)
                {
                    state.MarkPartial();
                    continue;
                }

                // The index can retain paths from another Codex profile after a switch.
                // These paths are outside this source's local usage scope.
                if (!roots.Any(root => IsWithinRoot(path, root))) continue;

                // Codex keeps the logical .jsonl path in the index after compression.
                if (!IsCompressedRollout(path) && !File.Exists(path) && File.Exists(path + ".zst"))
                    path += ".zst";

                string? model = reader.IsDBNull(1) ? null : reader.GetString(1);
                AddSessionFile(bySession, new SessionFile(
                    path,
                    SessionIdentity(path),
                    NormalizeModel(model)));
            }

            return bySession.Values
                .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SqliteException
                                           or IOException
                                           or UnauthorizedAccessException
                                           or ArgumentException
                                           or NotSupportedException
                                           or System.Security.SecurityException)
        {
            state.MarkPartial();
            return null;
        }
    }

    private static string? NormalizeIndexedRollout(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        try
        {
            string normalized = RemoveExtendedPathPrefix(rawPath);
            if (!Path.IsPathFullyQualified(normalized)) return null;

            string path = Path.GetFullPath(normalized);
            return IsRollout(path) ? path : null;
        }
        catch (Exception exception) when (exception is ArgumentException
                                           or NotSupportedException
                                           or PathTooLongException)
        {
            return null;
        }
    }

    private static string RemoveExtendedPathPrefix(string path)
    {
        const string uncPrefix = @"\\?\UNC\";
        const string devicePrefix = @"\\?\";
        if (path.StartsWith(uncPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[uncPrefix.Length..];
        }

        return path.StartsWith(devicePrefix, StringComparison.OrdinalIgnoreCase)
            ? path[devicePrefix.Length..]
            : path;
    }

    private static bool IsWithinRoot(string path, string root)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative)
               && !string.Equals(relative, "..", StringComparison.Ordinal)
               && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
               && !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static void AddSessionFile(
        Dictionary<string, SessionFile> files,
        SessionFile candidate)
    {
        if (!files.TryGetValue(candidate.SessionIdentity, out SessionFile? current))
        {
            files.Add(candidate.SessionIdentity, candidate);
            return;
        }

        long currentLength = TryGetLength(current.Path);
        long candidateLength = TryGetLength(candidate.Path);
        if (currentLength >= 0 && candidateLength >= 0
            && IsCompressedRollout(current.Path) != IsCompressedRollout(candidate.Path))
        {
            if (!IsCompressedRollout(candidate.Path)) files[candidate.SessionIdentity] = candidate;
            return;
        }
        if (candidateLength > currentLength
            || (candidateLength == currentLength
                && current.Model is null
                && candidate.Model is not null))
        {
            files[candidate.SessionIdentity] = candidate;
        }
    }

    private static long TryGetLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception exception) when (exception is IOException
                                           or UnauthorizedAccessException
                                           or NotSupportedException
                                           or System.Security.SecurityException)
        {
            return -1;
        }
    }

    private DateOnly RecentFrom()
    {
        TimeZoneInfo timeZone = TimeZoneInfo.FindSystemTimeZoneById(_groupingTimeZoneId);
        DateOnly today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), timeZone).DateTime);
        return today.AddDays(-(RecentLocalWindowDays - 1));
    }

    private static DateTime TryGetLastWriteTimeUtc(SessionFile file)
    {
        try
        {
            return File.GetLastWriteTimeUtc(file.Path);
        }
        catch (Exception exception) when (exception is IOException
                                           or UnauthorizedAccessException
                                           or NotSupportedException
                                           or System.Security.SecurityException)
        {
            return DateTime.MinValue;
        }
    }

    private static IEnumerable<string> EnumerateJsonlFiles(
        string root,
        LocalScanState state,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] files;
            string[] children;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.jsonl*", SearchOption.TopDirectoryOnly)
                    .Where(IsRollout)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                children = Directory.EnumerateDirectories(directory)
                    .OrderDescending(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception exception) when (exception is IOException
                                               or UnauthorizedAccessException
                                               or System.Security.SecurityException)
            {
                state.MarkPartial();
                continue;
            }

            foreach (string file in files)
            {
                bool include = false;
                try
                {
                    include = (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0;
                }
                catch (Exception exception) when (exception is IOException
                                                   or UnauthorizedAccessException
                                                   or System.Security.SecurityException)
                {
                    state.MarkPartial();
                }

                if (include)
                {
                    yield return file;
                }
                else
                {
                    state.MarkPartial();
                }
            }

            foreach (string child in children)
            {
                try
                {
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Push(child);
                    }
                    else
                    {
                        state.MarkPartial();
                    }
                }
                catch (Exception exception) when (exception is IOException
                                                   or UnauthorizedAccessException
                                                   or System.Security.SecurityException)
                {
                    state.MarkPartial();
                }
            }
        }
    }

    private string[] SessionRoots() =>
    [
        Path.Combine(_codexHome, "sessions"),
        Path.Combine(_codexHome, "archived_sessions"),
    ];

    private static string ResolveHome(string? configured, string userHome) =>
        ToolHomePath.Resolve(configured, userHome, Path.Combine(userHome, ".codex"));

    private static bool IsCompressedRollout(string path) =>
        path.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase);

    private static bool IsRollout(string path) =>
        IsCompressedRollout(path) || path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase);

    private static string SessionIdentity(string path) =>
        Path.GetFileNameWithoutExtension(IsCompressedRollout(path) ? path[..^4] : path).ToLowerInvariant();
}
