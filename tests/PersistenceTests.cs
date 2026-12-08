using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using NAudio.Wave;

namespace SrtEditor.Tests;

internal static class PersistenceTests
{
    public static void Run()
    {
        ClampToWorkAreasHandlesMultiMonitorAndOffscreen();
        WindowBoundsRoundTripAndUnshownSafety();
        LayoutPreferencesPersistAcrossSessions();
        AudioVolumePersistsAndResetsCleanly();
        LastOpenedFilesRestoreAndHandleMissingOrCorrupt();
        InitialDirectoriesResolveWithFallbackOrder();
    }

    private static void ClampToWorkAreasHandlesMultiMonitorAndOffscreen()
    {
        Rect primary = new(0, 0, 1920, 1040);
        Rect leftSecondary = new(-1920, 0, 1920, 1040);

        var exactPrimary = WindowPlacement.ClampToWorkAreas(
            new WindowBounds(120, 80, 1260, 800, false),
            [primary],
            880, 580, 1260, 800, allowResize: true);
        Check.True(exactPrimary == new WindowBounds(120, 80, 1260, 800, false),
            "Valid primary monitor bounds are preserved without alteration.");

        var onLeftMonitor = WindowPlacement.ClampToWorkAreas(
            new WindowBounds(-1500, 100, 1000, 700, true),
            [primary, leftSecondary],
            880, 580, 1260, 800, allowResize: true);
        Check.True(onLeftMonitor == new WindowBounds(-1500, 100, 1000, 700, true),
            "Window positioned on a secondary left monitor keeps its negative X coordinates and maximized flag.");

        var disconnectedMonitor = WindowPlacement.ClampToWorkAreas(
            new WindowBounds(-1500, 100, 1000, 700, false),
            [primary],
            880, 580, 1260, 800, allowResize: true);
        Check.True(disconnectedMonitor == new WindowBounds(460, 170, 1000, 700, false),
            "Window from a disconnected monitor recenters on the primary work area.");

        var partialOffscreen = WindowPlacement.ClampToWorkAreas(
            new WindowBounds(1500, 800, 1400, 900, false),
            [primary],
            880, 580, 1260, 800, allowResize: true);
        Check.True(partialOffscreen == new WindowBounds(520, 140, 1400, 900, false),
            "Partially off-screen window shifts inward so all edges stay inside the work area.");

        var tooSmall = WindowPlacement.ClampToWorkAreas(
            new WindowBounds(100, 100, 300, 200, false),
            [primary],
            880, 580, 1260, 800, allowResize: true);
        Check.True(tooSmall == new WindowBounds(100, 100, 880, 580, false),
            "Saved size below minimum dimensions expands to respect MinWidth and MinHeight.");

        var oversized = WindowPlacement.ClampToWorkAreas(
            new WindowBounds(100, 100, 2500, 1500, false),
            [primary],
            880, 580, 1260, 800, allowResize: true);
        Check.True(oversized == new WindowBounds(0, 0, 1920, 1040, false),
            "Saved size exceeding monitor dimensions clamps to the work area.");

        var fixedDialog = WindowPlacement.ClampToWorkAreas(
            new WindowBounds(1700, 900, 999, 999, true),
            [primary],
            0, 0, 640, 520, allowResize: false);
        Check.True(fixedDialog == new WindowBounds(1280, 520, 640, 520, false),
            "Non-resizable dialog clamps position, keeps XAML dimensions, and never restores maximized.");
    }

