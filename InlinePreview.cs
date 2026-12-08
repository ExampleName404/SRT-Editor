using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SrtEditor;

internal static class InlinePreview
{
    private enum Mark { None, Changed, Removed, Moved }

    private sealed record DiffPalette(
        Brush ChangeBackground,
        Brush ChangeForeground,
        Brush RemovalBackground,
        Brush RemovalForeground,
        Brush MoveBackground,
        Brush MoveForeground);

    private static readonly Brush FallbackChangeBackground = MakeBrush(25, 62, 42);
    private static readonly Brush FallbackChangeForeground = MakeBrush(184, 246, 203);
    private static readonly Brush FallbackRemovalBackground = MakeBrush(82, 30, 34);
    private static readonly Brush FallbackRemovalForeground = MakeBrush(255, 182, 178);
    private static readonly Brush FallbackMoveBackground = MakeBrush(78, 52, 22);
    private static readonly Brush FallbackMoveForeground = MakeBrush(255, 212, 138);

    public static void Update(RichTextBox preview, IReadOnlyList<PreviewCue> rows) =>
        Update(preview, rows, forceRebuild: false);

    public static void Refresh(RichTextBox preview, IReadOnlyList<PreviewCue> rows) =>
        Update(preview, rows, forceRebuild: true);

    private static void Update(RichTextBox preview, IReadOnlyList<PreviewCue> rows, bool forceRebuild)
    {
        var palette = ResolvePalette();
        preview.BeginChange();
        try
        {
            var blocks = preview.Document.Blocks;
            if (forceRebuild)
                blocks.Clear();

            Block? existing = blocks.FirstBlock;
            foreach (var row in rows)
            {
                if (existing is null)
                {
                    blocks.Add(Render(row, palette));
                    continue;
                }

                var next = existing.NextBlock;
                if (!Equals(existing.Tag, row))
                {
                    blocks.InsertBefore(existing, Render(row, palette));
                    blocks.Remove(existing);
                }

                existing = next;
            }

            while (existing is not null)
            {
                var next = existing.NextBlock;
                blocks.Remove(existing);
                existing = next;
            }
        }
        finally
        {
            preview.EndChange();
        }
    }

    private static DiffPalette ResolvePalette() => new(
        FindBrush("DiffChangeBackground", FallbackChangeBackground),
        FindBrush("DiffChangeForeground", FallbackChangeForeground),
        FindBrush("DiffRemovalBackground", FallbackRemovalBackground),
        FindBrush("DiffRemovalForeground", FallbackRemovalForeground),
        FindBrush("DiffMoveBackground", FallbackMoveBackground),
        FindBrush("DiffMoveForeground", FallbackMoveForeground));

    private static Brush FindBrush(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private static Paragraph Render(PreviewCue row, DiffPalette palette)
    {
        var paragraph = new Paragraph { Tag = row, Margin = new Thickness(0) };
        if (row.Current is not { } current)
        {
            Append(paragraph, palette, SrtFile.RenderBlock(row.Previous!, row.PreviousNumber, "\r\n"),
                Mark.Removed, "Удалённый блок");
        }
        else if (row.Previous is not { } previous)
        {
            Append(paragraph, palette, SrtFile.RenderBlock(current, row.Number, "\r\n"), Mark.Changed, "Добавленный блок");
        }
        else if (row.Edited || row.Moved)
        {
            string number = row.Number.ToString(CultureInfo.InvariantCulture);
            Append(paragraph, palette, number + "\r\n", row.Moved ? Mark.Moved : Mark.None,
                row.Moved ? $"Предыдущий номер: {row.PreviousNumber}" : null);

            var before = SrtFile.Normalize(previous);
            var after = SrtFile.Normalize(current);
            AppendDiff(paragraph, palette, before.Start, after.Start);
            Append(paragraph, palette, " --> ");
            AppendDiff(paragraph, palette, before.End, after.End);
            AppendDiff(paragraph, palette, before.Settings, after.Settings);
            paragraph.Inlines.Add(new LineBreak());
            AppendDiff(paragraph, palette, before.Text, after.Text);
        }
        else
        {
            Append(paragraph, palette, SrtFile.RenderBlock(current, row.Number, "\r\n"));
        }

        paragraph.Inlines.Add(new LineBreak());
        return paragraph;
    }

    private static void AppendDiff(Paragraph paragraph, DiffPalette palette, string before, string after)
    {
        foreach (var change in InlineDiff.Compare(before, after))
        {
            if (change.Before is null)
            {
                Append(paragraph, palette, change.Text);
            }
            else if (change.Removed)
            {
                Append(paragraph, palette, change.Before, Mark.Removed, "Удалённый фрагмент", markLineBreaks: true);
            }
            else
            {
                string hint = change.Before.Length > 0
                    ? $"Было: {change.Before.Replace("\r\n", " ↵ ")}"
                    : "Добавленный фрагмент";
                Append(paragraph, palette, change.Text, Mark.Changed, hint, markLineBreaks: true);
            }
        }
    }

    private static void Append(Paragraph paragraph, DiffPalette palette, string text, Mark mark = Mark.None,
        string? hint = null, bool markLineBreaks = false)
    {
        var lines = text.Split("\r\n");
        for (int index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                if (markLineBreaks)
                    AddRun(paragraph, palette, "↵", mark, hint);
                if (!markLineBreaks || mark != Mark.Removed)
                    paragraph.Inlines.Add(new LineBreak());
            }

            if (lines[index].Length > 0)
                AddRun(paragraph, palette, lines[index], mark, hint);
        }
    }

    private static void AddRun(Paragraph paragraph, DiffPalette palette, string text, Mark mark, string? hint)
    {
        var run = new Run(text) { ToolTip = hint };
        switch (mark)
        {
            case Mark.Changed:
                run.Background = palette.ChangeBackground;
                run.Foreground = palette.ChangeForeground;
                break;
            case Mark.Removed:
                run.Background = palette.RemovalBackground;
                run.Foreground = palette.RemovalForeground;
                run.TextDecorations = TextDecorations.Strikethrough;
                break;
            case Mark.Moved:
                run.Background = palette.MoveBackground;
                run.Foreground = palette.MoveForeground;
                break;
        }

        paragraph.Inlines.Add(run);
    }

    private static Brush MakeBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
