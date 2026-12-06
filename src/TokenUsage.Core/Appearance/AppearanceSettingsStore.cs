using System.Text.Json;
using TokenUsage.Core.Storage;

namespace TokenUsage.Core.Appearance;

public sealed partial class AppearanceSettingsStore
{
    public const int SchemaVersion = 7;
    private const int AmountSchemaVersion = 6;

    /// <summary>
    /// The shipped schema that stored transparency as the <c>increaseTransparency</c> switch.
    /// Loading it migrates the document to <see cref="SchemaVersion"/> once.
    /// </summary>
    public const int LegacySchemaVersion = 5;
    public const string DefaultFileName = "appearance.v1.json";
    public const int MaxDocumentBytes = 16 * 1024;
    public const int MaxJsonDepth = 8;

    private readonly VersionedDocumentFile _document;

    public AppearanceSettingsStore(string documentPath, TimeProvider? clock = null)
    {
        _document = new VersionedDocumentFile(
            documentPath,
            mutexNamePrefix: "TokenUsage.AppearanceSettingsStore",
            clock ?? TimeProvider.System,
            lockTimeoutMessage: "Timed out while waiting for the appearance settings lock.");
    }

    public string DocumentPath => _document.DocumentPath;

    public Task<AppearanceSettingsLoadResult> LoadAsync(
        CancellationToken cancellationToken = default) =>
        _document.RunLockedAsync(LoadCore, cancellationToken);

    public Task<AppearanceSettingsSaveResult> SaveAsync(
        AppearanceSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _document.RunLockedAsync(() => SaveCore(settings), cancellationToken);
    }

    private AppearanceSettingsLoadResult LoadCore()
    {
        if (!_document.Exists)
        {
            return AppearanceSettingsLoadResult.Defaults.Instance;
        }

        try
        {
            byte[] bytes = _document.ReadBoundedBytes(MaxDocumentBytes);
            using JsonDocument parsed = Parse(bytes);
            int version = ReadSchemaVersion(parsed.RootElement);
            if (version > SchemaVersion)
            {
                return new AppearanceSettingsLoadResult.UnsupportedVersion(version);
            }

            // Schema 5 is the first shipped schema; an older document is set aside like any
            // other unreadable file, byte for byte, and the defaults apply.
            AppearanceSettings settings = version switch
            {
                SchemaVersion => ReadDocument(parsed.RootElement, ReadTransparencyAmount(parsed.RootElement), readMaterial: true),
                AmountSchemaVersion => ReadDocument(parsed.RootElement, ReadTransparencyAmount(parsed.RootElement)),
                LegacySchemaVersion => ReadDocument(parsed.RootElement, ReadLegacyTransparency(parsed.RootElement)),
                _ => throw new AppearanceDocumentFormatException(),
            };
            if (version < SchemaVersion)
            {
                MigrateLegacyDocument(settings);
            }

            return new AppearanceSettingsLoadResult.Loaded(settings);
        }
        catch (Exception exception) when (IsInvalidDocument(exception))
        {
            return QuarantineCorrupt();
        }
    }

    /// <summary>
    /// Rewrites a shipped schema 5 or 6 document in the current schema. A failed write keeps the readable
    /// legacy file, so the next load or save migrates it instead.
    /// </summary>
    private void MigrateLegacyDocument(AppearanceSettings settings)
    {
        try
        {
            _document.WriteAtomically(Serialize(settings), MaxDocumentBytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private AppearanceSettingsSaveResult SaveCore(AppearanceSettings settings)
    {
        int? existingVersion = ProbeExistingSchemaVersion();
        if (existingVersion > SchemaVersion)
        {
            return new AppearanceSettingsSaveResult.RefusedUnsupportedVersion(
                existingVersion.Value);
        }

        byte[] bytes = Serialize(settings);
        _document.WriteAtomically(bytes, MaxDocumentBytes);
        return AppearanceSettingsSaveResult.Saved.Instance;
    }

    private int? ProbeExistingSchemaVersion()
    {
        if (!_document.Exists)
        {
            return null;
        }

        try
        {
            byte[] bytes = _document.ReadBoundedBytes(MaxDocumentBytes);
            using JsonDocument parsed = Parse(bytes);
            int version = ReadSchemaVersion(parsed.RootElement);
            _ = version switch
            {
                SchemaVersion => ReadDocument(parsed.RootElement, ReadTransparencyAmount(parsed.RootElement), readMaterial: true),
                AmountSchemaVersion => ReadDocument(parsed.RootElement, ReadTransparencyAmount(parsed.RootElement)),
                LegacySchemaVersion => ReadDocument(parsed.RootElement, ReadLegacyTransparency(parsed.RootElement)),
                > SchemaVersion => null,
                _ => throw new AppearanceDocumentFormatException(),
            };
            return version;
        }
        catch (Exception exception) when (IsInvalidDocument(exception))
        {
            throw new InvalidOperationException(
                "The existing appearance settings cannot be replaced safely.",
                exception);
        }
    }

    private AppearanceSettingsLoadResult.Corrupt QuarantineCorrupt() =>
        new(_document.QuarantineCorrupt());

    private static bool IsInvalidDocument(Exception exception) => exception is
        JsonException
        or AppearanceDocumentFormatException
        or VersionedDocumentFormatException
        or ArgumentException
        or InvalidOperationException
        or NotSupportedException
        or OverflowException;

    private sealed class AppearanceDocumentFormatException : Exception;
}

public abstract class AppearanceSettingsLoadResult
{
    private AppearanceSettingsLoadResult()
    {
    }

    public sealed class Defaults : AppearanceSettingsLoadResult
    {
        public static Defaults Instance { get; } = new();

        private Defaults()
        {
        }
    }

    public sealed class Loaded : AppearanceSettingsLoadResult
    {
        public Loaded(AppearanceSettings settings)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public AppearanceSettings Settings { get; }
    }

    public sealed class Corrupt : AppearanceSettingsLoadResult
    {
        public Corrupt(string quarantineFileName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(quarantineFileName);
            if (quarantineFileName.IndexOfAny(['/', '\\', ':']) >= 0)
            {
                throw new ArgumentException(
                    "The quarantine value must be a file name.",
                    nameof(quarantineFileName));
            }

            QuarantineFileName = quarantineFileName;
        }

        public string QuarantineFileName { get; }
    }

    public sealed class UnsupportedVersion : AppearanceSettingsLoadResult
    {
        public UnsupportedVersion(int schemaVersion)
        {
            SchemaVersion = schemaVersion;
        }

        public int SchemaVersion { get; }
    }
}

public abstract class AppearanceSettingsSaveResult
{
    private AppearanceSettingsSaveResult()
    {
    }

    public sealed class Saved : AppearanceSettingsSaveResult
    {
        public static Saved Instance { get; } = new();

        private Saved()
        {
        }
    }

    public sealed class RefusedUnsupportedVersion : AppearanceSettingsSaveResult
    {
        public RefusedUnsupportedVersion(int schemaVersion)
        {
            SchemaVersion = schemaVersion;
        }

        public int SchemaVersion { get; }
    }
}
