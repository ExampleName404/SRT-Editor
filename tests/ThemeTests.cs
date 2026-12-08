using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SrtEditor.Tests;

internal static class ThemeTests
{
    public static void Run()
    {
        try
        {
            AllThemeDictionariesHaveMatchingFrozenTokens();
            LiveThemeSwitchingUpdatesWindowsDiffAndWaveform();
            LiquidGlassTransparencyScalesFrozenBrushesAndPersists();
            CustomizableThemeLiveEditorAndColorPickerWork();
        }
        finally
        {
            if (Directory.Exists(AppPaths.ThemesDirectory))
            {
                try { Directory.Delete(AppPaths.ThemesDirectory, recursive: true); }
                catch (IOException) { }
            }
            EditorPreferences.Reset();
            AppTheme.SetGlassTransparency(EditorPreferences.DefaultGlassTransparency, applyIfActive: false);
            AppTheme.ReloadCatalog();
            AppTheme.Apply(AppTheme.Default.Id);
        }
    }

    private static void AllThemeDictionariesHaveMatchingFrozenTokens()
    {
        var skipped = AppTheme.ReloadCatalog();
        Check.True(skipped.Count == 0 &&
                   AppTheme.BuiltInCatalog.Count == 5 &&
                   AppTheme.Catalog.Count == AppTheme.BuiltInCatalog.Count + 1 &&
                   AppTheme.WarmSlate.DisplayName == "Warm Coffee (кофейная)" &&
                   AppTheme.Catalog.Any(t => AppTheme.IsCustomizable(t) && t.IsCustom),
            "Catalog registers 5 built-in presets plus the built-in customizable theme slot.");

        Check.True(AppTheme.Find(null) == AppTheme.Default &&
                   AppTheme.Find("unknown-theme") == AppTheme.Default &&
                   AppTheme.Find("PAPER-LIGHT") == AppTheme.PaperLight &&
                   AppTheme.IsCustomizable(AppTheme.Find("CUSTOM")),
            "AppTheme.Find resolves presets and customizable slot case-insensitively.");

        var reference = AppTheme.LoadDictionary(AppTheme.Default);
        var expectedKeys = reference.Keys.Cast<object>().Select(k => k.ToString()!).ToHashSet(StringComparer.Ordinal);
        Check.True(expectedKeys.Count > 50, "Default theme dictionary exposes all semantic tokens.");

        foreach (var slot in AppTheme.EditableColorSlots)
        {
            Check.True(expectedKeys.Contains(slot.Key),
                $"Editable color slot '{slot.Key}' exists in the reference theme dictionary.");
        }

        foreach (var theme in AppTheme.BuiltInCatalog)
        {
            var dict = AppTheme.LoadDictionary(theme);
            var keys = dict.Keys.Cast<object>().Select(k => k.ToString()!).ToHashSet(StringComparer.Ordinal);

            var missing = expectedKeys.Except(keys).ToArray();
            var extra = keys.Except(expectedKeys).ToArray();
            Check.True(missing.Length == 0 && extra.Length == 0,
                $"Theme '{theme.Id}' parity check failed. Missing: [{string.Join(", ", missing)}], Extra: [{string.Join(", ", extra)}].");

            foreach (string key in keys)
            {
                if (dict[key] is Freezable freezable)
                    Check.True(freezable.IsFrozen, $"Resource '{key}' in theme '{theme.Id}' must be frozen.");
            }

            var expectedGlow = theme == AppTheme.LiquidGlass ? Visibility.Visible : Visibility.Collapsed;
            Check.True(dict["AmbientGlowVisibility"] is Visibility glow && glow == expectedGlow,
                $"AmbientGlowVisibility for '{theme.Id}' matches expected glass ambient behavior.");

            if (theme == AppTheme.WarmSlate)
            {
                Check.True(((SolidColorBrush)dict["Canvas"]).Color == Color.FromRgb(0x20, 0x1F, 0x1D) &&
                           ((SolidColorBrush)dict["Accent"]).Color == Color.FromRgb(0xD9, 0x77, 0x57),
                    "Warm Coffee theme uses the sampled espresso canvas and terracotta-coral accent.");
            }
        }
    }

