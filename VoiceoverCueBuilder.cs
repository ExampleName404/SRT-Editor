using System.Text;

namespace SrtEditor;

internal static class VoiceoverCueBuilder
{
    private const int CandidateLimit = 16;
    private const int MaximumChangedWords = 3;
    private const int MinimumPauseMilliseconds = 450;

    private readonly record struct TimedWord(string Text, long Start, long End);

    public static Cue[] Create(IReadOnlyList<Cue> recognition, IReadOnlyList<string> groups,
        IReadOnlyList<RecognizedWord>? recognizedWords = null)
    {
        if (recognition.Count == 0 && recognizedWords is not { Count: > 0 })
            return groups.Select(text => new Cue(Text: text)).ToArray();

        var source = BuildSourceTimeline(recognition, recognizedWords);
        if (source.Count == 0)
            return groups.Select(text => new Cue(Text: text)).ToArray();

        var positions = new Dictionary<(string First, string? Second), List<int>>();
        for (int index = 0; index < source.Count; index++)
        {
            AddPosition(positions, (source[index].Text, null), index);
            if (index + 1 < source.Count)
                AddPosition(positions, (source[index].Text, source[index + 1].Text), index);
        }

        var cues = new Cue[groups.Count];
        int cursor = 0;
        long previousStart = -1;
        for (int index = 0; index < groups.Count; index++)
        {
            string text = groups[index];
            var words = ReadWords(text);
            cues[index] = new Cue(Text: text);
            if (words.Length == 0 || cursor >= source.Count)
                continue;

            int first = cursor;
            int last = TryMatchGroup(source, words, cursor);
            if (last == -1)
            {
                var nextWords = index + 1 < groups.Count ? ReadWords(groups[index + 1]) : null;
                (first, last) = TryMatchEditedEdges(source, words, cursor, nextWords);
                if (first < 0 || last < first)
                {
                    (first, last) = FindLookaheadMatch(source, words, positions, cursor);
                    if (first < 0 || last < first)
                        continue;
                }
            }

            cursor = last + 1;
            long start = source[first].Start;
            long end = source[last].End;
            if (start >= 0 && start >= previousStart && end > start)
            {
                cues[index] = cues[index] with { Start = SubtitleTime.Format(start), End = SubtitleTime.Format(end) };
                previousStart = start;
            }
        }

        return cues;
    }

    public static IReadOnlySet<int> FindPauseBoundaries(IReadOnlyList<Cue> recognition, string currentText,
        IReadOnlyList<RecognizedWord>? recognizedWords = null)
    {
        var boundaries = new HashSet<int>();
        if (recognition.Count < 2 && recognizedWords is not { Count: > 1 })
            return boundaries;

        var timeline = BuildSourceTimeline(recognition, recognizedWords);
        if (timeline.Count < 2)
            return boundaries;

        var source = timeline.Select(word => word.Text).ToArray();
        var current = ReadWords(currentText);
        if (source.SequenceEqual(current))
        {
            for (int index = 0; index + 1 < timeline.Count; index++)
                if (HasPauseAfter(timeline, index))
                    boundaries.Add(index + 1);
            return boundaries;
        }

        var sourcePairs = UniqueWordPairs(source);
        var currentPairs = UniqueWordPairs(current);
        var matches = new int[Math.Max(0, source.Length - 1)];
        int precedingPosition = -1;
        for (int index = 0; index < matches.Length; index++)
        {
            var pair = (source[index], source[index + 1]);
            int position = sourcePairs[pair] == index ? currentPairs.GetValueOrDefault(pair, -1) : -1;
            matches[index] = position;
            if (position > precedingPosition && HasPauseAfter(timeline, index) &&
                HasMatchingContext(source, index, current, position))
                boundaries.Add(position + 1);
            precedingPosition = Math.Max(precedingPosition, position);
        }

        // A pause must still agree with the order of the other recognizable word pairs.
        int followingPosition = current.Length;
        for (int index = matches.Length - 1; index >= 0; index--)
        {
            int position = matches[index];
            if (position < 0)
                continue;
            if (position >= followingPosition)
                boundaries.Remove(position + 1);
            followingPosition = Math.Min(followingPosition, position);
        }

        return boundaries;
    }

