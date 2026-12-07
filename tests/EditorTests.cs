using System.IO;

namespace SrtEditor.Tests;

internal static class EditorTests
{
    public static void Run()
    {
        Check.True(SubtitleTime.TryParse(" 3,1 ", out long time) && time == 3100, "Shorthand seconds with comma.");
        Check.True(SubtitleTime.TryParse("3.12", out time) && time == 3120, "Shorthand seconds with two decimal places.");
        Check.True(SubtitleTime.TryParseClock("123:59:58.123", out time) && time == 446398123, "Clock with extended hours.");
        Check.True(SubtitleTime.TryParseClock(SubtitleTime.Format(long.MaxValue), out time) && time == long.MaxValue,
            "Maximum representable time round-trips.");
        foreach (string invalid in new[] { "", "00:60:00,000", "1:00:00,000", "1.0000", "1.", "-1", "１", "9223372036854775808" })
            Check.True(!SubtitleTime.TryParse(invalid, out _), $"Invalid time '{invalid}' was accepted.");

        var editor = new EditorViewModel(new VersionStore(Path.Combine(AppContext.BaseDirectory, "unused")));
        var row = editor.Add();
        var initialPreview = editor.PreviewRows;
        int scheduled = 0;
        int published = 0;
        editor.EditRefreshRequested += () => scheduled++;
        editor.CuesChanged += _ => published++;
        row.Text = "H";
        row.Text = "Hi";
        row.Start = "1.25";
        row.End = "2";
        Check.True(scheduled == 1 && published == 0 && ReferenceEquals(editor.PreviewRows, initialPreview),
            "A burst of edits should schedule one refresh.");
        Check.True(editor.Preview.Contains("Hi", StringComparison.Ordinal) && editor.IsDirty, "The latest draft is already available.");

        editor.FlushPendingEdits();
        Check.True(published == 1 && editor.PreviewRows[0].Current == row.Data && !row.HasError,
            "Refresh publishes the latest combined edit and validation.");
        editor.FlushPendingEdits();
        Check.True(published == 1, "A completed refresh is not repeated.");
        editor.EndEdit();
        row.End = "0";
        editor.Undo();
        editor.FlushPendingEdits();
        Check.True(published == 2 && !row.HasError && row.End == "2", "Undo consumes a pending refresh without a duplicate update.");

        ApplyingVoiceoverCuesIsUndoable();
        CommandsFlushPendingEditsAndReuseNormalizedIds();
        MarkSelectedStartAdvancesAndSupportsUndo();
        TimeDragCommitsSingleUndoAndSupportsCancel();
        UndoHistoryIsBounded();
    }

    private static void UndoHistoryIsBounded()
    {
        var editor = new EditorViewModel(new VersionStore(Path.Combine(AppContext.BaseDirectory, "unused")));
        int totalSteps = EditorViewModel.MaxUndoSteps + 10;
        for (int step = 0; step < totalSteps; step++)
            editor.Add();

        int undone = 0;
        while (editor.CanUndo)
        {
            editor.Undo();
            undone++;
        }

        Check.True(undone == EditorViewModel.MaxUndoSteps && editor.Rows.Count == 10,
            "Undo history drops only the oldest snapshots beyond MaxUndoSteps.");
    }

    private static void MarkSelectedStartAdvancesAndSupportsUndo()
    {
        var editor = new EditorViewModel(new VersionStore(Path.Combine(AppContext.BaseDirectory, "unused")));
        editor.EditRefreshRequested += () => { };
        Check.True(!editor.MarkSelectedStart(1000), "MarkSelectedStart returns false without a selection.");

        var first = editor.Add();
        var second = editor.Add();
        editor.Selected = first;
        first.Text = "Первая реплика";

        Check.True(editor.MarkSelectedStart(2500), "MarkSelectedStart updates the selected row.");
        Check.True(first.Start == "00:00:02,500" && first.End.Length == 0 && !first.HasWarning &&
                   editor.Selected == second && editor.Status.Contains("блок 2", StringComparison.Ordinal),
            "MarkSelectedStart flushes pending edits, formats Start, keeps End empty, and selects the next row.");

        Check.True(editor.MarkSelectedStart(6125), "MarkSelectedStart also updates the last row.");
        Check.True(second.Start == "00:00:06,125" && editor.Selected == second &&
                   editor.Status.Contains("последний блок", StringComparison.Ordinal),
            "Marking the last row keeps selection on it.");

        editor.Undo();
        Check.True(second.Start.Length == 0 && editor.Selected == second,
            "First undo restores the second row Start and selection.");
        editor.Undo();
        Check.True(first.Start.Length == 0 && editor.Selected == first,
            "Second undo restores the first row Start and selection.");
    }

