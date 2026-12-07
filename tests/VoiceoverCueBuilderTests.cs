namespace SrtEditor.Tests;

internal static class VoiceoverCueBuilderTests
{
    public static void Run()
    {
        SplitAndMergeTimedSpeech();
        LeaveUnsupportedTimingsEmpty();
        InterpolateSafely();
        FindRecognizedPauses();
        MatchPausesAfterEditing();
        FuzzyMatchesEditedBoundariesAndUsesRealWordTimings();
        KeepsTimingsWhenFirstOrLastWordEdited();
    }

    private static void SplitAndMergeTimedSpeech()
    {
        Cue[] recognition = [Timed(3000, 5000, "Уже наступило утро."), Timed(6000, 9000, "Скоро откроется этот магазин.")];
        var split = VoiceoverCueBuilder.Create(recognition, ["Уже", "наступило утро!", "Скоро откроется этот магазин."]);
        Check.True(IsRange(split[0], 3000, 3666) && IsRange(split[1], 3666, 5000) && IsRange(split[2], 6000, 9000),
            "Split cues interpolate inside a recognized span and preserve the following pause.");
        Check.True(split[1].Text == "наступило утро!", "The draft keeps the author's punctuation.");

        var merged = VoiceoverCueBuilder.Create(recognition, ["Уже наступило утро.\r\nСкоро откроется наш магазин!"]);
        Check.True(IsRange(merged[0], 3000, 9000) && merged[0].Text.Contains("\r\n", StringComparison.Ordinal),
            "Merged speech keeps both recognized boundaries after an internal edit and preserves line breaks.");
    }

    private static void LeaveUnsupportedTimingsEmpty()
    {
        Cue[] recognition = [Timed(100, 1500, "Начало записи"), Timed(2000, 3000, "Вторая реплика"),
            Timed(4000, 5000, "Конец истории")];
        var reordered = VoiceoverCueBuilder.Create(recognition, ["Начало записи", "Добавленный комментарий", "Конец истории", "Вторая реплика"]);
        Check.True(IsRange(reordered[0], 100, 1500) && IsRange(reordered[2], 4000, 5000) &&
            IsUntimed(reordered[1]) && IsUntimed(reordered[3]), "Added text and cues moved backward remain available for manual timing.");

        var pasted = VoiceoverCueBuilder.Create([], ["Текст без аудио", "Число: 2026"]);
        Check.True(pasted.All(IsUntimed) && pasted[1].Text == "Число: 2026", "Pasted voiceover text has editable empty timings.");

        var editedEdge = VoiceoverCueBuilder.Create(recognition, ["Вступление записи", "Вторая реплика", "Конец истории новый"]);
        Check.True(IsUntimed(editedEdge[0]) && IsRange(editedEdge[1], 2000, 3000) && IsUntimed(editedEdge[2]),
            "Unrecognized first and last words do not get fabricated boundaries.");

        var ambiguous = VoiceoverCueBuilder.Create([Timed(0, 1000, "Сначала начнём"), Timed(1500, 2000, "Да"), Timed(2200, 3000, "Да")], ["Да"]);
        Check.True(IsUntimed(ambiguous[0]), "Repeated speech after a skipped span does not get an arbitrary match.");
    }

    private static void InterpolateSafely()
    {
        var shortCues = VoiceoverCueBuilder.Create([Timed(100, 101, "начало конец")], ["начало", "конец"]);
        Check.True(IsUntimed(shortCues[0]) && IsRange(shortCues[1], 100, 101), "Intervals shorter than one millisecond stay empty.");

        var largeCues = VoiceoverCueBuilder.Create([Timed(0, long.MaxValue, "а б в")], ["А", "б", "В"]);
        Check.True(largeCues[0].Start == "00:00:00,000" && largeCues[0].End == largeCues[1].Start &&
            largeCues[1].End == largeCues[2].Start && largeCues[2].End == SubtitleTime.Format(long.MaxValue),
            "Word boundary interpolation does not overflow for long intervals.");

        var normalized = VoiceoverCueBuilder.Create([Timed(0, 1000, "Йод 2026")], ["йод, 2026!"]);
        Check.True(IsRange(normalized[0], 0, 1000), "Canonical Unicode, casing and punctuation do not prevent timing matches.");
    }

