using System.Text.RegularExpressions;

namespace SrtEditor;

internal enum VoiceoverSplitMode
{
    Boundaries,
    Lines
}

internal static class VoiceoverText
{
    internal const string Boundary = "---";
    internal const string JoinedSentenceBoundary = """(?<=(?:[!?…]|\p{Ll}{2}\.)[»”’"')\]]{0,2})(?=[«“"(\[]?\p{Lu}\p{Ll})""";
    internal static readonly Regex WordPattern = new(@"[\p{L}\p{N}][\p{L}\p{M}\p{N}]*");
    private static readonly Regex SentenceSpace = new($"""([.!?…][»”’"')\]]*)(?:[^\S\r\n]+(?=\S)|{JoinedSentenceBoundary})""");

    internal readonly record struct BoundaryEdit(int Start, int Length, string Replacement, int Caret);

    internal static string[] Split(string text, VoiceoverSplitMode mode)
    {
        var blocks = new List<string>();
        var lines = new List<string>();
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (mode == VoiceoverSplitMode.Lines)
            {
                if (!string.IsNullOrWhiteSpace(line) && !IsMarker(line))
                    blocks.Add(line.Trim());
            }
            else if (IsMarker(line))
            {
                AppendBlock();
            }
            else
            {
                lines.Add(line);
            }
        }

        AppendBlock();
        return blocks.ToArray();

        void AppendBlock()
        {
            if (lines.Count == 0)
                return;

            string block = string.Join("\r\n", lines).Trim();
            if (block.Length > 0)
                blocks.Add(block);
            lines.Clear();
        }
    }

    internal static bool HasBoundaryAt(string text, int caret) => FindBoundary(text, caret) is not null;

    internal static string SentencesToLines(string text)
    {
        string newLine = PreferredLineEnding(text);
        return SentenceSpace.Replace(text, match => match.Groups[1].Value + newLine);
    }

    internal static BoundaryEdit ToggleBoundary(string text, int caret)
    {
        caret = SkipLf(text, caret);
        if (FindBoundary(text, caret) is { } marker)
        {
            int end = NextLineStart(text, marker.End);
            return new(marker.Start, end - marker.Start, "", marker.Start);
        }

        string newLine = PreferredLineEnding(text);
        string prefix = caret > 0 && !IsLineBreak(text[caret - 1]) ? newLine : "";
        string suffix = caret == text.Length || !IsLineBreak(text[caret]) ? newLine : "";
        string replacement = prefix + Boundary + suffix;
        int nextCaret = NextLineStart(text, caret) + replacement.Length;
        return new(caret, 0, replacement, nextCaret);
    }

    private static (int Start, int End)? FindBoundary(string text, int caret)
    {
        caret = SkipLf(text, caret);
        int start = LineStart(text, caret);
        int end = caret;
        while (end < text.Length && !IsLineBreak(text[end]))
            end++;

        if (IsMarker(text.AsSpan(start, end - start)))
            return (start, end);

        // A newly inserted mark leaves the caret at the start of the following line.
        if (start == 0 || caret != start)
            return null;

        int previousEnd = start - 1;
        if (previousEnd > 0 && text[previousEnd] == '\n' && text[previousEnd - 1] == '\r')
            previousEnd--;
        int previousStart = LineStart(text, previousEnd);
        return IsMarker(text.AsSpan(previousStart, previousEnd - previousStart)) ? (previousStart, previousEnd) : null;
    }

    private static int LineStart(string text, int position)
    {
        while (position > 0 && !IsLineBreak(text[position - 1]))
            position--;
        return position;
    }

    private static int NextLineStart(string text, int position) =>
        position < text.Length && IsLineBreak(text[position]) ? SkipLf(text, position + 1) : position;

    private static int SkipLf(string text, int position) =>
        position > 0 && position < text.Length && text[position - 1] == '\r' && text[position] == '\n'
            ? position + 1
            : position;

    private static string PreferredLineEnding(string text)
    {
        int position = text.AsSpan().IndexOfAny('\r', '\n');
        return position >= 0 ? text[position..NextLineStart(text, position)] : "\r\n";
    }

    private static bool IsLineBreak(char value) => value is '\n' or '\r';

    private static bool IsMarker(ReadOnlySpan<char> line) => line.Trim().SequenceEqual(Boundary);
}
