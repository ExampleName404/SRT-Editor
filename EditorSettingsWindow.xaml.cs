using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;

namespace SrtEditor;

public partial class EditorSettingsWindow : Window
{
    private const string GitHubProfileUrl = "https://github.com/ExampleName404";
    private const string GitHubRepoUrl = "https://github.com/ExampleName404/SRT-Editor";
    private const int EasterEggUnlockClicks = 5;
    private const int MaxActiveSparkles = 160;
    private const int SparkleBurstCount = 16;
    private const int TypewriterCharsPerTick = 2;
    private const double LogoTeaserImpulse = 230.0;
    private const double LogoRevImpulse = 390.0;
    private const double LogoLaunchVelocity = 2200.0;
    private const double LogoDampingRate = 1.15;

    private sealed record ShortcutRow(string Keys, string Description);

    private static readonly string[] EasterEggTakes =
    [
        "00:00:00,404 --> 00:00:04,040\n@dever / ExampleName404: ошибка 404 — баги не найдены,\nнайдены только идеально подогнанные субтитры.",
        "00:00:12,345 --> 00:00:16,789\nРежиссёрская версия @dever:\nни одной лишней миллисекунды на таймлайне.",
        "00:01:01,000 --> 00:01:05,500\nПока Whisper распознаёт аудио,\nExampleName404 подбирает идеальный акцент в 2 часа ночи.",
        "00:02:22,222 --> 00:02:26,000\nМагнит притягивает границы так мягко,\nчто даже VBR-хвост Ogg больше не спорит с @dever.",
        "00:03:14,159 --> 00:03:18,404\nПередайте в монтажёрскую: поправка времени выставлена,\nпересечений ноль — можно собирать релиз.",
        "00:04:04,404 --> 00:04:09,000\nСекретный статус ExampleName404:\nCtrl+S нажат 42 раза — душа спокойна.",
        "00:05:55,000 --> 00:06:00,000\nСпециальный бонус-трек для того, кто 5 раз\nпоздоровался с @dever в «О программе»!"
    ];

    private static readonly IEasingFunction EasterEggEase = CreateEasterEggEase();

    private static readonly IReadOnlyList<ShortcutRow> ShortcutRows = Array.AsReadOnly(
    [
        new ShortcutRow("Ctrl+N / Ctrl+O", "Создать новый или открыть файл .srt"),
        new ShortcutRow("Ctrl+S / Ctrl+Shift+S", "Сохранить текущий или как новый файл"),
        new ShortcutRow("Ctrl+Z", "Отменить последнее действие в редакторе"),
        new ShortcutRow("Ctrl+Enter", "Добавить новый блок субтитров после выбранного"),
        new ShortcutRow("M / Ctrl+M", "Поставить старт по аудио (или границу --- в озвучке)"),
        new ShortcutRow("Пробел", "Запустить аудио или поставить паузу (вне полей ввода)"),
        new ShortcutRow("Shift + колесо", "Горизонтальная прокрутка увеличенной звуковой волны"),
        new ShortcutRow("Shift + курсор", "Показать всплывающую подсказку элемента")
    ]);

    private readonly EditorViewModel editor;
    private readonly DispatcherTimer glassSaveTimer;
    private readonly DispatcherTimer easterEggTypewriterTimer;
    private CancellationTokenSource? modelOperation;
    private CancellationTokenSource? updateOperation;
    private bool closeAfterModelOperation;
    private bool closeAfterUpdateOperation;
    private bool settingsWereReset;
    private bool suppressCustomControls;
    private bool suppressGlassSlider;
    private bool suppressUpdateStartupToggle;
    private bool glassTransparencyDirty;
    private UpdateReleaseInfo? latestAvailableUpdate;
    private string appVersion = "";
    private int authorClickCount;
    private int easterEggTakeIndex;
    private int easterEggTakeCounter;
    private bool easterEggUnlocked;
    private double logoAngle;
    private double logoAngularVelocity;
    private bool logoSpinHooked;
    private long logoLastTickTimestamp;
    private bool logoDetached;
    private readonly object logoHomeGate = new();
    private Point? cachedLogoHomeOrigin;
    private FlyingLogoSession? activeFlyingLogo;
    private string easterEggFullText = "";
    private int easterEggTypedLength;

    internal bool SettingsWereReset => settingsWereReset;
    internal StagedAppUpdate? PendingUpdateToInstall { get; private set; }

    private sealed record ModelRow(WhisperModelInfo Model, bool Installed)
    {
        public string Title => $"{Model.Name} · {Model.DisplaySize}";
        public string Details => $"{Model.Description} · {(Installed ? "Скачана" : "Не скачана")}";
        public string ActionLabel => Installed ? "Удалить…" : "Скачать";
        public string ActionName => $"{ActionLabel} Whisper {Model.Name}";
    }

    private sealed record ColorTileRow(
        string Key,
        string Label,
        string Group,
        string Hint,
        Color EffectiveColor,
        Color BaseColor,
        bool IsOverridden,
        Brush EffectiveBrush)
    {
        public Visibility OverriddenVisibility => IsOverridden ? Visibility.Visible : Visibility.Collapsed;
        public string HexDisplay => AppTheme.FormatHexColor(EffectiveColor);
        public string ToolTipText => IsOverridden
            ? $"{Hint} (изменён: {HexDisplay})"
            : $"{Hint} (из базы: {HexDisplay})";
        public string ResetButtonName => $"Сбросить «{Label}» к базе";
    }

    private sealed record ColorTileGroup(string GroupName, IReadOnlyList<ColorTileRow> Items);