    private static void FindRecognizedPauses()
    {
        Cue[] recognition = [Timed(0, 1000, "Уже наступило утро"), Timed(1450, 2400, "Скоро будет обед"),
            Timed(2849, 3500, "Готовят на кухне"), Timed(3400, 4200, "У нас"), new(Text: "Нет времени")];
        var boundaries = VoiceoverCueBuilder.FindPauseBoundaries(recognition,
            "Уже наступило утро!\r\n---\r\nскоро будет обед, готовят на кухне у нас. Нет времени.");
        Check.True(boundaries.SetEquals([3]), "Only real gaps of at least 450 ms get marks; case, punctuation and existing separators do not move them.");
        Check.True(VoiceoverCueBuilder.FindPauseBoundaries([], "Обычный текст.").Count == 0,
            "Pasted text without speech timings has no audio pauses.");
    }

    private static void MatchPausesAfterEditing()
    {
        Cue[] recognition = [Timed(0, 1000, "Вот начало одной истории"), Timed(2000, 3000, "А вот её продолжение"),
            Timed(3600, 4200, "Здесь начинается совсем другой разговор")];
        var shifted = VoiceoverCueBuilder.FindPauseBoundaries(recognition,
            "На самом деле вот начало одной истории, а вот её продолжение. Здесь начинается совсем другой разговор.");
        Check.True(shifted.SetEquals([7, 11]), "An edit away from the pauses shifts the pause positions without losing them.");

        var edited = VoiceoverCueBuilder.FindPauseBoundaries(recognition,
            "Вот начало другой истории, а вот её продолжение. Здесь начинается совсем другой разговор.");
        Check.True(edited.SetEquals([8]), "An edit next to one pause leaves the independently matched pause in place.");

        var moved = VoiceoverCueBuilder.FindPauseBoundaries(recognition,
            "Здесь начинается совсем другой разговор. Вот начало одной истории, а вот её продолжение.");
        Check.True(moved.Count == 0, "A matching phrase moved across the recording does not carry its old pause.");

        Cue[] repeated = [Timed(0, 1000, "Ну да"), Timed(2000, 3000, "ну да"), Timed(4000, 5000, "ну да")];
        Check.True(VoiceoverCueBuilder.FindPauseBoundaries(repeated, "Эм, ну да, ну да.").Count == 0,
            "An edited repetition does not acquire a pause from an ambiguous occurrence.");
    }

    private static void FuzzyMatchesEditedBoundariesAndUsesRealWordTimings()
    {
        Cue[] recognition =
        [
            Timed(0, 4500, "В общем впривожусь нужно поправить то что куда бы я не навелся"),
            Timed(5000, 7200, "программы сохраняют этот текст")
        ];
        RecognizedWord[] words =
        [
            new("В", 100, 220),
            new("общем", 230, 520),
            new("впривожусь", 540, 1300),
            new("нужно", 1400, 1750),
            new("поправить", 1800, 2200),
            new("то", 2210, 2320),
            new("что", 2850, 3000), // 530ms real spoken pause inside segment 1
            new("куда", 3020, 3300),
            new("бы", 3310, 3420),
            new("я", 3430, 3510),
            new("не", 3520, 3650),
            new("навелся", 3660, 4300),
            new("программы", 5100, 5600),
            new("сохраняют", 5650, 6200),
            new("этот", 6250, 6500),
            new("текст", 6550, 7100)
        ];

        string[] groups =
        [
            "В общем!",
            "в приложухе нужно поправил",
            "То, что куда бы я не навёлся,",
            "Вставленная реплика.",
            "программа сохранит этот текста"
        ];
        var aligned = VoiceoverCueBuilder.Create(recognition, groups, words);

        Check.True(IsRange(aligned[0], 100, 520),
            "First group uses exact real Whisper word start/end instead of uniform division.");
        Check.True(IsRange(aligned[1], 540, 2200),
            "Split compound word 'в приложухе' and edited ending 'поправил' lock onto exact Whisper tokens.");
        Check.True(IsRange(aligned[2], 2210, 4300),
            "Ё/Е differences at boundaries ('навёлся') align without losing start/end timings.");
        Check.True(IsUntimed(aligned[3]),
            "Newly invented commentary not present in speech stays untimed.");
        Check.True(IsRange(aligned[4], 5100, 7100),
            "Lookahead recovers real timings after inserted text even when outer word endings changed.");

        var pauses = VoiceoverCueBuilder.FindPauseBoundaries(recognition,
            "В общем, впривожусь, нужно поправить то, что куда бы я не навелся.", words);
        Check.True(pauses.SetEquals([6]),
            "Auto-mark detects a real >=450ms word pause inside a single continuous Whisper segment.");
    }

