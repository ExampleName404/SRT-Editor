using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace SrtEditor;

internal enum CueField { Start, End, Text }

internal abstract class ObservableModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    protected void Set<T>(ref T storage, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
            return;

        storage = value;
        Notify(property);
    }
}

internal sealed class CueRow(EditorViewModel editor, Cue data) : ObservableModel
{
    private int number;
    private CueIssue? issue;

    public Cue Data { get; private set; } = data;

    public int Number
    {
        get => number;
        set
        {
            if (number == value)
                return;

            Set(ref number, value);
            Notify(nameof(HasPrevious));
        }
    }

    public bool HasPrevious => Number > 1;

    public string Start
    {
        get => Data.Start;
        set => editor.Edit(this, CueField.Start, value);
    }

    public string End
    {
        get => Data.End;
        set => editor.Edit(this, CueField.End, value);
    }

    public string Text
    {
        get => Data.Text;
        set => editor.Edit(this, CueField.Text, value);
    }

    public string IssueText => issue?.Message ?? "";
    public bool HasError => issue?.IsError == true;
    public bool HasWarning => issue?.IsError == false;

    public void SetIssue(CueIssue? value)
    {
        if (issue == value)
            return;

        issue = value;
        Notify(nameof(IssueText));
        Notify(nameof(HasError));
        Notify(nameof(HasWarning));
    }

    public void Replace(Cue value)
    {
        var previous = Data;
        Data = value;
        if (previous.Start != value.Start)
            Notify(nameof(Start));
        if (previous.End != value.End)
            Notify(nameof(End));
        if (previous.Text != value.Text)
            Notify(nameof(Text));
    }
}

internal sealed class EditorViewModel(VersionStore versionStore) : ObservableModel
{
    internal const int MaxUndoSteps = 200;
    private sealed record Snapshot(Cue[] Cues, int Selection);

    private readonly LinkedList<Snapshot> undo = new();
    private Cue[] saved = [];
    private string? savedFingerprint;
    private SrtFormat format = SrtFormat.Default;
    private (CueRow Row, CueField Field)? editing;
    private Dictionary<int, string>? commandErrors;
    private CueRow? selected;
    private string? preview;
    private string status = "";
    private string validation = "";
    private bool isDirty;
    private bool showChanges = true;
    private bool splitTimeInput;
    private bool editRefreshPending;
    private FileVersion? comparisonVersion;
    private string diffSummary = "";
    private IReadOnlyList<PreviewCue> previewRows = [];
    private Snapshot? dragSnapshot;
    private bool dragChanged;
    private string? dragStatus;

    public event Action<IReadOnlyList<Cue>>? CuesChanged;
    public event Action? EditRefreshRequested;

    public ObservableCollection<CueRow> Rows { get; } = [];
    public IReadOnlyList<PreviewCue> PreviewRows => previewRows;
    public string? FilePath { get; private set; }
    public bool HasFile => FilePath is not null;
    public string FileName => FilePath is null ? "Новый файл" : Path.GetFileName(FilePath);
    public string WindowTitle => $"{FileName}{(IsDirty ? " *" : "")} — SRT Editor";
    public string FileLabel => IsDirty ? $"{FileName} *" : FileName;
    public string BlockCount => $"Блоков: {Rows.Count}";
    public bool IsEmpty => Rows.Count == 0;
    public bool HasMultipleCues => Rows.Count > 1;
    public bool HasSelection => Selected is not null;
    public bool CanUndo => undo.Count > 0;
    internal int UndoDepth => undo.Count;

    public CueRow? Selected
    {
        get => selected;
        set
        {
            if (selected == value)
                return;

            Set(ref selected, value);
            Notify(nameof(HasSelection));
        }
    }

    public string Preview => preview ??= SrtFile.Render(Capture(), format.NewLine);
    public string Status { get => status; set => Set(ref status, value); }
    public string Validation { get => validation; private set => Set(ref validation, value); }
    public string DiffSummary { get => diffSummary; private set => Set(ref diffSummary, value); }
    public string CachePath => versionStore.DirectoryPath;
    public bool HasOlderComparison => comparisonVersion is not null;
    public bool SplitTimeInput
    {
        get => splitTimeInput;
        set => Set(ref splitTimeInput, value);
    }

