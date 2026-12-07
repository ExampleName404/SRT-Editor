using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrtEditor;

internal static class EditorPreferences
{
    private static string SettingsPath => AppPaths.SettingsPath;
    private static readonly object WriteGate = new();

    public static bool ReadSplitTimeInput()
        => ReadSettings()["splitTimeInput"] is JsonValue value && value.TryGetValue<bool>(out bool split) && split;

    public static bool ReadMagneticSnap()
        => ReadSettings()["magneticSnap"] is JsonValue value && value.TryGetValue<bool>(out bool enabled) && enabled;

    public static string? ReadWhisperModelId() => ReadString("whisperModel");

    public static string? ReadWhisperModelDirectory() => ReadString("whisperModelDirectory");

    public static void SaveSplitTimeInput(bool splitTimeInput) =>
        Save(settings => settings["splitTimeInput"] = splitTimeInput);

    public static void SaveMagneticSnap(bool enabled) =>
        Save(settings => settings["magneticSnap"] = enabled);

    public static void SaveWhisperModelId(string id) =>
        Save(settings => settings["whisperModel"] = id);

    public static void SaveWhisperModelDirectory(string? directory) =>
        Save(settings =>
        {
            if (directory is null)
                settings.Remove("whisperModelDirectory");
            else
                settings["whisperModelDirectory"] = directory;
        });

    public static bool Reset()
    {
        lock (WriteGate)
        {
            string path = SettingsPath;
            if (!File.Exists(path))
                return false;

            File.Delete(path);
            return true;
        }
    }

    private static string? ReadString(string key) =>
        ReadSettings()[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonObject ReadSettings()
    {
        try
        {
            using var stream = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonNode.Parse(stream) as JsonObject ?? new();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    private static void Save(Action<JsonObject> update)
    {
        lock (WriteGate)
        {
            var settings = ReadSettings();
            update(settings);
            Write(settings);
        }
    }

    private static void Write(JsonObject settings)
    {
        string path = SettingsPath;
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        bool ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                JsonSerializer.Serialize(stream, settings);
            }
            File.Move(temporary, path, overwrite: true);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
