using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace SrtEditor.Tests;

internal static class VoiceoverTextTests
{
    public static void Run()
    {
        SplitByMarkersAndLines();
        MoveSentencesToSeparateLines();
        ToggleAtCaret();
        PanelEditsAndBuilds();
    }

    private static void MoveSentencesToSeparateLines()
    {
        const string text = "Первое. Второе… «Да!» Третье.\n---\nЧисло 1.5. Дальше.";
        const string expected = "Первое.\nВторое…\n«Да!»\nТретье.\n---\nЧисло 1.5.\nДальше.";
        Check.True(VoiceoverText.SentencesToLines(text) == expected &&
                   VoiceoverText.SentencesToLines(expected) == expected,
            "Wrapping sentences keeps punctuation, decimals and manual marks.");
        Check.True(VoiceoverText.SentencesToLines("«Привет!»Как дела?Нормально.Спасибо.") ==
                   "«Привет!»\r\nКак дела?\r\nНормально.\r\nСпасибо.",
            "Wrapping recognizes adjacent sentences without spaces, including closing quotes.");
    }

    private static void SplitByMarkersAndLines()
    {
        const string source = " \r\n---\rСтрока один\r\n\r\nПродолжение\n  ---  \r\n\n---\r\n"
            + " Строка два --- продолжение \n ---\n";
        Check.True(VoiceoverText.Split(source, VoiceoverSplitMode.Boundaries).SequenceEqual(
            ["Строка один\r\n\r\nПродолжение", "Строка два --- продолжение"]),
            "Marked boundaries preserve multiline blocks and discard empty sections.");
        Check.True(VoiceoverText.Split(source, VoiceoverSplitMode.Lines).SequenceEqual(
            ["Строка один", "Продолжение", "Строка два --- продолжение"]),
            "Line mode ignores blanks and standalone marks.");
        Check.True(VoiceoverText.Split("---\n\n---", VoiceoverSplitMode.Boundaries).Length == 0 &&
                   VoiceoverText.Split("---\n\n---", VoiceoverSplitMode.Lines).Length == 0,
            "A draft containing only separators produces no blocks.");
    }

    private static void ToggleAtCaret()
    {
        const string text = "Первая. Вторая.\r\nТретья.";
        int position = text.IndexOf('В');
        var inserted = VoiceoverText.ToggleBoundary(text, position);
        string modified = Apply(text, inserted);
        Check.True(modified == "Первая. \r\n---\r\nВторая.\r\nТретья." &&
                   VoiceoverText.HasBoundaryAt(modified, inserted.Caret),
            "A mark at a mid-line caret makes a standalone separator.");
        var removed = VoiceoverText.ToggleBoundary(modified, inserted.Caret);
        Check.True(Apply(modified, removed) == "Первая. \r\nВторая.\r\nТретья.",
            "Unchecking the mark preserves the line break and joins the block.");

        position = text.IndexOf('\r');
        var betweenLines = VoiceoverText.ToggleBoundary(text, position);
        string markedLine = Apply(text, betweenLines);
        Check.True(markedLine == "Первая. Вторая.\r\n---\r\nТретья." &&
                   Apply(markedLine, VoiceoverText.ToggleBoundary(markedLine, betweenLines.Caret)) == text,
            "Marking and unmarking an existing line boundary preserves the draft.");
    }

    private static void PanelEditsAndBuilds()
    {
        var panel = new VoiceoverTextPanel { Text = "Первая. Вторая." };
        var window = new Window { Content = panel };
        try
        {
            new WindowInteropHelper(window).EnsureHandle();
            panel.Measure(new Size(750, 400));
            panel.Arrange(new Rect(0, 0, 750, 400));
            panel.UpdateLayout();

            var source = (TextBox)panel.FindName("SourceText");
            var boundary = (Button)panel.FindName("BoundaryButton");
            var build = (Button)panel.FindName("BuildByBoundary");
            var sentences = (Button)panel.FindName("SentenceLines");
            var autoMark = (Button)panel.FindName("AutoMark");
            var status = (TextBlock)panel.FindName("FormatStatus");
            string[] result = [];
            int changes = 0;
            panel.DraftChanged += () => changes++;
            panel.BuildRequested += blocks => result = blocks;

            Check.True((string)boundary.Content == "Поставить границу",
                "Boundary button initially offers inserting a boundary.");
            source.CaretIndex = source.Text.IndexOf('В');
            boundary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            build.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check.True((string)boundary.Content == "Убрать границу" && changes == 1 &&
                       result.SequenceEqual(["Первая.", "Вторая."]),
                "Clicking the boundary button inserts a discoverable boundary, flips its label, and generation uses both parts.");
            Check.True(panel.CanUndo, "Boundary insertion is undoable.");
            panel.Undo();
            Check.True(panel.Text == "Первая. Вторая." && (string)boundary.Content == "Поставить границу",
                "One undo restores the entire edit and button caption.");

            source.CaretIndex = source.Text.IndexOf('В');
            Check.True(panel.HandleShortcutKey(Key.M, ModifierKeys.Control, isRepeat: false) &&
                       panel.Text == "Первая. \r\n---\r\nВторая." && (string)boundary.Content == "Убрать границу",
                "Ctrl+M splits the text onto a new line with a boundary marker.");
            Check.True(panel.HandleShortcutKey(Key.M, ModifierKeys.Control, isRepeat: false) &&
                       panel.Text == "Первая. \r\nВторая." && (string)boundary.Content == "Поставить границу",
                "Pressing Ctrl+M again removes the boundary marker cleanly.");
            panel.Undo();
            panel.Undo();
            Check.True(panel.Text == "Первая. Вторая.", "Toggling boundaries with Ctrl+M unwinds cleanly with Undo.");

            sentences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check.True(panel.Text == "Первая.\r\nВторая." && panel.CanUndo, "Sentences can become separate lines.");
            Check.True(status.Visibility == Visibility.Visible && status.Text.Contains("Строк с текстом — 2", StringComparison.Ordinal),
                "Sentence feedback reports the resulting line count.");
            panel.Undo();
            Check.True(panel.Text == "Первая. Вторая.", "Sentence formatting is undone in one step.");

            panel.Text = "Короткая фраза без знаков";
            sentences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check.True(status.Visibility == Visibility.Visible && status.Text.Contains("Строк с текстом — 1", StringComparison.Ordinal) &&
                       !panel.CanUndo, "An unchanged short phrase still shows feedback and adds no undo entry.");
            autoMark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check.True(status.Visibility == Visibility.Visible && status.Text.Contains("Блоков по отметкам — 1", StringComparison.Ordinal) &&
                       !panel.CanUndo, "Auto-mark feedback confirms one block when no new boundary is needed.");

            panel.Text = "Первая. Вторая.";
            source.CaretIndex = source.Text.IndexOf('В');
            boundary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.Text = panel.Text;
            Check.True(!panel.CanUndo, "Loading a draft with the same text still clears the previous undo history.");
        }
        finally
        {
            window.Close();
        }
    }

    private static string Apply(string text, VoiceoverText.BoundaryEdit edit) =>
        text.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Replacement);
}