    private static void WindowBoundsRoundTripAndUnshownSafety()
    {
        RunInIsolatedDataDirectory(() =>
        {
            var unshownMain = new MainWindow();
            var unshownVersions = new VersionHistoryWindow("sample.srt", []);
            var unshownSettings = new EditorSettingsWindow((EditorViewModel)unshownMain.DataContext);
            var unshownTranscription = new TranscriptionWindow("sample.wav");

            unshownTranscription.Close();
            unshownSettings.Close();
            unshownVersions.Close();
            unshownMain.Close();

            Check.True(EditorPreferences.ReadWindowBounds(WindowPlacement.MainKey) is null &&
                       EditorPreferences.ReadWindowBounds(WindowPlacement.VersionsKey) is null &&
                       EditorPreferences.ReadWindowBounds(WindowPlacement.SettingsKey) is null &&
                       EditorPreferences.ReadWindowBounds(WindowPlacement.TranscriptionKey) is null &&
                       !File.Exists(AppPaths.SettingsPath),
                "Closing unshown windows with NaN coordinates never persists bogus bounds.");

            Rect work = SystemParameters.WorkArea;
            double safeLeft = Math.Round(work.Left + 40, 1);
            double safeTop = Math.Round(work.Top + 40, 1);
            double mainW = Math.Round(Math.Clamp(work.Width - 120, 880, 1120), 1);
            double mainH = Math.Round(Math.Clamp(work.Height - 120, 580, 700), 1);
            double versionsW = Math.Round(Math.Clamp(work.Width - 160, 660, 900), 1);
            double versionsH = Math.Round(Math.Clamp(work.Height - 160, 380, 560), 1);

            var main1 = new MainWindow
            {
                Left = safeLeft,
                Top = safeTop,
                Width = mainW,
                Height = mainH
            };
            main1.Close();

            var mainSaved = EditorPreferences.ReadWindowBounds(WindowPlacement.MainKey);
            Check.True(mainSaved == new WindowBounds(safeLeft, safeTop, mainW, mainH, false),
                "MainWindow saves normal bounds on close.");

            var main2 = new MainWindow();
            try
            {
                Check.True(main2.WindowStartupLocation == WindowStartupLocation.Manual &&
                           Math.Abs(main2.Left - safeLeft) < 0.2 &&
                           Math.Abs(main2.Top - safeTop) < 0.2 &&
                           Math.Abs(main2.Width - mainW) < 0.2 &&
                           Math.Abs(main2.Height - mainH) < 0.2 &&
                           main2.WindowState == WindowState.Normal,
                    "MainWindow restores saved position and size.");
            }
            finally
            {
                main2.Close();
            }

            EditorPreferences.SaveWindowBounds(WindowPlacement.MainKey, new WindowBounds(safeLeft, safeTop, mainW, mainH, true));
            var mainMax = new MainWindow();
            try
            {
                new WindowInteropHelper(mainMax).EnsureHandle();
                Check.True(mainMax.WindowState == WindowState.Maximized,
                    "MainWindow restores maximized state on SourceInitialized.");
            }
            finally
            {
                mainMax.Close();
            }

            var maxSaved = EditorPreferences.ReadWindowBounds(WindowPlacement.MainKey);
            Check.True(maxSaved is { IsMaximized: true } &&
                       Math.Abs(maxSaved.Value.Width - mainW) < 0.2 &&
                       Math.Abs(maxSaved.Value.Height - mainH) < 0.2,
                "Closing maximized MainWindow retains normal restore size alongside maximized flag.");

            var versions1 = new VersionHistoryWindow("sample.srt", [])
            {
                Left = safeLeft + 10,
                Top = safeTop + 10,
                Width = versionsW,
                Height = versionsH
            };
            versions1.Close();
            var versions2 = new VersionHistoryWindow("sample.srt", []);
            try
            {
                Check.True(versions2.WindowStartupLocation == WindowStartupLocation.Manual &&
                           Math.Abs(versions2.Left - (safeLeft + 10)) < 0.2 &&
                           Math.Abs(versions2.Top - (safeTop + 10)) < 0.2 &&
                           Math.Abs(versions2.Width - versionsW) < 0.2 &&
                           Math.Abs(versions2.Height - versionsH) < 0.2,
                    "VersionHistoryWindow restores position and size.");
            }
            finally
            {
                versions2.Close();
            }

            double settingsW = Math.Round(Math.Clamp(work.Width - 140, 580, 760), 1);
            double settingsH = Math.Round(Math.Clamp(work.Height - 140, 460, 660), 1);
            var settings1 = new EditorSettingsWindow(new EditorViewModel(new VersionStore(AppPaths.VersionsDirectory)))
            {
                Left = safeLeft + 20,
                Top = safeTop + 20,
                Width = settingsW,
                Height = settingsH
            };
            settings1.Close();
            var settings2 = new EditorSettingsWindow(new EditorViewModel(new VersionStore(AppPaths.VersionsDirectory)));
            try
            {
                Check.True(settings2.WindowStartupLocation == WindowStartupLocation.Manual &&
                           Math.Abs(settings2.Left - (safeLeft + 20)) < 0.2 &&
                           Math.Abs(settings2.Top - (safeTop + 20)) < 0.2 &&
                           Math.Abs(settings2.Width - settingsW) < 0.2 &&
                           Math.Abs(settings2.Height - settingsH) < 0.2,
                    "EditorSettingsWindow restores saved position and resizable dimensions.");
            }
            finally
            {
                settings2.Close();
            }

            var transcription1 = new TranscriptionWindow("sample.wav")
            {
                Left = safeLeft + 30,
                Top = safeTop + 30
            };
            var transcriptionContent = (FrameworkElement)transcription1.Content;
            transcriptionContent.Measure(new Size(520, 480));
            transcriptionContent.Arrange(new Rect(0, 0, 520, 320));
            transcriptionContent.UpdateLayout();
            transcription1.Close();
            var transcription2 = new TranscriptionWindow("sample.wav");
            try
            {
                Check.True(transcription2.WindowStartupLocation == WindowStartupLocation.Manual &&
                           Math.Abs(transcription2.Left - (safeLeft + 30)) < 0.2 &&
                           Math.Abs(transcription2.Top - (safeTop + 30)) < 0.2 &&
                           Math.Abs(transcription2.Width - 520) < 0.2,
                    "TranscriptionWindow restores position while keeping fixed width.");
            }
            finally
            {
                transcription2.Close();
            }
        });
    }