    public string ComparisonLabel => comparisonVersion is not null
        ? $"Версия от {comparisonVersion.RecordedAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}"
        : HasFile ? "Последняя сохранённая версия" : "Новый документ";

    public bool ShowChanges
    {
        get => showChanges;
        set
        {
            if (showChanges == value)
                return;

            FlushPendingEdits();
            Set(ref showChanges, value);
            if (!value)
                Notify(nameof(Preview));
            RefreshDiff(Capture());
        }
    }

    public bool IsDirty
    {
        get => isDirty;
        private set
        {
            if (isDirty == value)
                return;

            Set(ref isDirty, value);
            Notify(nameof(WindowTitle));
            Notify(nameof(FileLabel));
        }
    }

    public void New()
    {
        savedFingerprint = null;
        Load([], null, SrtFormat.Default, "Создан новый документ.");
    }

    internal void ApplyVoiceoverCues(Cue[] cues)
    {
        Remember();
        cues = CueComparison.ReuseIds(cues, Capture());
        Restore(cues, 0);
        Changed();
        int untimed = cues.Count(cue => cue.Start.Length == 0 || cue.End.Length == 0);
        Status = untimed > 0
            ? $"Создано блоков: {cues.Length}. Заполните тайминги в {untimed} из них."
            : $"Создано блоков: {cues.Length}. Проверьте текст и тайминги.";
    }

    public void Open(string path)
    {
        var document = SrtFile.Read(path);
        var cues = document.Cues;
        string message = "Файл открыт.";
        try
        {
            var latest = versionStore.ReadLatest(path);
            if (latest is not null)
                cues = CueComparison.ReuseIds(cues, latest.Cues);

            versionStore.Record(path, cues, latest);
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            message += " Не удалось обновить историю.";
        }

        savedFingerprint = document.Fingerprint;
        Load(cues, path, document.Format, message);
    }

    public bool PrepareToSave()
    {
        FlushPendingEdits();
        EndEdit();
        commandErrors = null;
        var cues = Capture();
        for (int index = 0; index < cues.Length; index++)
        {
            if (SrtFile.HasAmbiguousCueText(cues[index].Text))
                (commandErrors ??= [])[index] = "Уберите пустую строку перед номером и таймингом внутри текста.";
        }

        int firstError = Refresh(cues);
        if (firstError < 0)
            return true;

        Selected = Rows[firstError];
        Status = $"Исправьте поля перед сохранением. Первый блок с ошибкой — {firstError + 1}.";
        return false;
    }

    public void Save(string path)
    {
        bool changedPath = FilePath is null || !VersionStore.IsSameFile(FilePath, path);
        string? expectedFingerprint = changedPath ? null : savedFingerprint;
        if (expectedFingerprint is not null)
            SrtFile.EnsureUnchanged(path, expectedFingerprint);

        var cues = Capture();
        FileVersion? latest = null;
        bool historyFailed = false;

        try
        {
            latest = versionStore.ReadLatest(path);
            if (!changedPath)
                latest = versionStore.Record(path, saved, latest);
            else if (File.Exists(path))
            {
                var onDisk = SrtFile.Read(path).Cues;
                var reference = latest?.Cues ?? [];
                var original = CueComparison.ReuseIds(onDisk, reference);
                latest = versionStore.Record(path, original, latest);
            }
        }
        catch (Exception exception) when (IsCacheError(exception) ||
                                         exception is FormatException or System.Text.DecoderFallbackException)
        {
            historyFailed = true;
        }

        if (changedPath && latest is not null)
            cues = CueComparison.ReuseIds(cues, latest.Cues);

        string fingerprint = SrtFile.Write(path, cues, format, expectedFingerprint);
        try
        {
            versionStore.Record(path, cues, latest);
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            historyFailed = true;
        }

        if (changedPath)
        {
            Restore(cues, Selected is null ? -1 : Rows.IndexOf(Selected));
            comparisonVersion = null;
        }

        FilePath = path;
        savedFingerprint = fingerprint;
        saved = cues;
        NotifyFile();
        RefreshDiff(cues);
        IsDirty = false;
        Status = historyFailed ? "Файл сохранён. Не удалось полностью обновить историю." : "Файл сохранён.";
    }

