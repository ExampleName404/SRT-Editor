using System.Globalization;

namespace SrtEditor.Tests;

internal static class TranscriptionDraftTests
{
    public static void Run()
    {
        CheckDraftRanges();
        CheckBoundaryOverlap();
        CheckTextWrapping();
        CheckChunkOwnership();
        ExtractWordTimestampsFromWhisperTokens();
        TrimLeadingSilenceAndFixZeroLengthWords();
    }

    private static void CheckDraftRanges()
    {
        var draft = TranscriptionDraft.Create([
            Segment(1500.125, 2400, "こんにちは 👋"),
            Segment(30, 80, " \t\n "),
            Segment(-120, 129.5, "  Начало\t записи! "),
            Segment(900, 901, "Короткая реплика"),
            Segment(-300, -1, "До записи"),
            Segment(2000, 2100, "За концом записи"),
            Segment(1200, 1199, "Перепутанные границы"),
            Segment(1300, 1300, "Нулевая длительность")
        ], 2000);

        Check.True(draft.Length == 3, "The draft drops empty and out-of-range recognition segments.");
        Check.True(draft[0].Start == "00:00:00,000" && draft[0].End == "00:00:00,130" &&
                   draft[0].Text == "Начало записи!", "The first cue clamps to zero and preserves normalized speech.");
        Check.True(draft[1].Start == "00:00:00,900" && draft[1].End == "00:00:00,901",
            "The draft keeps short positive intervals.");
        Check.True(draft[2].Start == "00:00:01,500" && draft[2].End == "00:00:02,000" &&
                   draft[2].Text == "こんにちは 👋", "The last cue clamps to media duration and preserves Unicode.");
        Check.True(CueTiming.Validate(draft).All(issue => issue?.IsError != true),
            "Every generated cue is editable and has a valid SRT interval.");
        Check.True(TranscriptionDraft.Create([Segment(0, 100, "Текст")], 0).Length == 0,
            "An empty recording cannot contain a positive cue interval.");
    }

    private static void CheckBoundaryOverlap()
    {
        var draft = TranscriptionDraft.Create([
            Segment(100, 1000, "Да, понял"),
            Segment(140, 1030, "Да,  понял"),
            Segment(970, 1700, "Следующая фраза"),
            Segment(1750, 2050, "Да, понял"),
            Segment(1980, 2000, "Вложенная фраза"),
            Segment(2020, 3000, "Отдельная фраза")
        ], 3000);

        Check.True(draft.Length == 5 && draft.Count(cue => cue.Text == "Да, понял") == 2,
            "Only a near-coincident exact repeat is deduplicated.");
        Check.True(draft[0].End == draft[1].Start && draft[1].Start == "00:00:00,970",
            "A short tail overlap is trimmed without shifting the following cue.");
        Check.True(draft[2].End == "00:00:02,050" && draft[3].Text == "Вложенная фраза" &&
                   draft[4].Text == "Отдельная фраза", "Distinct nested and overlapping speech remains in the draft.");
    }

    private static void CheckTextWrapping()
    {
        string word = "сло́во👨‍👩‍👧‍👦";
        string speech = string.Join(' ', Enumerable.Repeat(word, 15));
        var draft = TranscriptionDraft.Create([
            Segment(0, 1200, speech),
            Segment(1200, 2500, "Число\n\n2026\n00:00:01,000 --> 00:00:02,000")
        ], 3000);

        var lines = draft[0].Text.Split("\r\n");
        Check.True(lines.Length > 1 && lines.All(line => new StringInfo(line).LengthInTextElements <= 42) &&
                   string.Join(' ', lines) == speech, "Word wrapping keeps grapheme clusters and uses readable lines.");
        Check.True(draft.Length == 2 && draft[0].End == "00:00:01,200" &&
                   !SrtFile.HasAmbiguousCueText(draft[1].Text), "Wrapping preserves timestamps and cannot create a phantom SRT block.");
    }

