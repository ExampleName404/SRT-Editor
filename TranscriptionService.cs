using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace SrtEditor;

internal readonly record struct TranscriptionProgress(string Message, int? Percent = null);

internal static class TranscriptionService
{
    private const int SampleRate = TranscriptionAudio.SampleRate;

    static TranscriptionService()
    {
        // The single-file host extracts the DLLs outside the editor's directory.
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is not string searchPaths)
            return;

        string runtime = $"win-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
        foreach (string directory in searchPaths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(Path.Combine(directory, "runtimes", runtime, "whisper.dll")))
            {
                RuntimeOptions.LibraryPath = Path.Combine(directory, "whisper.dll");
                break;
            }
        }
    }

    public static Task<TranscriptionResult> TranscribeAsync(string audioPath, string language, WhisperModelInfo choice,
        string modelDirectory, IProgress<TranscriptionProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => RecognizeAsync(audioPath, language, choice, modelDirectory, progress, cancellationToken), cancellationToken);

    private static async Task<TranscriptionResult> RecognizeAsync(string audioPath, string language, WhisperModelInfo choice,
        string modelDirectory, IProgress<TranscriptionProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new("Открытие аудио…"));
        using var audio = await TranscriptionAudio.OpenAsync(audioPath, cancellationToken).ConfigureAwait(false);
        string model = await WhisperModel.GetPathAsync(choice, modelDirectory, progress, cancellationToken).ConfigureAwait(false);
        progress?.Report(new("Запуск Whisper…"));
        using var factory = WhisperFactory.FromPath(model);
        const string running = "Распознавание речи…";
        long estimatedSamples = audio.DurationMilliseconds * SampleRate / 1000;
        long decodedSamples = 0;
        long chunkStart = 0;
        int chunkLength = 0;
        int lastPercent = 0;
        var segments = new List<RecognizedSegment>();
        await using var processor = factory.CreateBuilder()
            .WithLanguage(language)
            .WithTokenTimestamps()
            .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8))
            .WithProgressHandler(percent =>
            {
                if (estimatedSamples > 0 && progress is not null)
                {
                    double position = chunkStart + chunkLength * (percent / 100.0);
                    int overall = (int)Math.Clamp(100 * position / estimatedSamples, 0, 99);
                    if (overall > lastPercent)
                    {
                        lastPercent = overall;
                        progress.Report(new(running, overall));
                    }
                }
            })
            .Build();

        progress?.Report(new(running, estimatedSamples > 0 ? 0 : null));
        foreach (var chunk in audio.ReadChunks(cancellationToken))
        {
            chunkStart = chunk.StartSample;
            chunkLength = chunk.Samples.Length;
            decodedSamples = chunk.ContentEndSample;
            await foreach (var segment in processor.ProcessAsync(chunk.Samples, cancellationToken).ConfigureAwait(false))
            {
                if (BelongsToChunk(chunk, segment.Start, segment.End))
                {
                    var offset = TimeSpan.FromTicks(chunk.StartSample * (TimeSpan.TicksPerSecond / SampleRate));
                    var start = offset + segment.Start;
                    var end = offset + segment.End;
                    long offsetMs = offset.Ticks / TimeSpan.TicksPerMillisecond;
                    long segStartMs = Math.Max(0, start.Ticks / TimeSpan.TicksPerMillisecond);
                    long segEndMs = Math.Max(segStartMs, end.Ticks / TimeSpan.TicksPerMillisecond);
                    RecognizedWord[] words = segment.Tokens is { Length: > 0 }
                        ? ExtractWords(offsetMs, segStartMs, segEndMs,
                            segment.Tokens.Select(token => (token.Text, token.Start, token.End)).ToArray())
                        : [];
                    segments.Add(new(start, end, segment.Text, words));
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var draft = TranscriptionDraft.CreateWithWords(segments, (long)Math.Ceiling(decodedSamples * 1000.0 / SampleRate));
        progress?.Report(new(running, 100));
        return draft;
    }

    internal static RecognizedWord[] ExtractWords(long offsetMs, long segmentStartMs, long segmentEndMs,
        IReadOnlyList<(string? Text, long StartCentiseconds, long EndCentiseconds)> tokens)
    {
        if (tokens.Count == 0 || segmentEndMs <= segmentStartMs)
            return [];

        var buffer = new StringBuilder();
        var charTimings = new List<(long StartMs, long EndMs)>();
        foreach (var (text, startCs, endCs) in tokens)
        {
            if (string.IsNullOrEmpty(text) ||
                (text.StartsWith('[') && text.EndsWith(']')) ||
                (text.StartsWith("<|", StringComparison.Ordinal) && text.EndsWith("|>", StringComparison.Ordinal)))
                continue;

            long tokenStart = Math.Clamp(offsetMs + startCs * 10L, segmentStartMs, segmentEndMs);
            long tokenEnd = Math.Clamp(offsetMs + Math.Max(startCs, endCs) * 10L, tokenStart, segmentEndMs);
            buffer.Append(text);
            for (int index = 0; index < text.Length; index++)
                charTimings.Add((tokenStart, tokenEnd));
        }

        if (buffer.Length == 0)
            return [];

        string combined = buffer.ToString();
        var matches = VoiceoverText.WordPattern.Matches(combined);
        if (matches.Count == 0)
            return [];

        var words = new List<RecognizedWord>(matches.Count);
        long previousStart = segmentStartMs;
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            long wordStart = Math.Clamp(charTimings[match.Index].StartMs, segmentStartMs, segmentEndMs);
            wordStart = Math.Max(previousStart, wordStart);
            long wordEnd = Math.Clamp(charTimings[match.Index + match.Length - 1].EndMs, wordStart, segmentEndMs);
            words.Add(new RecognizedWord(match.Value, wordStart, wordEnd));
            previousStart = wordStart;
        }

        int groupStart = 0;
        while (groupStart < words.Count)
        {
            int groupEnd = groupStart;
            while (groupEnd + 1 < words.Count &&
                   words[groupEnd + 1].Start == words[groupStart].Start &&
                   words[groupEnd + 1].End == words[groupStart].End)
                groupEnd++;

            int count = groupEnd - groupStart + 1;
            long spanStart = words[groupStart].Start;
            long spanEnd = words[groupStart].End;
            if (count > 1 && spanEnd > spanStart)
            {
                long duration = spanEnd - spanStart;
                for (int offset = 0; offset < count; offset++)
                {
                    long partStart = spanStart + duration * offset / count;
                    long partEnd = spanStart + duration * (offset + 1) / count;
                    words[groupStart + offset] = words[groupStart + offset] with { Start = partStart, End = partEnd };
                }
            }

            groupStart = groupEnd + 1;
        }

        for (int index = 0; index < words.Count; index++)
        {
            if (words[index].End > words[index].Start)
                continue;

            long nextStart = index + 1 < words.Count ? words[index + 1].Start : segmentEndMs;
            words[index] = words[index] with { End = Math.Clamp(nextStart, words[index].Start, segmentEndMs) };
        }

        return words.ToArray();
    }

    // Samples shared by adjacent chunks give the model context around the cut.
    // Intermediate chunks claim fragments by midpoint; the final chunk keeps trailing fragments
    // even when Whisper reports an end timestamp past the actual audio length.
    internal static bool BelongsToChunk(TranscriptionAudioChunk chunk, TimeSpan start, TimeSpan end)
    {
        double startSample = chunk.StartSample + start.TotalSeconds * SampleRate;
        double midpoint = chunk.StartSample + (start.TotalSeconds + end.TotalSeconds) * SampleRate / 2;
        if (midpoint < chunk.ContentStartSample)
            return false;

        return chunk.IsLastChunk
            ? startSample < chunk.ContentEndSample
            : midpoint < chunk.ContentEndSample;
    }
}