    private static void LayoutPreferencesPersistAcrossSessions()
    {
        RunInIsolatedDataDirectory(() =>
        {
            var main1 = new MainWindow();
            try
            {
                var content = (FrameworkElement)main1.Content;
                content.Measure(new Size(1240, 790));
                content.Arrange(new Rect(0, 0, 1240, 790));
                content.UpdateLayout();

                var disclosure = (Button)main1.FindName("AudioDisclosure");
                disclosure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                var subtitlesListColumn = (ColumnDefinition)main1.FindName("SubtitlesListColumn");
                var previewColumn = (ColumnDefinition)main1.FindName("PreviewColumn");
                subtitlesListColumn.Width = new GridLength(0.75, GridUnitType.Star);
                previewColumn.Width = new GridLength(0.25, GridUnitType.Star);

                var editorRow = (RowDefinition)main1.FindName("EditorRow");
                var audioRow = (RowDefinition)main1.FindName("AudioRow");
                editorRow.Height = new GridLength(0.65, GridUnitType.Star);
                audioRow.Height = new GridLength(0.35, GridUnitType.Star);

                var panel = (AudioPanel)main1.FindName("SoundPanel");
                panel.ApplyWaveColumnRatio(0.72);
                content.UpdateLayout();

                var subtitlesSplitter = (GridSplitter)main1.FindName("SubtitlesSplitter");
                subtitlesSplitter.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            }
            finally
            {
                main1.Close();
            }

            var savedLayout = EditorPreferences.ReadMainLayout();
            Check.True(savedLayout.AudioPanelOpen &&
                       savedLayout.SubtitlesListRatio is { } sr && Math.Abs(sr - 0.75) < 0.02 &&
                       savedLayout.AudioPanelRatio is { } ar && Math.Abs(ar - 0.35) < 0.02 &&
                       savedLayout.AudioWaveRatio is { } wr && Math.Abs(wr - 0.72) < 0.02,
                "Closing MainWindow persists audio panel state and all three splitter ratios.");

            var main2 = new MainWindow();
            try
            {
                var panel2 = (AudioPanel)main2.FindName("SoundPanel");
                var disclosure2 = (Button)main2.FindName("AudioDisclosure");
                var subtitlesListColumn2 = (ColumnDefinition)main2.FindName("SubtitlesListColumn");
                var previewColumn2 = (ColumnDefinition)main2.FindName("PreviewColumn");
                var audioRow2 = (RowDefinition)main2.FindName("AudioRow");
                var editorRow2 = (RowDefinition)main2.FindName("EditorRow");

                double restoredSubtitlesRatio = subtitlesListColumn2.Width.Value /
                    (subtitlesListColumn2.Width.Value + previewColumn2.Width.Value);
                double restoredAudioRatio = audioRow2.Height.Value /
                    (editorRow2.Height.Value + audioRow2.Height.Value);

                Check.True(panel2.Visibility == Visibility.Visible &&
                           Equals(disclosure2.Content, "Скрыть аудио") &&
                           Math.Abs(restoredSubtitlesRatio - 0.75) < 0.02 &&
                           Math.Abs(restoredAudioRatio - 0.35) < 0.02 &&
                           Math.Abs(panel2.GetWaveColumnRatio() - 0.72) < 0.02,
                    "Reopened MainWindow restores audio panel visibility and all splitter proportions.");

                disclosure2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                main2.Close();
            }

            var closedAudioLayout = EditorPreferences.ReadMainLayout();
            Check.True(!closedAudioLayout.AudioPanelOpen &&
                       closedAudioLayout.AudioPanelRatio is { } preservedRatio &&
                       Math.Abs(preservedRatio - 0.35) < 0.02,
                "Hiding the audio panel persists AudioPanelOpen=false while retaining its preferred height ratio.");
        });
    }

