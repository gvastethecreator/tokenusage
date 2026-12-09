using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TokenUsage.Providers;
using TokenUsage.Providers.Cursor;
using TokenUsage.Providers.Grok;

namespace TokenUsage.Runtime.Windows.Accounts;

/// <summary>
/// The address or login each tool on this machine is signed in with, read from the tool's own
/// local files. Provider settings show it masked. It stays in memory: nothing here is written to
/// a snapshot, log, alert, or settings file, and tokens read along the way are dropped at once.
/// </summary>
public static class LocalAccountIdentities
{
    private const long MaximumFileBytes = 16 * 1024 * 1024;

    /// <summary>Provider id to address or login. A tool that is missing or unreadable is left out.</summary>
    public static IReadOnlyDictionary<string, string> Read()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var identities = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(identities, "claude", () => Claude(home));
        Add(identities, "codex", () => Codex(home));
        Add(identities, "copilot", () => Copilot(roaming));
        Add(identities, "grok", () => Grok(home));
        Add(identities, "cursor", () => Cursor(roaming));
        return identities;
    }

    private static void Add(Dictionary<string, string> identities, string providerId, Func<string?> read)
    {
        try
        {
            if (read() is { } identity && !string.IsNullOrWhiteSpace(identity) && identity.Length <= 320
                && !identity.Any(char.IsControl))
                identities[providerId] = identity.Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or FormatException or SqliteException
            or ArgumentException or KeyNotFoundException)
        {
            // An unreadable tool simply shows no address.
        }
    }

    private static string? Claude(string home)
    {
        string? configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        string path = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(home, ".claude.json")
            : Path.Combine(ToolHomePath.Resolve(configured, home, Path.Combine(home, ".claude")), ".claude.json");
        using JsonDocument? document = ReadJson(path);
        return document is not null
            && document.RootElement.TryGetProperty("oauthAccount", out JsonElement account)
            && account.ValueKind == JsonValueKind.Object
            && account.TryGetProperty("emailAddress", out JsonElement email)
            && email.ValueKind == JsonValueKind.String ? email.GetString() : null;
    }

    private static string? Codex(string home)
    {
        string codexHome = ToolHomePath.Resolve(Environment.GetEnvironmentVariable("CODEX_HOME"), home,
            Path.Combine(home, ".codex"));
        using JsonDocument? document = ReadJson(Path.Combine(codexHome, "auth.json"));
        if (document is null
            || !document.RootElement.TryGetProperty("tokens", out JsonElement tokens)
            || tokens.ValueKind != JsonValueKind.Object
            || !tokens.TryGetProperty("id_token", out JsonElement idToken)
            || idToken.ValueKind != JsonValueKind.String)
            return null;

        // Only the email claim of the sign-in token's payload is read; the token itself is not kept.
        string[] parts = idToken.GetString()!.Split('.');
        if (parts.Length < 2) return null;
        string payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        using JsonDocument claims = JsonDocument.Parse(Convert.FromBase64String(payload));
        return claims.RootElement.TryGetProperty("email", out JsonElement email)
            && email.ValueKind == JsonValueKind.String ? email.GetString() : null;
    }

    private static string? Copilot(string roaming)
    {
        string? configured = Environment.GetEnvironmentVariable("GH_CONFIG_DIR");
        string folder = string.IsNullOrWhiteSpace(configured) ? Path.Combine(roaming, "GitHub CLI") : configured;
        string path = Path.Combine(folder, "hosts.yml");
        if (!File.Exists(path) || new FileInfo(path).Length > MaximumFileBytes) return null;

        // hosts.yml lists each host at the top level with its signed-in "user:" one level below.
        bool inGitHub = false;
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.TrimStart().StartsWith('#')) continue;
            if (!char.IsWhiteSpace(line[0]))
            {
                inGitHub = line.TrimEnd() == "github.com:";
                continue;
            }

            string trimmed = line.Trim();
            int indent = line.Length - line.TrimStart().Length;
            if (inGitHub && indent <= 4 && trimmed.StartsWith("user:", StringComparison.Ordinal))
                return trimmed["user:".Length..].Trim().Trim('"', '\'');
        }

        return null;
    }

    private static string? Grok(string home)
    {
        string grokHome = GrokQuotaRuntime.ResolveHome(Environment.GetEnvironmentVariable("GROK_HOME"), home);
        using JsonDocument? document = ReadJson(Path.Combine(grokHome, "auth.json"));
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object) return null;
        string? fallback = null;
        foreach (JsonProperty entry in document.RootElement.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object
                || !entry.Value.TryGetProperty("email", out JsonElement email)
                || email.ValueKind != JsonValueKind.String)
                continue;
            if (entry.Name.StartsWith("https://auth.x.ai", StringComparison.Ordinal)) return email.GetString();
            fallback ??= email.GetString();
        }

        return fallback;
    }

    private static string? Cursor(string roaming)
    {
        string path = CursorUsagePaths.ResolveStateDatabasePath(roaming);
        if (!File.Exists(path)) return null;
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM ItemTable WHERE key = 'cursorAuth/cachedEmail' LIMIT 1";
        command.CommandTimeout = 5;
        return command.ExecuteScalar() switch
        {
            string text => text,
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            _ => null,
        };
    }

    private static JsonDocument? ReadJson(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > MaximumFileBytes) return null;
        return JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
    }
}
