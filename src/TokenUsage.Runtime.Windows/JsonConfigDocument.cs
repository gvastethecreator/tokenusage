using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TokenUsage.Runtime.Windows;

/// <summary>
/// Reads and writes the JSON config files that hook installers edit in other tools' folders.
/// Output is indented UTF-8 without a BOM, ends with a newline, and replaces the file through a
/// temporary sibling. Each caller names the file in its error messages.
/// </summary>
internal static class JsonConfigDocument
{
    /// <summary>
    /// Reads <paramref name="path"/> as a JSON object. A missing file, and a blank one when
    /// <paramref name="blankIsMissing"/> is set, yields <paramref name="createMissing"/>.
    /// </summary>
    public static JsonObject ReadForUpdate(
        string path,
        Func<JsonObject> createMissing,
        string notAnObjectMessage,
        bool blankIsMissing = false,
        JsonDocumentOptions documentOptions = default)
    {
        if (!File.Exists(path))
        {
            return createMissing();
        }

        string json = File.ReadAllText(path, Encoding.UTF8);
        if (blankIsMissing && string.IsNullOrWhiteSpace(json))
        {
            return createMissing();
        }

        return JsonNode.Parse(json, documentOptions: documentOptions) as JsonObject
            ?? throw new InvalidDataException(notAnObjectMessage);
    }

    /// <summary>Runs <paramref name="read"/> and reports an unreadable or invalid file as false.</summary>
    public static bool TryRead(Func<JsonObject> read, out JsonObject? document)
    {
        document = null;
        try
        {
            document = read();
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                           or UnauthorizedAccessException
                                           or JsonException
                                           or InvalidDataException)
        {
            return false;
        }
    }

    public static string Serialize(JsonObject document) =>
        document.ToJsonString(new JsonSerializerOptions { WriteIndented = true })
        + Environment.NewLine;

    /// <summary>Returns the object at <paramref name="name"/>, adding an empty one when absent.</summary>
    public static JsonObject GetOrCreateObject(JsonObject owner, string name, string fileLabel)
    {
        if (owner[name] is JsonObject existing)
        {
            return existing;
        }

        if (owner[name] is not null)
        {
            throw new InvalidDataException($"{fileLabel} '{name}' must be an object.");
        }

        var created = new JsonObject();
        owner[name] = created;
        return created;
    }

    /// <summary>Returns the array at <paramref name="name"/>, adding an empty one when absent.</summary>
    public static JsonArray GetOrCreateArray(JsonObject owner, string name, string fileLabel)
    {
        if (owner[name] is JsonArray existing)
        {
            return existing;
        }

        if (owner[name] is not null)
        {
            throw new InvalidDataException($"{fileLabel} '{name}' must be an array.");
        }

        var created = new JsonArray();
        owner[name] = created;
        return created;
    }

    public static void WriteAtomically(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, content, new UTF8Encoding(false));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
