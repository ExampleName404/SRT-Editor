using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrtEditor;

internal readonly record struct WindowBounds(double Left, double Top, double Width, double Height, bool IsMaximized);

internal readonly record struct MainLayoutPreferences(
    bool AudioPanelOpen,
    double? AudioPanelRatio,
    double? SubtitlesListRatio,
    double? AudioWaveRatio);

internal static class EditorPreferences
{
    internal const double DefaultAudioVolume = 0.8;
    internal const double DefaultGlassTransparency = 0.50;
    internal const bool DefaultCheckUpdatesOnStartup = true;
    internal const double DefaultSubtitlesListRatio = 1.65 / 2.65;
    internal const double DefaultAudioWaveRatio = 1.45 / 2.30;
    internal const double DefaultAudioPanelRatio = 0.24;

    internal const double MinAudioPanelRatio = 0.15;
    internal const double MaxAudioPanelRatio = 0.70;
    internal const double MinSubtitlesListRatio = 0.25;
    internal const double MaxSubtitlesListRatio = 0.85;
    internal const double MinAudioWaveRatio = 0.35;
    internal const double MaxAudioWaveRatio = 0.85;

    private static string SettingsPath => AppPaths.SettingsPath;
    private static readonly object WriteGate = new();

    public static bool ReadSplitTimeInput()
        => ReadSettings()["splitTimeInput"] is JsonValue value && value.TryGetValue<bool>(out bool split) && split;

    public static bool ReadMagneticSnap()
        => ReadSettings()["magneticSnap"] is JsonValue value && value.TryGetValue<bool>(out bool enabled) && enabled;

    public static bool ReadCheckUpdatesOnStartup()
        => ReadSettings()["checkUpdatesOnStartup"] is JsonValue value && value.TryGetValue<bool>(out bool enabled)
            ? enabled
            : DefaultCheckUpdatesOnStartup;

    public static string? ReadSkippedUpdateVersion() => ReadNonEmptyString("skippedUpdateVersion");

    public static string? ReadUpdateEtag() => ReadNonEmptyString("updateEtag");

    public static string? ReadCachedUpdateReleaseJson() => ReadNonEmptyString("updateReleaseCache");

    public static string? ReadWhisperModelId() => ReadString("whisperModel");

    public static string? ReadWhisperModelDirectory() => ReadString("whisperModelDirectory");

    public static string? ReadThemeId() => ReadNonEmptyString("theme");

    public static double ReadAudioVolume()
    {
        if (TryGetFiniteDouble(ReadSettings()["audioVolume"], out double volume))
            return Math.Clamp(volume, 0.0, 1.0);

        return DefaultAudioVolume;
    }

    public static double ReadGlassTransparency()
    {
        if (TryGetFiniteDouble(ReadSettings()["glassTransparency"], out double transparency))
            return Math.Clamp(transparency, 0.0, 1.0);

        return DefaultGlassTransparency;
    }

    public static WindowBounds? ReadWindowBounds(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;

        if (ReadSettings()["windows"] is not JsonObject windows ||
            windows[key] is not JsonObject entry)
            return null;

        if (!TryGetFiniteDouble(entry["left"], out double left) ||
            !TryGetFiniteDouble(entry["top"], out double top) ||
            !TryGetFiniteDouble(entry["width"], out double width) ||
            !TryGetFiniteDouble(entry["height"], out double height) ||
            width <= 0 || height <= 0)
            return null;

        bool maximized = entry["maximized"] is JsonValue maxVal &&
            maxVal.TryGetValue<bool>(out bool maxFlag) && maxFlag;

        return new WindowBounds(left, top, width, height, maximized);
    }

