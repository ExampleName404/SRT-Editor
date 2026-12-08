using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace SrtEditor;

public partial class EditorSettingsWindow : Window
{
    private readonly EditorViewModel editor;
    private CancellationTokenSource? modelOperation;
    private bool closeAfterModelOperation;
    private bool settingsWereReset;

    internal bool SettingsWereReset => settingsWereReset;

    private sealed record ModelRow(WhisperModelInfo Model, bool Installed)
    {
        public string Title => $"{Model.Name} · {Model.DisplaySize}";
        public string Details => $"{Model.Description} · {(Installed ? "Скачана" : "Не скачана")}";
        public string ActionLabel => Installed ? "Удалить…" : "Скачать";
        public string ActionName => $"{ActionLabel} Whisper {Model.Name}";
    }

    internal EditorSettingsWindow(EditorViewModel editor)
    {
        this.editor = editor;
        InitializeComponent();
        LiquidGlassWindow.Apply(this);
        WindowPlacement.Attach(this, WindowPlacement.SettingsKey, allowResize: true, shouldSave: () => !settingsWereReset);
        TimeInputMode.SelectedIndex = editor.SplitTimeInput ? 1 : 0;
        TimeInputMode.SelectionChanged += TimeInputMode_SelectionChanged;
        AppTheme.ReloadCatalog();
        CustomThemesFolder.Text = AppPaths.ThemesDirectory;
        ThemeSelection.ItemsSource = AppTheme.Catalog;
        ThemeSelection.SelectedItem = AppTheme.Find(AppTheme.Current.Id);
        ThemeHint.Text = AppTheme.Current.Description;
        ThemeSelection.SelectionChanged += ThemeSelection_SelectionChanged;
        CacheFolder.Text = AppPaths.DataDirectory;
        ModelSelection.ItemsSource = WhisperModel.Catalog;
        ModelSelection.SelectedItem = WhisperModel.Selected;
        ModelSelection.SelectionChanged += ModelSelection_SelectionChanged;
        RefreshModelRows();
        RefreshStorageSummary();
        var assembly = typeof(App).Assembly;
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3);
        ReleaseVersion.Text = $"Версия {version}";
    }

    private void SettingsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != SettingsTabs)
            return;

        if (IsLoaded && IsVisible && SettingsTabs.SelectedContent is UIElement activeContent)
            LiquidGlassWindow.AnimateReveal(activeContent, offsetY: 8, durationMs: 180, startOpacity: 0.45);
    }

    private void ThemeSelection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeSelection.SelectedItem is not AppThemeInfo theme)
            return;

        var applied = AppTheme.Apply(theme.Id);
        ThemeHint.Text = applied.Description;
        try
        {
            EditorPreferences.SaveThemeId(applied.Id);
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

    private void CreateCustomTheme_Click(object sender, RoutedEventArgs e) => CreateCustomThemeCore();

    private void OpenThemesFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppTheme.EnsureThemesGuideFile();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CustomThemesStatus.Text = $"Не удалось подготовить папку тем. {exception.Message}";
            return;
        }

        if (TryOpenFolderInExplorer(AppPaths.ThemesDirectory, "папку пользовательских тем", out string? error))
            CustomThemesStatus.Text = error;
    }

    private void ReloadThemes_Click(object sender, RoutedEventArgs e) => ReloadThemesCore();

    internal string CreateCustomThemeCore()
    {
        try
        {
            var (created, filePath) = AppTheme.CreateTemplateTheme(AppTheme.Current);
            ThemeSelection.SelectionChanged -= ThemeSelection_SelectionChanged;
            try
            {
                ThemeSelection.ItemsSource = AppTheme.Catalog;
                ThemeSelection.SelectedItem = created;
            }
            finally
            {
                ThemeSelection.SelectionChanged += ThemeSelection_SelectionChanged;
            }

            var applied = AppTheme.Apply(created.Id);
            ThemeHint.Text = applied.Description;
            try
            {
                EditorPreferences.SaveThemeId(applied.Id);
                settingsWereReset = false;
                ThemeStatus.Visibility = Visibility.Collapsed;
                RefreshStorageSummary();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ThemeStatus.Text = $"Тема применена, но не удалось сохранить выбор: {exception.Message}";
                ThemeStatus.Visibility = Visibility.Visible;
            }

            CustomThemesStatus.Text =
                $"Создан шаблон «{Path.GetFileName(filePath)}» и инструкция README.txt. Измените цвета в файле и нажмите «Обновить список».";
            return filePath;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CustomThemesStatus.Text = $"Не удалось создать шаблон темы. {exception.Message}";
            return "";
        }
    }

    internal IReadOnlyList<string> ReloadThemesCore()
    {
        string previousId = AppTheme.Current.Id;
        var skipped = AppTheme.ReloadCatalog();
        var applied = AppTheme.Apply(previousId);

        ThemeSelection.SelectionChanged -= ThemeSelection_SelectionChanged;
        try
        {
            ThemeSelection.ItemsSource = AppTheme.Catalog;
            ThemeSelection.SelectedItem = applied;
        }
        finally
        {
            ThemeSelection.SelectionChanged += ThemeSelection_SelectionChanged;
        }

        ThemeHint.Text = applied.Description;
        if (!string.Equals(previousId, applied.Id, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                EditorPreferences.SaveThemeId(applied.Id);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ThemeStatus.Text = $"Не удалось сохранить тему по умолчанию: {exception.Message}";
                ThemeStatus.Visibility = Visibility.Visible;
            }
        }

        int customCount = AppTheme.Catalog.Count - AppTheme.BuiltInCatalog.Count;
        CustomThemesStatus.Text = skipped.Count == 0
            ? $"Список обновлён. Своих тем: {customCount}."
            : $"Список обновлён. Своих тем: {customCount}. Пропущено из-за ошибки JSON: {string.Join(", ", skipped)}.";
        return skipped;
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
            CacheStatus.Text = error;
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
        string settingsState = summary.HasSettings ? "сохранены" : "по умолчанию";
        StorageSummaryText.Text =
            $"История: {summary.VersionCount} ({AppPaths.FormatBytes(summary.VersionsBytes)}) · " +
            $"Модели: {summary.ModelCount} ({AppPaths.FormatBytes(summary.ModelsBytes)}) · " +
            $"Настройки: {settingsState} · Временные и логи: {AppPaths.FormatBytes(summary.LogsAndTempBytes)}";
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
        if (modelOperation is null)
            return;

        e.Cancel = true;
        closeAfterModelOperation = true;
        CancelModelWork();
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
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception exception)
        {
            MessageBox.Show(this, $"Не удалось открыть ссылку.\n\n{exception.Message}", "GitHub",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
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
            CacheStatus.Text = $"Удалено версий: {count}.";
            RefreshStorageSummary();
            return count;
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            CacheStatus.Text = $"Не удалось очистить всю историю. {exception.Message}";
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
            CacheStatus.Text = count > 0 ? $"Удалено моделей Whisper: {count}." : "Скачанные модели отсутствуют.";
            RefreshModelRows();
            RefreshStorageSummary();
            return count;
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            CacheStatus.Text = $"Не удалось удалить все модели. {exception.Message}";
            RefreshModelRows();
            RefreshStorageSummary();
            return 0;
        }
    }

    private void ResetPreferencesUi()
    {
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
        ThemeSelection.SelectionChanged -= ThemeSelection_SelectionChanged;
        ThemeSelection.ItemsSource = AppTheme.Catalog;
        ThemeSelection.SelectedItem = defaultTheme;
        ThemeSelection.SelectionChanged += ThemeSelection_SelectionChanged;
        ThemeHint.Text = defaultTheme.Description;
        ThemeStatus.Visibility = Visibility.Collapsed;
    }

    internal bool ResetSettingsCore()
    {
        try
        {
            bool deleted = EditorPreferences.Reset();
            settingsWereReset = true;
            ResetPreferencesUi();
            CacheStatus.Text = deleted ? "Настройки сброшены к исходным." : "Файл настроек уже отсутствует.";
            RefreshStorageSummary();
            return deleted;
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            CacheStatus.Text = $"Не удалось сбросить настройки. {exception.Message}";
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
            int tempAudio = AppPaths.ClearTempAudio();

            ResetPreferencesUi();
            CacheStatus.Text =
                $"Очищено: версий {versions}, моделей {models}, временных файлов {tempAudio}" +
                $"{(settingsDeleted ? ", настройки сброшены" : "")}{(crashCleared ? ", лог сбоев удалён" : "")}.";
            RefreshStorageSummary();
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            CacheStatus.Text = $"Не удалось полностью очистить локальные файлы. {exception.Message}";
            RefreshModelRows();
            RefreshStorageSummary();
        }
    }
}
