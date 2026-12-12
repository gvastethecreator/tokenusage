using System.Text.Json;
using TokenUsage.Core.Storage;

namespace TokenUsage.Core.Appearance;

public sealed partial class AppearanceSettingsStore
{
    private static AppearanceSettings ReadDocument(JsonElement root, int transparencyAmount, bool readMaterial = false) => new(
        ReadRequiredEnum<AppThemeMode>(root, "theme"),
        ReadRequiredEnum<AppDensityMode>(root, "density"),
        transparencyAmount,
        ReadRequiredEnum<UsageDisplayMode>(root, "usageDisplay"),
        ReadRequiredEnum<ResetTimeDisplayMode>(root, "resetTimeDisplay"),
        ReadRequiredEnum<DashboardVisualizationMode>(root, "dashboardVisualization"),
        ReadTrayPopover(root),
        root.TryGetProperty("quotaDisplay", out _)
            ? ReadRequiredEnum<QuotaDisplayStyle>(root, "quotaDisplay") : QuotaDisplayStyle.Rings,
        readMaterial ? ReadRequiredEnum<BackdropType>(root, "backdropType") : BackdropType.Acrylic,
        readMaterial ? ReadSurfaceTint(root) : SurfaceTintSettings.Default,
        ReadOptionalInt32(root, "dashboardPeriodDays", AppearanceSettings.DefaultDashboardPeriodDays));

    private static SurfaceTintSettings ReadSurfaceTint(JsonElement root)
    {
        if (!root.TryGetProperty("surfaceTint", out JsonElement tint) || tint.ValueKind != JsonValueKind.Object
            || !tint.TryGetProperty("strength", out JsonElement strength) || !strength.TryGetInt32(out int amount)
            || !tint.TryGetProperty("customRgb", out JsonElement rgb) || !rgb.TryGetUInt32(out uint color))
            throw new AppearanceDocumentFormatException();
        return new(ReadRequiredEnum<SurfaceTintSource>(tint, "source"), amount, color);
    }

    private static int ReadTransparencyAmount(JsonElement root)
    {
        EnsureObject(root);
        if (!root.TryGetProperty("transparencyAmount", out JsonElement value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int amount))
        {
            throw new AppearanceDocumentFormatException();
        }

        return amount;
    }

    // Schema 5 stored an on/off switch; on maps to the default amount and off to 0.
    private static int ReadLegacyTransparency(JsonElement root) =>
        ReadRequiredBoolean(root, "increaseTransparency")
            ? AppearanceSettings.DefaultTransparencyAmount
            : AppearanceSettings.MinTransparencyAmount;

    private static TrayPopoverSettings ReadTrayPopover(JsonElement root)
    {
        EnsureObject(root);
        if (!root.TryGetProperty("trayPopover", out JsonElement popover))
        {
            throw new AppearanceDocumentFormatException();
        }

        EnsureObject(popover);
        if (!popover.TryGetProperty("providerCount", out JsonElement count)
            || !count.TryGetInt32(out int providerCount))
        {
            throw new AppearanceDocumentFormatException();
        }

        try
        {
            return new TrayPopoverSettings(
                ReadRequiredEnum<TrayPopoverMetric>(popover, "primaryMetric"),
                ReadRequiredEnum<TrayPopoverMetric>(popover, "secondaryMetric"),
                providerCount,
                ReadRequiredBoolean(popover, "showProviderName"),
                isEnabled: ReadRequiredBoolean(popover, "isEnabled"),
                hoverDelayMilliseconds: ReadOptionalInt32(
                    popover, "hoverDelayMilliseconds", TrayPopoverSettings.DefaultHoverDelayMilliseconds));
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new AppearanceDocumentFormatException();
        }
    }

    private static TEnum ReadRequiredEnum<TEnum>(JsonElement root, string propertyName)
        where TEnum : struct, Enum
    {
        EnsureObject(root);
        if (!root.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            throw new AppearanceDocumentFormatException();
        }

        return ParseEnum<TEnum>(value.GetString());
    }

    private static TEnum ParseEnum<TEnum>(string? value)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Enum.TryParse(value, ignoreCase: true, out TEnum parsed)
            || !Enum.IsDefined(parsed))
        {
            throw new AppearanceDocumentFormatException();
        }

        return parsed;
    }

    private static bool ReadRequiredBoolean(JsonElement root, string propertyName)
    {
        EnsureObject(root);
        if (!root.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new AppearanceDocumentFormatException();
        }

        return value.GetBoolean();
    }

    private static int ReadOptionalInt32(JsonElement root, string propertyName, int defaultValue)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value))
        {
            return defaultValue;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
        {
            throw new AppearanceDocumentFormatException();
        }

        return number;
    }

    private static bool ReadOptionalBoolean(
        JsonElement root,
        string propertyName,
        bool defaultValue)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value))
        {
            return defaultValue;
        }

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new AppearanceDocumentFormatException();
        }

        return value.GetBoolean();
    }

    private static int ReadSchemaVersion(JsonElement root)
    {
        EnsureObject(root);
        if (!root.TryGetProperty("schemaVersion", out JsonElement value))
        {
            return 0;
        }

        if (!value.TryGetInt32(out int version) || version < 1)
        {
            throw new AppearanceDocumentFormatException();
        }

        return version;
    }

    private static void EnsureObject(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new AppearanceDocumentFormatException();
        }
    }

    private static byte[] Serialize(AppearanceSettings settings)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(
            stream,
            new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("theme", ToStorageValue(settings.Theme));
            writer.WriteString("density", ToStorageValue(settings.Density));
            writer.WriteNumber("transparencyAmount", settings.TransparencyAmount);
            writer.WriteString("backdropType", ToStorageValue(settings.BackdropType));
            writer.WriteStartObject("surfaceTint");
            writer.WriteString("source", ToStorageValue(settings.SurfaceTint.Source));
            writer.WriteNumber("strength", settings.SurfaceTint.Strength);
            writer.WriteNumber("customRgb", settings.SurfaceTint.CustomRgb);
            writer.WriteEndObject();
            writer.WriteString("usageDisplay", ToStorageValue(settings.UsageDisplay));
            writer.WriteString("resetTimeDisplay", ToStorageValue(settings.ResetTimeDisplay));
            writer.WriteString("quotaDisplay", ToStorageValue(settings.QuotaDisplay));
            writer.WriteString(
                "dashboardVisualization",
                ToStorageValue(settings.DashboardVisualization));
            writer.WriteNumber("dashboardPeriodDays", settings.DashboardPeriodDays);
            writer.WriteStartObject("trayPopover");
            writer.WriteString(
                "primaryMetric",
                ToStorageValue(settings.TrayPopover.PrimaryMetric));
            writer.WriteString(
                "secondaryMetric",
                ToStorageValue(settings.TrayPopover.SecondaryMetric));
            writer.WriteNumber("providerCount", settings.TrayPopover.ProviderCount);
            writer.WriteBoolean("showProviderName", settings.TrayPopover.ShowProviderName);
            writer.WriteBoolean("isEnabled", settings.TrayPopover.IsEnabled);
            writer.WriteNumber("hoverDelayMilliseconds", settings.TrayPopover.HoverDelayMilliseconds);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static string ToStorageValue<TEnum>(TEnum value)
        where TEnum : struct, Enum =>
        value.ToString().ToLowerInvariant();

    private static JsonDocument Parse(byte[] bytes) => JsonDocument.Parse(
        VersionedDocumentFile.RemoveUtf8Preamble(bytes),
        new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
}