    private static void TimeDragCommitsSingleUndoAndSupportsCancel()
    {
        var editor = new EditorViewModel(new VersionStore(Path.Combine(AppContext.BaseDirectory, "unused")));
        editor.EditRefreshRequested += () => { };
        var first = editor.Add();
        first.Start = "00:00:01,000";
        first.End = "00:00:04,000";
        var second = editor.Add();
        second.Start = "00:00:04,000";
        second.End = "00:00:08,000";
        editor.FlushPendingEdits();

        Check.True(!editor.BeginTimeDrag(Guid.NewGuid()), "BeginTimeDrag ignores unknown cue IDs.");
        Check.True(editor.BeginTimeDrag(first.Data.Id) && editor.Selected == first, "BeginTimeDrag selects the dragged cue.");
        Check.True(editor.UpdateTimeDrag(first.Data.Id, isEnd: true, 3500) &&
                   editor.UpdateTimeDrag(first.Data.Id, isEnd: true, 3200) &&
                   editor.UpdateTimeDrag(first.Data.Id, isEnd: true, 3000) &&
                   first.End == "00:00:03,000",
            "Repeated drag moves update the cue live before committing.");
        editor.EndTimeDrag(commit: true);
        Check.True(first.End == "00:00:03,000" && editor.CanUndo, "Committed drag keeps updated End.");

        editor.Undo();
        Check.True(first.End == "00:00:04,000", "Multiple drag frames collapse into a single Ctrl+Z Undo step.");

        Check.True(editor.BeginTimeDrag(second.Data.Id) && editor.UpdateTimeDrag(second.Data.Id, isEnd: false, 5000),
            "Dragging Start previews the updated start timestamp.");
        Check.True(second.Start == "00:00:05,000", "Start reflects the live drag position.");
        editor.EndTimeDrag(commit: false);
        Check.True(second.Start == "00:00:04,000", "Canceling drag restores the pre-drag cue timing.");

        Check.True(editor.BeginTimeDrag(first.Data.Id), "BeginTimeDrag starts coupled neighbor transaction.");
        Check.True(editor.UpdateTimeDrag(first.Data.Id, isEnd: true, 5000,
                second.Data.Id, neighborIsEnd: false, 5000, neighborPushed: true),
            "Coupled drag pushes the neighbor cue forward cleanly.");
        Check.True(first.End == "00:00:05,000" && second.Start == "00:00:05,000",
            "Both End and neighbor Start update synchronously.");
        editor.EndTimeDrag(commit: true);
        editor.Undo();
        Check.True(first.End == "00:00:04,000" && second.Start == "00:00:04,000",
            "One Ctrl+Z rolls back both the dragged cue and its pushed neighbor.");

        int undoBefore = editor.UndoDepth;
        Check.True(editor.BeginTimeDrag(first.Data.Id), "BeginTimeDrag tracks return-to-origin drags.");
        editor.UpdateTimeDrag(first.Data.Id, isEnd: true, 5000, second.Data.Id, neighborIsEnd: false, 5000, neighborPushed: true);
        editor.UpdateTimeDrag(first.Data.Id, isEnd: true, 4000, second.Data.Id, neighborIsEnd: false, 4000, neighborPushed: false);
        editor.EndTimeDrag(commit: true);
        Check.True(first.End == "00:00:04,000" && second.Start == "00:00:04,000" && editor.UndoDepth == undoBefore,
            "Returning to baseline restores both timings without pushing a no-op Undo step.");
    }

    private static void CommandsFlushPendingEditsAndReuseNormalizedIds()
    {
        var editor = new EditorViewModel(new VersionStore(Path.Combine(AppContext.BaseDirectory, "unused")));
        editor.EditRefreshRequested += () => { };
        editor.FillEnds();
        Check.True(editor.Status.Length == 0, "FillEnds is a no-op with fewer than two cues.");

        var first = editor.Add();
        first.Start = "5";
        first.End = "bad";
        var second = editor.Add();
        second.Start = "3";
        second.End = "6";

        editor.FillEnds();
        editor.FlushPendingEdits();
        Check.True(first.HasError && editor.Status.Contains("Проверьте выделенные блоки", StringComparison.Ordinal),
            "FillEnds flushes pending edits so its error highlights and status are not wiped.");

        first.End = "bad";
        editor.CopyPreviousEnd(second);
        editor.FlushPendingEdits();
        Check.True(editor.Status.Contains("конец блока 1", StringComparison.Ordinal),
            "CopyPreviousEnd flushes pending edits so its status message persists.");

        var reference = new Cue("00:00:05,000", "00:00:08,000", "Первая\r\nстрока");
        var editedText = CueComparison.ReuseIds([new Cue("5", "8", "Другой текст")], [reference]);
        Check.True(editedText[0].Id == reference.Id,
            "ReuseIds matches cues by normalized timing even when shorthand seconds are entered.");

        var editedTiming = CueComparison.ReuseIds([new Cue("6", "9", "Первая\nстрока")], [reference]);
        Check.True(editedTiming[0].Id == reference.Id,
            "ReuseIds matches cues by normalized text regardless of line-ending style.");
    }

    private static void ApplyingVoiceoverCuesIsUndoable()
    {
        var editor = new EditorViewModel(new VersionStore(Path.Combine(AppContext.BaseDirectory, "unused")));
        Cue[] cues = [new("00:00:01,250", "00:00:02,000", "Привет.")];
        editor.ApplyVoiceoverCues(cues);
        Check.True(editor.FilePath is null && editor.IsDirty && editor.CanUndo && CueComparison.SameContent(editor.Rows[0].Data, cues[0]) &&
                   editor.Preview.Contains(cues[0].Text, StringComparison.Ordinal),
            "Recognized cues appear in an unsaved draft ready to edit.");

        editor.Undo();
        Check.True(editor.Rows.Count == 0 && !editor.IsDirty,
            "One undo returns the transcription draft to an empty document.");
    }
}
