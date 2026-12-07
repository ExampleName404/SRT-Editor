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
                    long offsetMs = offset.Ticks / TimeSpan.TicksPerMillisecond;
                    long localStartMs = Math.Max(0, segment.Start.Ticks / TimeSpan.TicksPerMillisecond);
                    long localEndMs = Math.Max(localStartMs, segment.End.Ticks / TimeSpan.TicksPerMillisecond);
                    long trimmedLocalStartMs = DetectLeadingSilenceMs(chunk.Samples, localStartMs, localEndMs);
                    long rawSegStartMs = offsetMs + localStartMs;
                    long segStartMs = offsetMs + trimmedLocalStartMs;
                    long segEndMs = Math.Max(segStartMs, offsetMs + localEndMs);
                    var start = trimmedLocalStartMs > localStartMs
                        ? offset + TimeSpan.FromMilliseconds(trimmedLocalStartMs)
                        : offset + segment.Start;
                    var end = offset + segment.End;
                    RecognizedWord[] words = segment.Tokens is { Length: > 0 }
                        ? ExtractWords(offsetMs, segStartMs, segEndMs,
                            segment.Tokens.Select(token => (token.Text, token.Start, token.End)).ToArray(),
                            rawSegStartMs)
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

    internal static long DetectLeadingSilenceMs(ReadOnlySpan<float> samples, long localStartMs, long localEndMs)
    {
        const int frameMs = 10;
        const int frameSamples = SampleRate / 100; // 160 samples at 16 kHz
        long maxMs = (long)samples.Length * 1000L / SampleRate;
        long clampedStart = Math.Clamp(localStartMs, 0, maxMs);
        long clampedEnd = Math.Clamp(localEndMs, clampedStart, maxMs);
        if (clampedEnd - clampedStart < 160)
            return localStartMs;

        long firstSample = clampedStart * SampleRate / 1000L;
        int availableFrames = (int)((samples.Length - firstSample) / frameSamples);
        int frameCount = Math.Min((int)((clampedEnd - clampedStart) / frameMs), availableFrames);
        if (frameCount < 4)
            return localStartMs;

        var frameRms = new float[frameCount];
        float peakRms = 0;
        for (int frame = 0; frame < frameCount; frame++)
        {
            int sampleOffset = (int)(firstSample + (long)frame * frameSamples);
            double sumSquares = 0;
            for (int index = 0; index < frameSamples; index++)
            {
                float sample = samples[sampleOffset + index];
                sumSquares += (double)sample * sample;
            }

            float rms = (float)Math.Sqrt(sumSquares / frameSamples);
            frameRms[frame] = rms;
            if (rms > peakRms)
                peakRms = rms;
        }

        if (peakRms < 0.003f)
            return localStartMs;

        var sortedRms = (float[])frameRms.Clone();
        Array.Sort(sortedRms);
        float noiseFloor = sortedRms[frameCount / 10];
        float threshold = Math.Clamp(Math.Max(noiseFloor * 3.5f, peakRms * 0.12f), 0.0015f, 0.025f);

        int speechFrame = -1;
        for (int frame = 0; frame < frameCount; frame++)
        {
            float current = frameRms[frame];
            if ((current >= threshold && frame + 1 < frameCount && frameRms[frame + 1] >= threshold) ||
                current >= threshold * 2.0f)
            {
                speechFrame = frame;
                break;
            }
        }

        if (speechFrame < 0)
            return localStartMs;

        long onset = Math.Max(clampedStart, clampedStart + speechFrame * (long)frameMs - 20L);
        return onset >= clampedStart + 40L && onset <= clampedEnd - 100L ? onset : localStartMs;
    }

    internal static RecognizedWord[] ExtractWords(long offsetMs, long segmentStartMs, long segmentEndMs,
        IReadOnlyList<(string? Text, long StartCentiseconds, long EndCentiseconds)> tokens,
        long rawSegmentStartMs = -1)
    {
        if (tokens.Count == 0 || segmentEndMs <= segmentStartMs)
            return [];

        long effectiveRawStart = rawSegmentStartMs >= 0 && rawSegmentStartMs < segmentStartMs
            ? rawSegmentStartMs
            : segmentStartMs;
        long firstRawStart = -1;
        if (effectiveRawStart < segmentStartMs && segmentEndMs > effectiveRawStart)
        {
            foreach (var (text, startCs, _) in tokens)
            {
                if (IsIgnoredToken(text))
                    continue;

                firstRawStart = Math.Clamp(offsetMs + startCs * 10L, effectiveRawStart, segmentEndMs);
                break;
            }
        }

        bool remap = firstRawStart >= 0 && firstRawStart < segmentStartMs && segmentEndMs > effectiveRawStart;
        double remapScale = remap ? (double)(segmentEndMs - segmentStartMs) / (segmentEndMs - effectiveRawStart) : 1.0;

        long Remap(long rawMs)
        {
            if (!remap)
                return Math.Clamp(rawMs, segmentStartMs, segmentEndMs);

            long mapped = segmentStartMs + (long)Math.Round((rawMs - effectiveRawStart) * remapScale);
            return Math.Clamp(mapped, segmentStartMs, segmentEndMs);
        }

        var buffer = new StringBuilder();
        var charTimings = new List<(long StartMs, long EndMs)>();
        foreach (var (text, startCs, endCs) in tokens)
        {
            if (IsIgnoredToken(text))
                continue;

            long rawStart = Math.Clamp(offsetMs + startCs * 10L, effectiveRawStart, segmentEndMs);
            long rawEnd = Math.Clamp(offsetMs + Math.Max(startCs, endCs) * 10L, rawStart, segmentEndMs);
            long tokenStart = Remap(rawStart);
            long tokenEnd = Math.Max(tokenStart, Remap(rawEnd));
            buffer.Append(text);
            for (int index = 0; index < text!.Length; index++)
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

        EnsurePositiveWordDurations(words, segmentStartMs, segmentEndMs);

        return words.ToArray();
    }

    internal static void EnsurePositiveWordDurations(List<RecognizedWord> words, long segmentStartMs, long segmentEndMs)
    {
        int index = 0;
        while (index < words.Count)
        {
            if (words[index].End > words[index].Start)
            {
                index++;
                continue;
            }

            int runStart = index;
            int runEnd = runStart;
            long t = words[runStart].Start;
            while (runEnd + 1 < words.Count &&
                   words[runEnd + 1].End <= words[runEnd + 1].Start &&
                   words[runEnd + 1].Start == t)
                runEnd++;

            long nextBound = runEnd + 1 < words.Count ? words[runEnd + 1].Start : segmentEndMs;
            if (nextBound > t)
            {
                DistributeSpan(words, runStart, runEnd, t, nextBound);
            }
            else if (runStart > 0 && words[runStart - 1].Start < t)
            {
                DistributeSpan(words, runStart - 1, runEnd, words[runStart - 1].Start, t);
            }
            else if (segmentStartMs < t)
            {
                DistributeSpan(words, runStart, runEnd, segmentStartMs, t);
            }

            index = runEnd + 1;
        }
    }

    private static void DistributeSpan(List<RecognizedWord> words, int firstIndex, int lastIndex, long spanStart, long spanEnd)
    {
        int count = lastIndex - firstIndex + 1;
        long duration = spanEnd - spanStart;
        if (count <= 0 || duration <= 0)
            return;

        for (int offset = 0; offset < count; offset++)
        {
            long partStart = spanStart + duration * offset / count;
            long partEnd = spanStart + duration * (offset + 1) / count;
            words[firstIndex + offset] = words[firstIndex + offset] with { Start = partStart, End = partEnd };
        }
    }

    private static bool IsIgnoredToken(string? text) =>
        string.IsNullOrEmpty(text) ||
        (text.StartsWith('[') && text.EndsWith(']')) ||
        (text.StartsWith("<|", StringComparison.Ordinal) && text.EndsWith("|>", StringComparison.Ordinal));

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