    private static List<TimedWord> BuildSourceTimeline(IReadOnlyList<Cue> recognition,
        IReadOnlyList<RecognizedWord>? recognizedWords)
    {
        if (recognizedWords is { Count: > 0 })
        {
            var realWords = new List<TimedWord>(recognizedWords.Count);
            foreach (var word in recognizedWords)
            {
                string normalized = NormalizeWord(word.Text);
                if (normalized.Length > 0)
                    realWords.Add(new(normalized, word.Start, word.End));
            }

            if (realWords.Count > 0)
                return realWords;
        }

        return BuildWordTimeline(recognition);
    }

    private static bool HasPauseAfter(List<TimedWord> timeline, int index)
    {
        long end = timeline[index].End;
        return end >= 0 && timeline[index + 1].Start - end >= MinimumPauseMilliseconds;
    }

    private static Dictionary<(string Before, string After), int> UniqueWordPairs(string[] words)
    {
        var positions = new Dictionary<(string Before, string After), int>();
        for (int index = 0; index + 1 < words.Length; index++)
        {
            var pair = (words[index], words[index + 1]);
            if (!positions.TryAdd(pair, index))
                positions[pair] = -1;
        }

        return positions;
    }

    private static bool HasMatchingContext(string[] source, int index, string[] current, int position) =>
        (index == 0 || position > 0 && WordsMatch(source[index - 1], current[position - 1])) &&
        (index + 2 == source.Length || position + 2 < current.Length && WordsMatch(source[index + 2], current[position + 2]));

    private static void AddPosition(Dictionary<(string First, string? Second), List<int>> positions,
        (string First, string? Second) key, int index)
    {
        if (!positions.TryGetValue(key, out var matches))
            positions.Add(key, matches = []);
        matches.Add(index);
    }

    private static List<TimedWord> BuildWordTimeline(IReadOnlyList<Cue> recognition)
    {
        var result = new List<TimedWord>();
        foreach (var cue in recognition)
        {
            var words = ReadWords(cue.Text);
            bool validEnd = SubtitleTime.TryParse(cue.End, out long end);
            bool timed = SubtitleTime.TryParse(cue.Start, out long start) && validEnd && end > start;
            long wordStart = timed ? start : -1;
            for (int index = 0; index < words.Length; index++)
            {
                long wordEnd = timed ? AtWordBoundary(start, end, index + 1, words.Length) : -1;
                result.Add(new(words[index], wordStart, wordEnd));
                wordStart = wordEnd;
            }
        }

        return result;
    }

    private static string[] ReadWords(string text) => VoiceoverText.WordPattern.Matches(text)
        .Select(match => NormalizeWord(match.Value)).Where(word => word.Length > 0).ToArray();

    private static string NormalizeWord(string value) =>
        value.Normalize(NormalizationForm.FormC).ToUpperInvariant().Replace('Ё', 'Е');

    private static long AtWordBoundary(long start, long end, int index, int wordCount)
    {
        long duration = end - start;
        return start + duration / wordCount * index + duration % wordCount * index / wordCount;
    }

    private static (int First, int Last) FindLookaheadMatch(List<TimedWord> source, string[] words,
        Dictionary<(string First, string? Second), List<int>> positions, int cursor)
    {
        if (positions.TryGetValue((words[0], words.Length > 1 ? words[1] : null), out var exactMatches))
        {
            int exactFirst = FindUniqueExactMatch(source, words, exactMatches, cursor);
            if (exactFirst >= 0)
                return (exactFirst, exactFirst + words.Length - 1);
            // Multiple exact candidates after cursor means the occurrence is genuinely ambiguous.
            int offset = exactMatches.BinarySearch(cursor);
            if (offset < 0)
                offset = ~offset;
            if (offset < exactMatches.Count)
                return (-1, -1);
        }

        if (words.Length == 1 && words[0].Length < 4)
            return (-1, -1);

        int limit = Math.Min(source.Count - 1, cursor + 120);
        int foundFirst = -1;
        int foundLast = -1;
        for (int s = cursor + 1; s <= limit; s++)
        {
            if (!StartsMatch(source, words, s))
                continue;

            int end = TryMatchGroup(source, words, s);
            if (end < s)
                continue;

            if (foundFirst >= 0)
                return (-1, -1);

            foundFirst = s;
            foundLast = end;
            s = end;
        }

        if (foundFirst < 0 && words.Length >= 3)
        {
            string[] tail = words[1..];
            for (int s = cursor + 2; s <= limit; s++)
            {
                if (!StartsMatch(source, tail, s))
                    continue;

                int end = TryMatchGroup(source, tail, s);
                if (end < s)
                    continue;

                if (foundFirst >= 0)
                    return (-1, -1);

                foundFirst = s - 1;
                foundLast = end;
                s = end;
            }
        }

        return (foundFirst, foundLast);
    }

