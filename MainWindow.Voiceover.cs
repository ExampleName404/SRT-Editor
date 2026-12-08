using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SrtEditor;

public partial class MainWindow
{
    private const string TextFileFilter = "Текстовые файлы (*.txt)|*.txt";
    private readonly VoiceoverDocument voiceover = new();
    private bool IsVoiceoverActive => VoiceoverTab.IsSelected;

    private void EditorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != EditorTabs || VoiceoverStatus is null)
            return;

        UpdateDocumentChrome();
        if (IsLoaded && IsVisible &&
            (IsVoiceoverActive ? (UIElement)VoiceoverPanel : SubtitlesTab.Content as UIElement) is { } activeContent)
            LiquidGlassWindow.AnimateReveal(activeContent, offsetY: 8, durationMs: 190, startOpacity: 0.45);
    }

    private void UpdateDocumentChrome()
    {
        Visibility text = IsVoiceoverActive ? Visibility.Visible : Visibility.Collapsed;
        Visibility subtitles = IsVoiceoverActive ? Visibility.Collapsed : Visibility.Visible;
        VoiceoverFileLabel.Visibility = VoiceoverStatus.Visibility = VoiceoverUndo.Visibility = text;
        SubtitleFileLabel.Visibility = SubtitleStatus.Visibility = SubtitleValidation.Visibility = subtitles;
        SubtitleUndo.Visibility = SubtitleVersions.Visibility = subtitles;
        VoiceoverFileLabel.Text = voiceover.FileName + (voiceover.IsDirty ? " *" : "");
        VoiceoverFileLabel.ToolTip = voiceover.FilePath;
        VoiceoverUndo.IsEnabled = VoiceoverPanel.CanUndo;
    }

    private void VoiceoverChanged()
    {
        voiceover.Text = VoiceoverPanel.Text;
        UpdateDocumentChrome();
    }

    internal void ShowRecognition(Cue[] cues, IReadOnlyList<RecognizedWord>? words = null)
    {
        voiceover.LoadRecognition(cues, words);
        VoiceoverPanel.Text = voiceover.Text;
        VoiceoverStatus.Text = "Распознавание завершено. Отредактируйте текст и разделите его на блоки.";
        EditorTabs.SelectedItem = VoiceoverTab;
        UpdateDocumentChrome();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (IsVisible && IsVoiceoverActive)
                VoiceoverPanel.FocusEditor();
        }));
    }

    private void NewActiveDocument()
    {
        if (!IsVoiceoverActive)
        {
            NewDocument();
            return;
        }

        if (!ConfirmVoiceoverChange())
            return;

        voiceover.Reset();
        EditorPreferences.SaveLastVoiceoverFile(null);
        VoiceoverPanel.Text = voiceover.Text;
        VoiceoverStatus.Text = "Создан новый текст.";
        UpdateDocumentChrome();
        VoiceoverPanel.FocusEditor();
    }

    private void OpenActiveDocument()
    {
        if (!IsVoiceoverActive)
        {
            OpenDocument();
            return;
        }

        var dialog = new OpenFileDialog
        {
            Filter = TextFileFilter,
            DefaultExt = ".txt",
            CheckFileExists = true,
            InitialDirectory = ResolveOpenVoiceoverInitialDirectory()
        };
        if (dialog.ShowDialog(this) != true || !ConfirmVoiceoverChange())
            return;

        try
        {
            voiceover.Open(dialog.FileName);
            EditorPreferences.SaveLastVoiceoverFile(dialog.FileName);
            VoiceoverPanel.Text = voiceover.Text;
            VoiceoverStatus.Text = "Текст открыт.";
            UpdateDocumentChrome();
            VoiceoverPanel.FocusEditor();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            ShowFileError("Не удалось открыть текст.", exception);
        }
    }

    private void SaveActiveDocument(bool saveAs = false)
    {
        if (IsVoiceoverActive)
            SaveVoiceover(saveAs);
        else
            SaveDocument(saveAs);
    }

    private bool SaveVoiceover(bool saveAs = false)
    {
        string? path = voiceover.FilePath;
        string name = path is null ? "voiceover.txt" : Path.GetFileName(path);
        while (true)
        {
            if (saveAs || path is null || !Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            {
                var dialog = new SaveFileDialog
                {
                    Filter = TextFileFilter,
                    DefaultExt = ".txt",
                    AddExtension = true,
                    OverwritePrompt = true,
                    InitialDirectory = ResolveSaveVoiceoverInitialDirectory(),
                    FileName = name
                };
                if (dialog.ShowDialog(this) != true)
                    return false;

                path = dialog.FileName;
                if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "Укажите имя с расширением .txt.", "Сохранить текст", MessageBoxButton.OK, MessageBoxImage.Information);
                    continue;
                }
            }

            try
            {
                voiceover.Save(path);
                EditorPreferences.SaveLastVoiceoverFile(path);
                VoiceoverStatus.Text = "Текст сохранён.";
                UpdateDocumentChrome();
                return true;
            }
            catch (ExternalSrtChangeException exception)
            {
                if (MessageBox.Show(this, $"{exception.Message}\n\nСохранить текст под другим именем?", "Файл изменился на диске",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return false;

                name = Path.GetFileNameWithoutExtension(path) + " - правки.txt";
                saveAs = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EncoderFallbackException)
            {
                ShowFileError("Не удалось сохранить текст.", exception);
                return false;
            }
        }
    }

    private bool ConfirmVoiceoverChange() => !voiceover.IsDirty || ConfirmSave(voiceover.FileName, () => SaveVoiceover());

    private void UndoActiveDocument()
    {
        if (IsVoiceoverActive)
        {
            VoiceoverPanel.Undo();
            UpdateDocumentChrome();
        }
        else
            editor.Undo();
    }

    private void BuildVoiceoverCues(string[] groups)
    {
        if (groups.Length == 0)
            return;

        RefreshPendingEdits();
        var cues = voiceover.CreateCues(groups);
        var previous = editor.Rows.Select(row => row.Data).ToArray();
        if (!CueComparison.HasSameContent(cues, previous))
        {
            if (previous.Length > 0 && MessageBox.Show(this,
                $"Заменить текущие субтитры новыми блоками ({cues.Length})? Действие можно отменить через Ctrl+Z.",
                "Создать блоки субтитров", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            editor.ApplyVoiceoverCues(cues);
        }

        EditorTabs.SelectedItem = SubtitlesTab;
        ScrollToSelected();
    }
}
