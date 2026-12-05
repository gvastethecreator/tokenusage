using System.Text;
using System.Text.Json.Nodes;
using TokenUsage.Providers.Cursor;

namespace TokenUsage.Runtime.Windows.Cursor;

public enum CursorHookInstallationStatus
{
    NotInstalled,
    Installed,
    Incomplete,
}

public sealed class CursorHookInstaller
{
    private const string FileLabel = "Cursor hooks.json";
    private const string ScriptFileName = "tokenusage-stop.ps1";
    private const string ResourceName =
        "TokenUsage.Runtime.Windows.Cursor.CursorStopHook.ps1";
    private readonly string _cursorHome;
    private readonly string _hooksPath;
    private readonly string _scriptPath;

    public CursorHookInstaller(string? homeDirectory = null)
    {
        _cursorHome = CursorUsagePaths.ResolveCursorHome(homeDirectory);
        _hooksPath = Path.Combine(_cursorHome, "hooks.json");
        _scriptPath = Path.Combine(_cursorHome, "hooks", ScriptFileName);
    }

    public string HooksPath => _hooksPath;

    public string ScriptPath => _scriptPath;

    /// <summary>True when a Cursor profile exists for this user.</summary>
    public bool IsProviderDetected => Directory.Exists(_cursorHome);

    public CursorHookInstallationStatus GetStatus()
    {
        bool hasScript = File.Exists(_scriptPath);
        bool hasRegistration = JsonConfigDocument.TryRead(ReadDocumentForUpdate, out JsonObject? document)
            && FindRegistration(document!) is not null;
        return (hasScript, hasRegistration) switch
        {
            (true, true) => CursorHookInstallationStatus.Installed,
            (false, false) => CursorHookInstallationStatus.NotInstalled,
            _ => CursorHookInstallationStatus.Incomplete,
        };
    }

    public void Install()
    {
        JsonObject document = ReadDocumentForUpdate();
        JsonObject hooks = JsonConfigDocument.GetOrCreateObject(document, "hooks", FileLabel);
        JsonArray stop = JsonConfigDocument.GetOrCreateArray(hooks, "stop", FileLabel);
        if (FindRegistration(document) is null)
        {
            stop.Add(new JsonObject
            {
                ["command"] = CreateCommand(),
                ["timeout"] = 5,
            });
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_scriptPath)!);
        using Stream resource = typeof(CursorHookInstaller).Assembly
            .GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The Cursor hook resource is missing.");
        using var reader = new StreamReader(resource, Encoding.UTF8, true);
        JsonConfigDocument.WriteAtomically(_scriptPath, reader.ReadToEnd());
        JsonConfigDocument.WriteAtomically(
            _hooksPath,
            JsonConfigDocument.Serialize(document));
    }

    public void Uninstall()
    {
        JsonObject document = ReadDocumentForUpdate();
        JsonNode? registration = FindRegistration(document);
        bool changed = registration is not null;
        if (registration?.Parent is JsonArray stop)
        {
            stop.Remove(registration);
        }

        while (FindRefreshRegistration(document) is { } refreshRegistration)
        {
            if (refreshRegistration.Parent is JsonArray refreshStop)
            {
                refreshStop.Remove(refreshRegistration);
                changed = true;
            }
            else
            {
                break;
            }
        }

        if (changed)
        {
            JsonConfigDocument.WriteAtomically(
                _hooksPath,
                JsonConfigDocument.Serialize(document));
        }

        if (File.Exists(_scriptPath))
        {
            File.Delete(_scriptPath);
        }
    }

    /// <summary>
    /// Registers the refresh trigger in Cursor's stop hooks. The trigger
    /// detaches immediately and never reads the event payload.
    /// </summary>
    public void InstallRefreshHook()
    {
        JsonObject document = ReadDocumentForUpdate();
        JsonObject hooks = JsonConfigDocument.GetOrCreateObject(document, "hooks", FileLabel);
        JsonArray stop = JsonConfigDocument.GetOrCreateArray(hooks, "stop", FileLabel);
        if (FindRefreshRegistration(document) is null)
        {
            stop.Add(new JsonObject
            {
                ["command"] = HookTriggerCommand.DetachedRefresh,
                ["timeout"] = 30,
            });
        }

        JsonConfigDocument.WriteAtomically(
            _hooksPath,
            JsonConfigDocument.Serialize(document));
    }

    public CursorHookInstallationStatus GetRefreshStatus()
    {
        if (!JsonConfigDocument.TryRead(ReadDocumentForUpdate, out JsonObject? document) || document is null)
        {
            return CursorHookInstallationStatus.NotInstalled;
        }

        return FindRefreshRegistration(document) is not null
            ? CursorHookInstallationStatus.Installed
            : CursorHookInstallationStatus.NotInstalled;
    }

    private static JsonNode? FindRefreshRegistration(JsonObject document)
    {
        if (document["hooks"] is not JsonObject hooks
            || hooks["stop"] is not JsonArray stop)
        {
            return null;
        }

        return stop.FirstOrDefault(node =>
            node is JsonObject item
            && item["command"] is JsonValue value
            && value.TryGetValue(out string? configuredCommand)
            && configuredCommand.Contains("tokenusage", StringComparison.OrdinalIgnoreCase)
            && configuredCommand.Contains("'hook','stop'", StringComparison.Ordinal));
    }

    private JsonObject ReadDocumentForUpdate() =>
        JsonConfigDocument.ReadForUpdate(
            _hooksPath,
            () => new JsonObject { ["version"] = 1 },
            "Cursor hooks.json must contain a JSON object.");

    private JsonNode? FindRegistration(JsonObject document)
    {
        if (document["hooks"] is not JsonObject hooks
            || hooks["stop"] is not JsonArray stop)
        {
            return null;
        }

        string command = CreateCommand();
        return stop.FirstOrDefault(node =>
            node is JsonObject item
            && item["command"] is JsonValue value
            && value.TryGetValue(out string? configuredCommand)
            && string.Equals(
                configuredCommand,
                command,
                StringComparison.OrdinalIgnoreCase));
    }

    private string CreateCommand() =>
        $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{_scriptPath}\"";
}