    private static (int First, int Last) TryMatchEditedEdges(List<TimedWord> source, string[] words,
        int cursor, string[]? nextWords)
    {
        if (words.Length < 3 || cursor >= source.Count)
            return (-1, -1);

        int s = cursor;
        int w = 0;
        while (s < source.Count && w < words.Length && MatchStepForward(source, words, ref s, ref w))
        {
        }

        if (w == words.Length - 1 && s < source.Count)
        {
            bool claimedByNext = nextWords is { Length: > 0 } && StartsMatch(source, nextWords, s);
            if (!claimedByNext)
                return (cursor, s);
        }

        ReadOnlySpan<(int SourceSkip, int WordSkip)> candidates = [(1, 1), (2, 1), (1, 2)];
        foreach (var (sSkip, wSkip) in candidates)
        {
            if (sSkip == 1 && wSkip == 1)
            {
                if (words.Length < 3 || cursor + 1 >= source.Count)
                    continue;
            }
            else if (words.Length < 4 || words.Length - wSkip < 2 || cursor + sSkip >= source.Count)
            {
                continue;
            }

            string[] tail = words[wSkip..];
            int tailLast = TryMatchGroup(source, tail, cursor + sSkip);
            if (tailLast >= cursor + sSkip)
                return (cursor, tailLast);
        }

        return (-1, -1);
    }

    private static int FindUniqueExactMatch(List<TimedWord> source, string[] words, List<int> positions, int cursor)
    {
        int offset = positions.BinarySearch(cursor);
        if (offset < 0)
            offset = ~offset;

        int found = -1;
        int available = positions.Count - offset;
        if (available > CandidateLimit)
            return -1;

        for (; offset < positions.Count; offset++)
        {
            int candidate = positions[offset];
            if (CommonExactPrefixLength(source, words, candidate) != words.Length)
                continue;
            if (found >= 0)
                return -1;
            found = candidate;
        }

        return found;
    }

    private static int TryMatchGroup(List<TimedWord> source, string[] words, int start)
    {
        int s = start;
        int w = 0;
        while (s < source.Count && w < words.Length && MatchStepForward(source, words, ref s, ref w))
        {
        }

        if (w == words.Length)
            return s - 1;

        int prefixS = s - start;
        int prefixW = w;
        if (prefixW == 0 || words.Length < 3)
            return -1;

        // Allow local edits inside a phrase only when speech supports both start and end boundaries.
        int maxChanged = Math.Max(MaximumChangedWords, words.Length / 3);
        int longest = Math.Min(words.Length + maxChanged, source.Count - start);
        int shortest = Math.Max(prefixS + 1, words.Length - maxChanged);
        int bestEnd = -1;
        int bestSuffix = 0;
        for (int length = shortest; length <= longest; length++)
        {
            int end = start + length - 1;
            int si = end;
            int wi = words.Length - 1;
            int suffixS = 0;
            int suffixW = 0;
            while (si >= start + prefixS && wi >= prefixW && MatchStepBackward(source, words, ref si, ref wi, ref suffixS, ref suffixW, start + prefixS, prefixW))
            {
            }

            int matching = prefixW + suffixW;
            int changed = Math.Max(length - (prefixS + suffixS), words.Length - matching);
            if (suffixW == 0 || changed > maxChanged || matching <= changed)
                continue;

            if (suffixW > bestSuffix)
            {
                bestSuffix = suffixW;
                bestEnd = end;
            }
            else if (suffixW == bestSuffix)
            {
                bestEnd = -1;
            }
        }

        return bestEnd;
    }

