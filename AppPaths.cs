using System.IO;
using SrtEditor;

namespace SrtEditor;

internal readonly record struct LocalStorageSummary(
    bool HasSettings,
    int VersionCount,
    long VersionsBytes,
    int ModelCount,
    long ModelsBytes,
    bool HasCrashLog,
    long LogsAndTempBytes);

internal static class AppPaths
{
    private static readonly object InitGate = new();
    private static string? dataDirectoryOverride;
    private static bool legacyMigrated;

    public static string LegacyCacheDirectory => Path.Combine(AppContext.BaseDirectory, "cache");

    public static string DefaultDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SRT Editor");

    public static string DataDirectory
    {
        get
        {
            if (dataDirectoryOverride is { } testDirectory)
                return testDirectory;

            EnsureLegacyMigrated();
            return DefaultDataDirectory;
        }
    }

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static string VersionsDirectory => Path.Combine(DataDirectory, "versions");
    public static string DefaultModelsDirectory => Path.Combine(DataDirectory, "models");
    public static string ThemesDirectory => Path.Combine(DataDirectory, "themes");
    public static string CrashLogPath => Path.Combine(DataDirectory, "crash.log");
    public static string UpdatesDirectory => Path.Combine(DataDirectory, "updates");
    public static string UpdateLogPath => Path.Combine(DataDirectory, "update.log");
    public static string TempAudioDirectory => Path.Combine(Path.GetTempPath(), "SrtEditor", "audio");

    internal static void SetDataDirectoryForTests(string? path)
    {
        lock (InitGate)
        {
            dataDirectoryOverride = path;
            legacyMigrated = false;
        }
    }

    private static void EnsureLegacyMigrated()
    {
        if (Volatile.Read(ref legacyMigrated))
            return;

        lock (InitGate)
        {
            if (legacyMigrated || dataDirectoryOverride is not null)
                return;

            legacyMigrated = true;
            MigrateLegacyCacheIfNeeded(LegacyCacheDirectory, DefaultDataDirectory);
        }
    }