    public IReadOnlyList<FileVersion> ReadVersions() =>
        FilePath is null ? [] : versionStore.Read(FilePath);

    public void UseComparisonVersion(FileVersion? version)
    {
        FlushPendingEdits();
        comparisonVersion = version;
        NotifyComparison();
        if (ShowChanges)
            RefreshDiff(Capture());
        else
            ShowChanges = true;
    }

    public void RestoreVersion(FileVersion version)
    {
        if (!Capture().SequenceEqual(version.Cues))
        {
            Remember();
            Restore(version.Cues, 0);
            Changed();
        }

        UseComparisonVersion(null);
        Status = "Версия восстановлена в редакторе. Сохраните файл, чтобы применить её.";
    }

    public void RestorePreviewCue(Guid id)
    {
        FlushPendingEdits();
        var change = PreviewRows.FirstOrDefault(row => row.Id == id);
        if (change is not { Changed: true })
            return;

        var cues = Capture().ToList();
        int position = change.Number - 1;
        if (change.Current is not null)
            cues.RemoveAt(position);

        if (change.Previous is not null)
        {
            if (change.Removed || change.Moved)
                position = CueComparison.RestorePosition(comparisonVersion?.Cues ?? saved, id, cues);

            cues.Insert(position, change.Previous);
        }

        Remember();
        Restore(cues.ToArray(), Math.Min(position, cues.Count - 1));
        Changed();
        Status = change.Added ? "Добавление блока отменено." : "Блок восстановлен из версии.";
    }

    public int ClearVersions()
    {
        int deleted = versionStore.Clear();
        if (HasOlderComparison)
            UseComparisonVersion(null);

        return deleted;
    }

    public static bool IsCacheError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;

    public CueRow Add()
    {
        Remember();
        int index = Selected is null ? Rows.Count : Rows.IndexOf(Selected) + 1;
        var row = new CueRow(this, new Cue());
        Rows.Insert(index, row);
        Selected = row;
        Changed();
        return row;
    }

    public void Delete()
    {
        if (Selected is null)
            return;

        Remember();
        int index = Rows.IndexOf(Selected);
        Rows.RemoveAt(index);
        Selected = Rows.Count == 0 ? null : Rows[Math.Min(index, Rows.Count - 1)];
        Changed();
    }

    public void Move(CueRow row, int insertionIndex)
    {
        int from = Rows.IndexOf(row);
        int to = insertionIndex > from ? insertionIndex - 1 : insertionIndex;
        if (from < 0 || from == to)
            return;

        Remember();
        Rows.Move(from, to);
        Selected = row;
        Changed();
    }

    public void Edit(CueRow row, CueField field, string value)
    {
        var previous = row.Data;
        var updated = field switch
        {
            CueField.Start => previous with { Start = value },
            CueField.End => previous with { End = value },
            _ => previous with { Text = value }
        };
        if (previous == updated)
            return;

        if (editing != (row, field))
        {
            Remember();
            editing = (row, field);
        }

        row.Replace(updated);
        preview = null;
        if (EditRefreshRequested is not { } request)
        {
            Changed();
            return;
        }

        IsDirty = true;
        Status = "";
        if (!editRefreshPending)
        {
            editRefreshPending = true;
            request();
        }
    }

    public void EndEdit() => editing = null;

    public void FlushPendingEdits()
    {
        if (editRefreshPending)
            Changed();
    }

    public void CopyPreviousEnd(CueRow row)
    {
        FlushPendingEdits();
        EndEdit();
        int index = Rows.IndexOf(row);
        if (index <= 0)
            return;

        Selected = row;
        if (!SubtitleTime.TryParse(Rows[index - 1].End, out long previousEnd))
        {
            Status = $"Укажите корректный конец блока {index}.";
            return;
        }

        string start = SubtitleTime.Format(previousEnd);
        if (row.Start != start)
        {
            Remember();
            row.Replace(row.Data with { Start = start });
            Changed();
        }

        Status = $"Начало блока {index + 1} взято из конца блока {index}.";
    }