    private static bool StartsMatch(List<TimedWord> source, string[] words, int s)
    {
        string sw = source[s].Text;
        string cw = words[0];
        if (WordsMatch(sw, cw))
            return true;
        if (words.Length > 1 && WordsMatchCompound(sw, cw, words[1]))
            return true;
        return s + 1 < source.Count && WordsMatchCompound(cw, sw, source[s + 1].Text);
    }

    private static bool MatchStepForward(List<TimedWord> source, string[] words, ref int s, ref int w)
    {
        string sw = source[s].Text;
        string cw = words[w];
        if (sw == cw || WordsMatch(sw, cw))
        {
            s++;
            w++;
            return true;
        }

        if (w + 1 < words.Length && WordsMatchCompound(sw, cw, words[w + 1]))
        {
            s++;
            w += 2;
            return true;
        }

        if (s + 1 < source.Count && WordsMatchCompound(cw, sw, source[s + 1].Text))
        {
            s += 2;
            w++;
            return true;
        }

        return false;
    }

    private static bool MatchStepBackward(List<TimedWord> source, string[] words, ref int si, ref int wi,
        ref int suffixS, ref int suffixW, int minSourceIndex, int minWordIndex)
    {
        string sw = source[si].Text;
        string cw = words[wi];
        if (sw == cw || WordsMatch(sw, cw))
        {
            si--;
            wi--;
            suffixS++;
            suffixW++;
            return true;
        }

        if (wi - 1 >= minWordIndex && WordsMatchCompound(sw, words[wi - 1], cw))
        {
            si--;
            wi -= 2;
            suffixS++;
            suffixW += 2;
            return true;
        }

        if (si - 1 >= minSourceIndex && WordsMatchCompound(cw, source[si - 1].Text, sw))
        {
            si -= 2;
            wi--;
            suffixS += 2;
            suffixW++;
            return true;
        }

        return false;
    }

    private static int CommonExactPrefixLength(List<TimedWord> source, string[] words, int start)
    {
        int limit = Math.Min(words.Length, source.Count - start);
        int length = 0;
        while (length < limit && source[start + length].Text == words[length])
            length++;
        return length;
    }

    private static bool WordsMatchCompound(string single, string part1, string part2)
    {
        if (single.Length < 4 || part1.Length + part2.Length < 4)
            return false;
        if ((part1.Length == 1 && single == part2) || (part2.Length == 1 && single == part1))
            return false;

        return WordsMatch(single, part1 + part2);
    }

    private static bool WordsMatch(string a, string b)
    {
        if (a == b)
            return true;

        int minLen = Math.Min(a.Length, b.Length);
        int maxLen = Math.Max(a.Length, b.Length);
        if (minLen <= 2 || maxLen - minLen > 3)
            return false;

        if (maxLen == 3)
            return a[0] == b[0] && EditDistance(a, b) <= 1;

        int distance = EditDistance(a, b);
        if (maxLen == 4)
            return distance <= 1;

        double similarity = 1.0 - (double)distance / maxLen;
        if (similarity >= 0.75)
            return true;

        int prefix = CommonPrefixChars(a, b);
        return maxLen >= 6 && prefix >= 4 && similarity >= 0.65;
    }

    private static int CommonPrefixChars(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        int limit = Math.Min(a.Length, b.Length);
        int count = 0;
        while (count < limit && a[count] == b[count])
            count++;
        return count;
    }

    private static int EditDistance(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.IsEmpty)
            return b.Length;
        if (b.IsEmpty)
            return a.Length;

        int[]? rented = b.Length + 1 > 64 ? new int[b.Length + 1] : null;
        Span<int> row = rented is not null ? rented.AsSpan() : stackalloc int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
            row[j] = j;

        for (int i = 1; i <= a.Length; i++)
        {
            int previousDiagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int saved = row[j];
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previousDiagonal + cost);
                previousDiagonal = saved;
            }
        }

        return row[b.Length];
    }
}
