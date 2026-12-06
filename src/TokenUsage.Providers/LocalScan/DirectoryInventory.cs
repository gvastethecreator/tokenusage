using System.IO.Enumeration;

namespace TokenUsage.Providers.LocalScan;

internal sealed record IndexedFile(string Path, long Length, DateTime CreationTimeUtc,
    DateTime LastWriteTimeUtc, FileAttributes Attributes);

/// <summary>Reuse directory membership only; stat every known file because appends do not
/// necessarily advance the parent directory timestamp. Never follow child reparse points.</summary>
internal sealed class DirectoryInventory
{
    // For dense leaves, the filesystem supplies every timestamp in one bulk listing.
    private const int MaximumCachedFiles = 7;
    private sealed record Membership(long CreationTicks, long WriteTicks, string[] Children, string[] Files);
    private readonly Dictionary<string, Membership> _members = new(StringComparer.OrdinalIgnoreCase);
    public int Listings { get; private set; }

    public IReadOnlyList<IndexedFile> ListFiles(IEnumerable<string> roots, string pattern,
        bool forceRefresh, LocalScanState state, CancellationToken token, int maximumResults = int.MaxValue)
    {
        Listings = 0;
        var result = new List<IndexedFile>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            var pending = new Stack<(string Path, bool Root)>();
            pending.Push((root, true));
            while (pending.TryPop(out var current))
            {
                token.ThrowIfCancellationRequested();
                string directory = current.Path;
                if (!visited.Add(directory)) continue;
                try
                {
                    var info = new DirectoryInfo(directory);
                    if (!info.Exists) { state.MarkPartial(); continue; }
                    if (!current.Root && (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    Membership? membership = null;
                    IndexedFile[] files = [];
                    if (!forceRefresh && _members.TryGetValue(directory, out Membership? cached)
                        && cached.CreationTicks == info.CreationTimeUtc.Ticks
                        && cached.WriteTicks == info.LastWriteTimeUtc.Ticks)
                    {
                        // Refreshing the metadata is necessary for an in-place session append.
                        files = cached.Files.Select(path => new FileInfo(path))
                            .Where(file => file.Exists)
                            .Select(file => new IndexedFile(file.FullName, file.Length, file.CreationTimeUtc,
                                file.LastWriteTimeUtc, file.Attributes)).ToArray();
                        if (files.Length == cached.Files.Length) membership = cached;
                    }

                    if (membership is null)
                    {
                        Listings++;
                        IndexedFile[] entries = new FileSystemEnumerable<IndexedFile>(directory,
                            (ref FileSystemEntry entry) => new IndexedFile(entry.ToSpecifiedFullPath(),
                                entry.Length, entry.CreationTimeUtc.UtcDateTime, entry.LastWriteTimeUtc.UtcDateTime,
                                entry.Attributes),
                            new EnumerationOptions { MatchType = MatchType.Win32, AttributesToSkip = 0, IgnoreInaccessible = false })
                        {
                            ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory
                                || FileSystemName.MatchesWin32Expression(pattern, entry.FileName),
                        }.ToArray();
                        files = entries.Where(entry => (entry.Attributes & FileAttributes.Directory) == 0)
                            .OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
                        membership = new(info.CreationTimeUtc.Ticks, info.LastWriteTimeUtc.Ticks,
                            entries.Where(entry => (entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                                == FileAttributes.Directory).Select(entry => entry.Path)
                                .OrderDescending(StringComparer.OrdinalIgnoreCase).ToArray(),
                            files.Select(file => file.Path).ToArray());
                        info.Refresh();
                        if (membership.Files.Length <= MaximumCachedFiles && info.Exists
                            && membership.CreationTicks == info.CreationTimeUtc.Ticks
                            && membership.WriteTicks == info.LastWriteTimeUtc.Ticks)
                            _members[directory] = membership;
                        else _members.Remove(directory);
                    }
                    foreach (IndexedFile file in files)
                    {
                        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) state.MarkPartial();
                        else
                        {
                            result.Add(file);
                            if (result.Count >= maximumResults)
                            {
                                // The Grok reader uses one extra file to detect a truncated scan.
                                state.MarkPartial();
                                _members.Clear();
                                return result;
                            }
                        }
                    }
                    foreach (string child in membership.Children) pending.Push((child, false));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                    or System.Security.SecurityException) { state.MarkPartial(); _members.Remove(directory); }
            }
        }
        foreach (string stale in _members.Keys.Where(path => !visited.Contains(path)).ToArray()) _members.Remove(stale);
        return result;
    }
}