    public bool MarkSelectedStart(long milliseconds)
    {
        FlushPendingEdits();
        EndEdit();
        if (Selected is null)
            return false;

        int index = Rows.IndexOf(Selected);
        if (index < 0)
            return false;

        string start = SubtitleTime.Format(Math.Max(0L, milliseconds));
        var current = Rows[index];
        if (current.Start != start)
        {
            Remember();
            current.Replace(current.Data with { Start = start });
            Changed();
        }

        if (index + 1 < Rows.Count)
        {
            Selected = Rows[index + 1];
            Status = $"Начало блока {index + 1} задано ({start}). Выбран блок {index + 2}.";
        }
        else
        {
            Status = $"Начало блока {index + 1} задано ({start}). Это последний блок.";
        }

        return true;
    }

    internal bool BeginTimeDrag(Guid cueId)
    {
        FlushPendingEdits();
        EndEdit();
        int index = FindIndexById(cueId);
        if (index < 0)
            return false;

        dragSnapshot = new Snapshot(Capture(), Selected is null ? -1 : Rows.IndexOf(Selected));
        dragChanged = false;
        dragStatus = null;
        Selected = Rows[index];
        return true;
    }

    internal bool UpdateTimeDrag(Guid cueId, bool isEnd, long milliseconds,
        Guid? neighborCueId = null, bool neighborIsEnd = false, long neighborMilliseconds = 0,
        bool neighborPushed = false, bool neighborSnapped = false)
    {
        if (dragSnapshot is null)
            return false;

        int index = FindIndexById(cueId);
        if (index < 0)
            return false;

        string formatted = SubtitleTime.Format(Math.Max(0L, milliseconds));
        var row = Rows[index];
        var updated = isEnd ? row.Data with { End = formatted } : row.Data with { Start = formatted };
        if (row.Data != updated)
        {
            row.Replace(updated);
            dragChanged = true;
            IsDirty = true;
        }

        int neighborIndex = -1;
        if (neighborCueId.HasValue)
        {
            neighborIndex = FindIndexById(neighborCueId.Value);
            if (neighborIndex >= 0)
            {
                string neighborFormatted = SubtitleTime.Format(Math.Max(0L, neighborMilliseconds));
                var neighborRow = Rows[neighborIndex];
                var neighborUpdated = neighborIsEnd
                    ? neighborRow.Data with { End = neighborFormatted }
                    : neighborRow.Data with { Start = neighborFormatted };
                if (neighborRow.Data != neighborUpdated)
                {
                    neighborRow.Replace(neighborUpdated);
                    dragChanged = true;
                    IsDirty = true;
                }
            }
        }

        string suffix = neighborPushed && neighborIndex >= 0
            ? neighborIsEnd
                ? $" (сдвинут конец блока {neighborIndex + 1})"
                : $" (сдвинуто начало блока {neighborIndex + 1})"
            : neighborSnapped && neighborIndex >= 0
                ? $" (примагничено к блоку {neighborIndex + 1})"
                : "";
        dragStatus = $"Блок {index + 1}: {(isEnd ? "конец" : "начало")} → {formatted}{suffix}";
        Status = dragStatus;
        return true;
    }

    internal void EndTimeDrag(bool commit)
    {
        if (dragSnapshot is not { } snapshot)
            return;

        bool changed = dragChanged;
        string? finalStatus = dragStatus;
        dragSnapshot = null;
        dragChanged = false;
        dragStatus = null;

        if (!commit)
        {
            Restore(snapshot.Cues, snapshot.Selection);
            Changed();
            Status = "Изменение тайминга отменено.";
            return;
        }

        bool actuallyChanged = !Capture().SequenceEqual(snapshot.Cues);
        if (actuallyChanged)
        {
            PushSnapshot(snapshot);
            Changed();
            if (finalStatus is not null)
                Status = finalStatus;
        }
        else if (changed)
        {
            Changed();
        }
    }

    private int FindIndexById(Guid cueId)
    {
        for (int index = 0; index < Rows.Count; index++)
        {
            if (Rows[index].Data.Id == cueId)
                return index;
        }
        return -1;
    }