    private static void CheckChunkOwnership()
    {
        const int rate = TranscriptionAudio.SampleRate;
        var single = new TranscriptionAudioChunk(new float[10 * rate], 0, 0, 10 * rate);
        Check.True(single.IsLastChunk, "A single chunk with no trailing overlap is the last chunk.");
        Check.True(TranscriptionService.BelongsToChunk(single, TimeSpan.FromSeconds(9.5), TimeSpan.FromSeconds(10.8)),
            "The final chunk keeps a trailing utterance even when Whisper overshoots the end of the audio.");
        Check.True(!TranscriptionService.BelongsToChunk(single, TimeSpan.FromSeconds(10.0), TimeSpan.FromSeconds(10.5)),
            "A segment starting at or past the end of the recording is still excluded.");

        var first = new TranscriptionAudioChunk(new float[12 * rate], 0, 0, 10 * rate);
        Check.True(!first.IsLastChunk, "A chunk with trailing overlap is followed by another chunk.");
        Check.True(TranscriptionService.BelongsToChunk(first, TimeSpan.FromSeconds(9.0), TimeSpan.FromSeconds(10.4)),
            "An intermediate chunk claims segments whose midpoint falls before the cut.");
        Check.True(!TranscriptionService.BelongsToChunk(first, TimeSpan.FromSeconds(9.5), TimeSpan.FromSeconds(10.8)),
            "An intermediate chunk leaves segments past the cut to the following chunk.");

        var last = new TranscriptionAudioChunk(new float[5 * rate], 8 * rate, 10 * rate, 13 * rate);
        Check.True(last.IsLastChunk, "The final chunk starts with leading overlap and ends at the recording length.");
        Check.True(!TranscriptionService.BelongsToChunk(last, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5)),
            "The final chunk skips segments that belong to the previous chunk.");
        Check.True(TranscriptionService.BelongsToChunk(last, TimeSpan.FromSeconds(4.6), TimeSpan.FromSeconds(5.8)),
            "The final chunk keeps an overshooting final segment after a leading overlap.");
    }

    private static RecognizedSegment Segment(double start, double end, string text) =>
        new(TimeSpan.FromMilliseconds(start), TimeSpan.FromMilliseconds(end), text);

    private static void ExtractWordTimestampsFromWhisperTokens()
    {
        var extracted = TranscriptionService.ExtractWords(10_000, 10_000, 14_000, [
            ("[_BEG_]", 0, 0),
            (" В", 0, 7),
            (" общем", 37, 37),
            (",", 46, 52),
            (" в", 52, 59),
            ("при", 59, 74),
            ("вожусь", 74, 125),
            (" я", 125, 125),
            (".", 150, 160),
            ("[_TT_200]", 400, 400)
        ]);

        Check.True(extracted.Length == 4 &&
                   extracted[0] == new RecognizedWord("В", 10_000, 10_070) &&
                   extracted[1] == new RecognizedWord("общем", 10_370, 10_520) &&
                   extracted[2] == new RecognizedWord("впривожусь", 10_520, 11_250) &&
                   extracted[3] == new RecognizedWord("я", 11_250, 14_000),
            "ExtractWords skips special tokens, merges BPE subwords, and converts centiseconds with chunk offset.");

        var result = TranscriptionDraft.CreateWithWords([
            new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(1000), "Да, понял",
                [new("Да", 100, 400), new("понял", 450, 990)]),
            new(TimeSpan.FromMilliseconds(140), TimeSpan.FromMilliseconds(1030), "Да,  понял",
                [new("Да", 140, 410), new("понял", 460, 1010)]),
            new(TimeSpan.FromMilliseconds(970), TimeSpan.FromMilliseconds(1700), "Дальше",
                [new("Дальше", 970, 1700)])
        ], 2000);

        Check.True(result.Cues.Length == 2 && result.Words.Length == 3 &&
                   result.Words[1] == new RecognizedWord("понял", 450, 970) &&
                   result.Words[2] == new RecognizedWord("Дальше", 970, 1700),
            "CreateWithWords clamps word timings across deduplication and overlap trimming.");
    }

    private static void TrimLeadingSilenceAndFixZeroLengthWords()
    {
        const int rate = TranscriptionAudio.SampleRate;
        var withSilence = new float[(int)(5.5 * rate)];
        int silenceSamples = (int)(3.5 * rate);
        for (int index = silenceSamples; index < withSilence.Length; index++)
            withSilence[index] = 0.08f * MathF.Sin(2 * MathF.PI * 220f * index / rate);

        long detectedOnset = TranscriptionService.DetectLeadingSilenceMs(withSilence, 0, 5500);
        Check.True(detectedOnset is >= 3450 and <= 3520,
            "DetectLeadingSilenceMs finds speech onset after leading silence with pre-roll.");

        var continuous = new float[2 * rate];
        for (int index = 0; index < continuous.Length; index++)
            continuous[index] = 0.05f * MathF.Sin(2 * MathF.PI * 220f * index / rate);

        Check.True(TranscriptionService.DetectLeadingSilenceMs(continuous, 0, 2000) == 0,
            "DetectLeadingSilenceMs preserves start at 0 when audio starts immediately.");

        var remapped = TranscriptionService.ExtractWords(0, 3480, 5500, [
            ("[_BEG_]", 0, 0),
            (" Привет", 0, 40),
            (" мир", 50, 120),
            (".", 120, 130)
        ], rawSegmentStartMs: 0);
        Check.True(remapped.Length == 2 && remapped[0].Start == 3480 && remapped[0].End > remapped[0].Start &&
                   remapped[1].Start >= remapped[0].End && remapped[1].End <= 5500 && remapped[1].End > remapped[1].Start,
            "ExtractWords remaps zero-anchored tokens into the speech window monotonically.");

        var keptExplicit = TranscriptionService.ExtractWords(0, 3480, 5500, [
            (" Привет", 355, 410),
            (" мир", 420, 500)
        ], rawSegmentStartMs: 0);
        Check.True(keptExplicit.Length == 2 && keptExplicit[0].Start == 3550 && keptExplicit[0].End == 4100 &&
                   keptExplicit[1].Start == 4200 && keptExplicit[1].End == 5000,
            "ExtractWords preserves explicit token timestamps when Whisper already placed them after speech onset.");

        var pinnedTail = TranscriptionService.ExtractWords(30_000, 30_000, 30_600, [
            (" а", 20, 60),
            (" ты", 60, 60),
            (" еще", 60, 60)
        ]);
        Check.True(pinnedTail.Length == 3 && pinnedTail.All(word => word.End > word.Start) &&
                   pinnedTail[0].Start == 30_200 && pinnedTail[2].End == 30_600 &&
                   pinnedTail[0].End == pinnedTail[1].Start && pinnedTail[1].End == pinnedTail[2].Start,
            "ExtractWords distributes clustered zero-length words at the segment tail into positive durations.");

        var clamped = TranscriptionDraft.CreateWithWords([
            new(TimeSpan.FromMilliseconds(30_000), TimeSpan.FromMilliseconds(30_600), "а ты еще", [
                new("а", 30_200, 30_600),
                new("ты", 30_600, 30_600),
                new("еще", 30_600, 30_600)
            ])
        ], 31_000);
        Check.True(clamped.Words.Length == 3 && clamped.Words.All(word => word.End > word.Start) &&
                   clamped.Words[2].End == 30_600,
            "CreateWithWords guarantees positive duration even for trailing zero-length words.");
    }
}
