using System.IO;
using System.Windows;

namespace SrtEditor.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string testDataDirectory = Directory.CreateTempSubdirectory("SrtEditor-appdata-test-").FullName;
        AppPaths.SetDataDirectoryForTests(testDataDirectory);
        AppUpdater.DisableAutomaticChecksForTests = true;

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        (string Name, Action Run)[] suites =
        [
            ("SRT files and history", SrtDataTests.Run),
            ("Timing input and edit refresh", EditorTests.Run),
            ("Audio loading", AudioLoadTests.Run),
            ("Audio keyboard and seek input", AudioUiTests.Run),
            ("Transcription audio", TranscriptionAudioTests.Run),
            ("Transcription draft", TranscriptionDraftTests.Run),
            ("Voiceover cue timing", VoiceoverCueBuilderTests.Run),
            ("Voiceover text editing", VoiceoverTextTests.Run),
            ("Automatic voiceover boundaries", VoiceoverAutoSplitTests.Run),
            ("Voiceover documents and tabs", VoiceoverDocumentTests.Run),
            ("Whisper model cache", WhisperModelTests.Run),
            ("Window, layout, volume and file persistence", PersistenceTests.Run),
            ("Themes and live interface switching", ThemeTests.Run),
            ("GitHub auto-updater", AppUpdaterTests.Run)
        ];
        int failed = 0;
        try
        {
            for (int index = 0; index < suites.Length; index++)
            {
                var suite = suites[index];
                string suiteDirectory = Path.Combine(testDataDirectory, $"suite-{index:00}");
                Directory.CreateDirectory(suiteDirectory);
                AppPaths.SetDataDirectoryForTests(suiteDirectory);
                try
                {
                    suite.Run();
                    Console.WriteLine($"PASS {suite.Name}");
                }
                catch (Exception exception)
                {
                    failed++;
                    Console.Error.WriteLine($"FAIL {suite.Name}: {exception}");
                }
            }
        }
        finally
        {
            AppPaths.SetDataDirectoryForTests(null);
            app.Shutdown();
            try { Directory.Delete(testDataDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return failed == 0 ? 0 : 1;
    }
}

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
