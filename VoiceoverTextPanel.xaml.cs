using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SrtEditor;

public partial class VoiceoverTextPanel : UserControl
{
    internal event Action? DraftChanged;
    internal event Action<string[]>? BuildRequested;
    internal Func<string, string>? AutoMarkText { get; set; }

    public VoiceoverTextPanel()
    {
        InitializeComponent();
        UpdateCommands();
    }

    internal string Text
    {
        get => SourceText.Text;
        set
        {
            SourceText.IsUndoEnabled = false;
            try
            {
                SourceText.Text = value;
                SourceText.CaretIndex = 0;
            }
            finally
            {
                SourceText.IsUndoEnabled = true;
            }
        }
    }

    internal bool CanUndo => SourceText.CanUndo;

    internal void FocusEditor() => Keyboard.Focus(SourceText);

    internal void Undo() => SourceText.Undo();

    private void BuildByBoundary_Click(object sender, RoutedEventArgs e) => Build(VoiceoverSplitMode.Boundaries);

    private void BuildByLine_Click(object sender, RoutedEventArgs e) => Build(VoiceoverSplitMode.Lines);

    private void AutoMark_Click(object sender, RoutedEventArgs e)
    {
        string text = Text;
        string marked = AutoMarkText?.Invoke(text) ?? VoiceoverAutoSplit.Mark(text);
        bool changed = marked != text;
        if (changed)
            EditText(0, text.Length, marked, 0);

        int blocks = VoiceoverText.Split(marked, VoiceoverSplitMode.Boundaries).Length;
        string result = changed ? "Отметки расставлены." : "Новых границ не найдено.";
        ShowFormatStatus(blocks == 0
            ? "Добавьте текст для авторазметки."
            : $"{result} Блоков по отметкам — {blocks}. Нажмите «Создать блоки по отметкам».");
    }

    private void SentenceLines_Click(object sender, RoutedEventArgs e)
    {
        string text = Text;
        string formatted = VoiceoverText.SentencesToLines(text);
        bool changed = formatted != text;
        if (changed)
            EditText(0, text.Length, formatted, 0);

        int lines = VoiceoverText.Split(formatted, VoiceoverSplitMode.Lines).Length;
        string result = changed ? "Предложения перенесены." : "Дополнительные переносы не найдены.";
        ShowFormatStatus(lines == 0
            ? "Добавьте текст для разбиения по строкам."
            : $"{result} Строк с текстом — {lines}. Нажмите «Создать блоки по строкам».");
    }

    private void ShowFormatStatus(string message)
    {
        FormatStatus.Text = message;
        FormatStatus.Visibility = Visibility.Visible;
    }

    private void Build(VoiceoverSplitMode mode)
    {
        string[] blocks = VoiceoverText.Split(Text, mode);
        if (blocks.Length == 0)
        {
            BuildError.Visibility = Visibility.Visible;
            return;
        }

        BuildError.Visibility = Visibility.Collapsed;
        BuildRequested?.Invoke(blocks);
    }

    private void Boundary_Click(object sender, RoutedEventArgs e)
    {
        var edit = VoiceoverText.ToggleBoundary(Text, SourceText.CaretIndex);
        EditText(edit.Start, edit.Length, edit.Replacement, edit.Caret);
    }

    private void EditText(int start, int length, string replacement, int caret)
    {
        SourceText.BeginChange();
        try
        {
            SourceText.Select(start, length);
            SourceText.SelectedText = replacement;
            SourceText.Select(caret, 0);
        }
        finally
        {
            SourceText.EndChange();
        }

        FocusEditor();
        UpdateCommands();
    }

    private void SourceText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (BuildError is null)
            return;

        FormatStatus.Visibility = Visibility.Collapsed;
        BuildError.Visibility = Visibility.Collapsed;
        UpdateCommands();
        DraftChanged?.Invoke();
    }

    private void SourceText_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (BoundaryCheck is not null)
            UpdateBoundaryState();
    }

    private void UpdateCommands()
    {
        bool hasText = !string.IsNullOrWhiteSpace(Text);
        AutoMark.IsEnabled = SentenceLines.IsEnabled = BuildByBoundary.IsEnabled = BuildByLine.IsEnabled = BoundaryCheck.IsEnabled = hasText;
        UpdateBoundaryState();
    }

    private void UpdateBoundaryState() =>
        BoundaryCheck.IsChecked = VoiceoverText.HasBoundaryAt(Text, SourceText.CaretIndex);
}