    public static MainLayoutPreferences ReadMainLayout()
    {
        if (ReadSettings()["layout"] is not JsonObject layout)
            return default;

        bool audioOpen = layout["audioPanelOpen"] is JsonValue openVal &&
            openVal.TryGetValue<bool>(out bool isOpen) && isOpen;

        double? audioRatio = TryGetFiniteDouble(layout["audioPanelRatio"], out double ar)
            ? Math.Clamp(ar, MinAudioPanelRatio, MaxAudioPanelRatio)
            : null;
        double? subtitlesRatio = TryGetFiniteDouble(layout["subtitlesListRatio"], out double sr)
            ? Math.Clamp(sr, MinSubtitlesListRatio, MaxSubtitlesListRatio)
            : null;
        double? waveRatio = TryGetFiniteDouble(layout["audioWaveRatio"], out double wr)
            ? Math.Clamp(wr, MinAudioWaveRatio, MaxAudioWaveRatio)
            : null;

        return new MainLayoutPreferences(audioOpen, audioRatio, subtitlesRatio, waveRatio);
    }

    public static string? ReadLastSrtFile() => ReadNonEmptyString("lastSrtFile");

    public static string? ReadLastAudioFile() => ReadNonEmptyString("lastAudioFile");

    public static string? ReadLastVoiceoverFile() => ReadNonEmptyString("lastVoiceoverFile");

    public static string? ReadLastDirectory() => ReadNonEmptyString("lastDirectory");

    public static string? ReadLastSrtDirectory() => ReadNonEmptyString("lastSrtDirectory");

    public static string? ReadLastAudioDirectory() => ReadNonEmptyString("lastAudioDirectory");

    public static string? ReadLastVoiceoverDirectory() => ReadNonEmptyString("lastVoiceoverDirectory");

    public static void SaveSplitTimeInput(bool splitTimeInput) =>
        Save(settings => settings["splitTimeInput"] = splitTimeInput);

    public static void SaveMagneticSnap(bool enabled) =>
        TrySave(settings => settings["magneticSnap"] = enabled);

    public static void SaveCheckUpdatesOnStartup(bool enabled) =>
        Save(settings => settings["checkUpdatesOnStartup"] = enabled);

    public static void SaveSkippedUpdateVersion(string? version) =>
        TrySave(settings =>
        {
            if (string.IsNullOrWhiteSpace(version))
                settings.Remove("skippedUpdateVersion");
            else
                settings["skippedUpdateVersion"] = version.Trim();
        });

    public static void SaveUpdateCache(string? etag, string? releaseJson) =>
        TrySave(settings =>
        {
            if (string.IsNullOrWhiteSpace(etag))
                settings.Remove("updateEtag");
            else
                settings["updateEtag"] = etag.Trim();

            if (string.IsNullOrWhiteSpace(releaseJson))
                settings.Remove("updateReleaseCache");
            else
                settings["updateReleaseCache"] = releaseJson;
        });

    public static void SaveWhisperModelId(string id) =>
        Save(settings => settings["whisperModel"] = id);

    public static void SaveThemeId(string id) =>
        Save(settings => settings["theme"] = id);

    public static void SaveGlassTransparency(double transparency) =>
        Save(settings => WriteGlassTransparency(settings, transparency));

    public static void TrySaveGlassTransparency(double transparency) =>
        TrySave(settings => WriteGlassTransparency(settings, transparency));

    public static void SaveWhisperModelDirectory(string? directory) =>
        Save(settings =>
        {
            if (directory is null)
                settings.Remove("whisperModelDirectory");
            else
                settings["whisperModelDirectory"] = directory;
        });

    public static void SaveAudioVolume(double volume) =>
        TrySave(settings => WriteAudioVolume(settings, volume));

