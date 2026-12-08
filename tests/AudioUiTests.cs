using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SrtEditor.Tests;

internal static class AudioUiTests
{
    public static void Run()
    {
        var window = new MainWindow();
        try
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())
                ?? throw new InvalidOperationException("The test window has no presentation source.");
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(1240, 790));
            content.Arrange(new Rect(0, 0, 1240, 790));
            content.UpdateLayout();

            var panel = (AudioPanel)window.FindName("SoundPanel");
            var playback = (AudioPlayback)panel.DataContext;
            SetPlaybackReady(playback);

            SpaceRespectsFocusedControls(window, panel, playback, source);
            CancelEmptyPositionClearsError(panel, source);
            SplitTimecodeBlocksSpace(source);
            SecondaryWindowsLoad();
            AppDataPathsAndSettingsCleanup();
            ThemeIsSelfContainedWithoutFluent(window);
            DisabledButtonsDimEntireControl(window);
            NonInteractiveTabContentUsesDefaultCursor(window);
            EmptySrtPanelVisibilityAndDropFilter(window);
            AudioPanelSupportsDragAndDrop(panel);
            VerticalSplittersResizeColumns(window, panel);
            DenseAndTouchingWaveformFlagsStayVisible(panel);
            TimeOffsetShiftsProjectionWithoutChangingSrt(window, panel, playback, source);
            ToolTipsRequireShiftModifier(window, panel, source);
            MarkStartShortcutAndWaveformMarkers(window, panel, playback, source);
            UpdateBannerWorkflow(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static void SpaceRespectsFocusedControls(MainWindow window, AudioPanel panel, AudioPlayback playback, HwndSource source)
    {
        var changes = FindCheckBox((DependencyObject)window.Content) ?? throw new InvalidOperationException("Preview checkbox was not found.");
        var disclosure = (Button)window.FindName("AudioDisclosure");
        var positionInput = (TextBox)panel.FindName("PositionInput");
        var slider = (Slider)panel.FindName("PositionSlider");

        Check.True(panel.Visibility == Visibility.Collapsed, "The audio panel starts collapsed.");
        Check.True(!RaisePreviewKey(changes, source, Key.Space) && !playback.IsPlaying, "Space on a checkbox reaches the native control.");
        Check.True(!RaisePreviewKey(disclosure, source, Key.Space) && !playback.IsPlaying, "Space on a button reaches the native control.");

        disclosure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((FrameworkElement)window.Content).UpdateLayout();
        Check.True(!RaisePreviewKey(positionInput, source, Key.Space) && !playback.IsPlaying, "Space in an editable textbox remains available for input.");
        Check.True(RaisePreviewKey(slider, source, Key.Space) && playback.IsPlaying, "Space on the timeline starts playback.");
        Check.True(RaisePreviewKey(window, source, Key.Space) && !playback.IsPlaying, "Space in the window still pauses playback.");
    }

    private static void CancelEmptyPositionClearsError(AudioPanel panel, HwndSource source)
    {
        var input = (TextBox)panel.FindName("PositionInput");
        var readout = (TextBlock)panel.FindName("PositionReadout");
        var error = (TextBlock)panel.FindName("PositionError");
        var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent
        };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(doubleClick, 2);
        readout.RaiseEvent(doubleClick);

        input.Clear();
        Check.True(RaisePreviewKey(input, source, Key.Enter) && error.Visibility == Visibility.Visible, "An empty seek time shows a validation error.");
        Check.True(RaisePreviewKey(input, source, Key.Escape) && input.Visibility == Visibility.Collapsed, "Escape closes the seek editor.");
        Check.True(error.Visibility == Visibility.Collapsed && input.ReadLocalValue(Control.BorderBrushProperty) == DependencyProperty.UnsetValue,
            "Closing the seek editor clears the validation message and border, even with an empty textbox.");
    }

    private static void SplitTimecodeBlocksSpace(HwndSource source)
    {
        var timecode = new TimecodeInput { Split = true, Text = "00:00:05,000" };
        var seconds = (TextBox)timecode.FindName("SecondsInput");
        Check.True(RaisePreviewKey(seconds, source, Key.Space) && seconds.Text == "05" && timecode.Text == "00:00:05,000",
            "Pressing Space inside split timecode fields is blocked so the formatted value stays intact.");
    }

    private static void UpdateBannerWorkflow(MainWindow window)
    {
        var banner = (Border)window.FindName("UpdateBanner");
        var bannerText = (TextBlock)window.FindName("UpdateBannerText");
        var installButton = (Button)window.FindName("UpdateBannerInstallButton");
        var skipButton = (Button)window.FindName("UpdateBannerSkipButton");

        Check.True(banner.Visibility == Visibility.Collapsed,
            "Main window update banner stays collapsed until an update is found.");

        var release = new UpdateReleaseInfo(
            "v1.1.88",
            new Version(1, 1, 88),
            AppUpdater.ReleasesPageUrl,
            "v1.1.88",
            null,
            "SrtEditor.exe",
            "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.88/SrtEditor.exe",
            68_000_000,
            null,
            null);
        window.ShowAvailableUpdateCore(release);

        Check.True(banner.Visibility == Visibility.Visible &&
                   installButton.Visibility == Visibility.Visible &&
                   bannerText.Text.Contains("1.1.88", StringComparison.Ordinal),
            "ShowAvailableUpdateCore reveals the Liquid Glass update banner with release version and direct update action.");

        skipButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check.True(banner.Visibility == Visibility.Collapsed &&
                   EditorPreferences.ReadSkippedUpdateVersion() == "v1.1.88",
            "Clicking Skip dismisses the update banner and records skippedUpdateVersion.");

        EditorPreferences.SaveSkippedUpdateVersion(null);
    }

    private static void SecondaryWindowsLoad()
    {
        var editor = new EditorViewModel(new VersionStore(System.IO.Path.Combine(AppContext.BaseDirectory, "unused")));
        var settings = new EditorSettingsWindow(editor);
        var history = new VersionHistoryWindow("sample.srt", []);
        var transcription = new TranscriptionWindow("sample.wav");
        Window[] dialogs = [settings, history, transcription];
        foreach (var dialog in dialogs)
        {
            var content = (FrameworkElement)dialog.Content;
            content.Measure(new Size(820, 760));
            content.Arrange(new Rect(0, 0, 820, 760));
            content.UpdateLayout();
        }

        var settingsTabs = (TabControl)settings.FindName("SettingsTabs");
        var editorTab = (TabItem)settings.FindName("EditorTab");
        var filesTab = (TabItem)settings.FindName("FilesTab");
        var interfaceTab = (TabItem)settings.FindName("InterfaceTab");
        var aboutTab = (TabItem)settings.FindName("AboutTab");
        Check.True(settingsTabs.Items.Count == 4 &&
                   settingsTabs.SelectedItem == editorTab &&
                   editorTab.Cursor is null && filesTab.Cursor is null &&
                   interfaceTab.Cursor is null && aboutTab.Cursor is null,
            "Settings window organizes preferences into 4 tabs without setting Cursor=Hand on TabItem roots.");

        var settingsContent = (FrameworkElement)settings.Content;
        settingsTabs.SelectedItem = interfaceTab;
        settingsContent.Measure(new Size(820, 760));
        settingsContent.Arrange(new Rect(0, 0, 820, 760));
        settingsContent.UpdateLayout();

        var themeSelect = (ComboBox)settings.FindName("ThemeSelection");
        var langSelect = (ComboBox)transcription.FindName("LanguageSelector");
        var timeMode = (ComboBox)settings.FindName("TimeInputMode");
        var modelSelect = (ComboBox)settings.FindName("ModelSelection");

        settingsTabs.SelectedItem = filesTab;
        settingsContent.Measure(new Size(820, 760));
        settingsContent.Arrange(new Rect(0, 0, 820, 760));
        settingsContent.UpdateLayout();
        var cacheFolder = (TextBox)settings.FindName("CacheFolder");
        Check.True(QueryCursor(cacheFolder) is null,
            "Non-interactive areas inside Settings FilesTab keep the default arrow cursor.");

        settingsTabs.SelectedItem = aboutTab;
        settingsContent.Measure(new Size(820, 760));
        settingsContent.Arrange(new Rect(0, 0, 820, 760));
        settingsContent.UpdateLayout();
        var aboutExePath = (TextBox)settings.FindName("AboutExecutablePath");
        var aboutLogo = (Image)settings.FindName("AboutLogoImage");
        var aboutBadge = (TextBlock)settings.FindName("AboutVersionBadge");
        var aboutRuntime = (TextBlock)settings.FindName("AboutRuntimeValue");
        var aboutOs = (TextBlock)settings.FindName("AboutOsValue");
        var aboutTheme = (TextBlock)settings.FindName("AboutThemeValue");
        var aboutShortcuts = (ItemsControl)settings.FindName("AboutShortcutsList");
        var aboutLicenses = (TextBox)settings.FindName("AboutLicensesText");
        string diagnostics = settings.BuildDiagnosticsSummaryCore();
        Check.True(QueryCursor(aboutExePath) is null &&
                   aboutLogo.Source is BitmapSource logoBitmap &&
                   logoBitmap.PixelWidth >= 128 &&
                   logoBitmap.PixelHeight >= 128 &&
                   logoBitmap.IsFrozen &&
                   !string.IsNullOrWhiteSpace(aboutBadge.Text) &&
                   !string.IsNullOrWhiteSpace(aboutRuntime.Text) &&
                   !string.IsNullOrWhiteSpace(aboutOs.Text) &&
                   aboutTheme.Text == AppTheme.Current.DisplayName &&
                   aboutShortcuts.Items.Count >= 6 &&
                   diagnostics.Contains("SRT Editor", StringComparison.Ordinal) &&
                   diagnostics.Contains(".NET", StringComparison.Ordinal) &&
                   diagnostics.Contains(AppPaths.DataDirectory, StringComparison.Ordinal),
            "About tab populates version, runtime, shortcuts, diagnostics summary, and preserves default arrow cursor.");
        Check.True(settings.ToggleLicensesCore() &&
                   aboutLicenses.Visibility == Visibility.Visible &&
                   aboutLicenses.Text.Contains("NAudio", StringComparison.Ordinal) &&
                   aboutLicenses.Text.Contains("Whisper.net", StringComparison.Ordinal) &&
                   !settings.ToggleLicensesCore() &&
                   aboutLicenses.Visibility == Visibility.Collapsed,
            "About tab lazily loads embedded ThirdPartyNotices.txt and toggles visibility cleanly.");

        var checkUpdatesButton = (Button)settings.FindName("CheckUpdatesButton");
        var checkUpdatesStartup = (CheckBox)settings.FindName("CheckUpdatesOnStartupCheckBox");
        var installUpdateButton = (Button)settings.FindName("InstallUpdateButton");
        var openReleaseButton = (Button)settings.FindName("OpenReleasePageButton");
        var updateStatusText = (TextBlock)settings.FindName("UpdateStatusText");
        var updateNotesText = (TextBlock)settings.FindName("UpdateNotesText");
        Check.True(checkUpdatesButton.Content?.ToString() == "Проверить обновления" &&
                   checkUpdatesStartup.IsChecked == true &&
                   EditorPreferences.ReadCheckUpdatesOnStartup(),
            "About tab exposes a Check Updates button and defaults startup update checking to enabled.");

        checkUpdatesStartup.IsChecked = false;
        Check.True(!EditorPreferences.ReadCheckUpdatesOnStartup(),
            "Unchecking the startup update toggle persists the preference cleanly.");

        var fakeRelease = new UpdateReleaseInfo(
            "v1.1.99",
            new Version(1, 1, 99),
            "https://github.com/ExampleName404/SRT-Editor/releases/tag/v1.1.99",
            "Release 1.1.99",
            "Исправлена ошибка и ускорено автообновление.",
            "SrtEditor.exe",
            "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.99/SrtEditor.exe",
            68_000_000,
            null,
            null);
        settings.ApplyUpdateCheckResultCore(new UpdateCheckResult(
            UpdateCheckStatus.UpdateAvailable,
            new Version(1, 1, 35),
            fakeRelease,
            "Доступна новая версия 1.1.99 (текущая 1.1.35)."));
        Check.True(installUpdateButton.Visibility == Visibility.Visible &&
                   openReleaseButton.Visibility == Visibility.Visible &&
                   updateNotesText.Visibility == Visibility.Visible &&
                   updateStatusText.Text.Contains("1.1.99", StringComparison.Ordinal),
            "Applying an available update reveals direct install, release link, and changelog controls.");

        settings.ApplyUpdateCheckResultCore(new UpdateCheckResult(
            UpdateCheckStatus.UpToDate,
            new Version(1, 1, 99),
            fakeRelease,
            "У вас установлена актуальная версия 1.1.99."));
        Check.True(installUpdateButton.Visibility == Visibility.Collapsed &&
                   updateNotesText.Visibility == Visibility.Collapsed,
            "Applying an UpToDate result collapses update installation controls cleanly.");

        settings.ResetSettingsCore();
        Check.True(checkUpdatesStartup.IsChecked == true,
            "Resetting settings restores startup update checks to the enabled default.");

        var authorNickButton = (Button)settings.FindName("AboutAuthorNickButton");
        var authorGitHubText = (TextBlock)settings.FindName("AboutAuthorGitHubText");
        var easterEggCard = (Border)settings.FindName("EasterEggCard");
        var easterEggText = (TextBlock)settings.FindName("EasterEggSubtitleText");
        Check.True(EditorSettingsWindow.FormatOsDescription(new Version(10, 0, 26300, 0), Architecture.X64, "Microsoft Windows 10.0.26300.0") == "Windows 11 (сборка 26300, X64)" &&
                   EditorSettingsWindow.FormatOsDescription(new Version(10, 0, 19045, 0), Architecture.X64, "Microsoft Windows 10.0.19045.0") == "Windows 10 (сборка 19045, X64)",
            "FormatOsDescription translates Windows build numbers into readable Windows 11/10 strings.");
        Check.True(authorNickButton.Content?.ToString() == "@dever" &&
                   authorGitHubText.Text.Contains("ExampleName404", StringComparison.Ordinal) &&
                   easterEggCard.Visibility == Visibility.Collapsed,
            "About tab displays @dever / ExampleName404 authorship and keeps the Easter egg card hidden initially.");
        Check.True(!settings.TriggerAuthorEasterEggCore() &&
                   !settings.TriggerAuthorEasterEggCore() &&
                   !settings.TriggerAuthorEasterEggCore() &&
                   !settings.TriggerAuthorEasterEggCore() &&
                   easterEggCard.Visibility == Visibility.Collapsed,
            "First 4 clicks on @dever build up teasers without unlocking the secret credits card prematurely.");
        Check.True(settings.TriggerAuthorEasterEggCore() &&
                   easterEggCard.Visibility == Visibility.Visible &&
                   easterEggText.Text.Contains("@dever / ExampleName404", StringComparison.Ordinal) &&
                   easterEggText.Text.Contains("-->", StringComparison.Ordinal),
            "5th click on @dever unlocks the Director's Cut SRT Easter egg card.");
        string firstQuote = easterEggText.Text;
        settings.NextEasterEggQuoteCore();
        Check.True(easterEggText.Text != firstQuote,
            "NextEasterEggQuoteCore cycles to another secret SRT take.");

        int firstBurst = settings.SpawnEasterEggSparklesCore(bypassVisibilityCheck: true);
        int secondBurst = settings.SpawnEasterEggSparklesCore(bypassVisibilityCheck: true);
        int cappedBurst = secondBurst;
        for (int burst = 0; burst < 12; burst++)
            cappedBurst = settings.SpawnEasterEggSparklesCore(bypassVisibilityCheck: true);
        var sparkleCanvas = (Canvas)settings.FindName("EasterEggConfettiCanvas");
        Check.True(firstBurst == 16 && secondBurst == 32 && cappedBurst <= 160 &&
                   sparkleCanvas.Children.Count == cappedBurst,
            "Spawning new Easter egg sparkle bursts layers onto active particles up to the safety cap instead of resetting them.");

        const string sampleTake = "9\n00:00:01,000 --> 00:00:02,000\nПроверка печати";
        settings.StartEasterEggTypewriterCore(sampleTake, immediate: false);
        Check.True(easterEggText.Text.EndsWith('▌') && easterEggText.Text.Length < sampleTake.Length + 2,
            "Typewriter effect reveals the header first and shows a live typing cursor.");
        while (settings.StepEasterEggTypewriterCore())
        {
        }
        Check.True(easterEggText.Text == sampleTake,
            "Typewriter finishes cleanly with the complete SRT text and removes the trailing cursor.");

        settings.HideEasterEggCore();
        Check.True(easterEggCard.Visibility == Visibility.Collapsed && sparkleCanvas.Children.Count == 0,
            "HideEasterEggCore dismisses the Easter egg card and clears active particles.");

        double velocityBeforeRev = settings.LogoAngularVelocityCore;
        settings.RevAboutLogoCore(390, allowLaunch: false);
        double velocityAfterRev = settings.LogoAngularVelocityCore;
        settings.StepLogoSpinPhysicsCore(0.05);
        double velocityAfterStep = settings.LogoAngularVelocityCore;
        Check.True(velocityAfterRev > velocityBeforeRev &&
                   velocityAfterStep < velocityAfterRev &&
                   !settings.IsLogoDetachedCore,
            "RevAboutLogoCore accumulates angular velocity and StepLogoSpinPhysicsCore applies rotation and damping.");

        bool detached = false;
        for (int tap = 0; tap < 10 && !detached; tap++)
            detached = settings.RevAboutLogoCore(390, allowLaunch: true);

        Check.True(detached && settings.IsLogoDetachedCore && aboutLogo.Opacity < 0.5,
            "Spinning the About logo past critical speed detaches it from its mount for desktop flight.");

        var session = new FlyingLogoSession();
        session.BonkMidAir();
        int queuedBonks = session.TakePendingBonks();
        session.AbortAndClose();
        session.AbortAndClose();
        session.BonkMidAir();
        int postAbortBonks = session.TakePendingBonks();
        Check.True(queuedBonks == 1 && session.IsAborted && postAbortBonks == 0,
            "FlyingLogoSession queues mid-air bonks atomically and ignores bonks after abort.");

        var sprite = FlyingLogoWindow.RenderBadgeSprite((BitmapSource)aboutLogo.Source, FlyingLogoPalette.Default, 1.5);
        bool spriteHasInk = false;
        for (int i = 3; i < sprite.Pixels.Length; i += 4)
        {
            if (sprite.Pixels[i] > 0)
            {
                spriteHasInk = true;
                break;
            }
        }
        Check.True(sprite.Width > 0 && sprite.Height > 0 &&
                   sprite.Pixels.Length == sprite.Width * sprite.Height * 4 && spriteHasInk,
            "FlyingLogoWindow.RenderBadgeSprite rasterizes a non-empty premultiplied badge sprite.");

        var workArea = new Rect(0, 0, 1280, 720);
        var homeOrigin = new Point(400, 300);
        var flying = new FlyingLogoWindow(sprite, homeOrigin, 45, 2250, workArea, 1.5, 1.5, () => homeOrigin, FlyingLogoPalette.Default);
        byte[] frameBuffer = new byte[192 * 192 * 4];
        flying.RenderFrameCore(frameBuffer, 192, 192);
        bool frameHasAlpha = false;
        for (int i = 3; i < frameBuffer.Length; i += 4)
        {
            if (frameBuffer[i] > 0)
            {
                frameHasAlpha = true;
                break;
            }
        }
        Check.True(frameHasAlpha, "FlyingLogoWindow.RenderFrameCore composites visible rotated pixels.");

        bool flyingActive = true;
        bool renderedBounceFrame = false;
        for (int tick = 0; tick < 1600 && flyingActive; tick++)
        {
            flyingActive = flying.StepPhysicsCore(1.0 / 180.0, workArea, () => homeOrigin);
            if (!renderedBounceFrame && flying.BounceCount > 0)
            {
                flying.RenderFrameCore(frameBuffer, 192, 192);
                renderedBounceFrame = true;
            }
        }

        Check.True(!flyingActive && flying.BounceCount >= 8 && renderedBounceFrame,
            "FlyingLogoWindow steps smoothly at 180 Hz, renders bounces/sparks, and returns home.");

        settingsTabs.SelectedItem = editorTab;
        settingsContent.Measure(new Size(820, 760));
        settingsContent.Arrange(new Rect(0, 0, 820, 760));
        settingsContent.UpdateLayout();

        foreach (var combo in new[] { timeMode, modelSelect, themeSelect, langSelect })
        {
            var toggle = combo.Template.FindName("ToggleButton", combo) as System.Windows.Controls.Primitives.ToggleButton;
            Check.True(toggle is not null && toggle.Template.FindName("DropBadge", toggle) is Border,
                "Custom ComboBox template includes a distinct clickable dropdown badge.");
            Check.True(combo.Cursor is null && toggle!.Cursor == Cursors.Hand,
                "ComboBox keeps Hand cursor on ToggleButton without propagating it to popup chrome.");
            combo.IsDropDownOpen = true;
            combo.IsDropDownOpen = false;
        }

        foreach (var dialog in dialogs)
            dialog.Close();
    }

    private static void AppDataPathsAndSettingsCleanup()
    {
        string expectedDefault = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SRT Editor");
        Check.True(string.Equals(AppPaths.DefaultDataDirectory, expectedDefault, StringComparison.OrdinalIgnoreCase),
            "Default data directory resolves to LocalApplicationData\\SRT Editor rather than executable folder.");

        string tempRoot = Directory.CreateTempSubdirectory("SrtEditor-storage-check-").FullName;
        string legacyCache = Path.Combine(tempRoot, "legacy-cache");
        string appDataTarget = Path.Combine(tempRoot, "appdata");
        try
        {
            Directory.CreateDirectory(Path.Combine(legacyCache, "versions"));
            Directory.CreateDirectory(Path.Combine(legacyCache, "models"));
            File.WriteAllText(Path.Combine(legacyCache, "settings.json"), "{\"splitTimeInput\":true}");
            File.WriteAllText(Path.Combine(legacyCache, "crash.log"), "sample crash");
            File.WriteAllText(Path.Combine(legacyCache, "versions", "sample.srt-version.json"), "{}");
            File.WriteAllText(Path.Combine(legacyCache, "models", "ggml-base.bin"), "model-bytes");

            AppPaths.MigrateLegacyCacheIfNeeded(legacyCache, appDataTarget);

            Check.True(File.Exists(Path.Combine(appDataTarget, "settings.json")) &&
                       File.Exists(Path.Combine(appDataTarget, "crash.log")) &&
                       File.Exists(Path.Combine(appDataTarget, "versions", "sample.srt-version.json")) &&
                       File.Exists(Path.Combine(appDataTarget, "models", "ggml-base.bin")) &&
                       !Directory.Exists(legacyCache),
                "Legacy cache files migrate to AppData cleanly and remove the empty cache folder.");

            string previousOverride = AppPaths.DataDirectory;
            AppPaths.SetDataDirectoryForTests(appDataTarget);
            try
            {
                EditorPreferences.SaveSplitTimeInput(true);
                EditorPreferences.SaveMagneticSnap(true);
                EditorPreferences.SaveWhisperModelId("small");
                Directory.CreateDirectory(WhisperModel.DefaultDirectory);
                File.WriteAllText(Path.Combine(WhisperModel.DefaultDirectory, "unrelated.bin"), "keep");
                File.WriteAllText(Path.Combine(WhisperModel.DefaultDirectory, "pending.download"), "tmp");

                var versionStore = new VersionStore(AppPaths.VersionsDirectory);
                var editor = new EditorViewModel(versionStore)
                {
                    SplitTimeInput = EditorPreferences.ReadSplitTimeInput()
                };
                var settings = new EditorSettingsWindow(editor);
                try
                {
                    var settingsTabs = (TabControl)settings.FindName("SettingsTabs");
                    settingsTabs.SelectedItem = settings.FindName("FilesTab");
                    var content = (FrameworkElement)settings.Content;
                    content.Measure(new Size(640, 760));
                    content.Arrange(new Rect(0, 0, 640, 760));
                    content.UpdateLayout();

                    var cacheFolder = (TextBox)settings.FindName("CacheFolder");
                    var openDataButton = (Button)settings.FindName("OpenDataFolderButton");
                    var openModelsButton = (Button)settings.FindName("OpenModelFolderButton");
                    var clearHistory = (Button)settings.FindName("ClearHistoryButton");
                    var clearModels = (Button)settings.FindName("ClearModelsButton");
                    var resetSettings = (Button)settings.FindName("ResetSettingsButton");
                    var clearAll = (Button)settings.FindName("ClearAllDataButton");
                    var historySummary = (TextBlock)settings.FindName("HistorySummaryText");
                    var modelsSummary = (TextBlock)settings.FindName("ModelsSummaryText");
                    var settingsSummary = (TextBlock)settings.FindName("SettingsSummaryText");
                    var logsSummary = (TextBlock)settings.FindName("LogsAndTempSummaryText");

                    var distinctParents = new[] { openDataButton, clearHistory, clearModels, resetSettings, clearAll }
                        .Select(b => b.Parent)
                        .Distinct()
                        .Count();

                    Check.True(cacheFolder.Text == appDataTarget &&
                               openDataButton is not null && openModelsButton is not null &&
                               clearHistory is not null && clearModels is not null &&
                               resetSettings is not null && clearAll is not null &&
                               !string.IsNullOrWhiteSpace(historySummary.Text) &&
                               !string.IsNullOrWhiteSpace(modelsSummary.Text) &&
                               !string.IsNullOrWhiteSpace(settingsSummary.Text) &&
                               !string.IsNullOrWhiteSpace(logsSummary.Text) &&
                               distinctParents == 5 &&
                               openDataButton.ActualHeight >= 34 &&
                               clearHistory.ActualHeight >= 34 &&
                               clearModels.ActualHeight >= 34 &&
                               resetSettings.ActualHeight >= 34 &&
                               clearAll.ActualHeight >= 34,
                        "Settings window exposes AppData path, expanded separated action cards, and individual summaries.");

                    Check.True(settings.ClearHistoryCore() == 1 &&
                               !File.Exists(Path.Combine(appDataTarget, "versions", "sample.srt-version.json")) &&
                               File.Exists(Path.Combine(WhisperModel.DefaultDirectory, "ggml-base.bin")),
                        "Clearing history deletes only version snapshots.");

                    Check.True(settings.ClearModelsCore() == 1 &&
                               !File.Exists(Path.Combine(WhisperModel.DefaultDirectory, "ggml-base.bin")) &&
                               !File.Exists(Path.Combine(WhisperModel.DefaultDirectory, "pending.download")) &&
                               File.Exists(Path.Combine(WhisperModel.DefaultDirectory, "unrelated.bin")) &&
                               File.Exists(AppPaths.SettingsPath),
                        "Clearing models deletes known catalog models and partial downloads without touching settings or unrelated files.");

                    Check.True(settings.ResetSettingsCore() &&
                               !File.Exists(AppPaths.SettingsPath) &&
                               !editor.SplitTimeInput &&
                               !EditorPreferences.ReadMagneticSnap() &&
                               WhisperModel.Selected.Id == "base",
                        "Resetting settings removes settings.json and restores default editor preferences.");

                    File.WriteAllText(Path.Combine(appDataTarget, "versions", "extra.srt-version.json"), "{}");
                    File.WriteAllText(Path.Combine(WhisperModel.DefaultDirectory, "ggml-tiny.bin"), "tiny");
                    File.WriteAllText(AppPaths.CrashLogPath, "crash");
                    EditorPreferences.SaveSplitTimeInput(true);
                    settings.ClearAllDataCore();
                    Check.True(!File.Exists(Path.Combine(appDataTarget, "versions", "extra.srt-version.json")) &&
                               !File.Exists(Path.Combine(WhisperModel.DefaultDirectory, "ggml-tiny.bin")) &&
                               !File.Exists(AppPaths.SettingsPath) &&
                               !File.Exists(AppPaths.CrashLogPath),
                        "ClearAllDataCore removes history, models, settings, and crash log together.");
                }
                finally
                {
                    settings.Close();
                }
            }
            finally
            {
                AppPaths.SetDataDirectoryForTests(previousOverride);
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void ThemeIsSelfContainedWithoutFluent(MainWindow window)
    {
        var merged = Application.Current.Resources.MergedDictionaries
            .Select(dict => dict.Source?.OriginalString ?? "")
            .ToArray();
        Check.True(merged.All(src => !src.Contains("PresentationFramework.Fluent", StringComparison.OrdinalIgnoreCase)),
            "Application theme no longer depends on Windows PresentationFramework.Fluent.");

        var diffPreview = (RichTextBox)window.FindName("DiffPreview");
        Check.True(diffPreview.ContextMenu is not null && diffPreview.ContextMenu.Items.Count >= 3,
            "Custom styled ContextMenu and items remain attached to DiffPreview.");
    }

    private static void DisabledButtonsDimEntireControl(MainWindow window)
    {
        var undoButton = (Button)window.FindName("SubtitleUndo");
        Check.True(!undoButton.IsEnabled && undoButton.Template.FindName("Root", undoButton) is FrameworkElement undoRoot &&
                   undoRoot.Opacity < 0.5,
            "Disabled toolbar buttons dim their entire root including text.");

        foreach (string styleKey in new[] { "PrimaryButton", "DestructiveButton" })
        {
            var button = new Button
            {
                Style = (Style)Application.Current.FindResource(styleKey),
                IsEnabled = false,
                Content = styleKey
            };
            button.Measure(new Size(160, 40));
            button.Arrange(new Rect(0, 0, 160, 40));
            button.ApplyTemplate();

            var root = button.Template.FindName("Root", button) as FrameworkElement;
            var hover = button.Template.FindName("HoverOverlay", button) as FrameworkElement;
            var pressed = button.Template.FindName("PressedOverlay", button) as FrameworkElement;
            Check.True(root is not null && hover is not null && pressed is not null && root.Opacity < 0.5,
                $"{styleKey} keeps Root/HoverOverlay/PressedOverlay and dims the entire disabled button.");
        }
    }

    private static void NonInteractiveTabContentUsesDefaultCursor(MainWindow window)
    {
        var editorTabs = (TabControl)window.FindName("EditorTabs");
        var subtitlesTab = (TabItem)window.FindName("SubtitlesTab");
        var voiceoverTab = (TabItem)window.FindName("VoiceoverTab");
        var cueList = (ListBox)window.FindName("CueList");
        var voiceoverPanel = (VoiceoverTextPanel)window.FindName("VoiceoverPanel");
        var content = (FrameworkElement)window.Content;

        Check.True(subtitlesTab.Cursor is null && voiceoverTab.Cursor is null,
            "TabItem styles must not set Cursor=Hand directly because WPF QueryCursor routes through logical parents.");
        Check.True(QueryCursor(cueList) is null,
            "Non-interactive areas inside SubtitlesTab keep the default arrow cursor.");

        var subtitlesHeader = subtitlesTab.Template.FindName("HeaderRoot", subtitlesTab) as FrameworkElement
            ?? throw new InvalidOperationException("SubtitlesTab HeaderRoot was not found.");
        var voiceoverHeader = voiceoverTab.Template.FindName("HeaderRoot", voiceoverTab) as FrameworkElement
            ?? throw new InvalidOperationException("VoiceoverTab HeaderRoot was not found.");

        Check.True(subtitlesHeader.Cursor is null && voiceoverHeader.Cursor == Cursors.Hand,
            "Inactive tab header pill shows Hand cursor while active tab header pill shows default arrow.");

        editorTabs.SelectedItem = voiceoverTab;
        content.UpdateLayout();
        try
        {
            Check.True(QueryCursor(voiceoverPanel) is null,
                "Non-interactive areas inside VoiceoverTab keep the default arrow cursor.");
            Check.True(voiceoverHeader.Cursor is null && subtitlesHeader.Cursor == Cursors.Hand,
                "Switching tabs moves Hand cursor only to the inactive tab header pill.");
        }
        finally
        {
            editorTabs.SelectedItem = subtitlesTab;
            content.UpdateLayout();
        }
    }

    private static Cursor? QueryCursor(UIElement element)
    {
        var args = new QueryCursorEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.QueryCursorEvent };
        element.RaiseEvent(args);
        return args.Cursor;
    }

    private static void EmptySrtPanelVisibilityAndDropFilter(MainWindow window)
    {
        var editor = (EditorViewModel)window.DataContext;
        var openPanel = (Button)window.FindName("OpenSrtEmptyPanel");
        var content = (FrameworkElement)window.Content;

        Check.True(editor.IsEmpty && openPanel.Visibility == Visibility.Visible && openPanel.AllowDrop,
            "Empty subtitle list shows the interactive Open SRT panel with drag-and-drop enabled.");

        editor.Add();
        content.UpdateLayout();
        Check.True(!editor.IsEmpty && openPanel.Visibility == Visibility.Collapsed,
            "Adding a cue collapses the Open SRT empty panel.");

        editor.New();
        content.UpdateLayout();
        Check.True(editor.IsEmpty && openPanel.Visibility == Visibility.Visible,
            "Resetting to a new document reveals the Open SRT panel again.");

        string tempSrt = Path.Combine(Path.GetTempPath(), $"srt-editor-drop-{Guid.NewGuid():N}.srt");
        string tempTxt = Path.Combine(Path.GetTempPath(), $"srt-editor-drop-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(tempSrt, "");
            File.WriteAllText(tempTxt, "");
            Check.True(MainWindow.FindDroppedSrtPath([tempTxt, tempSrt]) == tempSrt,
                "Drop filter picks an existing .srt file and skips other extensions.");
            Check.True(MainWindow.FindDroppedSrtPath([tempTxt, tempSrt + ".missing.srt"]) is null,
                "Drop filter rejects non-.srt and missing paths.");
        }
        finally
        {
            File.Delete(tempSrt);
            File.Delete(tempTxt);
        }
    }

    private static void MarkStartShortcutAndWaveformMarkers(MainWindow window, AudioPanel panel,
        AudioPlayback playback, HwndSource source)
    {
        var editor = (EditorViewModel)window.DataContext;
        var wave = (WaveformView)panel.FindName("WaveDisplay");
        var cueList = (ListBox)window.FindName("CueList");
        var disclosure = (Button)window.FindName("AudioDisclosure");
        var positionInput = (TextBox)panel.FindName("PositionInput");
        var tabs = (TabControl)window.FindName("EditorTabs");
        var subtitlesTab = (TabItem)window.FindName("SubtitlesTab");
        var voiceoverTab = (TabItem)window.FindName("VoiceoverTab");
        var voiceoverPanel = (VoiceoverTextPanel)window.FindName("VoiceoverPanel");
        var voiceoverSource = (TextBox)voiceoverPanel.FindName("SourceText");
        var magnetButton = (System.Windows.Controls.Primitives.ToggleButton)panel.FindName("MagneticSnapButton");
        bool previousSnap = EditorPreferences.ReadMagneticSnap();
        var content = (FrameworkElement)window.Content;

        try
        {
            var first = editor.Add();
            first.Text = "Первая";
            var second = editor.Add();
            second.Text = "Вторая";
            editor.FlushPendingEdits();
            editor.Selected = first;

            playback.Seek(2500);
            Check.True(wave.Markers.Count == 0 && wave.DurationMs == 20_000d,
                "Waveform receives timeline duration and skips cues without Start timestamps.");

            Check.True(RaisePreviewKey(cueList, source, Key.M), "M shortcut is handled when focus is in the cue list.");
            Check.True(first.Start == "00:00:02,500" && first.End.Length == 0 && editor.Selected == second,
                "Pressing M stamps playback time on the selected block Start and moves selection to the next block.");
            Check.True(wave.Markers.Count == 1 && wave.Markers[0].Number == 1 && wave.Markers[0].StartMs == 2500 &&
                       wave.Markers[0].EndMs is null && wave.SelectedMarkerId == second.Data.Id,
                "Waveform tracks stamped block start markers and highlights the selected block.");

            playback.Seek(6125);
            Check.True(RaisePreviewKey(disclosure, source, Key.M), "M shortcut works when focus is on a button.");
            Check.True(second.Start == "00:00:06,125" && editor.Selected == second && wave.Markers.Count == 2 &&
                       wave.Markers[1].Number == 2 && wave.Markers[1].StartMs == 6125,
                "Pressing M on the last block marks its Start without moving past the end.");

            Check.True(!RaisePreviewKey(positionInput, source, Key.M) && second.Start == "00:00:06,125",
                "Plain M inside an editable textbox is left for text entry.");

            playback.Seek(7000);
            Check.True(window.HandleShortcutKey(Key.M, ModifierKeys.Control, isRepeat: false, positionInput) &&
                       second.Start == "00:00:07,000",
                "Ctrl+M marks Start even while typing inside an editable field.");
            editor.Undo();
            Check.True(second.Start == "00:00:06,125", "Ctrl+Z reverts the stamped Start cleanly.");

            editor.FillEnds();
            Check.True(wave.Markers.Count == 2 && wave.Markers[0].EndMs == 6125,
                "FillEnds populates the marker End time on the waveform.");

            second.End = "00:00:10,000";
            editor.FlushPendingEdits();

            wave.Measure(new Size(720, 96));
            wave.Arrange(new Rect(0, 0, 720, 96));
            wave.UpdateLayout();

            double seamX = (6125.0 / 20_000.0) * wave.RenderSize.Width;
            var hitEnd = wave.HitTestMarkerHandle(new Point(seamX - 4, 10));
            var hitStart = wave.HitTestMarkerHandle(new Point(seamX + 4, 10));
            Check.True(hitEnd == new WaveformMarkerHit(first.Data.Id, 1, WaveformMarkerEdge.End),
                "Hovering left of a shared boundary targets the previous cue's End handle.");
            Check.True(hitStart == new WaveformMarkerHit(second.Data.Id, 2, WaveformMarkerEdge.Start),
                "Hovering right of a shared boundary targets the next cue's Start handle.");
            Check.True(wave.HitTestMarkerHandle(new Point(seamX, 45)) is null,
                "Clicking on the waveform below the flag strip continues to seek instead of grabbing markers.");

            Check.True(panel.TryBeginMarkerDragAt(new Point(seamX - 4, 10)),
                "Dragging an End flag starts a live timing transaction.");
            panel.MoveMarkerDragTo((5000.0 / 20_000.0) * wave.RenderSize.Width);
            panel.CompleteMarkerDrag(commit: true);
            Check.True(first.End == "00:00:05,000" && wave.Markers[0].EndMs == 5000,
                "Dragging the End flag updates both the cue timing and waveform marker span.");

            double movedEndX = (5000.0 / 20_000.0) * wave.RenderSize.Width;
            Check.True(panel.TryBeginMarkerDragAt(new Point(movedEndX - 4, 10)),
                "Dragging an End flag can start again after moving.");
            panel.MoveMarkerDragTo((1000.0 / 20_000.0) * wave.RenderSize.Width);
            panel.CompleteMarkerDrag(commit: true);
            Check.True(first.End == "00:00:02,510",
                "Dragging an End flag past Start clamps safely to maintain minimum duration.");

            editor.Undo();
            editor.Undo();
            Check.True(first.End == "00:00:06,125", "Each marker drag commits cleanly for single-step Ctrl+Z undo.");

            Check.True(panel.TryBeginMarkerDragAt(new Point(seamX + 4, 10)),
                "Dragging the Start flag starts cleanly on the right side of the seam.");
            panel.MoveMarkerDragTo((7500.0 / 20_000.0) * wave.RenderSize.Width);
            Check.True(window.HandleShortcutKey(Key.Escape, ModifierKeys.None, isRepeat: false, wave) &&
                       second.Start == "00:00:06,125",
                "Pressing Escape cancels an active flag drag and restores the original timing.");

            // Elastic neighbor push & spring-back when dragging End past next block's Start (2500..5000 vs 6125..10000)
            panel.IsMagneticSnapEnabled = false;
            Check.True(panel.TryBeginMarkerDragAt(new Point(seamX - 4, 10)),
                "Setup drag moves cue 1 End back to 5s to create a gap before cue 2.");
            panel.MoveMarkerDragTo((5000.0 / 20_000.0) * wave.RenderSize.Width);
            panel.CompleteMarkerDrag(commit: true);
            double firstEndAt5000X = (5000.0 / 20_000.0) * wave.RenderSize.Width;

            Check.True(panel.TryBeginMarkerDragAt(new Point(firstEndAt5000X - 4, 10)),
                "Begin coupled End-flag drag on cue 1.");
            panel.MoveMarkerDragTo((7500.0 / 20_000.0) * wave.RenderSize.Width);
            Check.True(first.End == "00:00:07,500" && second.Start == "00:00:07,500" &&
                       wave.Markers[1].StartMs == 7500,
                "Dragging End into next block pushes next block Start forward without overlap.");

            panel.MoveMarkerDragTo((4500.0 / 20_000.0) * wave.RenderSize.Width);
            Check.True(first.End == "00:00:04,500" && second.Start == "00:00:06,125" &&
                       wave.Markers[1].StartMs == 6125,
                "Dragging End back before releasing springs next block Start back to its original position.");

            panel.MoveMarkerDragTo((12000.0 / 20_000.0) * wave.RenderSize.Width);
            Check.True(first.End == "00:00:09,990" && second.Start == "00:00:09,990",
                "Pushing into next block stops cleanly before collapsing next block below 10ms.");

            panel.MoveMarkerDragTo((7200.0 / 20_000.0) * wave.RenderSize.Width);
            panel.CompleteMarkerDrag(commit: true);
            Check.True(first.End == "00:00:07,200" && second.Start == "00:00:07,200",
                "Committing pushed boundary keeps non-overlapping adjacent timings.");
            editor.Undo();
            Check.True(first.End == "00:00:05,000" && second.Start == "00:00:06,125",
                "One Ctrl+Z restores both cue 1 End and cue 2 Start to their pre-drag positions.");

            // Symmetrical Start push & spring-back (dragging cue 2 Start left past cue 1 End at 5000)
            Check.True(panel.TryBeginMarkerDragAt(new Point(seamX + 4, 10)),
                "Begin coupled Start-flag drag on cue 2.");
            panel.MoveMarkerDragTo((3500.0 / 20_000.0) * wave.RenderSize.Width);
            Check.True(first.End == "00:00:03,500" && second.Start == "00:00:03,500",
                "Dragging Start left into previous block pushes previous block End backward.");
            panel.MoveMarkerDragTo((5500.0 / 20_000.0) * wave.RenderSize.Width);
            Check.True(first.End == "00:00:05,000" && second.Start == "00:00:05,500",
                "Pulling Start back right springs previous block End back to its original timestamp.");
            Check.True(window.HandleShortcutKey(Key.Escape, ModifierKeys.None, isRepeat: false, wave) &&
                       first.End == "00:00:05,000" && second.Start == "00:00:06,125",
                "Canceling Start push restores both cues cleanly.");

            // Magnetic snap mode: toggle button, approach snap, detent hold, breakaway push, and re-arm
            Check.True(magnetButton is not null && magnetButton.Cursor == Cursors.Hand,
                "Audio panel includes the Magnetic Snap ToggleButton with Hand cursor.");
            panel.IsMagneticSnapEnabled = false;
            magnetButton!.IsChecked = true;
            magnetButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check.True(panel.IsMagneticSnapEnabled && EditorPreferences.ReadMagneticSnap(),
                "Clicking the magnet toggle enables magnetic snap and persists the setting.");

            double cue2StartX = seamX;
            double cue1EndX = firstEndAt5000X;
            Check.True(panel.TryBeginMarkerDragAt(new Point(cue1EndX - 4, 10)),
                "Begin magnetic End-flag drag on cue 1.");
            panel.MoveMarkerDragTo(cue2StartX - 5.0);
            Check.True(first.End == "00:00:06,125" && second.Start == "00:00:06,125" &&
                       wave.SnapGuideMs == 6125 && editor.Status.Contains("примагничено", StringComparison.Ordinal),
                "Approaching cue 2 Start magnetically snaps cue 1 End and displays the snap guide.");
            panel.MoveMarkerDragTo(cue2StartX + 8.0);
            Check.True(first.End == "00:00:06,125" && second.Start == "00:00:06,125" && wave.SnapGuideMs == 6125,
                "Initial push past the touching boundary holds magnetically within the detent threshold.");
            panel.MoveMarkerDragTo(cue2StartX + 22.0);
            Check.True(wave.SnapGuideMs is null && first.End == second.Start &&
                       SubtitleTime.TryParse(second.Start, out long pushedEndMs) && pushedEndMs > 6125,
                "Dragging past the breakaway threshold pushes cue 2 Start forward.");
            panel.MoveMarkerDragTo(cue2StartX - 20.0);
            Check.True(second.Start == "00:00:06,125" && wave.SnapGuideMs is null,
                "Pulling back past the re-arm threshold springs cue 2 Start back and re-arms the magnet.");
            panel.MoveMarkerDragTo(cue2StartX - 5.0);
            Check.True(first.End == "00:00:06,125" && wave.SnapGuideMs == 6125,
                "Re-approaching cue 2 Start after re-arming snaps cleanly again.");
            Check.True(window.HandleShortcutKey(Key.Escape, ModifierKeys.None, isRepeat: false, wave) &&
                       wave.SnapGuideMs is null && first.End == "00:00:05,000" && second.Start == "00:00:06,125",
                "Canceling magnetic End drag restores timings and clears the snap guide.");

            Check.True(panel.TryBeginMarkerDragAt(new Point(cue2StartX + 4, 10)),
                "Begin magnetic Start-flag drag on cue 2.");
            panel.MoveMarkerDragTo(cue1EndX + 5.0);
            Check.True(second.Start == "00:00:05,000" && first.End == "00:00:05,000" && wave.SnapGuideMs == 5000,
                "Approaching cue 1 End magnetically snaps cue 2 Start.");
            panel.MoveMarkerDragTo(cue1EndX - 8.0);
            Check.True(second.Start == "00:00:05,000" && first.End == "00:00:05,000" && wave.SnapGuideMs == 5000,
                "Start flag holds magnetically within the detent threshold.");
            panel.MoveMarkerDragTo(cue1EndX - 22.0);
            Check.True(wave.SnapGuideMs is null && first.End == second.Start &&
                       SubtitleTime.TryParse(first.End, out long pushedStartMs) && pushedStartMs < 5000,
                "Pushing Start flag past breakaway moves cue 1 End backward.");
            Check.True(window.HandleShortcutKey(Key.Escape, ModifierKeys.None, isRepeat: false, wave) &&
                       wave.SnapGuideMs is null && first.End == "00:00:05,000" && second.Start == "00:00:06,125",
                "Canceling magnetic Start drag restores timings and clears the snap guide.");

            editor.Undo();
            Check.True(first.End == "00:00:06,125" && second.Start == "00:00:06,125",
                "Restoring touching seam for unstick and push checks.");

            Check.True(panel.TryBeginMarkerDragAt(new Point(seamX - 4, 10)),
                "Begin drag on already-touching cue 1 End.");
            panel.MoveMarkerDragTo(seamX - 5.0);
            Check.True(first.End != "00:00:06,125" && wave.SnapGuideMs is null,
                "Pulling away from an already-touching boundary detaches immediately without sticking.");
            window.HandleShortcutKey(Key.Escape, ModifierKeys.None, isRepeat: false, wave);

            Check.True(panel.TryBeginMarkerDragAt(new Point(seamX - 4, 10)),
                "Re-begin drag on touching seam to verify push detent.");
            panel.MoveMarkerDragTo(seamX + 8.0);
            Check.True(first.End == "00:00:06,125" && second.Start == "00:00:06,125" && wave.SnapGuideMs == 6125,
                "Pushing right from an already-touching seam holds magnetically on first contact.");
            panel.MoveMarkerDragTo(seamX + 22.0);
            Check.True(wave.SnapGuideMs is null && SubtitleTime.TryParse(second.Start, out long touchingPushedMs) && touchingPushedMs > 6125,
                "Continuing past breakaway pushes the touching neighbor forward.");
            Check.True(window.HandleShortcutKey(Key.Escape, ModifierKeys.None, isRepeat: false, wave) &&
                       first.End == "00:00:06,125" && second.Start == "00:00:06,125",
                "Canceling touching seam push restores both cues cleanly.");

            wave.SetHoveredHandle(hitStart);
            wave.SetSnapGuideMs(6125);
            var waveBitmap = new RenderTargetBitmap(720, 110, 96, 96, PixelFormats.Pbgra32);
            waveBitmap.Render(wave);

            wave.SetViewport(new WaveformViewport(0.05, 0.4));
            wave.UpdateLayout();
            waveBitmap.Render(wave);
            wave.SetSnapGuideMs(null);
            wave.SetHoveredHandle(null);
            wave.SetViewport(WaveformViewport.Full);

            tabs.SelectedItem = voiceoverTab;
            content.UpdateLayout();
            voiceoverPanel.Text = "Первая. Вторая.";
            voiceoverSource.CaretIndex = voiceoverSource.Text.IndexOf('В');
            string savedFirstStart = first.Start;
            Check.True(!window.HandleShortcutKey(Key.M, ModifierKeys.None, isRepeat: false, cueList) &&
                       first.Start == savedFirstStart,
                "Plain M does not trigger subtitle marking when the Voiceover tab is selected.");
            Check.True(window.HandleShortcutKey(Key.M, ModifierKeys.Control, isRepeat: false, voiceoverSource) &&
                       voiceoverPanel.Text == "Первая. \r\n---\r\nВторая.",
                "Ctrl+M inserts a boundary line break at the caret on the Voiceover tab.");
        }
        finally
        {
            panel.IsMagneticSnapEnabled = previousSnap;
            EditorPreferences.SaveMagneticSnap(previousSnap);
            voiceoverPanel.Text = "";
            tabs.SelectedItem = subtitlesTab;
            editor.New();
            content.UpdateLayout();
        }
    }

    private static void AudioPanelSupportsDragAndDrop(AudioPanel panel)
    {
        Check.True(panel.AllowDrop && panel.Content is Grid rootGrid && rootGrid.Background == Brushes.Transparent,
            "AudioPanel accepts drag-and-drop across the entire hit-testable surface.");

        string tempWav = Path.Combine(Path.GetTempPath(), $"srt-editor-drop-{Guid.NewGuid():N}.wav");
        string tempMp3 = Path.Combine(Path.GetTempPath(), $"srt-editor-drop-{Guid.NewGuid():N}.MP3");
        string tempOgg = Path.Combine(Path.GetTempPath(), $"srt-editor-drop-{Guid.NewGuid():N}.ogg");
        string tempSrt = Path.Combine(Path.GetTempPath(), $"srt-editor-drop-{Guid.NewGuid():N}.srt");
        try
        {
            File.WriteAllText(tempWav, "");
            File.WriteAllText(tempMp3, "");
            File.WriteAllText(tempOgg, "");
            File.WriteAllText(tempSrt, "");
            Check.True(AudioPanel.FindDroppedAudioPath([tempSrt, tempWav]) == tempWav &&
                       AudioPanel.FindDroppedAudioPath([tempMp3]) == tempMp3 &&
                       AudioPanel.FindDroppedAudioPath([tempOgg]) == tempOgg,
                "AudioPanel drop filter selects existing audio files regardless of extension case.");
            Check.True(AudioPanel.FindDroppedAudioPath([tempSrt, tempWav + ".missing.wav"]) is null,
                "AudioPanel drop filter rejects subtitle and missing files.");
        }
        finally
        {
            File.Delete(tempWav);
            File.Delete(tempMp3);
            File.Delete(tempOgg);
            File.Delete(tempSrt);
        }
    }

    private static void VerticalSplittersResizeColumns(MainWindow window, AudioPanel panel)
    {
        var subtitlesSplitter = window.FindName("SubtitlesSplitter") as GridSplitter;
        var audioColumnsSplitter = panel.FindName("AudioColumnsSplitter") as GridSplitter;
        foreach (var splitter in new[] { subtitlesSplitter, audioColumnsSplitter })
        {
            Check.True(splitter is not null &&
                       splitter.ResizeDirection == GridResizeDirection.Columns &&
                       splitter.ResizeBehavior == GridResizeBehavior.PreviousAndNext &&
                       splitter.Cursor == Cursors.SizeWE,
                "Vertical GridSplitter uses PreviousAndNext column resizing with SizeWE cursor.");
        }
    }

    private static void TimeOffsetShiftsProjectionWithoutChangingSrt(MainWindow window, AudioPanel panel,
        AudioPlayback playback, HwndSource source)
    {
        Check.True(AudioPanel.TryParseOffsetMilliseconds("", out long zeroMs) && zeroMs == 0 &&
                   AudioPanel.TryParseOffsetMilliseconds("  ", out zeroMs) && zeroMs == 0 &&
                   AudioPanel.TryParseOffsetMilliseconds("0", out zeroMs) && zeroMs == 0 &&
                   AudioPanel.TryParseOffsetMilliseconds("-0", out zeroMs) && zeroMs == 0 &&
                   AudioPanel.TryParseOffsetMilliseconds("1", out long oneSec) && oneSec == 1000 &&
                   AudioPanel.TryParseOffsetMilliseconds("+1.5", out long posMs) && posMs == 1500 &&
                   AudioPanel.TryParseOffsetMilliseconds("1,250", out long commaMs) && commaMs == 1250 &&
                   AudioPanel.TryParseOffsetMilliseconds("-0.5", out long negHalf) && negHalf == -500 &&
                   AudioPanel.TryParseOffsetMilliseconds("−2", out long unicodeMinus) && unicodeMinus == -2000 &&
                   AudioPanel.TryParseOffsetMilliseconds("00:00:03,000", out long clockPos) && clockPos == 3000 &&
                   AudioPanel.TryParseOffsetMilliseconds("-00:00:01,500", out long clockNeg) && clockNeg == -1500,
            "Offset parser accepts empty, zero, signed seconds, and signed HH:MM:SS,MS formats.");

        foreach (string bad in new[] { "abc", "-", "+", "+ 1", "1.2.3", "1.1234", "999999999" })
        {
            Check.True(!AudioPanel.TryParseOffsetMilliseconds(bad, out _),
                $"Offset parser rejects invalid input '{bad}'.");
        }

        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var setFile = typeof(AudioPlayback).GetMethod("SetFile", members)!;
        var editor = (EditorViewModel)window.DataContext;
        var wave = (WaveformView)panel.FindName("WaveDisplay");
        var cueList = (ListBox)window.FindName("CueList");
        var offsetInput = (TextBox)panel.FindName("OffsetInput");
        var resetOffset = (Button)panel.FindName("ResetOffsetButton");
        var positionError = (TextBlock)panel.FindName("PositionError");
        var content = (FrameworkElement)window.Content;

        try
        {
            setFile.Invoke(playback, ["sample.wav"]);
            content.UpdateLayout();

            var first = editor.Add();
            first.Start = "00:00:00,000";
            first.End = "00:00:02,000";
            first.Text = "Первая";
            var second = editor.Add();
            second.Start = "00:00:04,000";
            second.End = "00:00:06,000";
            second.Text = "Вторая";
            editor.FlushPendingEdits();

            offsetInput.Text = "1";
            Check.True(panel.OffsetMilliseconds == 1000 && playback.SubtitleOffsetMilliseconds == 1000 &&
                       resetOffset.Visibility == Visibility.Visible,
                "Positive time offset updates AudioPanel and AudioPlayback and reveals the reset button.");

            Check.True(first.Start == "00:00:00,000" && first.End == "00:00:02,000" &&
                       second.Start == "00:00:04,000" && second.End == "00:00:06,000",
                "Applying a positive offset keeps SRT cue timings anchored from zero.");

            Check.True(wave.Markers.Count == 2 &&
                       wave.Markers[0].StartMs == 1000 && wave.Markers[0].EndMs == 3000 &&
                       wave.Markers[1].StartMs == 5000 && wave.Markers[1].EndMs == 7000,
                "Waveform markers project forward by +1s on the audio timeline.");

            playback.Seek(500);
            Check.True(playback.Caption == "", "Caption stays blank before the offset-shifted start at 500ms.");
            playback.Seek(1500);
            Check.True(playback.Caption == "Первая", "Caption appears at 1500ms when +1s offset shifts 0..2s block.");
            playback.Seek(2500);
            Check.True(playback.Caption == "Первая", "Caption remains active at 2500ms during projected interval.");
            playback.Seek(3500);
            Check.True(playback.Caption == "", "Caption clears after 3000ms projected end.");
            playback.Seek(5500);
            Check.True(playback.Caption == "Вторая", "Second block caption projects onto 5000..7000ms.");

            Check.True(!RaisePreviewKey(offsetInput, source, Key.Space) && !playback.IsPlaying,
                "Space inside the offset textbox does not toggle audio playback.");

            wave.Measure(new Size(720, 96));
            wave.Arrange(new Rect(0, 0, 720, 96));
            wave.UpdateLayout();

            double endFlagX = 3000.0 / 20_000.0 * wave.RenderSize.Width;
            Check.True(panel.TryBeginMarkerDragAt(new Point(endFlagX - 4, 10)),
                "Projected End flag is hit-testable at its shifted audio coordinate (3000ms).");
            panel.MoveMarkerDragTo(4500.0 / 20_000.0 * wave.RenderSize.Width);
            panel.CompleteMarkerDrag(commit: true);
            Check.True(first.End == "00:00:03,500" && first.Start == "00:00:00,000" &&
                       wave.Markers[0].EndMs == 4500,
                "Dragging an End flag at 4500ms audio converts back to 3500ms in SRT while keeping Start at zero.");

            double startFlagX = 1000.0 / 20_000.0 * wave.RenderSize.Width;
            Check.True(panel.TryBeginMarkerDragAt(new Point(startFlagX + 4, 10)),
                "Projected Start flag is hit-testable at 1000ms audio.");
            panel.MoveMarkerDragTo(0);
            panel.CompleteMarkerDrag(commit: true);
            Check.True(first.Start == "00:00:00,000" && wave.Markers[0].StartMs == 1000,
                "Dragging Start past audio zero stops at the offset floor so SRT timing cannot go negative.");

            editor.Selected = second;
            playback.Seek(3500);
            Check.True(RaisePreviewKey(cueList, source, Key.M) && second.Start == "00:00:02,500",
                "Pressing M at 3500ms audio with +1s offset stamps 00:00:02,500 into SRT.");

            editor.Selected = first;
            playback.Seek(500);
            Check.True(RaisePreviewKey(cueList, source, Key.M) && first.Start == "00:00:00,000",
                "Pressing M before the offset start clamps SRT Start safely to 00:00:00,000.");

            first.Start = "00:00:02,000";
            first.End = "00:00:04,000";
            second.Start = "00:00:04,500";
            editor.FlushPendingEdits();
            offsetInput.Text = "-0.5";
            Check.True(panel.OffsetMilliseconds == -500 &&
                       wave.Markers[0].StartMs == 1500 && wave.Markers[0].EndMs == 3500 &&
                       first.Start == "00:00:02,000",
                "Negative time offset shifts waveform markers earlier without modifying SRT timings.");
            playback.Seek(1600);
            Check.True(playback.Caption == "Первая", "Negative offset activates caption earlier on audio.");
            playback.Seek(3600);
            Check.True(playback.Caption == "", "Negative offset ends caption earlier on audio.");

            offsetInput.Text = "abc";
            Check.True(RaisePreviewKey(offsetInput, source, Key.Enter) &&
                       positionError.Visibility == Visibility.Visible &&
                       offsetInput.ReadLocalValue(Control.BorderBrushProperty) != DependencyProperty.UnsetValue &&
                       panel.OffsetMilliseconds == -500,
                "Confirming an invalid offset displays an error banner and preserves the previous offset.");

            Check.True(RaisePreviewKey(offsetInput, source, Key.Escape) &&
                       offsetInput.Text == "-0.5" &&
                       positionError.Visibility == Visibility.Collapsed &&
                       offsetInput.ReadLocalValue(Control.BorderBrushProperty) == DependencyProperty.UnsetValue &&
                       panel.OffsetMilliseconds == -500,
                "Pressing Escape reverts invalid offset text and clears error state.");

            resetOffset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check.True(panel.OffsetMilliseconds == 0 && playback.SubtitleOffsetMilliseconds == 0 &&
                       offsetInput.Text == "" && resetOffset.Visibility == Visibility.Collapsed &&
                       wave.Markers[0].StartMs == 2000 && wave.Markers[0].EndMs == 4000,
                "Clicking the reset button zeros the offset and restores direct 1:1 projection.");
        }
        finally
        {
            panel.SetSubtitleOffset(0);
            setFile.Invoke(playback, [null]);
            editor.New();
            content.UpdateLayout();
        }
    }

    private static void ToolTipsRequireShiftModifier(MainWindow window, AudioPanel panel, HwndSource source)
    {
        var previousModifiers = ShiftToolTip.ModifiersProvider;
        var previousMouse = ShiftToolTip.MouseButtonDownProvider;

        try
        {
            var waveSurface = (Border)panel.FindName("WaveSurface");
            var waveDisplay = (WaveformView)panel.FindName("WaveDisplay");
            var zoomInButton = (Button)panel.FindName("ZoomInButton");
            var run = new Run("фрагмент") { ToolTip = "Было: 1" };

            bool mouseDown = false;
            ModifierKeys activeModifiers = ModifierKeys.None;
            ShiftToolTip.ModifiersProvider = () => activeModifiers;
            ShiftToolTip.MouseButtonDownProvider = () => mouseDown;

            IInputElement[] targets = [waveSurface, zoomInButton, run];
            ModifierKeys[] blockedModifiers =
            [
                ModifierKeys.None,
                ModifierKeys.Alt,
                ModifierKeys.Control,
                ModifierKeys.Shift | ModifierKeys.Alt,
                ModifierKeys.Shift | ModifierKeys.Control
            ];

            foreach (var modifiers in blockedModifiers)
            {
                activeModifiers = modifiers;
                foreach (var target in targets)
                {
                    Check.True(RaiseToolTipOpening(target),
                        $"Tooltip opening on {target.GetType().Name} is suppressed when modifiers are {modifiers}.");
                }
            }

            activeModifiers = ModifierKeys.Shift;
            mouseDown = true;
            foreach (var target in targets)
            {
                Check.True(RaiseToolTipOpening(target),
                    $"Tooltip opening on {target.GetType().Name} is suppressed while a mouse button is pressed.");
            }

            mouseDown = false;
            foreach (var target in targets)
            {
                Check.True(!RaiseToolTipOpening(target),
                    $"Tooltip opening on {target.GetType().Name} is allowed when Shift is held alone.");
            }

            var owner = ShiftToolTip.FindToolTipOwner(waveDisplay, window);
            Check.True(owner is { } found && ReferenceEquals(found.Owner, waveSurface),
                "FindToolTipOwner walks up from WaveDisplay to WaveSurface when enabled.");

            var disabledBox = new Border { ToolTip = "Недоступно", IsEnabled = false };
            Check.True(ShiftToolTip.FindToolTipOwner(disabledBox, disabledBox) is null,
                "Disabled controls without ShowOnDisabled do not resolve a tooltip.");

            var runOwner = ShiftToolTip.FindToolTipOwner(run, new Paragraph(run));
            Check.True(runOwner is { } foundRun && ReferenceEquals(foundRun.Owner, run) &&
                       Equals(foundRun.Content, "Было: 1"),
                "FindToolTipOwner safely resolves ContentElement Run tooltips without VisualTreeHelper exceptions.");

            var emptyTipBox = new Border { ToolTip = "   " };
            Check.True(ShiftToolTip.FindToolTipOwner(emptyTipBox, emptyTipBox) is null,
                "Blank tooltip strings are ignored.");

            Check.True(ShiftToolTip.TryShowForElement(waveDisplay, window) && ShiftToolTip.HasOpenManualTip,
                "Holding Shift on a hovered control opens a manual tooltip immediately on demand.");
            Check.True(RaiseToolTipOpening(waveSurface),
                "Native tooltip opening stays suppressed while a Shift manual tooltip is open.");

            RaisePreviewKey(window, source, Key.A);
            Check.True(!ShiftToolTip.HasOpenManualTip,
                "Pressing a non-Shift key closes the active Shift tooltip.");

            Check.True(ShiftToolTip.TryShowForElement(waveDisplay, window) && ShiftToolTip.HasOpenManualTip,
                "Re-open Shift tooltip to verify wheel dismissal.");
            window.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            });
            Check.True(!ShiftToolTip.HasOpenManualTip,
                "Mouse wheel (e.g. Shift+wheel pan) closes the active Shift tooltip.");

            Check.True(ShiftToolTip.TryShowForElement(waveDisplay, window) && ShiftToolTip.HasOpenManualTip,
                "Re-open Shift tooltip to verify Shift release dismissal.");
            activeModifiers = ModifierKeys.None;
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.LeftShift)
            {
                RoutedEvent = Keyboard.PreviewKeyUpEvent
            });
            Check.True(!ShiftToolTip.HasOpenManualTip,
                "Releasing Shift closes the active tooltip immediately.");
        }
        finally
        {
            ShiftToolTip.HideAll();
            ShiftToolTip.ModifiersProvider = previousModifiers;
            ShiftToolTip.MouseButtonDownProvider = previousMouse;
        }
    }

    private static bool RaiseToolTipOpening(IInputElement target)
    {
        var args = (ToolTipEventArgs)Activator.CreateInstance(
            typeof(ToolTipEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            [true],
            null)!;
        target.RaiseEvent(args);
        return args.Handled;
    }

    private static void DenseAndTouchingWaveformFlagsStayVisible(AudioPanel panel)
    {
        var wave = (WaveformView)panel.FindName("WaveDisplay");
        wave.Measure(new Size(720, 96));
        wave.Arrange(new Rect(0, 0, 720, 96));
        wave.UpdateLayout();

        try
        {
            wave.SetSelectedMarker(null);

            // 1. Contiguous FillEnds blocks (0..3s, 3..6s, ..., 15..18s): every block keeps both Start & End flags.
            var touching = new WaveformCueMarker[6];
            for (int i = 0; i < touching.Length; i++)
                touching[i] = new WaveformCueMarker(Guid.NewGuid(), i + 1, i * 3000.0, (i + 1) * 3000.0);
            wave.SetMarkers(touching);
            for (int i = 0; i < touching.Length; i++)
            {
                double sx = touching[i].StartMs / 20_000.0 * 720.0;
                double ex = touching[i].EndMs!.Value / 20_000.0 * 720.0;
                Check.True(wave.HitTestMarkerHandle(new Point(sx + 4, 10)) ==
                           new WaveformMarkerHit(touching[i].Id, i + 1, WaveformMarkerEdge.Start),
                    $"Touching block {i + 1} Start flag stays visible at the seam.");
                Check.True(wave.HitTestMarkerHandle(new Point(ex - 3, 10)) ==
                           new WaveformMarkerHit(touching[i].Id, i + 1, WaveformMarkerEdge.End),
                    $"Touching block {i + 1} End flag stays visible at the seam.");
            }

            // 2. Many dense contiguous blocks (40 blocks x 500ms = 18px each across 20s): all 40 keep visible flags.
            var dense = new WaveformCueMarker[40];
            for (int i = 0; i < dense.Length; i++)
                dense[i] = new WaveformCueMarker(Guid.NewGuid(), i + 1, i * 500.0, (i + 1) * 500.0);
            wave.SetMarkers(dense);
            for (int i = 0; i < dense.Length; i++)
            {
                double sx = dense[i].StartMs / 20_000.0 * 720.0;
                Check.True(wave.HitTestMarkerHandle(new Point(sx + 2, 10)) ==
                           new WaveformMarkerHit(dense[i].Id, i + 1, WaveformMarkerEdge.Start),
                    $"Dense cue {i + 1} (18px wide) still displays an interactive Start flag.");
            }

            // 3. Dense M-stamped start-only markers (25 x 500ms apart, End == null): none are hidden by neighbors.
            var stamped = new WaveformCueMarker[25];
            for (int i = 0; i < stamped.Length; i++)
                stamped[i] = new WaveformCueMarker(Guid.NewGuid(), i + 1, i * 500.0, null);
            wave.SetMarkers(stamped);
            for (int i = 0; i < stamped.Length; i++)
            {
                double sx = stamped[i].StartMs / 20_000.0 * 720.0;
                Check.True(wave.HitTestMarkerHandle(new Point(sx + 3, 10)) ==
                           new WaveformMarkerHit(stamped[i].Id, i + 1, WaveformMarkerEdge.Start),
                    $"Dense Start-only marker {i + 1} remains visible and clickable.");
            }

            // 4. Overlapping long marker [0..15s] never suppresses inner markers ([3..5s], [6..8s]).
            var outer = new WaveformCueMarker(Guid.NewGuid(), 1, 0, 15_000);
            var inner1 = new WaveformCueMarker(Guid.NewGuid(), 2, 3_000, 5_000);
            var inner2 = new WaveformCueMarker(Guid.NewGuid(), 3, 6_000, 8_000);
            wave.SetMarkers([outer, inner1, inner2]);
            Check.True(wave.HitTestMarkerHandle(new Point(3_000.0 / 20_000.0 * 720.0 + 4, 10))?.CueId == inner1.Id &&
                       wave.HitTestMarkerHandle(new Point(6_000.0 / 20_000.0 * 720.0 + 4, 10))?.CueId == inner2.Id,
                "Overlapping outer cue End does not hide nested cue flags.");
        }
        finally
        {
            wave.SetMarkers([]);
        }
    }

    private static void SetPlaybackReady(AudioPlayback playback)
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(AudioPlayback).GetMethod("SetDuration", members)!.Invoke(playback, [20_000d]);
        var setState = typeof(AudioPlayback).GetMethod("SetState", members)!;
        setState.Invoke(playback, [Enum.Parse(setState.GetParameters()[0].ParameterType, "Ready")]);
    }

    private static bool RaisePreviewKey(UIElement element, HwndSource source, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(args);
        return args.Handled;
    }

    private static CheckBox? FindCheckBox(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is CheckBox checkBox)
                return checkBox;
            if (FindCheckBox(child) is { } nested)
                return nested;
        }

        return null;
    }
}