    private static void AudioVolumePersistsAndResetsCleanly()
    {
        RunInIsolatedDataDirectory(() =>
        {
            Check.True(Math.Abs(EditorPreferences.ReadAudioVolume() - EditorPreferences.DefaultAudioVolume) < 0.001,
                "Default audio volume is 0.8 when settings.json does not exist.");

            var main1 = new MainWindow();
            try
            {
                var panel1 = (AudioPanel)main1.FindName("SoundPanel");
                panel1.Volume = 0.35;
            }
            finally
            {
                main1.Close();
            }

            Check.True(Math.Abs(EditorPreferences.ReadAudioVolume() - 0.35) < 0.001,
                "Closing MainWindow flushes debounced audio volume changes.");

            var main2 = new MainWindow();
            try
            {
                var panel2 = (AudioPanel)main2.FindName("SoundPanel");
                Check.True(Math.Abs(panel2.Volume - 0.35) < 0.001,
                    "New MainWindow restores persisted audio volume.");
            }
            finally
            {
                main2.Close();
            }

            File.WriteAllText(AppPaths.SettingsPath, "{\"audioVolume\": 2.5}");
            Check.True(Math.Abs(EditorPreferences.ReadAudioVolume() - 1.0) < 0.001,
                "Out-of-range high volume clamps to 1.0.");

            File.WriteAllText(AppPaths.SettingsPath, "{\"audioVolume\": -0.4}");
            Check.True(Math.Abs(EditorPreferences.ReadAudioVolume() - 0.0) < 0.001,
                "Out-of-range negative volume clamps to 0.0.");

            File.WriteAllText(AppPaths.SettingsPath, "{\"audioVolume\": \"oops\"}");
            Check.True(Math.Abs(EditorPreferences.ReadAudioVolume() - 0.8) < 0.001,
                "Wrong-type audioVolume falls back to default 0.8.");

            File.WriteAllText(AppPaths.SettingsPath, "{bad-json");
            Check.True(Math.Abs(EditorPreferences.ReadAudioVolume() - 0.8) < 0.001,
                "Corrupt settings.json falls back to default 0.8.");

            Rect work = SystemParameters.WorkArea;
            var mainForReset = new MainWindow
            {
                Left = work.Left + 50,
                Top = work.Top + 50,
                Width = Math.Min(1000, work.Width - 100),
                Height = Math.Min(650, work.Height - 100)
            };
            try
            {
                var panel = (AudioPanel)mainForReset.FindName("SoundPanel");
                panel.Volume = 0.4;
                panel.FlushPendingPreferences();

                var settings = new EditorSettingsWindow((EditorViewModel)mainForReset.DataContext)
                {
                    Left = work.Left + 80,
                    Top = work.Top + 80
                };
                Check.True(settings.ResetSettingsCore() && settings.SettingsWereReset,
                    "ResetSettingsCore clears settings.json and marks SettingsWereReset.");
                settings.Close();

                Check.True(!File.Exists(AppPaths.SettingsPath),
                    "Closing EditorSettingsWindow after resetting does not recreate settings.json with window bounds.");

                panel.RefreshPreferences();
                Check.True(Math.Abs(panel.Volume - 0.8) < 0.001,
                    "RefreshPreferences after reset restores AudioPanel volume to default 0.8.");

                typeof(MainWindow)
                    .GetMethod("ResetLayoutToDefaults", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(mainForReset, null);
            }
            finally
            {
                mainForReset.Close();
            }

            Check.True(!File.Exists(AppPaths.SettingsPath),
                "Closing MainWindow right after resetting settings does not recreate settings.json.");
        });
    }

    private static void LastOpenedFilesRestoreAndHandleMissingOrCorrupt()
    {
        RunInIsolatedDataDirectory(() =>
        {
            string tempRoot = Directory.CreateTempSubdirectory("SrtEditor-files-test-").FullName;
            try
            {
                string dirSrt = Path.Combine(tempRoot, "subtitles");
                string dirVoice = Path.Combine(tempRoot, "voiceover");
                string dirAudio = Path.Combine(tempRoot, "audio");
                Directory.CreateDirectory(dirSrt);
                Directory.CreateDirectory(dirVoice);
                Directory.CreateDirectory(dirAudio);

                string srtPath = Path.Combine(dirSrt, "episode.srt");
                string txtPath = Path.Combine(dirVoice, "script.txt");
                string wavPath = Path.Combine(dirAudio, "voice.wav");
                string corruptSrtPath = Path.Combine(dirSrt, "corrupt.srt");

                File.WriteAllText(srtPath, "1\r\n00:00:01,000 --> 00:00:03,000\r\nПервая реплика\r\n\r\n2\r\n00:00:04,000 --> 00:00:06,000\r\nВторая реплика\r\n");
                File.WriteAllText(txtPath, "Привет.\r\n---\r\nПока.");
                WriteSilentWav(wavPath, milliseconds: 500);
                File.WriteAllText(corruptSrtPath, "this is not valid srt");

                const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
                var loadSrt = typeof(MainWindow).GetMethod("LoadSrtFile", privateInstance)!;
                var loadAudio = typeof(MainWindow).GetMethod("LoadAudioFile", privateInstance)!;
                var newDoc = typeof(MainWindow).GetMethod("NewDocument", privateInstance)!;
                var newActiveDoc = typeof(MainWindow).GetMethod("NewActiveDocument", privateInstance)!;
                var voiceoverField = typeof(MainWindow).GetField("voiceover", privateInstance)!;

                var main1 = new MainWindow();
                try
                {
                    loadSrt.Invoke(main1, [srtPath]);
                    loadAudio.Invoke(main1, [wavPath]);
                    var voiceover1 = (VoiceoverDocument)voiceoverField.GetValue(main1)!;
                    voiceover1.Open(txtPath);
                    EditorPreferences.SaveLastVoiceoverFile(txtPath);

                    var panel1 = (AudioPanel)main1.FindName("SoundPanel");
                    WaitForCondition(() => ((AudioPlayback)panel1.DataContext).IsReady, TimeSpan.FromSeconds(5));
                }
                finally
                {
                    main1.Close();
                }

                Check.True(EditorPreferences.ReadLastSrtFile() == Path.GetFullPath(srtPath) &&
                           EditorPreferences.ReadLastAudioFile() == Path.GetFullPath(wavPath) &&
                           EditorPreferences.ReadLastVoiceoverFile() == Path.GetFullPath(txtPath) &&
                           EditorPreferences.ReadLastSrtDirectory() == Path.GetFullPath(dirSrt) &&
                           EditorPreferences.ReadLastAudioDirectory() == Path.GetFullPath(dirAudio) &&
                           EditorPreferences.ReadLastVoiceoverDirectory() == Path.GetFullPath(dirVoice),
                    "Opening files saves last file paths and directories, and shutdown keeps lastAudioFile.");

                var main2 = new MainWindow();
                try
                {
                    var editor2 = (EditorViewModel)main2.DataContext;
                    var panel2 = (AudioPanel)main2.FindName("SoundPanel");
                    var voiceoverPanel2 = (VoiceoverTextPanel)main2.FindName("VoiceoverPanel");
                    WaitForCondition(() => ((AudioPlayback)panel2.DataContext).IsReady, TimeSpan.FromSeconds(5));

                    Check.True(editor2.FilePath == Path.GetFullPath(srtPath) &&
                               editor2.Rows.Count == 2 &&
                               !editor2.IsDirty &&
                               panel2.CurrentFilePath == Path.GetFullPath(wavPath) &&
                               voiceoverPanel2.Text == "Привет.\r\n---\r\nПока.",
                        "New MainWindow automatically restores last SRT, voiceover text, and audio files.");

                    var closeAudio = typeof(AudioPanel).GetMethod("Close_Click", privateInstance)!;
                    closeAudio.Invoke(panel2, [panel2, new RoutedEventArgs()]);
                    newDoc.Invoke(main2, null);

                    var tabs = (TabControl)main2.FindName("EditorTabs");
                    tabs.SelectedIndex = 1;
                    newActiveDoc.Invoke(main2, null);

                    Check.True(EditorPreferences.ReadLastAudioFile() is null &&
                               EditorPreferences.ReadLastAudioDirectory() == Path.GetFullPath(dirAudio) &&
                               EditorPreferences.ReadLastSrtFile() is null &&
                               EditorPreferences.ReadLastSrtDirectory() == Path.GetFullPath(dirSrt) &&
                               EditorPreferences.ReadLastVoiceoverFile() is null &&
                               EditorPreferences.ReadLastVoiceoverDirectory() == Path.GetFullPath(dirVoice),
                        "Explicitly closing audio or creating a new document clears last*File while preserving last*Directory.");
                }
                finally
                {
                    main2.Close();
                }

                string missingSrt = Path.Combine(dirSrt, "deleted.srt");
                string missingTxt = Path.Combine(dirVoice, "deleted.txt");
                string missingWav = Path.Combine(dirAudio, "deleted.wav");
                EditorPreferences.SaveLastSrtFile(missingSrt);
                EditorPreferences.SaveLastVoiceoverFile(missingTxt);
                EditorPreferences.SaveLastAudioFile(missingWav);

                var mainMissing = new MainWindow();
                try
                {
                    var editorMissing = (EditorViewModel)mainMissing.DataContext;
                    var panelMissing = (AudioPanel)mainMissing.FindName("SoundPanel");
                    Check.True(editorMissing.IsEmpty && editorMissing.FilePath is null &&
                               panelMissing.CurrentFilePath is null &&
                               EditorPreferences.ReadLastSrtFile() is null &&
                               EditorPreferences.ReadLastVoiceoverFile() is null &&
                               EditorPreferences.ReadLastAudioFile() is null &&
                               EditorPreferences.ReadLastSrtDirectory() == Path.GetFullPath(dirSrt),
                        "Missing last files fall back cleanly to an empty document and clear stale file entries without wiping directories.");
                }
                finally
                {
                    mainMissing.Close();
                }

                EditorPreferences.SaveLastSrtFile(corruptSrtPath);
                var mainCorrupt = new MainWindow();
                try
                {
                    var editorCorrupt = (EditorViewModel)mainCorrupt.DataContext;
                    Check.True(editorCorrupt.IsEmpty && editorCorrupt.FilePath is null &&
                               editorCorrupt.Status.Contains("Не удалось открыть последний файл", StringComparison.Ordinal),
                        "Corrupt last SRT starts cleanly with a non-blocking status message.");
                }
                finally
                {
                    mainCorrupt.Close();
                }
            }
            finally
            {
                DeleteDirectoryWithRetry(tempRoot);
            }
        });
    }

    private static void InitialDirectoriesResolveWithFallbackOrder()
    {
        RunInIsolatedDataDirectory(() =>
        {
            string tempRoot = Directory.CreateTempSubdirectory("SrtEditor-dirs-test-").FullName;
            try
            {
                string dir1 = Path.Combine(tempRoot, "dir1");
                string dir2 = Path.Combine(tempRoot, "dir2");
                string dir3 = Path.Combine(tempRoot, "dir3");
                Directory.CreateDirectory(dir1);
                Directory.CreateDirectory(dir2);
                Directory.CreateDirectory(dir3);
                string missingDir = Path.Combine(tempRoot, "missing");

                Check.True(EditorPreferences.ResolveInitialDirectory(missingDir, null, "  ", dir2, dir3) == Path.GetFullPath(dir2),
                    "ResolveInitialDirectory returns the first existing directory.");
                Check.True(EditorPreferences.ResolveInitialDirectory(missingDir, null) == "",
                    "ResolveInitialDirectory returns empty string when no candidates exist.");

                string srtFile = Path.Combine(dir1, "sub.srt");
                string audioFile = Path.Combine(dir2, "sound.wav");
                string txtFile = Path.Combine(dir3, "notes.txt");
                File.WriteAllText(srtFile, "1\r\n00:00:00,000 --> 00:00:01,000\r\nText\r\n");
                WriteSilentWav(audioFile, milliseconds: 200);
                File.WriteAllText(txtFile, "Текст");

                EditorPreferences.SaveLastSrtFile(srtFile);
                EditorPreferences.SaveLastAudioFile(audioFile);
                EditorPreferences.SaveLastVoiceoverFile(txtFile);

                var main = new MainWindow();
                try
                {
                    var panel = (AudioPanel)main.FindName("SoundPanel");
                    WaitForCondition(() => ((AudioPlayback)panel.DataContext).IsReady, TimeSpan.FromSeconds(5));

                    Check.True(main.ResolveOpenSrtInitialDirectory() == Path.GetFullPath(dir1) &&
                               main.ResolveSaveSrtInitialDirectory() == Path.GetFullPath(dir1) &&
                               main.ResolveOpenAudioInitialDirectory() == Path.GetFullPath(dir2) &&
                               main.ResolveOpenVoiceoverInitialDirectory() == Path.GetFullPath(dir3) &&
                               main.ResolveSaveVoiceoverInitialDirectory() == Path.GetFullPath(dir3),
                        "Dialog directory helpers resolve typed last directories cleanly.");

                    // When the specific audio directory disappears, fall back to the active SRT directory.
                    panel.Close();
                    Directory.Delete(dir2, recursive: true);
                    Check.True(main.ResolveOpenAudioInitialDirectory() == Path.GetFullPath(dir1),
                        "Open audio directory falls back to the open SRT folder when lastAudioDirectory was deleted.");

                    // Save SRT prefers the active document folder over a newer lastSrtDirectory from another action.
                    string newerSrtDir = Path.Combine(tempRoot, "newer-srt");
                    Directory.CreateDirectory(newerSrtDir);
                    EditorPreferences.SaveLastSrtFile(Path.Combine(newerSrtDir, "other.srt"));
                    Check.True(main.ResolveOpenSrtInitialDirectory() == Path.GetFullPath(newerSrtDir) &&
                               main.ResolveSaveSrtInitialDirectory() == Path.GetFullPath(dir1),
                        "Open SRT prefers lastSrtDirectory while Save SRT prefers the active document folder.");
                }
                finally
                {
                    main.Close();
                }
            }
            finally
            {
                DeleteDirectoryWithRetry(tempRoot);
            }
        });
    }

    private static void RunInIsolatedDataDirectory(Action action)
    {
        string previous = AppPaths.DataDirectory;
        string isolated = Directory.CreateTempSubdirectory("SrtEditor-persist-test-").FullName;
        AppPaths.SetDataDirectoryForTests(isolated);
        try
        {
            action();
        }
        finally
        {
            AppPaths.SetDataDirectoryForTests(previous);
            DeleteDirectoryWithRetry(isolated);
        }
    }

    private static void WriteSilentWav(string path, int milliseconds)
    {
        var format = new WaveFormat(16000, 16, 1);
        using var writer = new WaveFileWriter(path, format);
        byte[] silence = new byte[(format.AverageBytesPerSecond * milliseconds) / 1000];
        writer.Write(silence, 0, silence.Length);
    }

    private static void WaitForCondition(Func<bool> predicate, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!predicate() && stopwatch.Elapsed < timeout)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        Check.True(predicate(), "Timed out waiting for asynchronous audio load in PersistenceTests.");
    }

    private static void DeleteDirectoryWithRetry(string path)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(30);
            }
        }
    }
}
