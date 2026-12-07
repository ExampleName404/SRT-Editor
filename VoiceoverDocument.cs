using System.IO;
using System.Text;

namespace SrtEditor;

internal sealed class VoiceoverDocument
{
    private string savedText = "";
    private Encoding encoding = SrtFormat.Default.Encoding;
    private string? fingerprint;
    private Cue[] recognition = [];
    private RecognizedWord[] recognitionWords = [];

    public string Text { get; set; } = "";
    public string? FilePath { get; private set; }
    public string FileName => FilePath is null ? "Новый текст" : Path.GetFileName(FilePath);
    public bool IsDirty => !string.Equals(Text, savedText, StringComparison.Ordinal);

    public void Reset()
    {
        Text = savedText = "";
        FilePath = fingerprint = null;
        encoding = SrtFormat.Default.Encoding;
        recognition = [];
        recognitionWords = [];
    }

    public void LoadRecognition(Cue[] cues, IReadOnlyList<RecognizedWord>? words = null)
    {
        Reset();
        recognition = cues;
        recognitionWords = words is { Count: > 0 } ? words.ToArray() : [];
        Text = string.Join(' ', cues.Select(cue => cue.Text.ReplaceLineEndings(" ")));
    }

    public void Open(string path)
    {
        var (text, fileEncoding, fileFingerprint) = SrtFile.ReadText(path);
        Reset();
        Text = savedText = text.ReplaceLineEndings("\r\n");
        FilePath = path;
        encoding = fileEncoding;
        fingerprint = fileFingerprint;
    }

    public void Save(string path)
    {
        bool sameFile = FilePath is not null && VersionStore.IsSameFile(FilePath, path);
        fingerprint = SrtFile.WriteText(path, Text, encoding, sameFile ? fingerprint : null);
        FilePath = path;
        savedText = Text;
    }

    public string MarkAutomatically(string text) =>
        VoiceoverAutoSplit.Mark(text, VoiceoverCueBuilder.FindPauseBoundaries(recognition, text, recognitionWords));

    public Cue[] CreateCues(string[] groups) => VoiceoverCueBuilder.Create(recognition, groups, recognitionWords);
}