    private static void KeepsTimingsWhenFirstOrLastWordEdited()
    {
        RecognizedWord[] firstEditedWords =
        [
            new("Собственно", 450, 900),
            new("нужно", 920, 1200),
            new("сделать", 1220, 1600),
            new("так", 1620, 1900),
            new("дели", 2100, 2300),
            new("так", 2320, 2500),
            new("тоже", 2520, 2800),
            new("есть", 2820, 3100),
            new("визуальный", 3120, 3600)
        ];
        var editedFirst = VoiceoverCueBuilder.Create([], [
            "Впрочем нужно сделать так",
            "редактор тоже есть визуальный"
        ], firstEditedWords);
        Check.True(IsRange(editedFirst[0], 450, 1900) && IsRange(editedFirst[1], 2100, 3600),
            "Replacing the first word (1->1 or 2->1) still preserves the real start and end timings.");

        RecognizedWord[] tailWords =
        [
            new("Это", 400, 700),
            new("нужно", 720, 1000),
            new("проверить", 1020, 1400),
            new("прямо", 1420, 1750),
            new("Дальше", 2100, 2500),
            new("идёт", 2520, 2800),
            new("текст", 2820, 3200)
        ];
        var editedLast = VoiceoverCueBuilder.Create([], [
            "Это нужно проверить сейчас",
            "Дальше идёт текст"
        ], tailWords);
        Check.True(IsRange(editedLast[0], 400, 1750) && IsRange(editedLast[1], 2100, 3200),
            "Replacing the last word keeps the spoken end timing without stealing from the next block.");

        var extraAppended = VoiceoverCueBuilder.Create([], [
            "Это нужно прямо",
            "Дальше идёт текст"
        ], [
            new("Это", 400, 700),
            new("нужно", 720, 1000),
            new("Дальше", 2100, 2500),
            new("идёт", 2520, 2800),
            new("текст", 2820, 3200)
        ]);
        Check.True(IsUntimed(extraAppended[0]) && IsRange(extraAppended[1], 2100, 3200),
            "An extra appended word when the next spoken word starts the following block does not steal that word.");

        var afterInsert = VoiceoverCueBuilder.Create([], [
            "Вставленный комментарий.",
            "Давайте проверять прямо сейчас",
            "Дальше идёт текст"
        ], [
            new("Можно", 500, 800),
            new("проверить", 820, 1200),
            new("прямо", 1220, 1500),
            new("сейчас", 1520, 1900),
            new("Дальше", 2200, 2500),
            new("идёт", 2520, 2800),
            new("текст", 2820, 3200)
        ]);
        Check.True(IsUntimed(afterInsert[0]) && IsRange(afterInsert[1], 500, 1900) && IsRange(afterInsert[2], 2200, 3200),
            "Lookahead recovers start timing after inserted commentary even when the block's first word was edited.");
    }

    private static Cue Timed(long start, long end, string text) => new(SubtitleTime.Format(start), SubtitleTime.Format(end), text);

    private static bool IsRange(Cue cue, long start, long end) =>
        cue.Start == SubtitleTime.Format(start) && cue.End == SubtitleTime.Format(end);

    private static bool IsUntimed(Cue cue) => cue.Start.Length == 0 && cue.End.Length == 0;
}
