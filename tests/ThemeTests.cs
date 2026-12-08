using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
            CustomJsonThemesCreateReloadApplyAndFallback();
        }
        finally
        {
            AppTheme.ReloadCatalog();
            AppTheme.Apply(AppTheme.Default.Id);
        }
    }

    private static void AllThemeDictionariesHaveMatchingFrozenTokens()
    {
        Check.True(AppTheme.BuiltInCatalog.Count == 5 &&
                   AppTheme.WarmSlate.DisplayName == "Warm Coffee (кофейная)",
            "Built-in catalog registers all 5 themes including Warm Coffee.");
        Check.True(AppTheme.Find(null) == AppTheme.Default &&
                   AppTheme.Find("unknown-theme") == AppTheme.Default &&
                   AppTheme.Find("PAPER-LIGHT") == AppTheme.PaperLight,
            "AppTheme.Find resolves themes case-insensitively and falls back to Liquid Glass.");

        var reference = AppTheme.LoadDictionary(AppTheme.Default);
        var expectedKeys = reference.Keys.Cast<object>().Select(k => k.ToString()!).ToHashSet(StringComparer.Ordinal);
        Check.True(expectedKeys.Count > 50, "Default theme dictionary exposes all semantic tokens.");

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
            Check.True(themeCombo.Items.Count == AppTheme.Catalog.Count,
                "ThemeSelection ComboBox lists every registered theme.");

            Color? darkDiffColor = null;
            Color? lightDiffColor = null;

            foreach (var theme in AppTheme.Catalog.Where(t => t != AppTheme.Default).Append(AppTheme.Default))
            {
                themeCombo.SelectedItem = theme;
                content.UpdateLayout();
                settingsContent.UpdateLayout();

                Check.True(AppTheme.Current == theme &&
                           EditorPreferences.ReadThemeId() == theme.Id &&
                           themeHint.Text == theme.Description,
                    $"Selecting theme '{theme.Id}' applies it live and persists it to settings.json.");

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
                       Equals(themeCombo.SelectedItem, AppTheme.Default),
                "ResetSettingsCore reverts active theme back to Liquid Glass.");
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

    private static void CustomJsonThemesCreateReloadApplyAndFallback()
    {
        var window = new MainWindow();
        var editor = (EditorViewModel)window.DataContext;
        EditorSettingsWindow? settings = null;
        string? templatePath = null;
        string? brokenPath = null;

        try
        {
            settings = new EditorSettingsWindow(editor);
            var themesFolderBox = (TextBox)settings.FindName("CustomThemesFolder");
            var themeCombo = (ComboBox)settings.FindName("ThemeSelection");
            Check.True(themesFolderBox.Text == AppPaths.ThemesDirectory,
                "Settings Interface tab displays AppPaths.ThemesDirectory.");

            templatePath = settings.CreateCustomThemeCore();
            string guidePath = Path.Combine(AppPaths.ThemesDirectory, "README.txt");

            Check.True(!string.IsNullOrEmpty(templatePath) &&
                       File.Exists(templatePath) &&
                       File.Exists(guidePath) &&
                       File.ReadAllText(templatePath).Contains("Моя тема", StringComparison.Ordinal),
                "CreateCustomThemeCore creates a readable Russian JSON template and README.txt.");

            Check.True(AppTheme.Catalog.Count == AppTheme.BuiltInCatalog.Count + 1 &&
                       AppTheme.Current.IsCustom &&
                       AppTheme.Current.Id == "custom:my-theme" &&
                       Equals(themeCombo.SelectedItem, AppTheme.Current) &&
                       EditorPreferences.ReadThemeId() == "custom:my-theme",
                "Creating a custom theme registers, activates, and persists it.");

            File.WriteAllText(templatePath, """
                {
                  "name": "Тестовая кофейная",
                  "description": "Проверка живого обновления",
                  "base": "warm-slate",
                  "colors": {
                    "Canvas": "#112233",
                    "Accent": "#FF6600"
                  }
                }
                """);

            var skipped = settings.ReloadThemesCore();
            Check.True(skipped.Count == 0 &&
                       ((SolidColorBrush)Application.Current.FindResource("Canvas")).Color == Color.FromRgb(0x11, 0x22, 0x33) &&
                       ((SolidColorBrush)Application.Current.FindResource("Accent")).Color == Color.FromRgb(0xFF, 0x66, 0x00) &&
                       ((SolidColorBrush)Application.Current.FindResource("PrimaryGlassFill")).Color == Color.FromRgb(0xFF, 0x66, 0x00) &&
                       Application.Current.Resources.MergedDictionaries.Count(AppTheme.IsThemeDictionary) == 1,
                "ReloadThemesCore applies edited JSON colors and derived button fills live without duplicating merged dictionaries.");

            brokenPath = Path.Combine(AppPaths.ThemesDirectory, "broken.json");
            File.WriteAllText(brokenPath, "{not-valid-json");
            skipped = settings.ReloadThemesCore();
            Check.True(skipped.Count == 1 && skipped[0] == "broken.json" &&
                       AppTheme.Current.Id == "custom:my-theme",
                "Broken custom theme JSON files are skipped cleanly without crashing or dropping the valid active theme.");

            File.Delete(templatePath);
            File.Delete(brokenPath);
            templatePath = null;
            brokenPath = null;

            skipped = settings.ReloadThemesCore();
            Check.True(skipped.Count == 0 &&
                       AppTheme.Catalog.Count == AppTheme.BuiltInCatalog.Count &&
                       AppTheme.Current == AppTheme.Default &&
                       Equals(themeCombo.SelectedItem, AppTheme.Default),
                "Deleting an active custom theme falls back cleanly to Liquid Glass on reload.");
        }
        finally
        {
            settings?.Close();
            if (templatePath is not null && File.Exists(templatePath))
                File.Delete(templatePath);
            if (brokenPath is not null && File.Exists(brokenPath))
                File.Delete(brokenPath);
            if (Directory.Exists(AppPaths.ThemesDirectory))
            {
                try { Directory.Delete(AppPaths.ThemesDirectory, recursive: true); }
                catch (IOException) { }
            }
            window.Close();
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