    private static void LiveThemeSwitchingUpdatesWindowsDiffAndWaveform()
    {
        var window = new MainWindow();
        var editor = (EditorViewModel)window.DataContext;
        EditorSettingsWindow? settings = null;

        try
        {
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(1240, 790));
            content.Arrange(new Rect(0, 0, 1240, 790));
            content.UpdateLayout();

            var first = editor.Add();
            first.Start = "00:00:01,000";
            first.End = "00:00:03,000";
            first.Text = "Было";
            editor.FlushPendingEdits();

            var diffPreview = (RichTextBox)window.FindName("DiffPreview");
            var ambientLayer = (UIElement)window.FindName("AmbientGlowLayer");
            var panel = (AudioPanel)window.FindName("SoundPanel");
            var wave = (WaveformView)panel.FindName("WaveDisplay");
            wave.SetDuration(10_000);
            wave.SetMarkers([new WaveformCueMarker(first.Data.Id, 1, 1000, 3000)]);
            wave.SetSelectedMarker(first.Data.Id);
            wave.SetSnapGuideMs(3000);
            wave.Measure(new Size(720, 110));
            wave.Arrange(new Rect(0, 0, 720, 110));
            wave.UpdateLayout();

            settings = new EditorSettingsWindow(editor);
            var settingsContent = (FrameworkElement)settings.Content;
            settingsContent.Measure(new Size(660, 620));
            settingsContent.Arrange(new Rect(0, 0, 660, 620));
            settingsContent.UpdateLayout();

            var themeCombo = (ComboBox)settings.FindName("ThemeSelection");
            var themeHint = (TextBlock)settings.FindName("ThemeHint");
            var editorCard = (Border)settings.FindName("CustomThemeEditorCard");
            var customizeButton = (Button)settings.FindName("CustomizeCurrentThemeButton");

            Check.True(themeCombo.Items.Count == AppTheme.Catalog.Count,
                "ThemeSelection ComboBox lists all built-in presets and customizable theme.");

            Color? darkDiffColor = null;
            Color? lightDiffColor = null;

            foreach (var theme in AppTheme.BuiltInCatalog.Where(t => t != AppTheme.Default).Append(AppTheme.Default))
            {
                themeCombo.SelectedItem = theme;
                content.UpdateLayout();
                settingsContent.UpdateLayout();

                Check.True(AppTheme.Current == theme &&
                           EditorPreferences.ReadThemeId() == theme.Id &&
                           themeHint.Text == theme.Description &&
                           editorCard.Visibility == Visibility.Collapsed &&
                           customizeButton.Visibility == Visibility.Visible,
                    $"Selecting preset '{theme.Id}' applies it live, hides inline custom editor, and saves selection.");

                var mergedSources = Application.Current.Resources.MergedDictionaries
                    .Select(d => d.Source?.OriginalString ?? "")
                    .ToArray();
                Check.True(mergedSources.Count(AppThemeSourceMatches) == 1 &&
                           mergedSources.Any(s => s.Contains(theme.ResourceFile, StringComparison.OrdinalIgnoreCase)) &&
                           mergedSources.All(s => !s.Contains("PresentationFramework.Fluent", StringComparison.OrdinalIgnoreCase)),
                    $"MergedDictionaries replaces only the theme palette for '{theme.Id}' without Fluent dependency.");

                Visibility expectedGlow = theme == AppTheme.LiquidGlass ? Visibility.Visible : Visibility.Collapsed;
                Check.True(ambientLayer.Visibility == expectedGlow,
                    $"Ambient glow visibility updates live for theme '{theme.Id}'.");

                var runBg = ExtractFirstNonNullRunBackground(diffPreview);
                Check.True(runBg is SolidColorBrush,
                    $"InlinePreview renders themed diff brushes for '{theme.Id}'.");

                var expectedDiff = (SolidColorBrush)Application.Current.FindResource("DiffChangeBackground");
                Check.True(((SolidColorBrush)runBg!).Color == expectedDiff.Color,
                    $"InlinePreview uses active theme DiffChangeBackground for '{theme.Id}'.");

                if (theme == AppTheme.LiquidGlass)
                    darkDiffColor = ((SolidColorBrush)runBg).Color;
                else if (theme == AppTheme.PaperLight)
                    lightDiffColor = ((SolidColorBrush)runBg).Color;

                var bitmap = new RenderTargetBitmap(720, 110, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(wave);
            }

            Check.True(darkDiffColor.HasValue && lightDiffColor.HasValue && darkDiffColor.Value != lightDiffColor.Value,
                "Paper Light switches InlinePreview diff highlights away from dark-mode colors.");

            Check.True(settings.ResetSettingsCore() &&
                       AppTheme.Current == AppTheme.Default &&
                       Equals(themeCombo.SelectedItem, AppTheme.Default) &&
                       editorCard.Visibility == Visibility.Collapsed,
                "ResetSettingsCore reverts active theme back to Liquid Glass and hides custom editor.");
            settings.Close();
            settings = null;

            Check.True(!File.Exists(AppPaths.SettingsPath),
                "Closing EditorSettingsWindow after reset does not recreate settings.json.");
        }
        finally
        {
            settings?.Close();
            editor.New();
            window.Close();
        }
    }