    internal EditorSettingsWindow(EditorViewModel editor)
    {
        this.editor = editor;
        glassSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        glassSaveTimer.Tick += (_, _) => FlushGlassTransparencySave();
        easterEggTypewriterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        easterEggTypewriterTimer.Tick += (_, _) => StepEasterEggTypewriterCore();
        InitializeComponent();
        LiquidGlassWindow.Apply(this);
        WindowPlacement.Attach(this, WindowPlacement.SettingsKey, allowResize: true, shouldSave: () => !settingsWereReset);
        TimeInputMode.SelectedIndex = editor.SplitTimeInput ? 1 : 0;
        TimeInputMode.SelectionChanged += TimeInputMode_SelectionChanged;
        AppTheme.ReloadCatalog();
        ThemeSelection.ItemsSource = AppTheme.Catalog;
        ThemeSelection.SelectedItem = FindThemeInCatalog(AppTheme.Current.Id);
        ThemeHint.Text = AppTheme.Current.Description;
        ThemeSelection.SelectionChanged += ThemeSelection_SelectionChanged;
        CustomBaseSelection.ItemsSource = AppTheme.BuiltInCatalog;
        CustomBaseSelection.SelectionChanged += CustomBaseSelection_SelectionChanged;
        SyncGlassTransparencyUi(animateReveal: false);
        SyncCustomThemeEditor(animateReveal: false);
        CacheFolder.Text = AppPaths.DataDirectory;
        ModelSelection.ItemsSource = WhisperModel.Catalog;
        ModelSelection.SelectedItem = WhisperModel.Selected;
        ModelSelection.SelectionChanged += ModelSelection_SelectionChanged;
        RefreshModelRows();
        RefreshStorageSummary();
        var assembly = typeof(App).Assembly;
        appVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3)
            ?? "1.1";
        ReleaseVersion.Text = $"Версия {appVersion}";
        suppressUpdateStartupToggle = true;
        CheckUpdatesOnStartupCheckBox.IsChecked = EditorPreferences.ReadCheckUpdatesOnStartup();
        suppressUpdateStartupToggle = false;
        PopulateAboutTab();
        LocationChanged += (_, _) =>
        {
            if (logoDetached)
                UpdateCachedLogoHomeOrigin();
        };
        SizeChanged += (_, _) =>
        {
            if (logoDetached)
                UpdateCachedLogoHomeOrigin();
        };
    }

    private void SettingsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != SettingsTabs)
            return;

        if (logoDetached)
        {
            UpdateCachedLogoHomeOrigin();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (logoDetached)
                    UpdateCachedLogoHomeOrigin();
            });
        }

        if (IsLoaded && IsVisible && SettingsTabs.SelectedContent is UIElement activeContent)
            LiquidGlassWindow.AnimateReveal(activeContent, offsetY: 8, durationMs: 180, startOpacity: 0.45);
    }

    private void ThemeSelection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeSelection.SelectedItem is not AppThemeInfo selected)
            return;

        var previousTheme = AppTheme.Current;
        bool wasCustom = previousTheme.IsCustom;
        AppThemeInfo target = selected;

        try
        {
            if (AppTheme.IsCustomizable(selected) && !AppTheme.HasSavedCustomizableTheme())
                target = AppTheme.EnsureCustomizableInitialized(previousTheme);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetCustomThemesStatus($"Не удалось создать файл настраиваемой темы. {exception.Message}");
        }

        var applied = AppTheme.Apply(target.Id);
        SyncThemeComboSelection(applied);
        ThemeHint.Text = applied.Description;
        SaveSelectedThemePreference(applied);
        SyncGlassTransparencyUi(animateReveal: applied == AppTheme.LiquidGlass);
        SyncCustomThemeEditor(animateReveal: !wasCustom && applied.IsCustom);
    }

    private void CustomizeCurrentTheme_Click(object sender, RoutedEventArgs e)
    {
        var current = AppTheme.Current;
        if (current.IsCustom)
            return;

        try
        {
            if (AppTheme.HasSavedCustomizableTheme())
            {
                var existingCustom = AppTheme.Find(AppTheme.CustomizableId);
                var existingData = AppTheme.LoadCustomData(existingCustom, AppTheme.Default);
                bool differsFromCurrent =
                    !string.Equals(existingData.BaseThemeId, current.Id, StringComparison.OrdinalIgnoreCase) ||
                    existingData.ExplicitColors.Count > 0 ||
                    existingData.IsDark != current.IsDark ||
                    existingData.UseGlassBackdrop != current.UseGlassBackdrop;

                if (differsFromCurrent)
                {
                    var choice = MessageBox.Show(
                        this,
                        $"У вас уже сохранена настраиваемая тема.\n\n" +
                        $"Да — начать заново на основе «{current.DisplayName}» (текущие свои цвета будут сброшены)\n" +
                        $"Нет — открыть уже сохранённую настраиваемую тему",
                        "Настраиваемая тема",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question,
                        MessageBoxResult.No);

                    if (choice == MessageBoxResult.Cancel)
                        return;

                    if (choice == MessageBoxResult.Yes)
                        AppTheme.ResetCustomTheme(existingCustom, current);
                }
            }
            else
            {
                AppTheme.EnsureCustomizableInitialized(current);
            }

            var applied = AppTheme.Apply(AppTheme.CustomizableId);
            SyncThemeComboSelection(applied);
            ThemeHint.Text = applied.Description;
            SaveSelectedThemePreference(applied);
            SyncGlassTransparencyUi(animateReveal: false);
            SyncCustomThemeEditor(animateReveal: true);
            SetCustomThemesStatus("");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetCustomThemesStatus($"Не удалось открыть редактор настраиваемой темы. {exception.Message}");
        }
    }

    private void OpenThemesFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppTheme.EnsureThemesGuideFile();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetCustomThemesStatus($"Не удалось подготовить папку тем. {exception.Message}");
            return;
        }

        if (TryOpenFolderInExplorer(AppPaths.ThemesDirectory, "папку пользовательских тем", out string? error))
            SetCustomThemesStatus(error);
    }

    private void ReloadThemes_Click(object sender, RoutedEventArgs e) => ReloadThemesCore();

    private void CustomBaseSelection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressCustomControls || CustomBaseSelection.SelectedItem is not AppThemeInfo baseTheme)
            return;

        SelectCustomBaseCore(baseTheme);
    }

    private void CustomAppearanceFlag_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressCustomControls || !AppTheme.Current.IsCustom)
            return;

        bool isDark = CustomDarkModeToggle.IsChecked == true;
        bool useGlass = CustomGlassBackdropToggle.IsChecked == true;
        UpdateAndSaveCustomData(data => data with
        {
            IsDark = isDark,
            UseGlassBackdrop = useGlass
        });
    }

    private void EditColorTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ColorTileRow row } || !AppTheme.Current.IsCustom)
            return;

        var activeTheme = AppTheme.Current;
        var initialData = AppTheme.LoadCustomData(activeTheme, AppTheme.Default);

        var picker = new ColorPickerWindow(
            row.Label,
            row.EffectiveColor,
            row.BaseColor,
            row.IsOverridden,
            liveColor =>
            {
                var previewColors = new Dictionary<string, Color>(initialData.ExplicitColors, StringComparer.Ordinal);
                if (liveColor is { } chosen)
                    previewColors[row.Key] = chosen;
                else
                    previewColors.Remove(row.Key);

                AppTheme.PreviewCustomData(activeTheme, initialData with { ExplicitColors = previewColors });
            })
        {
            Owner = this
        };

        if (picker.ShowDialog() == true)
            SetCustomColorCore(row.Key, picker.ResetToBaseRequested ? null : picker.SelectedColor);
        else
            SyncCustomThemeEditor(animateReveal: false);
    }

    private void ResetSingleColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ColorTileRow row })
            return;

        e.Handled = true;
        SetCustomColorCore(row.Key, null);
    }

    private void ResetCustomTheme_Click(object sender, RoutedEventArgs e) => ResetCustomThemeCore();

    internal void SelectCustomBaseCore(AppThemeInfo baseTheme)
    {
        if (!AppTheme.Current.IsCustom || baseTheme.IsCustom)
            return;

        UpdateAndSaveCustomData(data => data with
        {
            BaseThemeId = baseTheme.Id,
            IsDark = baseTheme.IsDark,
            UseGlassBackdrop = baseTheme.UseGlassBackdrop
        });
    }

    internal void SetCustomDarkModeCore(bool isDark)
    {
        if (!AppTheme.Current.IsCustom)
            return;

        UpdateAndSaveCustomData(data => data with { IsDark = isDark });
    }

    internal void SetCustomGlassBackdropCore(bool useGlass)
    {
        if (!AppTheme.Current.IsCustom)
            return;

        UpdateAndSaveCustomData(data => data with { UseGlassBackdrop = useGlass });
    }

    internal void SetCustomColorCore(string key, Color? color)
    {
        if (!AppTheme.Current.IsCustom)
            return;

        UpdateAndSaveCustomData(data =>
        {
            var updatedColors = new Dictionary<string, Color>(data.ExplicitColors, StringComparer.Ordinal);
            if (color is { } chosen)
                updatedColors[key] = chosen;
            else
                updatedColors.Remove(key);

            return data with { ExplicitColors = updatedColors };
        });
    }

    internal void ResetCustomThemeCore()
    {
        if (!AppTheme.Current.IsCustom)
            return;

        try
        {
            var baseTheme = CustomBaseSelection.SelectedItem as AppThemeInfo ?? AppTheme.Default;
            var applied = AppTheme.ResetCustomTheme(AppTheme.Current, baseTheme);
            SyncThemeComboSelection(applied);
            ThemeHint.Text = applied.Description;
            SaveSelectedThemePreference(applied);
            SyncCustomThemeEditor(animateReveal: false);
            SetCustomThemesStatus("Цвета сброшены к базовой палитре.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetCustomThemesStatus($"Не удалось сбросить палитру. {exception.Message}");
        }
    }

    internal IReadOnlyList<string> ReloadThemesCore()
    {
        string previousId = AppTheme.Current.Id;
        var skipped = AppTheme.ReloadCatalog();
        var applied = AppTheme.Apply(previousId);

        SyncThemeComboSelection(applied);
        ThemeHint.Text = applied.Description;
        SyncGlassTransparencyUi(animateReveal: false);
        SyncCustomThemeEditor(animateReveal: false);

        if (!string.Equals(previousId, applied.Id, StringComparison.OrdinalIgnoreCase))
            SaveSelectedThemePreference(applied);

        int customFileCount = AppTheme.Catalog.Count(t => t.IsCustom && !AppTheme.IsCustomizable(t));
        if (skipped.Count > 0)
        {
            SetCustomThemesStatus($"Список обновлён. Пропущено с ошибкой JSON: {string.Join(", ", skipped)}.");
        }
        else
        {
            SetCustomThemesStatus(customFileCount > 0
                ? $"Список обновлён. Дополнительных тем (.json): {customFileCount}."
                : "Список тем и палитра обновлены.");
        }

        return skipped;
    }

    private void UpdateAndSaveCustomData(Func<CustomThemeData, CustomThemeData> update)
    {
        try
        {
            var current = AppTheme.Current;
            var seed = CustomBaseSelection.SelectedItem as AppThemeInfo ?? AppTheme.Default;
            var existing = AppTheme.LoadCustomData(current, seed);
            var updated = update(existing);
            var applied = AppTheme.SaveCustomData(current, updated);

            SyncThemeComboSelection(applied);
            ThemeHint.Text = applied.Description;
            SaveSelectedThemePreference(applied);
            SyncCustomThemeEditor(animateReveal: false);
            SetCustomThemesStatus("");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetCustomThemesStatus($"Не удалось сохранить палитру. {exception.Message}");
        }
    }

    private void SyncCustomThemeEditor(bool animateReveal)
    {
        var current = AppTheme.Current;
        bool isCustom = current.IsCustom;

        CustomizeCurrentThemeButton.Visibility = isCustom ? Visibility.Collapsed : Visibility.Visible;

        bool wasCollapsed = CustomThemeEditorCard.Visibility != Visibility.Visible;
        CustomThemeEditorCard.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;

        if (!isCustom)
            return;

        CustomEditorTitle.Text = AppTheme.IsCustomizable(current)
            ? "Настройка палитры"
            : $"Настройка палитры · {current.DisplayName}";

        var data = AppTheme.LoadCustomData(current, AppTheme.Default);
        var effectiveColors = AppTheme.ResolveEditableColors(data, out var baseColors);
        var baseTheme = AppTheme.BuiltInCatalog.FirstOrDefault(
            t => string.Equals(t.Id, data.BaseThemeId, StringComparison.OrdinalIgnoreCase)) ?? AppTheme.Default;

        CustomBaseSelection.SelectionChanged -= CustomBaseSelection_SelectionChanged;
        try
        {
            CustomBaseSelection.SelectedItem = baseTheme;
        }
        finally
        {
            CustomBaseSelection.SelectionChanged += CustomBaseSelection_SelectionChanged;
        }

        suppressCustomControls = true;
        try
        {
            CustomDarkModeToggle.IsChecked = data.IsDark;
            CustomGlassBackdropToggle.IsChecked = data.UseGlassBackdrop;
        }
        finally
        {
            suppressCustomControls = false;
        }

        var groups = AppTheme.EditableColorSlots
            .GroupBy(slot => slot.Group)
            .Select(group => new ColorTileGroup(
                group.Key,
                group.Select(slot =>
                {
                    Color effective = effectiveColors.GetValueOrDefault(slot.Key, Colors.Transparent);
                    Color baseColor = baseColors.GetValueOrDefault(slot.Key, effective);
                    bool isOverridden = data.ExplicitColors.ContainsKey(slot.Key);
                    var brush = new SolidColorBrush(effective);
                    brush.Freeze();
                    return new ColorTileRow(slot.Key, slot.Label, slot.Group, slot.Hint, effective, baseColor, isOverridden, brush);
                }).ToArray()))
            .ToArray();

        CustomColorGroups.ItemsSource = groups;
        ResetCustomThemeButton.IsEnabled =
            data.ExplicitColors.Count > 0 ||
            data.IsDark != baseTheme.IsDark ||
            data.UseGlassBackdrop != baseTheme.UseGlassBackdrop;

        CustomThemeFileHint.Text = current.CustomFilePath is { } path
            ? $"Файл темы: {path}"
            : $"Файл темы: {AppTheme.CustomizableFilePath}";

        if (animateReveal && wasCollapsed && IsLoaded && IsVisible)
            LiquidGlassWindow.AnimateReveal(CustomThemeEditorCard, offsetY: 8, durationMs: 180, startOpacity: 0.45);
    }

    private void SyncThemeComboSelection(AppThemeInfo selected)
    {
        ThemeSelection.SelectionChanged -= ThemeSelection_SelectionChanged;
        try
        {
            ThemeSelection.ItemsSource = AppTheme.Catalog;
            ThemeSelection.SelectedItem = FindThemeInCatalog(selected.Id) ?? selected;
        }
        finally
        {
            ThemeSelection.SelectionChanged += ThemeSelection_SelectionChanged;
        }

        AboutThemeValue.Text = AppTheme.Current.DisplayName;
    }

    private static AppThemeInfo? FindThemeInCatalog(string id) =>
        AppTheme.Catalog.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    private void SaveSelectedThemePreference(AppThemeInfo theme)
    {
        try
        {
            EditorPreferences.SaveThemeId(theme.Id);
            settingsWereReset = false;
            ThemeStatus.Visibility = Visibility.Collapsed;
            RefreshStorageSummary();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ThemeStatus.Text = $"Тема применена, но не удалось сохранить выбор: {exception.Message}";
            ThemeStatus.Visibility = Visibility.Visible;
        }
    }

    internal void SetGlassTransparencyCore(double transparency)
    {
        glassSaveTimer.Stop();
        glassTransparencyDirty = false;
        AppTheme.SetGlassTransparency(transparency);
        try
        {
            EditorPreferences.SaveGlassTransparency(AppTheme.GlassTransparency);
            settingsWereReset = false;
            ThemeStatus.Visibility = Visibility.Collapsed;
            RefreshStorageSummary();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ThemeStatus.Text = $"Прозрачность применена, но не удалось сохранить выбор: {exception.Message}";
            ThemeStatus.Visibility = Visibility.Visible;
        }
        SyncGlassTransparencyUi(animateReveal: false);
    }

    private void GlassTransparencySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (suppressGlassSlider)
            return;

        double normalized = Math.Clamp(GlassTransparencySlider.Value / 100.0, 0.0, 1.0);
        AppTheme.SetGlassTransparency(normalized);
        UpdateGlassTransparencyLabels(AppTheme.GlassTransparency);
        glassTransparencyDirty = true;
        settingsWereReset = false;
        glassSaveTimer.Stop();
        glassSaveTimer.Start();
    }

    private void GlassTransparencySlider_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        FlushGlassTransparencySave();

    private void GlassTransparencySlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e) =>
        FlushGlassTransparencySave();

    private void ResetGlassTransparency_Click(object sender, RoutedEventArgs e) =>
        SetGlassTransparencyCore(EditorPreferences.DefaultGlassTransparency);

    private void FlushGlassTransparencySave()
    {
        glassSaveTimer.Stop();
        if (!glassTransparencyDirty || settingsWereReset)
            return;

        glassTransparencyDirty = false;
        EditorPreferences.TrySaveGlassTransparency(AppTheme.GlassTransparency);
        RefreshStorageSummary();
    }

    private void SyncGlassTransparencyUi(bool animateReveal)
    {
        bool show = AppTheme.Current == AppTheme.LiquidGlass;
        bool wasCollapsed = LiquidGlassOpacityPanel.Visibility != Visibility.Visible;
        LiquidGlassOpacityPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
            return;

        suppressGlassSlider = true;
        try
        {
            GlassTransparencySlider.Value = Math.Round(AppTheme.GlassTransparency * 100.0);
        }
        finally
        {
            suppressGlassSlider = false;
        }

        UpdateGlassTransparencyLabels(AppTheme.GlassTransparency);

        if (animateReveal && wasCollapsed && IsLoaded && IsVisible)
            LiquidGlassWindow.AnimateReveal(LiquidGlassOpacityPanel, offsetY: 6, durationMs: 170, startOpacity: 0.45);
    }

    private void UpdateGlassTransparencyLabels(double transparency)
    {
        int percent = (int)Math.Round(transparency * 100.0);
        GlassTransparencyValueText.Text = $"{percent}%";
        ResetGlassTransparencyButton.Visibility = Math.Abs(transparency - EditorPreferences.DefaultGlassTransparency) >= 0.01
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SetCustomThemesStatus(string message)
    {
        CustomThemesStatus.Text = message;
        CustomThemesStatus.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void ModelSelection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelSelection.SelectedItem is not WhisperModelInfo model)
            return;

        try
        {
            EditorPreferences.SaveWhisperModelId(model.Id);
            settingsWereReset = false;
            ModelStatus.Text = $"Выбрана модель Whisper {model.Name}.";
            RefreshStorageSummary();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ModelSelection.SelectionChanged -= ModelSelection_SelectionChanged;
            ModelSelection.SelectedItem = WhisperModel.Selected;
            ModelSelection.SelectionChanged += ModelSelection_SelectionChanged;
            ModelStatus.Text = $"Не удалось сохранить выбор модели. {exception.Message}";
        }
    }

    private void ChooseModelFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выбрать папку для моделей Whisper",
            InitialDirectory = Directory.Exists(ModelFolder.Text) ? ModelFolder.Text : AppPaths.DataDirectory
        };
        if (dialog.ShowDialog(this) == true)
            SaveModelFolder(dialog.FolderName);
    }

    private void DefaultModelFolder_Click(object sender, RoutedEventArgs e) => SaveModelFolder(null);

    private void OpenModelFolder_Click(object sender, RoutedEventArgs e)
    {
        if (TryOpenFolderInExplorer(WhisperModel.DirectoryPath, "папку моделей", out string? error))
            ModelStatus.Text = error;
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        if (TryOpenFolderInExplorer(AppPaths.DataDirectory, "папку локальных файлов", out string? error))
            SetCacheStatus(error);
    }

    private static bool TryOpenFolderInExplorer(string path, string description, out string error)
    {
        try
        {
            Directory.CreateDirectory(path);
            using var explorer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            error = "";
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            error = $"Не удалось открыть {description}. {exception.Message}";
            return true;
        }
    }

    private void SaveModelFolder(string? path)
    {
        try
        {
            EditorPreferences.SaveWhisperModelDirectory(path);
            settingsWereReset = false;
            ModelStatus.Text = "Папка моделей изменена.";
            RefreshModelRows();
            RefreshStorageSummary();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ModelStatus.Text = $"Не удалось сохранить папку моделей. {exception.Message}";
        }
    }

    private void RefreshModelRows()
    {
        string folder = WhisperModel.DirectoryPath;
        ModelFolder.Text = folder;
        DefaultModelFolder.IsEnabled = !string.Equals(Path.TrimEndingDirectorySeparator(folder),
            Path.TrimEndingDirectorySeparator(WhisperModel.DefaultDirectory), StringComparison.OrdinalIgnoreCase);
        ModelList.ItemsSource = WhisperModel.Catalog.Select(model => new ModelRow(model, WhisperModel.IsInstalled(model, folder))).ToArray();
    }

    private void RefreshStorageSummary()
    {
        var summary = AppPaths.ReadSummary(WhisperModel.DirectoryPath);
        string settingsShort = summary.HasSettings ? "сохранены" : "по умолчанию";
        string settingsDetailed = summary.HasSettings ? "сохранены в settings.json" : "по умолчанию";
        StorageSummaryText.Text =
            $"История: {summary.VersionCount} ({AppPaths.FormatBytes(summary.VersionsBytes)}) · " +
            $"Модели: {summary.ModelCount} ({AppPaths.FormatBytes(summary.ModelsBytes)}) · " +
            $"Настройки: {settingsShort} · Временные и логи: {AppPaths.FormatBytes(summary.LogsAndTempBytes)}";
        HistorySummaryText.Text = $"Снимков: {summary.VersionCount} · {AppPaths.FormatBytes(summary.VersionsBytes)}";
        ModelsSummaryText.Text = $"Установлено: {summary.ModelCount} · {AppPaths.FormatBytes(summary.ModelsBytes)}";
        SettingsSummaryText.Text = $"Состояние: {settingsDetailed}";
        LogsAndTempSummaryText.Text =
            $"Удалит историю, модели, настройки, временные файлы и логи ({AppPaths.FormatBytes(summary.LogsAndTempBytes)})";
    }

    private void SetCacheStatus(string message)
    {
        CacheStatus.Text = message;
        CacheStatus.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private async void ModelAction_Click(object sender, RoutedEventArgs e)
    {
        if (modelOperation is not null || sender is not Button { DataContext: ModelRow row })
            return;

        string directory = ModelFolder.Text;
        if (row.Installed)
        {
            string path = Path.Combine(directory, row.Model.FileName);
            var confirmation = MessageBox.Show(this, $"Удалить модель Whisper {row.Model.Name}?\n\n{path}",
                "Удаление модели", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirmation != MessageBoxResult.Yes)
                return;
        }

        using var operation = new CancellationTokenSource();
        modelOperation = operation;
        ModelOptions.IsEnabled = false;
        ClearModelsButton.IsEnabled = false;
        ClearAllDataButton.IsEnabled = false;
        ModelProgress.Visibility = Visibility.Visible;
        ModelProgressBar.Value = 0;
        ModelProgressBar.IsIndeterminate = true;
        CancelModelOperation.IsEnabled = true;
        ModelStatus.Text = $"Проверка Whisper {row.Model.Name}…";
        var progress = new Progress<TranscriptionProgress>(update =>
        {
            if (modelOperation != operation || operation.IsCancellationRequested)
                return;

            ModelStatus.Text = update.Message;
            ModelProgressBar.IsIndeterminate = update.Percent is null;
            if (update.Percent is { } percent)
                ModelProgressBar.Value = percent;
        });

        try
        {
            if (row.Installed)
            {
                bool removed = await WhisperModel.RemoveAsync(row.Model, directory, operation.Token);
                ModelStatus.Text = removed
                    ? $"Модель Whisper {row.Model.Name} удалена."
                    : "Файл отсутствует или отличается от модели Whisper.";
            }
            else
            {
                await WhisperModel.GetPathAsync(row.Model, directory, progress, operation.Token);
                ModelStatus.Text = $"Модель Whisper {row.Model.Name} готова.";
            }
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            ModelStatus.Text = "Операция отменена.";
        }
        catch (Exception exception)
        {
            ModelStatus.Text = operation.IsCancellationRequested
                ? "Операция отменена."
                : $"Не удалось {(row.Installed ? "удалить" : "скачать")} модель. {exception.Message}";
        }
        finally
        {
            if (operation.IsCancellationRequested)
                await System.Windows.Threading.Dispatcher.Yield();

            modelOperation = null;
            ModelProgress.Visibility = Visibility.Collapsed;
            ModelOptions.IsEnabled = true;
            ClearModelsButton.IsEnabled = true;
            ClearAllDataButton.IsEnabled = true;
            RefreshModelRows();
            RefreshStorageSummary();
        }

        if (closeAfterModelOperation)
            Close();
    }

    private void CancelModelOperation_Click(object sender, RoutedEventArgs e) => CancelModelWork();

    private void CancelModelWork()
    {
        if (modelOperation is not { IsCancellationRequested: false } operation)
            return;

        CancelModelOperation.IsEnabled = false;
        ModelProgressBar.IsIndeterminate = true;
        ModelStatus.Text = "Отмена…";
        operation.Cancel();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (modelOperation is null && updateOperation is null)
        {
            easterEggTypewriterTimer.Stop();
            StopLogoSpinLoop();
            AbortActiveFlyingLogo();
            FlushGlassTransparencySave();
            return;
        }

        e.Cancel = true;
        if (modelOperation is not null)
        {
            closeAfterModelOperation = true;
            CancelModelWork();
        }
        if (updateOperation is not null)
        {
            closeAfterUpdateOperation = true;
            CancelUpdateWork();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        easterEggTypewriterTimer.Stop();
        StopLogoSpinLoop();
        AbortActiveFlyingLogo();
        updateOperation?.Cancel();
        base.OnClosed(e);
    }

    private void TimeInputMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TimeInputMode.SelectedIndex < 0)
            return;

        editor.SplitTimeInput = TimeInputMode.SelectedIndex == 1;
        try
        {
            EditorPreferences.SaveSplitTimeInput(editor.SplitTimeInput);
            settingsWereReset = false;
            TimeInputStatus.Visibility = Visibility.Collapsed;
            RefreshStorageSummary();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TimeInputStatus.Text = "Не удалось сохранить выбор формата ввода. Он будет действовать в текущем окне.";
            TimeInputStatus.Visibility = Visibility.Visible;
        }
    }

    private void GitHub_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        OpenExternalUrl(e.Uri.AbsoluteUri, "GitHub");
    }

    private void PopulateAboutTab()
    {
        AboutLogoImage.Source = LoadHighResAppIcon();
        AboutVersionBadge.Text = $"v{appVersion}";
        AboutVersionValue.Text = $"{appVersion} ({RuntimeInformation.ProcessArchitecture})";
        AboutRuntimeValue.Text = RuntimeInformation.FrameworkDescription;
        AboutOsValue.Text = FormatOsDescription(
            Environment.OSVersion.Version,
            RuntimeInformation.OSArchitecture,
            RuntimeInformation.OSDescription);
        AboutThemeValue.Text = AppTheme.Current.DisplayName;
        AboutExecutablePath.Text = Environment.ProcessPath ?? AppContext.BaseDirectory;
        AboutShortcutsList.ItemsSource = ShortcutRows;
    }

    private static BitmapSource? LoadHighResAppIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/SrtEditor;component/Assets/SrtEditor.ico", UriKind.Absolute);
            if (Application.GetResourceStream(uri)?.Stream is not { } stream)
                return null;

            using (stream)
            {
                var decoder = new IconBitmapDecoder(
                    stream,
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);

                var bestFrame = decoder.Frames
                    .OrderByDescending(frame => frame.PixelWidth)
                    .FirstOrDefault();

                if (bestFrame is null)
                    return null;

                if (bestFrame.CanFreeze && !bestFrame.IsFrozen)
                    bestFrame.Freeze();

                return bestFrame;
            }
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static string FormatOsDescription(Version osVersion, Architecture arch, string fallbackDescription)
    {
        if (osVersion.Major == 10 && osVersion.Build >= 22000)
            return $"Windows 11 (сборка {osVersion.Build}, {arch})";
        if (osVersion.Major == 10 && osVersion.Build > 0)
            return $"Windows 10 (сборка {osVersion.Build}, {arch})";

        return $"{fallbackDescription.Trim()} ({arch})";
    }

    private void AuthorNick_Click(object sender, RoutedEventArgs e) => TriggerAuthorEasterEggCore();

    private void FooterAuthorNick_Click(object sender, RoutedEventArgs e)
    {
        SettingsTabs.SelectedItem = AboutTab;
        TriggerAuthorEasterEggCore();
    }

    private void AboutLogo_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        RevAboutLogoCore(LogoRevImpulse, allowLaunch: true, updateStatus: true);
        e.Handled = true;
    }

    private void EasterEggNext_Click(object sender, RoutedEventArgs e) => NextEasterEggQuoteCore();

    private void EasterEggClose_Click(object sender, RoutedEventArgs e) => HideEasterEggCore();

    internal double LogoAngularVelocityCore => logoAngularVelocity;

    internal bool IsLogoDetachedCore => logoDetached;

    internal bool TriggerAuthorEasterEggCore()
    {
        authorClickCount++;
        if (authorClickCount < EasterEggUnlockClicks && !easterEggUnlocked)
        {
            string teaser = authorClickCount switch
            {
                1 => "00:00:00,001 --> 00:00:01,500 · @dever на связи…",
                2 => "Тайминг идеальный. Ещё чуть-чуть…",
                3 => "Почти синхронизировалось… (осталось 2 клика)",
                _ => "Обнаружена скрытая дорожка субтитров! (последний клик)"
            };
            SetAboutStatus(teaser);
            RevAboutLogoCore(LogoTeaserImpulse, allowLaunch: false, updateStatus: false);
            return false;
        }

        bool firstUnlock = !easterEggUnlocked;
        easterEggUnlocked = true;
        if (firstUnlock)
            SetAboutStatus("");

        if (firstUnlock)
            easterEggTakeIndex = 0;
        else
            easterEggTakeIndex = (easterEggTakeIndex + 1) % EasterEggTakes.Length;

        ShowCurrentEasterEggTake(animateReveal: firstUnlock);
        RevAboutLogoCore(LogoRevImpulse, allowLaunch: !firstUnlock, updateStatus: !firstUnlock);
        LaunchEasterEggSparkles();
        return true;
    }

    internal void NextEasterEggQuoteCore()
    {
        easterEggUnlocked = true;
        easterEggTakeIndex = (easterEggTakeIndex + 1) % EasterEggTakes.Length;
        ShowCurrentEasterEggTake(animateReveal: false);
        RevAboutLogoCore(LogoRevImpulse, allowLaunch: true, updateStatus: true);
        LaunchEasterEggSparkles();
    }

    internal void HideEasterEggCore()
    {
        easterEggTypewriterTimer.Stop();
        EasterEggConfettiCanvas.Children.Clear();
        EasterEggCard.Visibility = Visibility.Collapsed;
        SetAboutStatus("");
    }

    private void ShowCurrentEasterEggTake(bool animateReveal)
    {
        bool wasCollapsed = EasterEggCard.Visibility != Visibility.Visible;
        EasterEggCard.Visibility = Visibility.Visible;
        easterEggTakeCounter++;
        EasterEggTakeCounter.Text = $"Дубль #{easterEggTakeCounter}";

        string fullText = $"{easterEggTakeCounter}\n{EasterEggTakes[easterEggTakeIndex]}";
        bool animateTyping = IsLoaded && IsVisible && SystemParameters.ClientAreaAnimation;
        StartEasterEggTypewriterCore(fullText, immediate: !animateTyping);

        if ((animateReveal || wasCollapsed) && IsLoaded && IsVisible)
            LiquidGlassWindow.AnimateReveal(EasterEggCard, offsetY: 8, durationMs: 200, startOpacity: 0.45);
    }

    internal void StartEasterEggTypewriterCore(string fullText, bool immediate = false)
    {
        easterEggTypewriterTimer.Stop();
        easterEggFullText = fullText;
        if (immediate || string.IsNullOrEmpty(fullText))
        {
            easterEggTypedLength = fullText.Length;
            EasterEggSubtitleText.Text = fullText;
            return;
        }

        int firstLineEnd = fullText.IndexOf('\n');
        easterEggTypedLength = firstLineEnd >= 0 ? Math.Min(fullText.Length, firstLineEnd + 1) : 1;
        UpdateTypedSubtitleDisplay();
        if (easterEggTypedLength < easterEggFullText.Length)
            easterEggTypewriterTimer.Start();
    }

    internal bool StepEasterEggTypewriterCore()
    {
        if (easterEggTypedLength >= easterEggFullText.Length)
        {
            easterEggTypewriterTimer.Stop();
            EasterEggSubtitleText.Text = easterEggFullText;
            return false;
        }

        easterEggTypedLength = Math.Min(easterEggFullText.Length, easterEggTypedLength + TypewriterCharsPerTick);
        UpdateTypedSubtitleDisplay();

        if (easterEggTypedLength >= easterEggFullText.Length)
        {
            easterEggTypewriterTimer.Stop();
            EasterEggSubtitleText.Text = easterEggFullText;
            return false;
        }

        return true;
    }

    private void UpdateTypedSubtitleDisplay()
    {
        EasterEggSubtitleText.Text = easterEggTypedLength < easterEggFullText.Length
            ? easterEggFullText[..easterEggTypedLength] + "▌"
            : easterEggFullText;
    }

    internal bool RevAboutLogoCore(double impulseDegPerSec, bool allowLaunch = true, bool updateStatus = true)
    {
        if (logoDetached)
        {
            activeFlyingLogo?.BonkMidAir();
            return false;
        }

        logoAngularVelocity += impulseDegPerSec;

        if (allowLaunch && logoAngularVelocity >= LogoLaunchVelocity)
        {
            LaunchFlyingLogo();
            return true;
        }

        if (updateStatus)
        {
            int rpm = (int)Math.Round(logoAngularVelocity / 6.0);
            if (logoAngularVelocity >= 1600.0)
                SetAboutStatus($"🔥 Критические обороты: {rpm} об/мин — сейчас сорвётся!");
            else if (logoAngularVelocity >= 950.0)
                SetAboutStatus($"⚡ Разгон: {rpm} об/мин — кликай ещё быстрее!");
            else if (logoAngularVelocity >= 550.0)
                SetAboutStatus($"🌀 Раскрутка: {rpm} об/мин…");
        }

        StartLogoSpinLoop();
        return false;
    }

    internal void StepLogoSpinPhysicsCore(double dtSeconds)
    {
        if (logoDetached || logoAngularVelocity <= 0 || dtSeconds <= 0)
            return;

        double dt = Math.Min(dtSeconds, 0.05);
        logoAngle += logoAngularVelocity * dt;
        logoAngularVelocity *= Math.Exp(-LogoDampingRate * dt);

        if (logoAngularVelocity < 8.0)
        {
            logoAngularVelocity = 0.0;
            ResetLogoSpinVisuals(resetAngle: false);
            StopLogoSpinLoop();
            return;
        }

        double heat = Math.Clamp(logoAngularVelocity / LogoLaunchVelocity, 0.0, 1.25);
        double scale = 1.0 + heat * 0.14;

        double shakeX = 0.0;
        double shakeY = 0.0;
        if (heat > 0.42)
        {
            double amp = (heat - 0.42) * 5.2;
            var random = Random.Shared;
            shakeX = (random.NextDouble() * 2.0 - 1.0) * amp;
            shakeY = (random.NextDouble() * 2.0 - 1.0) * amp;
        }

        ApplyLogoSpinVisuals(logoAngle, scale, shakeX, shakeY);
    }

    private void StartLogoSpinLoop()
    {
        if (logoSpinHooked || !IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation)
            return;

        AboutLogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        AboutLogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        logoLastTickTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnLogoSpinRendering;
        logoSpinHooked = true;
    }

    private void StopLogoSpinLoop()
    {
        if (!logoSpinHooked)
            return;

        CompositionTarget.Rendering -= OnLogoSpinRendering;
        logoSpinHooked = false;
    }

    private void OnLogoSpinRendering(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (double)(now - logoLastTickTimestamp) / Stopwatch.Frequency;
        logoLastTickTimestamp = now;
        StepLogoSpinPhysicsCore(dt);
    }

    private void LaunchFlyingLogo()
    {
        double launchSpeed = Math.Max(logoAngularVelocity, LogoLaunchVelocity);
        StopLogoSpinLoop();
        logoAngularVelocity = 0.0;
        logoDetached = true;
        ResetLogoSpinVisuals(resetAngle: false);
        AboutLogoImage.Opacity = 0.14;
        SetAboutStatus("🚀 Логотип @dever сорвался с креплений и полетел по рабочему столу!");
        LaunchEasterEggSparkles();

        if (!IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation ||
            !TryGetLogoScreenOrigin(out Point initialOrigin))
        {
            return;
        }

        AbortActiveFlyingLogo();
        logoDetached = true;
        lock (logoHomeGate)
            cachedLogoHomeOrigin = initialOrigin;

        Rect monitorArea = GetCurrentMonitorWorkArea(initialOrigin);
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double dpiScaleX = dpi.DpiScaleX > 0 && double.IsFinite(dpi.DpiScaleX) ? dpi.DpiScaleX : 1.0;
        double dpiScaleY = dpi.DpiScaleY > 0 && double.IsFinite(dpi.DpiScaleY) ? dpi.DpiScaleY : 1.0;
        FlyingLogoPalette palette = CaptureFlyingLogoPalette();
        FlyingLogoSprite sprite = FlyingLogoWindow.RenderBadgeSprite(
            CaptureFrozenLogoIcon(AboutLogoImage.Source),
            palette,
            Math.Max(dpiScaleX, dpiScaleY));

        activeFlyingLogo = FlyingLogoWindow.LaunchDetached(
            sprite,
            initialOrigin,
            logoAngle % 360.0,
            launchSpeed,
            monitorArea,
            dpiScaleX,
            dpiScaleY,
            palette,
            ReadCachedLogoHomeOrigin,
            (completedSession, bounces) =>
            {
                if (!Dispatcher.HasShutdownStarted)
                    _ = Dispatcher.BeginInvoke(() => OnFlyingLogoCompleted(completedSession, bounces));
            });
    }

    private void OnFlyingLogoCompleted(FlyingLogoSession session, int bounces)
    {
        if (activeFlyingLogo != session)
            return;

        activeFlyingLogo = null;
        ClearCachedLogoHomeOrigin();
        logoDetached = false;
        logoAngle = 0.0;
        AboutLogoImage.Opacity = 1.0;
        ResetLogoSpinVisuals(resetAngle: true);
        SetAboutStatus($"🛬 Логотип вернулся на базу! Отскоков от краёв экрана: {bounces}.");
        LaunchEasterEggSparkles();

        if (SystemParameters.ClientAreaAnimation)
        {
            var landAnim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            landAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.18,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95)), EasterEggEase));
            landAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240)), EasterEggEase));
            AboutLogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, landAnim, HandoffBehavior.SnapshotAndReplace);
            AboutLogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, landAnim, HandoffBehavior.SnapshotAndReplace);
        }
    }

    private void AbortActiveFlyingLogo()
    {
        ClearCachedLogoHomeOrigin();
        if (activeFlyingLogo is not { } session)
            return;

        activeFlyingLogo = null;
        logoDetached = false;
        session.AbortAndClose();
    }

    private void UpdateCachedLogoHomeOrigin()
    {
        Point? origin = TryGetLogoScreenOrigin(out Point resolved) ? resolved : null;
        lock (logoHomeGate)
            cachedLogoHomeOrigin = origin;
    }

    private void ClearCachedLogoHomeOrigin()
    {
        lock (logoHomeGate)
            cachedLogoHomeOrigin = null;
    }

    private Point? ReadCachedLogoHomeOrigin()
    {
        lock (logoHomeGate)
            return cachedLogoHomeOrigin;
    }

    private FlyingLogoPalette CaptureFlyingLogoPalette()
    {
        var fallback = FlyingLogoPalette.Default;
        return new FlyingLogoPalette(
            TryGetResourceColor("Card", fallback.Card),
            TryGetResourceColor("Accent", fallback.Accent),
            TryGetResourceColor("AccentHover", fallback.AccentHover),
            TryGetResourceColor("Warning", fallback.Warning),
            TryGetResourceColor("Success", fallback.Success));
    }

    private Color TryGetResourceColor(string key, Color fallback)
    {
        return TryFindResource(key) switch
        {
            SolidColorBrush solid => solid.Color,
            GradientBrush gradient when gradient.GradientStops.Count > 0 => gradient.GradientStops[0].Color,
            Color color => color,
            _ => fallback
        };
    }

    private static BitmapSource? CaptureFrozenLogoIcon(ImageSource? source)
    {
        if (source is not BitmapSource bitmap)
            return null;

        if (bitmap.IsFrozen)
            return bitmap;

        return bitmap.CanFreeze && bitmap.GetAsFrozen() is BitmapSource frozen
            ? frozen
            : null;
    }

    private bool TryGetLogoScreenOrigin(out Point dipOrigin)
    {
        dipOrigin = default;
        if (!IsLoaded || !IsVisible || AboutTab.IsSelected != true ||
            AboutLogoBorder.ActualWidth <= 0 || AboutLogoBorder.ActualHeight <= 0)
        {
            return false;
        }

        if (PresentationSource.FromVisual(AboutLogoBorder) is not { CompositionTarget: { } target })
            return false;

        Point devicePoint = AboutLogoBorder.PointToScreen(new Point(0, 0));
        dipOrigin = target.TransformFromDevice.Transform(devicePoint);
        return double.IsFinite(dipOrigin.X) && double.IsFinite(dipOrigin.Y);
    }

    private Rect GetCurrentMonitorWorkArea(Point dipPoint)
    {
        var areas = WindowPlacement.GetMonitorWorkAreas(this);
        foreach (Rect area in areas)
        {
            if (area.Contains(dipPoint))
                return area;
        }

        return areas.Count > 0 ? areas[0] : SystemParameters.WorkArea;
    }

    private void ApplyLogoSpinVisuals(double angle, double scale, double shakeX, double shakeY)
    {
        AboutLogoRotate.Angle = angle % 360.0;
        AboutLogoScale.ScaleX = scale;
        AboutLogoScale.ScaleY = scale;
        AboutLogoShake.X = shakeX;
        AboutLogoShake.Y = shakeY;
    }

    private void ResetLogoSpinVisuals(bool resetAngle)
    {
        if (resetAngle)
            AboutLogoRotate.Angle = 0.0;
        AboutLogoScale.ScaleX = 1.0;
        AboutLogoScale.ScaleY = 1.0;
        AboutLogoShake.X = 0.0;
        AboutLogoShake.Y = 0.0;
    }

    private void LaunchEasterEggSparkles() => _ = SpawnEasterEggSparklesCore();

    internal int SpawnEasterEggSparklesCore(bool bypassVisibilityCheck = false)
    {
        if (!bypassVisibilityCheck && (!IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation))
            return EasterEggConfettiCanvas.Children.Count;

        while (EasterEggConfettiCanvas.Children.Count + SparkleBurstCount > MaxActiveSparkles &&
               EasterEggConfettiCanvas.Children.Count > 0)
        {
            EasterEggConfettiCanvas.Children.RemoveAt(0);
        }

        double width = Math.Max(EasterEggCard.ActualWidth, 360);
        double height = Math.Max(EasterEggCard.ActualHeight, 120);

        Brush[] palette =
        [
            FindResource("Accent") as Brush ?? Brushes.DeepSkyBlue,
            FindResource("AccentHover") as Brush ?? Brushes.LightSkyBlue,
            FindResource("Success") as Brush ?? Brushes.LightGreen,
            FindResource("Warning") as Brush ?? Brushes.Gold,
            MakeSparkleBrush(Color.FromRgb(0xF4, 0x72, 0xB6))
        ];

        var random = Random.Shared;
        for (int index = 0; index < SparkleBurstCount; index++)
        {
            double size = random.Next(5, 9);
            System.Windows.Shapes.Shape particle = index % 2 == 0
                ? new System.Windows.Shapes.Ellipse { Width = size, Height = size }
                : new System.Windows.Shapes.Rectangle { Width = size * 1.25, Height = size * 0.65, RadiusX = 1.5, RadiusY = 1.5 };
            particle.Fill = palette[(index + random.Next(palette.Length)) % palette.Length];
            particle.IsHitTestVisible = false;
            particle.RenderTransformOrigin = new Point(0.5, 0.5);

            var translate = new TranslateTransform();
            var rotate = new RotateTransform(random.Next(0, 360));
            var group = new TransformGroup();
            group.Children.Add(rotate);
            group.Children.Add(translate);
            particle.RenderTransform = group;

            double baseX = width * (0.10 + 0.80 * (index / (double)(SparkleBurstCount - 1)));
            double startX = Math.Clamp(baseX + random.Next(-16, 17), 10, width - 16);
            double startY = random.Next(8, (int)Math.Max(20, height * 0.45));
            Canvas.SetLeft(particle, startX);
            Canvas.SetTop(particle, startY);
            EasterEggConfettiCanvas.Children.Add(particle);

            var duration = TimeSpan.FromMilliseconds(random.Next(620, 1050));
            double driftX = random.Next(-64, 65);
            double driftY = random.Next(-28, 56);
            double spinDelta = random.Next(-140, 141);

            translate.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, driftX, duration) { EasingFunction = EasterEggEase });
            translate.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, driftY, duration) { EasingFunction = EasterEggEase });
            rotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(rotate.Angle, rotate.Angle + spinDelta, duration) { EasingFunction = EasterEggEase });

            var fade = new DoubleAnimation(0.95, 0.0, duration) { EasingFunction = EasterEggEase };
            var capturedParticle = particle;
            fade.Completed += (_, _) => EasterEggConfettiCanvas.Children.Remove(capturedParticle);
            particle.BeginAnimation(OpacityProperty, fade);
        }

        return EasterEggConfettiCanvas.Children.Count;
    }

    private static SolidColorBrush MakeSparkleBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static IEasingFunction CreateEasterEggEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private void OpenGitHubRepo_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(GitHubRepoUrl, "GitHub");

    private void OpenAuthorProfile_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(GitHubProfileUrl, "GitHub");

    private void OpenExternalUrl(string url, string title)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Win32Exception exception)
        {
            MessageBox.Show(this, $"Не удалось открыть ссылку.\n\n{exception.Message}", title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(BuildDiagnosticsSummaryCore());
            SetAboutStatus("Системные сведения скопированы в буфер обмена.");
        }
        catch (ExternalException exception)
        {
            SetAboutStatus($"Не удалось скопировать в буфер обмена. {exception.Message}");
        }
    }

    internal string BuildDiagnosticsSummaryCore() =>
        $"SRT Editor v{appVersion} ({RuntimeInformation.ProcessArchitecture}){Environment.NewLine}" +
        $".NET: {RuntimeInformation.FrameworkDescription}{Environment.NewLine}" +
        $"ОС: {FormatOsDescription(Environment.OSVersion.Version, RuntimeInformation.OSArchitecture, RuntimeInformation.OSDescription)}{Environment.NewLine}" +
        $"Тема: {AppTheme.Current.DisplayName} ({AppTheme.Current.Id}){Environment.NewLine}" +
        $"EXE: {AboutExecutablePath.Text}{Environment.NewLine}" +
        $"Данные: {AppPaths.DataDirectory}";

    private void OpenAppFolder_Click(object sender, RoutedEventArgs e)
    {
        string? folder = Path.GetDirectoryName(AboutExecutablePath.Text);
        string target = !string.IsNullOrEmpty(folder) ? folder : AppContext.BaseDirectory;
        if (TryOpenFolderInExplorer(target, "папку программы", out string? error))
            SetAboutStatus(error);
    }

    private void OpenCrashLog_Click(object sender, RoutedEventArgs e)
    {
        string logPath = AppPaths.CrashLogPath;
        if (!File.Exists(logPath))
        {
            SetAboutStatus("Журнал сбоев пуст — ошибок не зафиксировано.");
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
            SetAboutStatus("");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            SetAboutStatus($"Не удалось открыть журнал сбоев. {exception.Message}");
        }
    }

    private void ToggleLicenses_Click(object sender, RoutedEventArgs e) => ToggleLicensesCore();

    private void CheckUpdatesOnStartup_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressUpdateStartupToggle)
            return;

        bool enabled = CheckUpdatesOnStartupCheckBox.IsChecked == true;
        try
        {
            EditorPreferences.SaveCheckUpdatesOnStartup(enabled);
            settingsWereReset = false;
            RefreshStorageSummary();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            UpdateStatusText.Text = $"Не удалось сохранить настройку автопроверки. {exception.Message}";
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (updateOperation is not null)
            return;

        using var operation = new CancellationTokenSource();
        updateOperation = operation;
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        OpenReleasePageButton.Visibility = Visibility.Collapsed;
        UpdateNotesText.Visibility = Visibility.Collapsed;
        UpdateProgressPanel.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateProgressBar.Value = 0;
        CancelUpdateButton.IsEnabled = true;
        UpdateStatusText.Text = "Проверка последнего релиза на GitHub…";

        try
        {
            UpdateCheckResult result = await AppUpdater.CheckForUpdatesAsync(isManual: true, operation.Token);
            ApplyUpdateCheckResultCore(result);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            UpdateStatusText.Text = "Проверка обновлений отменена.";
        }
        catch (Exception exception)
        {
            UpdateStatusText.Text = $"Не удалось проверить обновления. {exception.Message}";
            OpenReleasePageButton.Visibility = Visibility.Visible;
        }
        finally
        {
            if (operation.IsCancellationRequested)
                await Dispatcher.Yield();

            updateOperation = null;
            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            CheckUpdatesButton.IsEnabled = true;
        }

        if (closeAfterUpdateOperation && modelOperation is null)
            Close();
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (updateOperation is not null || latestAvailableUpdate is not { } release)
            return;

        if (!AppUpdater.CanSelfUpdate(Environment.ProcessPath, out string? selfUpdateError))
        {
            UpdateStatusText.Text = selfUpdateError ?? "Автозамена EXE сейчас недоступна. Откройте страницу релиза вручную.";
            OpenReleasePageButton.Visibility = Visibility.Visible;
            return;
        }

        if (string.IsNullOrWhiteSpace(release.AssetDownloadUrl))
        {
            UpdateStatusText.Text = "В релизе на GitHub не найден файл SrtEditor.exe. Скачайте обновление со страницы релиза.";
            OpenReleasePageButton.Visibility = Visibility.Visible;
            return;
        }

        using var operation = new CancellationTokenSource();
        updateOperation = operation;
        bool shouldCloseToApply = false;
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateProgressPanel.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateProgressBar.Value = 0;
        CancelUpdateButton.IsEnabled = true;
        UpdateStatusText.Text = $"Подготовка к загрузке SrtEditor v{release.Version}…";

        var progress = new Progress<UpdateDownloadProgress>(update =>
        {
            if (updateOperation != operation || operation.IsCancellationRequested)
                return;

            UpdateStatusText.Text = update.Message;
            UpdateProgressBar.IsIndeterminate = update.Percent is null;
            if (update.Percent is { } percent)
                UpdateProgressBar.Value = percent;
        });

        try
        {
            StagedAppUpdate staged = await AppUpdater.DownloadAndStageUpdateAsync(release, progress, operation.Token);
            EditorPreferences.SaveSkippedUpdateVersion(null);
            PendingUpdateToInstall = staged;
            shouldCloseToApply = true;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            UpdateStatusText.Text = "Загрузка обновления отменена.";
        }
        catch (Exception exception)
        {
            UpdateStatusText.Text = $"Не удалось загрузить обновление. {exception.Message}";
            OpenReleasePageButton.Visibility = Visibility.Visible;
        }
        finally
        {
            if (operation.IsCancellationRequested)
                await Dispatcher.Yield();

            updateOperation = null;
            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            CheckUpdatesButton.IsEnabled = true;
            InstallUpdateButton.IsEnabled = true;
            RefreshStorageSummary();
        }

        if (shouldCloseToApply || (closeAfterUpdateOperation && modelOperation is null))
            Close();
    }

    private void OpenReleasePage_Click(object sender, RoutedEventArgs e)
    {
        string url = latestAvailableUpdate?.ReleaseUrl ?? AppUpdater.ReleasesPageUrl;
        OpenExternalUrl(url, "Обновления GitHub");
    }

    private void CancelUpdate_Click(object sender, RoutedEventArgs e) => CancelUpdateWork();

    private void CancelUpdateWork()
    {
        if (updateOperation is not { IsCancellationRequested: false } operation)
            return;

        CancelUpdateButton.IsEnabled = false;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateStatusText.Text = "Отмена…";
        operation.Cancel();
    }

    internal void ApplyUpdateCheckResultCore(UpdateCheckResult result)
    {
        UpdateStatusText.Text = result.Message;
        if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Release is { } release)
        {
            latestAvailableUpdate = release;
            InstallUpdateButton.Content = $"Обновить до v{release.Version} и перезапустить";
            InstallUpdateButton.Visibility = release.AssetDownloadUrl is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
            OpenReleasePageButton.Visibility = Visibility.Visible;

            string? previewNotes = BuildNotesPreview(release.Notes);
            if (!string.IsNullOrWhiteSpace(previewNotes))
            {
                UpdateNotesText.Text = previewNotes;
                UpdateNotesText.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateNotesText.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            latestAvailableUpdate = result.Release;
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            OpenReleasePageButton.Visibility = result.Status is UpdateCheckStatus.RateLimited or UpdateCheckStatus.Error or UpdateCheckStatus.NoReleases
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateNotesText.Visibility = Visibility.Collapsed;
        }
    }

    private static string? BuildNotesPreview(string? rawNotes)
    {
        if (string.IsNullOrWhiteSpace(rawNotes))
            return null;

        string normalized = rawNotes.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return normalized.Length <= 280 ? normalized : normalized[..280].TrimEnd() + "…";
    }

    internal bool ToggleLicensesCore()
    {
        bool expand = AboutLicensesText.Visibility != Visibility.Visible;
        if (expand && string.IsNullOrEmpty(AboutLicensesText.Text))
            AboutLicensesText.Text = LoadThirdPartyNotices();

        AboutLicensesText.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        ToggleLicensesButton.Content = expand ? "Скрыть лицензии" : "Показать лицензии";
        return expand;
    }

    private void SetAboutStatus(string message)
    {
        AboutStatusText.Text = message;
        AboutStatusText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private static string LoadThirdPartyNotices()
    {
        var assembly = typeof(App).Assembly;
        string? resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("ThirdPartyNotices.txt", StringComparison.OrdinalIgnoreCase));
        if (resourceName is null)
            return "Уведомления о лицензиях не найдены в ресурсах сборки.";

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
            return "Не удалось прочитать уведомления о лицензиях.";

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        var confirmation = MessageBox.Show(this,
            "Удалить локальные версии всех SRT из истории редактора?",
            "Очистка истории", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
            return;

        ClearHistoryCore();
    }

    private void ClearModels_Click(object sender, RoutedEventArgs e)
    {
        if (modelOperation is not null)
            return;

        string folder = WhisperModel.DirectoryPath;
        var confirmation = MessageBox.Show(this,
            $"Удалить скачанные модели Whisper из папки:\n{folder}?",
            "Очистка моделей Whisper", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
            return;

        ClearModelsCore();
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        var confirmation = MessageBox.Show(this,
            "Удалить файл settings.json и вернуть параметры редактора к исходным значениям?",
            "Сброс настроек", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
            return;

        ResetSettingsCore();
    }

    private void ClearAllData_Click(object sender, RoutedEventArgs e)
    {
        if (modelOperation is not null)
            return;

        var confirmation = MessageBox.Show(this,
            "Удалить историю версий, скачанные модели Whisper, настройки (settings.json), журнал сбоев и временные аудиофайлы?",
            "Полная очистка кэша", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
            return;

        ClearAllDataCore();
    }

    internal int ClearHistoryCore()
    {
        try
        {
            int count = editor.ClearVersions();
            SetCacheStatus($"Удалено версий: {count}.");
            RefreshStorageSummary();
            return count;
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            SetCacheStatus($"Не удалось очистить всю историю. {exception.Message}");
            RefreshStorageSummary();
            return 0;
        }
    }

    internal int ClearModelsCore()
    {
        try
        {
            int count = AppPaths.ClearDownloadedModels(WhisperModel.DirectoryPath);
            ModelStatus.Text = count > 0 ? $"Удалено моделей Whisper: {count}." : "Скачанные модели не найдены.";
            SetCacheStatus(count > 0 ? $"Удалено моделей Whisper: {count}." : "Скачанные модели отсутствуют.");
            RefreshModelRows();
            RefreshStorageSummary();
            return count;
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            SetCacheStatus($"Не удалось удалить все модели. {exception.Message}");
            RefreshModelRows();
            RefreshStorageSummary();
            return 0;
        }
    }

    private void ResetPreferencesUi()
    {
        glassSaveTimer.Stop();
        glassTransparencyDirty = false;
        AppTheme.SetGlassTransparency(EditorPreferences.DefaultGlassTransparency, applyIfActive: false);

        editor.SplitTimeInput = false;
        TimeInputMode.SelectionChanged -= TimeInputMode_SelectionChanged;
        TimeInputMode.SelectedIndex = 0;
        TimeInputMode.SelectionChanged += TimeInputMode_SelectionChanged;
        TimeInputStatus.Visibility = Visibility.Collapsed;

        ModelSelection.SelectionChanged -= ModelSelection_SelectionChanged;
        ModelSelection.SelectedItem = WhisperModel.Selected;
        ModelSelection.SelectionChanged += ModelSelection_SelectionChanged;
        ModelStatus.Text = "";
        RefreshModelRows();

        var defaultTheme = AppTheme.Apply(AppTheme.Default.Id);
        SyncThemeComboSelection(defaultTheme);
        ThemeHint.Text = defaultTheme.Description;
        ThemeStatus.Visibility = Visibility.Collapsed;
        SetCustomThemesStatus("");
        SyncGlassTransparencyUi(animateReveal: false);
        SyncCustomThemeEditor(animateReveal: false);

        suppressUpdateStartupToggle = true;
        CheckUpdatesOnStartupCheckBox.IsChecked = EditorPreferences.DefaultCheckUpdatesOnStartup;
        suppressUpdateStartupToggle = false;
    }

    internal bool ResetSettingsCore()
    {
        try
        {
            bool deleted = EditorPreferences.Reset();
            settingsWereReset = true;
            ResetPreferencesUi();
            SetCacheStatus(deleted ? "Настройки сброшены к исходным." : "Файл настроек уже отсутствует.");
            RefreshStorageSummary();
            return deleted;
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            SetCacheStatus($"Не удалось сбросить настройки. {exception.Message}");
            RefreshStorageSummary();
            return false;
        }
    }

    internal void ClearAllDataCore()
    {
        try
        {
            int versions = editor.ClearVersions();
            int models = AppPaths.ClearDownloadedModels(WhisperModel.DirectoryPath);
            bool settingsDeleted = EditorPreferences.Reset();
            settingsWereReset = true;
            bool crashCleared = AppPaths.ClearCrashLog();
            bool updateLogCleared = AppPaths.ClearUpdateLog();
            int tempAudio = AppPaths.ClearTempAudio() + AppPaths.ClearUpdateCache();

            ResetPreferencesUi();
            SetCacheStatus(
                $"Очищено: версий {versions}, моделей {models}, временных файлов {tempAudio}" +
                $"{(settingsDeleted ? ", настройки сброшены" : "")}{(crashCleared || updateLogCleared ? ", логи удалены" : "")}.");
            RefreshStorageSummary();
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            SetCacheStatus($"Не удалось полностью очистить локальные файлы. {exception.Message}");
            RefreshModelRows();
            RefreshStorageSummary();
        }
    }
}
