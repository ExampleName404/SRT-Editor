namespace SrtEditor.Tests;

internal static class VoiceoverAutoSplitTests
{
    public static void Run()
    {
        PreferSentenceEndsWithoutBreakingAbbreviations();
        PreferUsefulClauseEnds();
        WrapLongSpeechAtSpaces();
        HonorPausesAndManualMarks();
        PreserveLineEndingsAndParagraphs();
    }

    private static void PreferSentenceEndsWithoutBreakingAbbreviations()
    {
        const string input = "Это г. Москва. «Получилось?» А.С. Пушкин написал это. Число 3.14 здесь.";
        Check.True(VoiceoverText.Split(VoiceoverAutoSplit.Mark(input), VoiceoverSplitMode.Boundaries)
            .SequenceEqual(["Это г. Москва.", "«Получилось?»", "А.С. Пушкин написал это.", "Число 3.14 здесь."]),
            "Sentence ends are preferred while abbreviations, initials and decimals stay together.");
        Check.True(VoiceoverAutoSplit.Mark(" \r\n---\r\n ") == " \r\n---\r\n ",
            "Empty text and standalone manual marks remain unchanged.");
        Check.True(VoiceoverText.Split(VoiceoverAutoSplit.Mark("«Привет!»Как дела?Нормально.Спасибо."),
                       VoiceoverSplitMode.Boundaries).SequenceEqual(["«Привет!»", "Как дела?", "Нормально.", "Спасибо."]),
            "Auto-mark recognizes sentence boundaries without spaces.");
    }

    private static void PreferUsefulClauseEnds()
    {
        const string input = "Честно говоря, я уже собирался уходить, когда в коридоре вдруг включился свет.";
        string marked = VoiceoverAutoSplit.Mark(input);
        Check.True(marked == "Честно говоря, я уже собирался уходить,\r\n---\r\nкогда в коридоре вдруг включился свет.",
            "A longer sentence breaks at its clause boundary while the short introduction stays attached.");
        Check.True(VoiceoverAutoSplit.Mark("Привет, меня зовут Маша.") == "Привет, меня зовут Маша.",
            "A comma alone is rarely enough reason to break a short subtitle.");
        Check.True(VoiceoverAutoSplit.Mark(marked) == marked, "Automatic boundaries are stable on repeated use.");
    }

    private static void WrapLongSpeechAtSpaces()
    {
        string input = string.Join(' ', Enumerable.Repeat("длинная фраза без знаков", 25));
        var marked = VoiceoverAutoSplit.Mark(input);
        string[] blocks = VoiceoverText.Split(marked, VoiceoverSplitMode.Boundaries);
        Check.True(blocks.Length > 3 && blocks.All(block => block.Length <= 80) && string.Join(' ', blocks) == input,
            "Long passages without punctuation split at spaces without changing a word.");
        Check.True(VoiceoverAutoSplit.Mark(marked) == marked, "Fallback cuts cannot cause extra cuts on rerun.");

        string singleWord = new('а', 82);
        Check.True(VoiceoverAutoSplit.Mark(singleWord) == singleWord, "An unbroken word remains intact.");
    }

    private static void HonorPausesAndManualMarks()
    {
        const string input = "Я пришёл домой   потом сел\n   ---   \nзагорелся свет дальше мы ждали";
        string marked = VoiceoverAutoSplit.Mark(input, new HashSet<int> { 3, 7 });
        Check.True(marked == "Я пришёл домой\n---\nпотом сел\n   ---   \nзагорелся свет\n---\nдальше мы ждали",
            "Pause offsets are one-based and accumulate across untouched manual boundaries.");
        Check.True(VoiceoverAutoSplit.Mark(marked, new HashSet<int> { 3, 7 }) == marked,
            "A pause already marked is never duplicated.");
        const string separatedPunctuation = "сначала записали фразу , затем продолжили";
        Check.True(VoiceoverAutoSplit.Mark(separatedPunctuation, new HashSet<int> { 3 }) ==
                   "сначала записали фразу ,\r\n---\r\nзатем продолжили",
            "A pause at the end of a phrase keeps detached closing punctuation on the left.");
    }

    private static void PreserveLineEndingsAndParagraphs()
    {
        const string input = "Старая строка\nеё продолжение\n\nНовый абзац. Дальше.";
        string marked = VoiceoverAutoSplit.Mark(input);
        Check.True(marked == "Старая строка\nеё продолжение\n---\nНовый абзац.\n---\nДальше.",
            "Unrelated breaks are retained and new markers follow the document newline convention.");
    }
}