    private static void CustomizableThemeLiveEditorAndColorPickerWork()
    {
        var window = new MainWindow();
        var editor = (EditorViewModel)window.DataContext;
        EditorSettingsWindow? settings = null;
        string? externalThemePath = null;
        string? brokenPath = null;

        try
        {
            var ambientLayer = (UIElement)window.FindName("AmbientGlowLayer");

            settings = new EditorSettingsWindow(editor);
            var settingsTabs = (TabControl)settings.FindName("SettingsTabs");
            var interfaceTab = (TabItem)settings.FindName("InterfaceTab");
            settingsTabs.SelectedItem = interfaceTab;

            var settingsContent = (FrameworkElement)settings.Content;
            settingsContent.Measure(new Size(660, 620));
            settingsContent.Arrange(new Rect(0, 0, 660, 620));
            settingsContent.UpdateLayout();

            var themeCombo = (ComboBox)settings.FindName("ThemeSelection");
            var baseCombo = (ComboBox)settings.FindName("CustomBaseSelection");
            var editorCard = (Border)settings.FindName("CustomThemeEditorCard");
            var customizeButton = (Button)settings.FindName("CustomizeCurrentThemeButton");

            // 1. Switching from Warm Coffee to Настраиваемая seeds custom.json from Warm Coffee
            themeCombo.SelectedItem = AppTheme.WarmSlate;
            themeCombo.SelectedItem = AppTheme.Find(AppTheme.CustomizableId);
            settingsContent.UpdateLayout();

            Check.True(AppTheme.HasSavedCustomizableTheme() &&
                       AppTheme.IsCustomizable(AppTheme.Current) &&
                       EditorPreferences.ReadThemeId() == AppTheme.CustomizableId &&
                       editorCard.Visibility == Visibility.Visible &&
                       customizeButton.Visibility == Visibility.Collapsed &&
                       File.ReadAllText(AppTheme.CustomizableFilePath).Contains("\"warm-slate\"", StringComparison.Ordinal),
                "Selecting Настраиваемая initializes custom.json from the previously active theme and opens the inline editor.");

            var baseToggle = baseCombo.Template.FindName("ToggleButton", baseCombo) as System.Windows.Controls.Primitives.ToggleButton;
            Check.True(baseCombo.Cursor is null && baseToggle is not null && baseToggle.Cursor == Cursors.Hand,
                "CustomBaseSelection ComboBox preserves non-Hand cursor on root and Hand cursor on ToggleButton.");

            // 2. Editing colors in-app updates resources, derived brushes, and auto-contrast AccentInk
            settings.SetCustomColorCore("Canvas", Color.FromRgb(0x11, 0x22, 0x33));
            settings.SetCustomColorCore("Surface", Color.FromRgb(0x22, 0x33, 0x44));
            settings.SetCustomColorCore("Accent", Color.FromRgb(0xFF, 0xE6, 0x00));
            settings.SetCustomColorCore("Error", Color.FromRgb(0xE5, 0x39, 0x35));

            var brightAccentInk = (SolidColorBrush)Application.Current.FindResource("AccentInk");
            var canvasBrush = (SolidColorBrush)Application.Current.FindResource("Canvas");
            var primaryFill = (SolidColorBrush)Application.Current.FindResource("PrimaryGlassFill");
            var buttonFill = (SolidColorBrush)Application.Current.FindResource("GlassButtonFill");
            var waveBrush = (SolidColorBrush)Application.Current.FindResource("WaveSignalBrush");
            var destructiveFill = (SolidColorBrush)Application.Current.FindResource("DestructiveGlassFill");

            Check.True(canvasBrush.Color == Color.FromRgb(0x11, 0x22, 0x33) &&
                       canvasBrush.IsFrozen &&
                       primaryFill.Color == Color.FromRgb(0xFF, 0xE6, 0x00) &&
                       buttonFill.Color != Color.FromRgb(0x22, 0x33, 0x44) &&
                       waveBrush.IsFrozen &&
                       destructiveFill.Color.R == 0xE5 &&
                       brightAccentInk.Color == Color.FromRgb(0x14, 0x14, 0x16),
                "In-app color edits freeze brushes, derive chrome/wave/destructive fills, and pick dark AccentInk on bright yellow Accent.");

            settings.SetCustomColorCore("Accent", Color.FromRgb(0x1A, 0x23, 0x7E));
            var darkAccentInk = (SolidColorBrush)Application.Current.FindResource("AccentInk");
            Check.True(darkAccentInk.Color == Colors.White &&
                       Application.Current.Resources.MergedDictionaries.Count(AppTheme.IsThemeDictionary) == 1,
                "Dark indigo Accent automatically picks white AccentInk without duplicating theme dictionaries.");

            // 3. Toggles, base switch, single-color reset, live preview without disk write, and full reset
            settings.SetCustomGlassBackdropCore(true);
            Check.True(AppTheme.Current.UseGlassBackdrop && ambientLayer.Visibility == Visibility.Visible,
                "Enabling glass backdrop inside custom editor enables Acrylic mode and AmbientGlowVisibility.");

            settings.SetCustomDarkModeCore(false);
            Check.True(!AppTheme.Current.IsDark,
                "Toggling dark mode off persists IsDark=false on the customizable theme.");

            settings.SelectCustomBaseCore(AppTheme.PaperLight);
            settings.SetCustomColorCore("Canvas", null);
            Check.True(((SolidColorBrush)Application.Current.FindResource("Canvas")).Color == Color.FromRgb(0xEE, 0xF1, 0xF5) &&
                       ((SolidColorBrush)Application.Current.FindResource("Accent")).Color == Color.FromRgb(0x1A, 0x23, 0x7E),
                "Resetting single Canvas color falls back to newly selected Paper Light base while preserving explicit Accent.");

            var savedJsonBeforePreview = File.ReadAllText(AppTheme.CustomizableFilePath);
            var liveData = AppTheme.LoadCustomData(AppTheme.Current, AppTheme.PaperLight);
            liveData.ExplicitColors["Accent"] = Color.FromRgb(0x00, 0xBF, 0xA5);
            AppTheme.PreviewCustomData(AppTheme.Current, liveData);
            Check.True(((SolidColorBrush)Application.Current.FindResource("Accent")).Color == Color.FromRgb(0x00, 0xBF, 0xA5) &&
                       File.ReadAllText(AppTheme.CustomizableFilePath) == savedJsonBeforePreview,
                "PreviewCustomData updates application brushes live without touching custom.json on disk.");
            AppTheme.Apply(AppTheme.CustomizableId);

            settings.ResetCustomThemeCore();
            Check.True(((SolidColorBrush)Application.Current.FindResource("Accent")).Color == Color.FromRgb(0x00, 0x66, 0xCC) &&
                       AppTheme.LoadCustomData(AppTheme.Current, AppTheme.PaperLight).ExplicitColors.Count == 0,
                "ResetCustomThemeCore clears explicit overrides back to the active base palette.");

            // 4. ColorPickerWindow conversion math, hex parsing, layout, and cancel rollback
            var originalSample = Color.FromRgb(0xD9, 0x77, 0x57);
            var (h, s, v) = ColorPickerWindow.RgbToHsv(originalSample);
            var roundtrip = ColorPickerWindow.HsvToRgb(h, s, v);
            Check.True(Math.Abs(roundtrip.R - originalSample.R) <= 1 &&
                       Math.Abs(roundtrip.G - originalSample.G) <= 1 &&
                       Math.Abs(roundtrip.B - originalSample.B) <= 1 &&
                       ColorPickerWindow.TryParseFlexibleHex("ff6600", out Color hexParsed) &&
                       hexParsed == Color.FromRgb(0xFF, 0x66, 0x00) &&
                       ColorPickerWindow.TryParseFlexibleHex("#80112233", out Color alphaParsed) &&
                       alphaParsed == Color.FromArgb(0x80, 0x11, 0x22, 0x33) &&
                       !ColorPickerWindow.TryParseFlexibleHex("not-hex", out _),
                "ColorPickerWindow HSV roundtrip and flexible HEX parser handle opaque, alpha, and invalid inputs accurately.");

            Color? lastLiveRollback = Color.FromRgb(0xAA, 0xBB, 0xCC);
            var picker = new ColorPickerWindow(
                "Главный акцент",
                Color.FromRgb(0x0A, 0x84, 0xFF),
                Color.FromRgb(0x00, 0x66, 0xCC),
                isOverridden: false,
                c => lastLiveRollback = c);
            var pickerContent = (FrameworkElement)picker.Content;
            pickerContent.Measure(new Size(356, 520));
            pickerContent.Arrange(new Rect(0, 0, 356, 520));
            pickerContent.UpdateLayout();
            picker.Close();
            Check.True(lastLiveRollback is null,
                "Closing ColorPickerWindow without confirmation triggers live-preview rollback.");

            // 5. External *.json compatibility, broken JSON skipping, no custom.json duplicate, fallback on delete
            externalThemePath = Path.Combine(AppPaths.ThemesDirectory, "ocean.json");
            File.WriteAllText(externalThemePath, """
                {
                  "name": "Океан",
                  "base": "graphite-dark",
                  "colors": {
                    "Accent": "#00B4D8"
                  }
                }
                """);
            brokenPath = Path.Combine(AppPaths.ThemesDirectory, "broken.json");
            File.WriteAllText(brokenPath, "{not-valid-json");

            var reloadSkipped = settings.ReloadThemesCore();
            Check.True(reloadSkipped.Count == 1 &&
                       reloadSkipped[0] == "broken.json" &&
                       AppTheme.Catalog.Count == AppTheme.BuiltInCatalog.Count + 2 &&
                       AppTheme.Catalog.Count(t => AppTheme.IsCustomizable(t)) == 1,
                "ReloadThemesCore loads external custom JSON themes without duplicating custom.json and skips malformed JSON.");

            var oceanTheme = AppTheme.Find("custom:ocean");
            themeCombo.SelectedItem = oceanTheme;
            settings.SetCustomColorCore("Canvas", Color.FromRgb(0x08, 0x1C, 0x28));
            Check.True(editorCard.Visibility == Visibility.Visible &&
                       File.ReadAllText(externalThemePath).Contains("#081C28", StringComparison.OrdinalIgnoreCase),
                "Selecting an external custom JSON theme keeps the inline palette editor active and saves edits back to its file.");

            File.Delete(externalThemePath);
            File.Delete(brokenPath);
            externalThemePath = null;
            brokenPath = null;

            reloadSkipped = settings.ReloadThemesCore();
            Check.True(reloadSkipped.Count == 0 &&
                       AppTheme.Current == AppTheme.Default &&
                       editorCard.Visibility == Visibility.Collapsed,
                "Deleting an active external JSON theme falls back cleanly to Liquid Glass.");
        }
        finally
        {
            settings?.Close();
            if (externalThemePath is not null && File.Exists(externalThemePath))
                File.Delete(externalThemePath);
            if (brokenPath is not null && File.Exists(brokenPath))
                File.Delete(brokenPath);
            editor.New();
            window.Close();
        }
    }

