using System.Text;
using System.Text.RegularExpressions;

namespace SrtEditor;

internal static class VoiceoverAutoSplit
{
    private const string Marker = VoiceoverText.Boundary;
    private const int TargetLength = 64;
    private const int ClauseThreshold = 72;
    private const int MaximumLength = 80;
    private const int MinimumClauseLength = 22;
    private const int MinimumTailLength = 14;

    private static readonly Regex ManualBoundary = new($@"(?<![^\r\n])[^\S\r\n]*{Regex.Escape(Marker)}[^\S\r\n]*(?![^\r\n])");
    private static readonly Regex Tokens = new($@"\S+?(?=\s|$|{VoiceoverText.JoinedSentenceBoundary})");
    private static readonly Regex LineBreaks = new(@"\r\n|[\r\n]");
    private static readonly Regex Initials = new(@"^(?:\p{Lu}\.){0,2}\p{Lu}$");
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "г", "гг", "ул", "им", "см", "рис", "стр", "проф", "акад", "пер", "кв", "корп", "руб", "коп",
        "т.д", "т.п", "т.е", "т.н", "т", "д", "е", "п", "e.g", "i.e", "mr", "mrs", "ms", "dr", "vs"
    };

    private readonly record struct Token(int Start, int End, bool Closing, bool PauseAfter);
    private readonly record struct Boundary(int LeftEnd, int RightStart, bool Paragraph = false);

    public static string Mark(string text, IReadOnlySet<int>? pauseAfterWords = null)
    {
        var boundaries = new List<Boundary>();
        int regionStart = 0;
        int wordsRead = 0;
        foreach (var marker in ManualBoundary.EnumerateMatches(text))
        {
            FindBoundaries(text.AsSpan(regionStart, marker.Index - regionStart), regionStart,
                pauseAfterWords, ref wordsRead, boundaries);
            regionStart = marker.Index + marker.Length;
        }
        FindBoundaries(text.AsSpan(regionStart), regionStart, pauseAfterWords, ref wordsRead, boundaries);
        if (boundaries.Count == 0)
            return text;

        string lineBreak = LineBreaks.Match(text) is { Success: true } existing ? existing.Value : "\r\n";
        var marked = new StringBuilder(text.Length);
        int position = 0;
        foreach (var boundary in boundaries)
        {
            if (boundary.Paragraph)
            {
                // A blank line already has space for a standalone marker. Keep its line endings.
                int insertion = boundary.LeftEnd;
                while (text[insertion] is not ('\r' or '\n'))
                    insertion++;
                insertion += text.AsSpan(insertion).StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1;
                marked.Append(text, position, insertion - position).Append(Marker);
                position = insertion;
            }
            else
            {
                marked.Append(text, position, boundary.LeftEnd - position)
                    .Append(lineBreak).Append(Marker).Append(lineBreak);
                position = boundary.RightStart;
            }
        }
        return marked.Append(text, position, text.Length - position).ToString();
    }

    private static void FindBoundaries(ReadOnlySpan<char> region, int offset, IReadOnlySet<int>? pauseAfterWords,
        ref int wordsRead, List<Boundary> boundaries)
    {
        var tokens = new List<Token>();
        int firstWord = wordsRead;
        foreach (var match in Tokens.EnumerateMatches(region))
        {
            var value = region.Slice(match.Index, match.Length);
            bool closing = value.IndexOfAnyExcept(",.?!…;:»”’\"')]}") < 0 || value.SequenceEqual(Marker);
            int words = pauseAfterWords is { Count: > 0 } ? VoiceoverText.WordPattern.Count(value) : 0;
            wordsRead += words;
            tokens.Add(new(match.Index, match.Index + match.Length, closing,
                wordsRead > firstWord && (words > 0 || closing) && pauseAfterWords?.Contains(wordsRead) == true));
        }

        int start = 0;
        bool sentenceEnd = false;
        for (int index = 0; index + 1 < tokens.Count; index++)
        {
            var current = tokens[index];
            var next = tokens[index + 1];
            bool paragraph = LineBreaks.Count(region[current.End..next.Start]) >= 2;
            sentenceEnd = IsSentenceEnd(region[current.Start..current.End]) || (sentenceEnd && current.Closing);
            if (paragraph || !next.Closing && (current.PauseAfter || sentenceEnd))
            {
                SplitLongRun(region, tokens, start, index, offset, boundaries);
                boundaries.Add(new(offset + current.End, offset + next.Start, paragraph));
                start = index + 1;
                sentenceEnd = false;
            }
        }
        SplitLongRun(region, tokens, start, tokens.Count - 1, offset, boundaries);
    }

    private static void SplitLongRun(ReadOnlySpan<char> region, List<Token> tokens, int start, int end,
        int offset, List<Boundary> boundaries)
    {
        while (start < end)
        {
            int length = tokens[end].End - tokens[start].Start;
            if (length <= ClauseThreshold)
                break;

            int bestClause = -1;
            int clauseDistance = int.MaxValue;
            int bestSpace = -1;
            int spaceDistance = int.MaxValue;
            for (int index = start; index < end; index++)
            {
                var token = tokens[index];
                int left = token.End - tokens[start].Start;
                if (left > MaximumLength)
                    break;
                if (tokens[index + 1].Closing)
                    continue;

                int right = tokens[end].End - tokens[index + 1].Start;
                int distance = Math.Abs(left - TargetLength) + (right < MinimumTailLength ? MaximumLength : 0);
                if (distance < spaceDistance)
                {
                    bestSpace = index;
                    spaceDistance = distance;
                }

                if (left >= MinimumClauseLength && right >= MinimumTailLength && distance < clauseDistance &&
                    IsClauseEnd(region[token.Start..token.End]))
                {
                    bestClause = index;
                    clauseDistance = distance;
                }
            }

            if (bestClause < 0 && length <= MaximumLength)
                break;

            int split = bestClause >= 0 ? bestClause : bestSpace;
            if (split < 0)
            {
                split = start;
                while (split < end && tokens[split + 1].Closing)
                    split++;
                if (split == end)
                    break;
            }
            boundaries.Add(new(offset + tokens[split].End, offset + tokens[split + 1].Start));
            start = split + 1;
        }
    }

    private static bool IsSentenceEnd(ReadOnlySpan<char> token)
    {
        var punctuation = token.TrimEnd("»”’\"')]}");
        if (punctuation.EndsWith("...") || punctuation.EndsWith("…") ||
            punctuation.EndsWith("?") || punctuation.EndsWith("!"))
            return true;

        if (!punctuation.EndsWith("."))
            return false;

        var stem = punctuation[..^1].TrimStart("«“‘\"'([{");
        return !Initials.IsMatch(stem) && !Abbreviations.Contains(stem.ToString());
    }

    private static bool IsClauseEnd(ReadOnlySpan<char> token)
    {
        var punctuation = token.TrimEnd("»”’\"')]}");
        return !punctuation.IsEmpty && punctuation[^1] is ',' or ';' or ':' or '—' or '–';
    }
}
