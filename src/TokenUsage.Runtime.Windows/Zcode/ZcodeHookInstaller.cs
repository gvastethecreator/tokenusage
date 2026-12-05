using System.Text.Json.Nodes;
using TokenUsage.Providers.Zcode;

namespace TokenUsage.Runtime.Windows.Zcode;

public enum ZcodeHookInstallationStatus
{
    NotInstalled,
    Installed,
    Incomplete,
}

/// <summary>
/// Registers TokenUsage in ZCode's documented user hook configuration. The
/// Stop hook is an async command trigger only: TokenUsage discards the event
/// payload and refreshes its own local usage stores. No prompt, response, or
/// transcript data is read or stored.
/// </summary>
public sealed class ZcodeHookInstaller
{
    public const string HookCommand = "tokenusage";
    public const int HookTimeoutMilliseconds = 60_000;

    private const string FileLabel = "ZCode config.json";
    private readonly string _configPath;
    private readonly string _zcodeHome;

    public ZcodeHookInstaller(
        string? homeDirectory = null,
        string? zcodeHomeOverride = null)
    {
        _zcodeHome = ZcodeUsagePaths.ResolveConfiguredHome(
            homeDirectory,
            zcodeHomeOverride ?? Environment.GetEnvironmentVariable("ZCODE_HOME"));
        _configPath = Path.Combine(_zcodeHome, "cli", "config.json");
    }

    public string ConfigPath => _configPath;

    /// <summary>True when a ZCode installation exists for this user.</summary>
    public bool IsProviderDetected => Directory.Exists(_zcodeHome);

    public ZcodeHookInstallationStatus GetStatus()
    {
        if (!JsonConfigDocument.TryRead(ReadDocumentForUpdate, out JsonObject? document) || document is null)
        {
            return ZcodeHookInstallationStatus.NotInstalled;
        }

        if (FindRegistration(document!) is null)
        {
            return ZcodeHookInstallationStatus.NotInstalled;
        }

        return document!["hooks"] is JsonObject hooks
            && hooks["enabled"] is JsonValue enabled
            && enabled.TryGetValue(out bool enabledValue)
            && enabledValue
            ? ZcodeHookInstallationStatus.Installed
            : ZcodeHookInstallationStatus.Incomplete;
    }

    public void Install()
    {
        JsonObject document = ReadDocumentForUpdate();
        JsonObject hooks = JsonConfigDocument.GetOrCreateObject(document, "hooks", FileLabel);
        hooks["enabled"] = true;
        JsonObject events = JsonConfigDocument.GetOrCreateObject(hooks, "events", FileLabel);
        JsonArray stop = JsonConfigDocument.GetOrCreateArray(events, "Stop", FileLabel);
        if (FindRegistration(document) is null)
        {
            stop.Add(new JsonObject
            {
                ["matcher"] = "",
                ["hooks"] = new JsonArray(CreateRegistration()),
            });
        }

        JsonConfigDocument.WriteAtomically(_configPath, JsonConfigDocument.Serialize(document));
    }

    public void Uninstall()
    {
        if (!File.Exists(_configPath))
        {
            return;
        }

        JsonObject document = ReadDocumentForUpdate();
        bool changed = false;
        while (FindRegistration(document) is { } registration)
        {
            if (registration.Parent is JsonArray entries
                && entries.Parent is JsonObject group)
            {
                entries.Remove(registration);
                changed = true;
                if (entries.Count == 0
                    && group.Parent is JsonArray stop)
                {
                    stop.Remove(group);
                }
            }
            else
            {
                break;
            }
        }

        if (document["hooks"] is JsonObject hooks
            && hooks["events"] is JsonObject events
            && events["Stop"] is JsonArray stopEvents
            && stopEvents.Count == 0)
        {
            events.Remove("Stop");
            changed = true;
        }

        if (changed)
        {
            JsonConfigDocument.WriteAtomically(_configPath, JsonConfigDocument.Serialize(document));
        }
    }

    private static JsonObject CreateRegistration() => new()
    {
        ["type"] = "command",
        ["command"] = HookCommand,
        ["args"] = new JsonArray("zcode", "stop-hook"),
        ["async"] = true,
        ["enabled"] = true,
        ["timeoutMs"] = HookTimeoutMilliseconds,
    };

    private static JsonNode? FindRegistration(JsonObject document)
    {
        if (document["hooks"] is not JsonObject hooks
            || hooks["events"] is not JsonObject events
            || events["Stop"] is not JsonArray stop)
        {
            return null;
        }

        foreach (JsonNode? group in stop)
        {
            if (group is not JsonObject groupObject
                || groupObject["hooks"] is not JsonArray entries)
            {
                continue;
            }

            foreach (JsonNode? entry in entries)
            {
                if (entry is not JsonObject entryObject
                    || entryObject["command"] is not JsonValue command
                    || !command.TryGetValue(out string? configuredCommand)
                    || !string.Equals(
                        configuredCommand,
                        HookCommand,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entryObject["args"] is JsonArray args
                    && args.Count > 0
                    && args[0] is JsonValue firstArgument
                    && firstArgument.TryGetValue(out string? argument)
                    && string.Equals(argument, "zcode", StringComparison.Ordinal))
                {
                    return entry;
                }
            }
        }

        return null;
    }

    private JsonObject ReadDocumentForUpdate() =>
        JsonConfigDocument.ReadForUpdate(
            _configPath,
            () => new JsonObject(),
            "ZCode config.json must contain a JSON object.");
}