    private static void LiquidGlassTransparencyScalesFrozenBrushesAndPersists()
    {
        var editor = new EditorViewModel(new VersionStore(Path.Combine(AppPaths.DataDirectory, "unused-glass")));
        EditorSettingsWindow? settings = null;

        try
        {
            AppTheme.SetGlassTransparency(EditorPreferences.DefaultGlassTransparency, applyIfActive: false);
            AppTheme.Apply(AppTheme.LiquidGlass.Id);

            settings = new EditorSettingsWindow(editor);
            var settingsTabs = (TabControl)settings.FindName("SettingsTabs");
            settingsTabs.SelectedItem = settings.FindName("InterfaceTab");
            var settingsContent = (FrameworkElement)settings.Content;
            settingsContent.Measure(new Size(660, 620));
            settingsContent.Arrange(new Rect(0, 0, 660, 620));
            settingsContent.UpdateLayout();

            var opacityPanel = (Border)settings.FindName("LiquidGlassOpacityPanel");
            var valueText = (TextBlock)settings.FindName("GlassTransparencyValueText");
            var themeCombo = (ComboBox)settings.FindName("ThemeSelection");

            Check.True(opacityPanel.Visibility == Visibility.Visible && valueText.Text == "50%",
                "LiquidGlassOpacityPanel is visible on Liquid Glass with default 50% transparency.");

            themeCombo.SelectedItem = AppTheme.WarmSlate;
            Check.True(opacityPanel.Visibility == Visibility.Collapsed,
                "LiquidGlassOpacityPanel hides when switching away from Liquid Glass.");

            themeCombo.SelectedItem = AppTheme.LiquidGlass;
            Check.True(opacityPanel.Visibility == Visibility.Visible,
                "LiquidGlassOpacityPanel reappears when returning to Liquid Glass.");

            // 0% transparency -> solid opaque surfaces while frozen and 1 merged dictionary
            settings.SetGlassTransparencyCore(0.0);
            var backdrop0 = (LinearGradientBrush)Application.Current.FindResource("GlassWindowBackdrop");
            var surface0 = (LinearGradientBrush)Application.Current.FindResource("Surface");
            var field0 = (SolidColorBrush)Application.Current.FindResource("Field");
            var card0 = (SolidColorBrush)Application.Current.FindResource("Card");
            Check.True(backdrop0.IsFrozen && surface0.IsFrozen && field0.IsFrozen && card0.IsFrozen &&
                       backdrop0.GradientStops[0].Color.A == 255 &&
                       surface0.GradientStops[0].Color.A == 255 &&
                       field0.Color.A == 255 &&
                       card0.Color.A == 255 &&
                       Math.Abs(EditorPreferences.ReadGlassTransparency() - 0.0) < 0.001 &&
                       valueText.Text == "0%" &&
                       Application.Current.Resources.MergedDictionaries.Count(AppTheme.IsThemeDictionary) == 1,
                "Setting 0% Liquid Glass transparency produces solid opaque frozen brushes and persists 0.0.");

            // 100% transparency -> airy backdrop/surfaces while keeping popup menu readable
            settings.SetGlassTransparencyCore(1.0);
            var backdrop100 = (LinearGradientBrush)Application.Current.FindResource("GlassWindowBackdrop");
            var surface100 = (LinearGradientBrush)Application.Current.FindResource("Surface");
            var field100 = (SolidColorBrush)Application.Current.FindResource("Field");
            var popup100 = (SolidColorBrush)Application.Current.FindResource("GlassPopupSurface");
            Check.True(backdrop100.IsFrozen && surface100.IsFrozen && field100.IsFrozen && popup100.IsFrozen &&
                       backdrop100.GradientStops[0].Color.A < 60 &&
                       surface100.GradientStops[0].Color.A < 90 &&
                       field100.Color.A >= 70 &&
                       popup100.Color.A >= 195 &&
                       Math.Abs(EditorPreferences.ReadGlassTransparency() - 1.0) < 0.001 &&
                       valueText.Text == "100%",
                "Setting 100% Liquid Glass transparency makes glass airy while keeping fields and popups legible.");

            // Reset back to 50% restores original XAML Liquid Glass dictionary
            settings.SetGlassTransparencyCore(0.5);
            var restoredSources = Application.Current.Resources.MergedDictionaries
                .Select(d => d.Source?.OriginalString ?? "")
                .ToArray();
            Check.True(restoredSources.Any(s => s.Contains(AppTheme.LiquidGlass.ResourceFile, StringComparison.OrdinalIgnoreCase)) &&
                       valueText.Text == "50%",
                "Restoring 50% Liquid Glass transparency switches cleanly back to the built-in Theme.LiquidGlass.xaml.");

            // ResetSettingsCore clears custom transparency back to default 50%
            settings.SetGlassTransparencyCore(0.9);
            Check.True(settings.ResetSettingsCore() &&
                       Math.Abs(AppTheme.GlassTransparency - EditorPreferences.DefaultGlassTransparency) < 0.001,
                "ResetSettingsCore reverts Liquid Glass transparency to default 50%.");
        }
        finally
        {
            settings?.Close();
            AppTheme.SetGlassTransparency(EditorPreferences.DefaultGlassTransparency, applyIfActive: false);
            AppTheme.Apply(AppTheme.Default.Id);
        }
    }

    private static bool AppThemeSourceMatches(string source) =>
        source.Contains("Themes/Theme.", StringComparison.OrdinalIgnoreCase);

    private static Brush? ExtractFirstNonNullRunBackground(RichTextBox richTextBox)
    {
        foreach (var block in richTextBox.Document.Blocks)
        {
            if (block is Paragraph paragraph)
            {
                foreach (var inline in paragraph.Inlines)
                {
                    if (inline is Run { Background: not null } run)
                        return run.Background;
                }
            }
        }
        return null;
    }
}