    internal static void MigrateLegacyCacheIfNeeded(string legacyDirectory, string targetDirectory)
    {
        if (!Directory.Exists(legacyDirectory) ||
            string.Equals(Path.GetFullPath(legacyDirectory), Path.GetFullPath(targetDirectory),
                StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            MoveFileIfMissing(
                Path.Combine(legacyDirectory, "settings.json"),
                Path.Combine(targetDirectory, "settings.json"));
            MoveFileIfMissing(
                Path.Combine(legacyDirectory, "crash.log"),
                Path.Combine(targetDirectory, "crash.log"));
            MoveDirectoryFilesIfMissing(
                Path.Combine(legacyDirectory, "versions"),
                Path.Combine(targetDirectory, "versions"));
            MoveDirectoryFilesIfMissing(
                Path.Combine(legacyDirectory, "models"),
                Path.Combine(targetDirectory, "models"));

            DeleteDirectoryIfEmpty(Path.Combine(legacyDirectory, "versions"));
            DeleteDirectoryIfEmpty(Path.Combine(legacyDirectory, "models"));
            DeleteDirectoryIfEmpty(legacyDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static LocalStorageSummary ReadSummary(string modelsDirectory)
    {
        bool hasSettings = File.Exists(SettingsPath);
        bool hasCrashLog = File.Exists(CrashLogPath);

        var (versionCount, versionsBytes) = MeasureFiles(VersionsDirectory, "*.srt-version.json");
        var (modelCount, modelsBytes) = MeasureKnownModels(modelsDirectory);

        long logsAndTemp = hasCrashLog ? SafeFileLength(CrashLogPath) : 0;
        if (File.Exists(UpdateLogPath))
            logsAndTemp += SafeFileLength(UpdateLogPath);
        logsAndTemp += MeasureFiles(TempAudioDirectory, "*").Bytes;
        logsAndTemp += MeasureFiles(UpdatesDirectory, "*").Bytes;

        return new LocalStorageSummary(
            hasSettings,
            versionCount,
            versionsBytes,
            modelCount,
            modelsBytes,
            hasCrashLog,
            logsAndTemp);
    }

    internal static int ClearDownloadedModels(string modelsDirectory)
    {
        if (!Directory.Exists(modelsDirectory))
            return 0;

        int deleted = 0;
        Exception? failure = null;

        foreach (var model in WhisperModel.Catalog)
        {
            string path = Path.Combine(modelsDirectory, model.FileName);
            if (!File.Exists(path))
                continue;

            try
            {
                File.Delete(path);
                deleted++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failure ??= exception;
            }
        }

        foreach (string partial in SafeEnumerateFiles(modelsDirectory, "*.download"))
        {
            try { File.Delete(partial); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        DeleteDirectoryIfEmpty(modelsDirectory);

        if (failure is not null)
            throw failure;

        return deleted;
    }

    internal static bool ClearCrashLog()
    {
        if (!File.Exists(CrashLogPath))
            return false;

        File.Delete(CrashLogPath);
        return true;
    }

    internal static bool ClearUpdateLog()
    {
        if (!File.Exists(UpdateLogPath))
            return false;

        File.Delete(UpdateLogPath);
        return true;
    }

    internal static int ClearTempAudio()
    {
        if (!Directory.Exists(TempAudioDirectory))
            return 0;

        int deleted = 0;
        foreach (string file in SafeEnumerateFiles(TempAudioDirectory, "*"))
        {
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        DeleteDirectoryIfEmpty(TempAudioDirectory);
        return deleted;
    }

    internal static int ClearUpdateCache()
    {
        if (!Directory.Exists(UpdatesDirectory))
            return 0;

        int deleted = 0;
        foreach (string file in SafeEnumerateFiles(UpdatesDirectory, "*"))
        {
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        DeleteDirectoryIfEmpty(UpdatesDirectory);
        return deleted;
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
            return "0 Б";
        if (bytes < 1024)
            return $"{bytes} Б";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:0.#} КБ";
        return $"{bytes / (1024.0 * 1024.0):0.#} МиБ";
    }

    private static (int Count, long Bytes) MeasureKnownModels(string modelsDirectory)
    {
        if (!Directory.Exists(modelsDirectory))
            return (0, 0);

        int count = 0;
        long bytes = 0;
        foreach (var model in WhisperModel.Catalog)
        {
            string path = Path.Combine(modelsDirectory, model.FileName);
            if (!File.Exists(path))
                continue;

            count++;
            bytes += SafeFileLength(path);
        }

        foreach (string partial in SafeEnumerateFiles(modelsDirectory, "*.download"))
            bytes += SafeFileLength(partial);

        return (count, bytes);
    }

    private static (int Count, long Bytes) MeasureFiles(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
            return (0, 0);

        int count = 0;
        long bytes = 0;
        foreach (string file in SafeEnumerateFiles(directory, pattern))
        {
            count++;
            bytes += SafeFileLength(file);
        }

        return (count, bytes);
    }

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string directory, string pattern)
    {
        try { return Directory.EnumerateFiles(directory, pattern).ToArray(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return []; }
    }

    private static void MoveFileIfMissing(string source, string destination)
    {
        if (!File.Exists(source))
            return;

        if (File.Exists(destination))
            return;

        string? parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        File.Move(source, destination);
    }

    private static void MoveDirectoryFilesIfMissing(string sourceDir, string destinationDir)
    {
        if (!Directory.Exists(sourceDir))
            return;

        foreach (string sourceFile in SafeEnumerateFiles(sourceDir, "*"))
        {
            string destinationFile = Path.Combine(destinationDir, Path.GetFileName(sourceFile));
            MoveFileIfMissing(sourceFile, destinationFile);
        }
    }

    private static void DeleteDirectoryIfEmpty(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
