using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace SrtEditor.Tests;

internal static class VoiceoverDocumentTests
{
    public static void Run()
    {
        RecognitionStartsAsText();
        OpeningTextFilePreservesRecognitionAnchors();
        TextFilesKeepMarkersAndProtectExternalEdits();
        RecognitionOpensInTheCurrentWindow();
        TextTabCreatesSubtitlesOnRequest();
    }

    private static void RecognitionStartsAsText()
    {
        var document = new VoiceoverDocument();
        document.LoadRecognition([new("1", "3", "Первая\r\nфраза."), new("4", "6", "Вторая.")]);
        Check.True(document.FilePath is null && document.IsDirty && document.Text == "Первая фраза. Вторая.",
            "A transcription starts as one unsaved text that can be grouped afterwards.");

        var cues = document.CreateCues(["Первая фраза.", "Вторая."]);
        Check.True(cues[0].Start == "00:00:01,000" && cues[1].Start == "00:00:04,000",
            "Grouping retains the recognized phrase boundaries.");

        document.Reset();
        Check.True(!document.IsDirty && document.CreateCues(["Вторая."])[0].Start.Length == 0,
            "A new pasted text has no timing anchors from the previous transcription.");
    }

    private static void OpeningTextFilePreservesRecognitionAnchors()
    {
        string path = Path.Combine(Path.GetTempPath(), $"srt-editor-anchors-{Guid.NewGuid():N}.txt");
        try
        {
            var document = new VoiceoverDocument();
            RecognizedWord[] words =
            [
                new("Первая", 1200, 1600),
                new("фраза", 1620, 2100),
                new("Вторая", 2800, 3200),
                new("часть", 3220, 3600)
            ];
            document.LoadRecognition([new("00:00:01,200", "00:00:03,600", "Первая фраза Вторая часть")], words);

            File.WriteAllText(path, "Первая фраза\r\n---\r\nВторая часть");
            document.Open(path);
            Check.True(!document.IsDirty && document.FilePath == path,
                "Opening a saved text file loads it cleanly without marking it dirty.");

            string marked = document.MarkAutomatically("Первая фраза Вторая часть");
            Check.True(marked.Contains("---", StringComparison.Ordinal),
                "Auto-mark retains Whisper pause anchors after opening a text file.");

            var cues = document.CreateCues(VoiceoverText.Split(document.Text, VoiceoverSplitMode.Boundaries));
            Check.True(cues.Length == 2 && cues[0].Start == "00:00:01,200" && cues[0].End == "00:00:02,100" &&
                       cues[1].Start == "00:00:02,800" && cues[1].End == "00:00:03,600",
                "Opening a text file preserves Whisper timings until Reset is called.");

            document.Reset();
            Check.True(document.CreateCues(["Первая фраза"]).All(cue => cue.Start.Length == 0),
                "Reset clears the saved Whisper timing anchors.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void TextFilesKeepMarkersAndProtectExternalEdits()
    {
        string path = Path.Combine(Path.GetTempPath(), $"srt-editor-voiceover-{Guid.NewGuid():N}.txt");
        try
        {
            const string text = "Первая.\r\n---\r\nВторая.";
            var document = new VoiceoverDocument { Text = text };
            document.Save(path);
            var reopened = new VoiceoverDocument();
            reopened.Open(path);
            Check.True(!document.IsDirty && !reopened.IsDirty && reopened.Text == text,
                "TXT round-trips Cyrillic and manual boundaries.");

            File.WriteAllText(path, "Внешняя версия.");
            reopened.Text += " Правка.";
            bool conflict = false;
            try { reopened.Save(path); }
            catch (ExternalSrtChangeException) { conflict = true; }
            Check.True(conflict && File.ReadAllText(path) == "Внешняя версия." && reopened.IsDirty,
                "An external edit survives an attempted save and the text stays unsaved.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void RecognitionOpensInTheCurrentWindow()
    {
        var window = new MainWindow();
        var panel = (VoiceoverTextPanel)window.FindName("VoiceoverPanel");
        var editor = (EditorViewModel)window.DataContext;
        try
        {
            Cue original = new("00:00:01,000", "00:00:02,000", "Открытые субтитры.");
            editor.ApplyVoiceoverCues([original]);
            int windowCount = Application.Current.Windows.Count;

            const string first = "сначала мы записали первую фразу";
            const string second = "затем мы перешли к следующей";
            string recognized = $"{first} {second}";
            window.ShowRecognition([new("00:00:03,000", "00:00:05,000", first), new("00:00:06,000", "00:00:08,000", second)]);
            new WindowInteropHelper(window).EnsureHandle();
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(920, 620));
            content.Arrange(new Rect(0, 0, 920, 620));
            content.UpdateLayout();

            var tabs = (TabControl)window.FindName("EditorTabs");
            Check.True(Application.Current.Windows.Count == windowCount && tabs.SelectedIndex == 1 &&
                       panel.Text == recognized, "Recognition switches to the current window's voiceover tab.");

            var autoMark = (Button)panel.FindName("AutoMark");
            autoMark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check.True(VoiceoverText.Split(panel.Text, VoiceoverSplitMode.Boundaries).SequenceEqual([first, second]),
                "The auto-mark button uses a recognition pause even without punctuation.");
            Check.True(editor.IsDirty && editor.Rows.Count == 1 && CueComparison.SameContent(editor.Rows[0].Data, original),
                "Opening and marking recognition preserves the existing unsaved subtitle draft.");
            panel.Undo();
            Check.True(panel.Text == recognized, "One undo removes the proposed boundaries.");
        }
        finally
        {
            panel.Text = "";
            editor.New();
            window.Close();
        }
    }

    private static void TextTabCreatesSubtitlesOnRequest()
    {
        var window = new MainWindow();
        var panel = (VoiceoverTextPanel)window.FindName("VoiceoverPanel");
        var editor = (EditorViewModel)window.DataContext;
        try
        {
            var tabs = (TabControl)window.FindName("EditorTabs");
            tabs.SelectedIndex = 1;
            panel.Text = "Первая.\r\n---\r\nВторая.";
            Check.True(editor.Rows.Count == 0, "Typing on the voiceover tab does not create subtitle blocks.");

            var build = (Button)panel.FindName("BuildByBoundary");
            build.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check.True(tabs.SelectedIndex == 0 && editor.Rows.Count == 2 && editor.Rows[1].Text == "Вторая." &&
                       editor.Rows[0].Start.Length == 0 && panel.Text.Contains("---", StringComparison.Ordinal),
                "Building creates untimed blocks from pasted text and switches to subtitles.");

            editor.Undo();
            Check.True(editor.Rows.Count == 0, "Building the blocks is one undoable operation.");
        }
        finally
        {
            panel.Text = "";
            editor.New();
            window.Close();
        }
    }
}