    public void FillEnds()
    {
        FlushPendingEdits();
        EndEdit();
        if (Rows.Count <= 1)
            return;

        var current = Capture();
        var (updated, errors) = CueTiming.FillEnds(current);
        if (errors.Count > 0)
        {
            commandErrors = errors;
            int first = errors.Keys.Min();
            Selected = Rows[first];
            Refresh(current);
            Status = $"Проверьте выделенные блоки, начиная с {first + 1}, и повторите заполнение.";
            return;
        }

        if (!current.SequenceEqual(updated))
        {
            Remember();
            for (int index = 0; index < Rows.Count; index++)
                Rows[index].Replace(updated[index]);
        }

        Changed();
        Status = $"Концы заполнены для блоков с 1 по {Rows.Count - 1}.";
    }

    public void Undo()
    {
        EndEdit();
        if (undo.Last is not { Value: var snapshot })
            return;

        undo.RemoveLast();
        Restore(snapshot.Cues, snapshot.Selection);
        Changed();
        Status = "Действие отменено.";
        Notify(nameof(CanUndo));
    }

    private Cue[] Capture() => Rows.Select(row => row.Data).ToArray();

    private void Load(Cue[] cues, string? path, SrtFormat newFormat, string message)
    {
        EndEdit();
        undo.Clear();
        saved = cues;
        FilePath = path;
        comparisonVersion = null;
        format = newFormat;
        Restore(cues, 0);
        NotifyFile();
        Changed();
        Status = message;
        Notify(nameof(CanUndo));
    }

    private void Restore(Cue[] cues, int selection)
    {
        if (Rows.Count == cues.Length)
        {
            for (int index = 0; index < cues.Length; index++)
                Rows[index].Replace(cues[index]);
        }
        else
        {
            Rows.Clear();
            foreach (var cue in cues)
                Rows.Add(new CueRow(this, cue));
        }

        Selected = selection >= 0 && selection < Rows.Count ? Rows[selection] : null;
    }

    private void Remember()
    {
        EndEdit();
        PushSnapshot(new Snapshot(Capture(), Selected is null ? -1 : Rows.IndexOf(Selected)));
    }

    private void PushSnapshot(Snapshot snapshot)
    {
        undo.AddLast(snapshot);
        if (undo.Count > MaxUndoSteps)
            undo.RemoveFirst();
        Notify(nameof(CanUndo));
    }

    private void Changed()
    {
        editRefreshPending = false;
        commandErrors = null;
        Status = "";
        var cues = Capture();
        Refresh(cues);
        CuesChanged?.Invoke(cues);
    }

    private int Refresh(Cue[] cues)
    {
        var issues = CueTiming.Validate(cues);
        int firstError = -1;
        int errors = 0;
        int overlaps = 0;
        for (int index = 0; index < Rows.Count; index++)
        {
            var issue = issues[index];
            if (commandErrors?.TryGetValue(index, out string? message) == true)
                issue = new CueIssue(message, true);

            Rows[index].Number = index + 1;
            Rows[index].SetIssue(issue);
            if (issue?.IsError == true)
            {
                if (firstError < 0)
                    firstError = index;
                errors++;
            }
            if (issue?.IsError == false)
                overlaps++;
        }

        preview = null;
        if (!ShowChanges)
            Notify(nameof(Preview));
        IsDirty = !CueComparison.HasSameContent(cues, saved);
        RefreshDiff(cues);
        Validation = errors > 0
            ? $"Блоков с ошибками: {errors}"
            : overlaps > 0 ? $"Блоков с пересечениями: {overlaps}" : "";
        Notify(nameof(BlockCount));
        Notify(nameof(IsEmpty));
        Notify(nameof(HasMultipleCues));
        return firstError;
    }

    private void RefreshDiff(Cue[] cues)
    {
        PreviewCue[] rows = ShowChanges ? CueComparison.Compare(comparisonVersion?.Cues ?? saved, cues) : [];
        if (!previewRows.SequenceEqual(rows))
            Set(ref previewRows, rows, nameof(PreviewRows));
        int changed = rows.Count(row => row.Changed);
        DiffSummary = changed == 0 ? "Изменений нет" : $"Изменённых блоков: {changed}";
    }

    private void NotifyFile()
    {
        Notify(nameof(FilePath));
        Notify(nameof(FileName));
        Notify(nameof(HasFile));
        Notify(nameof(WindowTitle));
        Notify(nameof(FileLabel));
        NotifyComparison();
    }

    private void NotifyComparison()
    {
        Notify(nameof(HasOlderComparison));
        Notify(nameof(ComparisonLabel));
    }
}
