using System.Text;

namespace SrtEditor;

internal static class VoiceoverCueBuilder
{
    private const int CandidateLimit = 16;
    private const int MaximumChangedWords = 3;
    private const int MinimumPauseMilliseconds = 450;

    private readonly record struct TimedWord(string Text, long Start, long End);

    public static Cue[] Create(IReadOnlyList<Cue> recognition, IReadOnlyList<string> groups)
    {
        if (recognition.Count == 0)
            return groups.Select(text => new Cue(Text: text)).ToArray();

        var source = BuildWordTimeline(recognition);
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
            if (words.Length == 0 || cursor == source.Count)
                continue;

            int first = cursor;
            int last = FindEditedEnd(source, words, cursor);
            if (last == -1)
            {
                if (!positions.TryGetValue((words[0], words.Length > 1 ? words[1] : null), out var matches))
                    continue;
                first = FindUniqueMatch(source, words, matches, cursor);
                if (first == -1)
                    continue;
                last = first + words.Length - 1;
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

    public static IReadOnlySet<int> FindPauseBoundaries(IReadOnlyList<Cue> recognition, string currentText)
    {
        var boundaries = new HashSet<int>();
        if (recognition.Count < 2)
            return boundaries;

        var timeline = BuildWordTimeline(recognition);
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
        (index == 0 || position > 0 && source[index - 1] == current[position - 1]) &&
        (index + 2 == source.Length || position + 2 < current.Length && source[index + 2] == current[position + 2]);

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
        .Select(match => match.Value.Normalize(NormalizationForm.FormC).ToUpperInvariant()).ToArray();

    private static long AtWordBoundary(long start, long end, int index, int wordCount)
    {
        long duration = end - start;
        return start + duration / wordCount * index + duration % wordCount * index / wordCount;
    }

    private static int FindUniqueMatch(List<TimedWord> source, string[] words, List<int> positions, int cursor)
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
            if (CommonPrefixLength(source, words, candidate) != words.Length)
                continue;
            if (found >= 0)
                return -1;
            found = candidate;
        }

        return found;
    }

    private static int FindEditedEnd(List<TimedWord> source, string[] words, int start)
    {
        int prefix = CommonPrefixLength(source, words, start);
        if (prefix == words.Length)
            return start + prefix - 1;
        if (prefix == 0 || words.Length < 3)
            return -1;

        // Allow a local correction only when speech supports both edges of the group.
        int longest = Math.Min(words.Length + MaximumChangedWords, source.Count - start);
        int shortest = Math.Max(prefix + 1, words.Length - MaximumChangedWords);
        int bestEnd = -1;
        int bestSuffix = 0;
        for (int length = shortest; length <= longest; length++)
        {
            int end = start + length - 1;
            int suffix = 0;
            int limit = Math.Min(length, words.Length) - prefix;
            while (suffix < limit && source[end - suffix].Text == words[^(suffix + 1)])
                suffix++;

            int matching = prefix + suffix;
            int changed = Math.Max(length, words.Length) - matching;
            if (suffix == 0 || changed > MaximumChangedWords || matching <= changed)
                continue;

            if (suffix > bestSuffix)
            {
                bestSuffix = suffix;
                bestEnd = end;
            }
            else if (suffix == bestSuffix)
            {
                bestEnd = -1;
            }
        }

        return bestEnd;
    }

    private static int CommonPrefixLength(List<TimedWord> source, string[] words, int start)
    {
        int limit = Math.Min(words.Length, source.Count - start);
        int length = 0;
        while (length < limit && source[start + length].Text == words[length])
            length++;
        return length;
    }
}