    public static void SaveWindowBounds(string key, WindowBounds bounds)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        TrySave(settings => WriteWindowBounds(settings, key, bounds));
    }

    public static void SaveMainLayout(MainLayoutPreferences layout) =>
        TrySave(settings => WriteMainLayout(settings, layout));

    public static void SaveMainWindowState(WindowBounds? bounds, MainLayoutPreferences layout, double volume) =>
        TrySave(settings =>
        {
            if (bounds is { } validBounds)
                WriteWindowBounds(settings, "main", validBounds);
            WriteMainLayout(settings, layout);
            WriteAudioVolume(settings, volume);
        });

    public static void SaveLastSrtFile(string? filePath) =>
        SaveLastFile("lastSrtFile", "lastSrtDirectory", filePath);

    public static void SaveLastAudioFile(string? filePath) =>
        SaveLastFile("lastAudioFile", "lastAudioDirectory", filePath);

    public static void SaveLastVoiceoverFile(string? filePath) =>
        SaveLastFile("lastVoiceoverFile", "lastVoiceoverDirectory", filePath);

    public static string ResolveInitialDirectory(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            try
            {
                string full = Path.GetFullPath(candidate);
                if (Directory.Exists(full))
                    return full;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or
                                             PathTooLongException or IOException or UnauthorizedAccessException)
            {
            }
        }

        return "";
    }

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

    private static void SaveLastFile(string fileKey, string directoryKey, string? filePath)
    {
        string? normalized = NormalizeFullPath(filePath);
        TrySave(settings =>
        {
            if (normalized is null)
            {
                settings.Remove(fileKey);
                return;
            }

            settings[fileKey] = normalized;
            string? directory = Path.GetDirectoryName(normalized);
            if (!string.IsNullOrEmpty(directory))
            {
                settings[directoryKey] = directory;
                settings["lastDirectory"] = directory;
            }
        });
    }

    private static string? NormalizeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static void WriteAudioVolume(JsonObject settings, double volume)
    {
        double clamped = double.IsFinite(volume) ? Math.Clamp(volume, 0.0, 1.0) : DefaultAudioVolume;
        settings["audioVolume"] = Math.Round(clamped, 3);
    }

    private static void WriteGlassTransparency(JsonObject settings, double transparency)
    {
        double clamped = double.IsFinite(transparency) ? Math.Clamp(transparency, 0.0, 1.0) : DefaultGlassTransparency;
        settings["glassTransparency"] = Math.Round(clamped, 2);
    }

    private static void WriteWindowBounds(JsonObject settings, string key, WindowBounds bounds)
    {
        if (!double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top) ||
            !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
            bounds.Width <= 0 || bounds.Height <= 0)
            return;

        if (settings["windows"] is not JsonObject windows)
        {
            windows = new();
            settings["windows"] = windows;
        }

        windows[key] = new JsonObject
        {
            ["left"] = Math.Round(bounds.Left, 1),
            ["top"] = Math.Round(bounds.Top, 1),
            ["width"] = Math.Round(bounds.Width, 1),
            ["height"] = Math.Round(bounds.Height, 1),
            ["maximized"] = bounds.IsMaximized
        };
    }

    private static void WriteMainLayout(JsonObject settings, MainLayoutPreferences layout)
    {
        var layoutObj = settings["layout"] as JsonObject ?? new();
        settings["layout"] = layoutObj;

        layoutObj["audioPanelOpen"] = layout.AudioPanelOpen;
        SetOptionalRatio(layoutObj, "audioPanelRatio", layout.AudioPanelRatio, MinAudioPanelRatio, MaxAudioPanelRatio);
        SetOptionalRatio(layoutObj, "subtitlesListRatio", layout.SubtitlesListRatio, MinSubtitlesListRatio, MaxSubtitlesListRatio);
        SetOptionalRatio(layoutObj, "audioWaveRatio", layout.AudioWaveRatio, MinAudioWaveRatio, MaxAudioWaveRatio);
    }

    private static void SetOptionalRatio(JsonObject layoutObj, string key, double? value, double min, double max)
    {
        if (value is { } ratio && double.IsFinite(ratio))
            layoutObj[key] = Math.Round(Math.Clamp(ratio, min, max), 4);
        else
            layoutObj.Remove(key);
    }

    private static bool TryGetFiniteDouble(JsonNode? node, out double result)
    {
        result = 0;
        if (node is not JsonValue value)
            return false;

        if (value.TryGetValue(out double d) && double.IsFinite(d))
        {
            result = d;
            return true;
        }

        if (value.TryGetValue(out int i))
        {
            result = i;
            return true;
        }

        if (value.TryGetValue(out long l))
        {
            result = l;
            return true;
        }

        if (value.TryGetValue(out decimal dec))
        {
            result = (double)dec;
            return double.IsFinite(result);
        }

        return false;
    }

    private static string? ReadNonEmptyString(string key)
    {
        string? text = ReadString(key);
        return string.IsNullOrWhiteSpace(text) ? null : text;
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

    private static void TrySave(Action<JsonObject> update)
    {
        try
        {
            Save(update);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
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
