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
        TimeInputMode.SelectedIndex = editor.SplitTimeInput ? 1 : 0;
        TimeInputMode.SelectionChanged += TimeInputMode_SelectionChanged;
        CacheFolder.Text = editor.CachePath;
        ModelSelection.ItemsSource = WhisperModel.Catalog;
        ModelSelection.SelectedItem = WhisperModel.Selected;
        ModelSelection.SelectionChanged += ModelSelection_SelectionChanged;
        RefreshModelRows();
        var assembly = typeof(App).Assembly;
        string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3);
        ReleaseVersion.Text = $"Версия {version}";
    }

    private void ModelSelection_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModelSelection.SelectedItem is not WhisperModelInfo model)
            return;

        try
        {
            EditorPreferences.SaveWhisperModelId(model.Id);
            ModelStatus.Text = $"Выбрана модель Whisper {model.Name}.";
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
            InitialDirectory = Directory.Exists(ModelFolder.Text) ? ModelFolder.Text : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog(this) == true)
            SaveModelFolder(dialog.FolderName);
    }

    private void DefaultModelFolder_Click(object sender, RoutedEventArgs e) => SaveModelFolder(null);

    private void SaveModelFolder(string? path)
    {
        try
        {
            EditorPreferences.SaveWhisperModelDirectory(path);
            ModelStatus.Text = "Папка моделей изменена.";
            RefreshModelRows();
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
            RefreshModelRows();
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
            TimeInputStatus.Visibility = Visibility.Collapsed;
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

        try
        {
            int count = editor.ClearVersions();
            CacheStatus.Text = $"Удалено версий: {count}.";
        }
        catch (Exception exception) when (EditorViewModel.IsCacheError(exception))
        {
            CacheStatus.Text = $"Не удалось очистить всю историю. {exception.Message}";
        }
    }
}
