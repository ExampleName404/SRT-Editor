using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace SrtEditor;

public partial class AudioPanel : UserControl
{
    private const double SnapApproachPixels = 9.0;
    private const double SnapBreakawayPixels = 14.0;
    private const double SnapRearmPixels = 12.0;
    private const long MaxOffsetMilliseconds = 359_999_999L;

    private static readonly HashSet<string> SupportedAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".ogg", ".oga", ".opus", ".m4a", ".aac", ".flac", ".wma"
    };

    private readonly record struct DragNeighbor(Guid CueId, WaveformMarkerEdge Edge, long OriginalMs);
    private readonly record struct MarkerDragState(
        WaveformMarkerHit Hit,
        double MinMs,
        double MaxMs,
        DragNeighbor? Neighbor,
        double OriginX,
        bool HasMoved,
        bool StartedAtNeighbor,
        bool DetentBroken);

    private readonly AudioPlayback playback = new();
    private readonly DispatcherTimer volumeSaveTimer;
    private WaveformViewport viewport = WaveformViewport.Full;
    private (double PointerX, WaveformViewport Viewport)? waveformPan;
    private MarkerDragState? markerDrag;
    private Cue[] currentCues = [];
    private long offsetMilliseconds;
    private string lastValidOffsetText = "";
    private bool updatingOffsetInput;
    private bool suppressVolumeSave;
    private string? positionErrorMessage;
    private string? offsetErrorMessage;
    private double previousProgress;
    private bool updatingPositionSlider;
    private Guid? selectedCueId;
    private bool magneticSnapEnabled;

    internal event Action? OpenAudioRequested;
    internal event Action<string>? AudioFileDropped;
    internal event Action? AudioClosedByUser;
    internal event Action? LayoutChanged;
    internal event Action? VolumeChangedByUser;
    internal event Action<string>? TranscriptionRequested;
    internal event Func<Guid, bool>? MarkerDragStarted;
    internal event Action<Guid, WaveformMarkerEdge, long, Guid?, WaveformMarkerEdge, long, bool, bool>? MarkerDragMoved;
    internal event Action<bool>? MarkerDragFinished;

    public AudioPanel()
    {
        InitializeComponent();
        volumeSaveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        volumeSaveTimer.Tick += (_, _) => FlushPendingPreferences();
        PositionInput.TextChanged += (_, _) => ClearPositionError();
        playback.PropertyChanged += Playback_PropertyChanged;
        DataContext = playback;
        WaveDisplay.SetDuration(0);
        IsMagneticSnapEnabled = EditorPreferences.ReadMagneticSnap();
        ApplyAudioVolumeFromPreferences();
        ApplyWaveColumnRatio(EditorPreferences.ReadMainLayout().AudioWaveRatio);
        UpdateZoomControls();
    }

    internal bool IsMagneticSnapEnabled
    {
        get => magneticSnapEnabled;
        set
        {
            magneticSnapEnabled = value;
            if (MagneticSnapButton.IsChecked != value)
                MagneticSnapButton.IsChecked = value;
        }
    }

    internal string? CurrentFilePath => playback.FilePath;

    internal double Volume
    {
        get => playback.Volume;
        set => playback.Volume = Math.Clamp(value, 0.0, 1.0);
    }

    internal double GetWaveColumnRatio()
    {
        double left = WaveformColumn.ActualWidth;
        double right = CaptionColumn.ActualWidth;
        if (left > 0 && right > 0)
            return Math.Clamp(left / (left + right), EditorPreferences.MinAudioWaveRatio, EditorPreferences.MaxAudioWaveRatio);

        if (WaveformColumn.Width.IsStar && CaptionColumn.Width.IsStar &&
            WaveformColumn.Width.Value > 0 && CaptionColumn.Width.Value > 0)
        {
            double total = WaveformColumn.Width.Value + CaptionColumn.Width.Value;
            return Math.Clamp(WaveformColumn.Width.Value / total, EditorPreferences.MinAudioWaveRatio, EditorPreferences.MaxAudioWaveRatio);
        }

        return EditorPreferences.DefaultAudioWaveRatio;
    }

    internal void ApplyWaveColumnRatio(double? ratio)
    {
        if (ratio is { } value && double.IsFinite(value))
        {
            double clamped = Math.Clamp(value, EditorPreferences.MinAudioWaveRatio, EditorPreferences.MaxAudioWaveRatio);
            WaveformColumn.Width = new GridLength(clamped, GridUnitType.Star);
            CaptionColumn.Width = new GridLength(1.0 - clamped, GridUnitType.Star);
        }
        else
        {
            WaveformColumn.Width = new GridLength(1.45, GridUnitType.Star);
            CaptionColumn.Width = new GridLength(0.85, GridUnitType.Star);
        }
    }

    internal void FlushPendingPreferences()
    {
        if (!volumeSaveTimer.IsEnabled)
            return;

        volumeSaveTimer.Stop();
        EditorPreferences.SaveAudioVolume(playback.Volume);
    }

    internal void RefreshPreferences()
    {
        IsMagneticSnapEnabled = EditorPreferences.ReadMagneticSnap();
        ApplyAudioVolumeFromPreferences();
        ApplyWaveColumnRatio(EditorPreferences.ReadMainLayout().AudioWaveRatio);
    }

    internal void RefreshTheme() => WaveDisplay.RefreshTheme();

    private void ApplyAudioVolumeFromPreferences()
    {
        volumeSaveTimer.Stop();
        suppressVolumeSave = true;
        try
        {
            playback.Volume = EditorPreferences.ReadAudioVolume();
        }
        finally
        {
            suppressVolumeSave = false;
        }
    }

    internal bool CanTogglePlayback => playback.IsReady;
    internal long OffsetMilliseconds => offsetMilliseconds;
    internal long CapturePositionMilliseconds() => playback.CapturePositionMilliseconds();
    internal long CaptureSubtitlePositionMilliseconds() =>
        Math.Max(0L, playback.CapturePositionMilliseconds() - offsetMilliseconds);

    internal void SetSubtitleOffset(long milliseconds)
    {
        long clamped = Math.Clamp(milliseconds, -MaxOffsetMilliseconds, MaxOffsetMilliseconds);
        string formatted = clamped == 0
            ? ""
            : FormattableString.Invariant($"{clamped / 1000.0:0.###}");

        updatingOffsetInput = true;
        try
        {
            OffsetInput.Text = formatted;
        }
        finally
        {
            updatingOffsetInput = false;
        }

        lastValidOffsetText = formatted;
        ClearOffsetError();
        UpdateResetOffsetButton();
        ApplySubtitleOffset(clamped);
    }

    internal static bool TryParseOffsetMilliseconds(string? input, out long milliseconds)
    {
        milliseconds = 0;
        if (string.IsNullOrWhiteSpace(input))
            return true;

        var span = input.AsSpan().Trim();
        int sign = 1;
        if (span[0] is '+' or '-' or '−')
        {
            if (span[0] is '-' or '−')
                sign = -1;
            span = span[1..];
            if (span.IsEmpty || char.IsWhiteSpace(span[0]))
                return false;
        }

        if (!SubtitleTime.TryParse(span.ToString(), out long magnitude) || magnitude > MaxOffsetMilliseconds)
            return false;

        milliseconds = sign < 0 ? -magnitude : magnitude;
        return true;
    }

    internal void SetSelectedCue(Guid? cueId)
    {
        selectedCueId = cueId;
        WaveDisplay.SetSelectedMarker(cueId);
    }

    internal void Open(string path, IEnumerable<Cue> cues)
    {
        CompleteMarkerDrag(commit: false);
        EndPositionEdit();
        EndWaveformPan();
        WaveDisplay.SetHoveredHandle(null);
        WaveDisplay.SetSnapGuideMs(null);
        SetViewport(WaveformViewport.Full);
        currentCues = cues.ToArray();
        WaveDisplay.SetMarkers(BuildMarkers(currentCues, offsetMilliseconds));
        WaveDisplay.SetSelectedMarker(selectedCueId);
        WaveDisplay.SetDuration(0);
        playback.SetSubtitleOffset(offsetMilliseconds);
        playback.Open(path, currentCues);
    }

    internal void UpdateCues(IEnumerable<Cue> cues)
    {
        currentCues = cues.ToArray();
        WaveDisplay.SetMarkers(BuildMarkers(currentCues, offsetMilliseconds));
        playback.ReplaceCues(currentCues);
    }

    internal void Close()
    {
        volumeSaveTimer.Stop();
        CompleteMarkerDrag(commit: false);
        EndPositionEdit();
        EndWaveformPan();
        WaveDisplay.SetHoveredHandle(null);
        WaveDisplay.SetSnapGuideMs(null);
        SetViewport(WaveformViewport.Full);
        WaveDisplay.SetDuration(0);
        playback.Close();
    }

    private static WaveformCueMarker[] BuildMarkers(IEnumerable<Cue> cues, long offsetMs)
    {
        var result = new List<WaveformCueMarker>();
        int number = 0;
        foreach (var cue in cues)
        {
            number++;
            if (!SubtitleTime.TryParse(cue.Start, out long startMs))
                continue;

            double projectedStart = startMs + offsetMs;
            double? projectedEnd = SubtitleTime.TryParse(cue.End, out long end) && end > startMs
                ? end + offsetMs
                : null;
            result.Add(new WaveformCueMarker(cue.Id, number, projectedStart, projectedEnd));
        }

        return result.ToArray();
    }

    internal void TogglePlaybackFromKeyboard() => TogglePlay(rewindOnPause: true);

    private void OpenAudio_Click(object sender, RoutedEventArgs e) => OpenAudioRequested?.Invoke();

    internal static string? FindDroppedAudioPath(IEnumerable<string>? paths)
    {
        if (paths is null)
            return null;

        foreach (string path in paths)
        {
            if (SupportedAudioExtensions.Contains(Path.GetExtension(path)) && File.Exists(path))
                return path;
        }

        return null;
    }

    private void AudioPanel_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        string? path = FindDroppedAudioPath(e.Data.GetData(DataFormats.FileDrop) as string[]);
        e.Effects = path is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void AudioPanel_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        string? path = FindDroppedAudioPath(e.Data.GetData(DataFormats.FileDrop) as string[]);
        e.Handled = true;
        if (path is not null)
            AudioFileDropped?.Invoke(path);
    }

    private void Transcribe_Click(object sender, RoutedEventArgs e)
    {
        if (playback.IsReady && playback.FilePath is { } audioPath)
            TranscriptionRequested?.Invoke(audioPath);
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay(rewindOnPause: false);

    private void MagneticSnap_Click(object sender, RoutedEventArgs e)
    {
        magneticSnapEnabled = MagneticSnapButton.IsChecked == true;
        EditorPreferences.SaveMagneticSnap(magneticSnapEnabled);
    }
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        playback.Stop();
        RevealPlayhead();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingPreferences();
        Close();
        AudioClosedByUser?.Invoke();
    }

    private void AudioColumnsSplitter_DragCompleted(object sender, DragCompletedEventArgs e) =>
        LayoutChanged?.Invoke();

    private void TogglePlay(bool rewindOnPause)
    {
        playback.TogglePlay(rewindOnPause);
        RevealPlayhead();
    }

    private void Playback_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AudioPlayback.Volume):
                if (!suppressVolumeSave)
                {
                    volumeSaveTimer.Stop();
                    volumeSaveTimer.Start();
                    VolumeChangedByUser?.Invoke();
                }
                break;
            case nameof(AudioPlayback.Caption):
                CaptionScroll.ScrollToTop();
                if (IsLoaded && IsVisible && playback.Caption.Length > 0)
                    LiquidGlassWindow.AnimateReveal(CaptionText, offsetY: 5, durationMs: 140, startOpacity: 0.15);
                break;
            case nameof(AudioPlayback.Position):
                // Let the user inspect another part of the recording while audio plays.
                if (!playback.IsPlaying || viewport.Contains(previousProgress))
                    RevealPlayhead();
                previousProgress = playback.Progress;
                UpdatePositionSlider();
                break;
            case nameof(AudioPlayback.TimelineLength):
                UpdatePositionSlider(updateRange: true);
                WaveDisplay.SetDuration(playback.CanSeek ? playback.TimelineLength : 0);
                break;
            case nameof(AudioPlayback.CanSeek):
            case nameof(AudioPlayback.Waveform):
                WaveDisplay.SetDuration(playback.CanSeek ? playback.TimelineLength : 0);
                UpdateZoomControls();
                break;
        }
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(2, ZoomAnchor());
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(0.5, ZoomAnchor());
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetViewport(WaveformViewport.Full);

    private double ZoomAnchor() => viewport.Contains(playback.Progress) ? viewport.ToView(playback.Progress) : 0.5;

    private void Zoom(double factor, double anchor)
    {
        if (playback.CanSeek && playback.Waveform is not null)
            SetViewport(viewport.Zoom(factor, anchor));
    }

    private void Waveform_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!playback.CanSeek || playback.Waveform is null || WaveDisplay.ActualWidth <= 0 ||
            waveformPan is not null || markerDrag is not null || e.LeftButton == MouseButtonState.Pressed)
            return;

        double steps = e.Delta / 120.0;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            SetViewport(viewport.PanTo(viewport.Start - steps * viewport.Length / 3));
        else
            Zoom(Math.Pow(2, steps), e.GetPosition(WaveDisplay).X / WaveDisplay.ActualWidth);

        e.Handled = true;
    }

    private void WaveformScroll_Scroll(object sender, ScrollEventArgs e) => SetViewport(viewport.PanTo(e.NewValue));

    private void RevealPlayhead()
    {
        if (waveformPan is null && !viewport.Contains(playback.Progress))
            SetViewport(viewport.PanTo(playback.Progress - viewport.Length / 2));
    }

    private void SetViewport(WaveformViewport value)
    {
        if (viewport == value)
            return;

        viewport = value;
        WaveDisplay.SetViewport(viewport);
        WaveformScroll.Maximum = viewport.MaximumStart;
        WaveformScroll.ViewportSize = viewport.Length;
        WaveformScroll.SmallChange = viewport.Length / 8;
        WaveformScroll.LargeChange = viewport.Length * 0.8;
        WaveformScroll.Value = viewport.Start;
        WaveformScroll.Visibility = viewport.Length < 1 ? Visibility.Visible : Visibility.Collapsed;
        UpdateZoomControls();
        UpdatePositionSlider(updateRange: true);
    }

    private void UpdateZoomControls()
    {
        bool available = playback.CanSeek && playback.Waveform is not null;
        ZoomInButton.IsEnabled = available && viewport.Length > WaveformViewport.MinimumLength;
        ZoomOutButton.IsEnabled = ZoomResetButton.IsEnabled = available && viewport.Length < 1;
        ZoomResetButton.Content = $"{1 / viewport.Length:0.#}×";
    }

    private void UpdatePositionSlider(bool updateRange = false)
    {
        updatingPositionSlider = true;
        try
        {
            if (updateRange)
            {
                PositionSlider.Minimum = viewport.Start * playback.TimelineLength;
                PositionSlider.Maximum = viewport.End * playback.TimelineLength;
            }
            PositionSlider.Value = Math.Clamp(playback.Position, PositionSlider.Minimum, PositionSlider.Maximum);
        }
        finally
        {
            updatingPositionSlider = false;
        }
    }

    private void PositionReadout_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || !playback.CanSeek)
            return;

        PositionInput.Text = playback.PositionTimeLabel;
        PositionReadout.Visibility = Visibility.Hidden;
        PositionInput.Visibility = Visibility.Visible;
        PositionInput.Focus();
        PositionInput.SelectAll();
        e.Handled = true;
    }

    private void PositionInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;

        e.Handled = true;
        if (e.Key == Key.Enter)
        {
            if (!SubtitleTime.TryParse(PositionInput.Text, out long milliseconds))
            {
                ShowPositionError("Введите секунды или время в формате 00:00:12,345.");
                return;
            }
            if (milliseconds > playback.TimelineLength)
            {
                ShowPositionError("Указанное время за пределами записи.");
                return;
            }

            playback.Seek(milliseconds);
            RevealPlayhead();
        }

        EndPositionEdit();
        PositionSlider.Focus();
    }

    private void PositionInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EndPositionEdit();

    private void ClearPositionError()
    {
        positionErrorMessage = null;
        PositionInput.ClearValue(BorderBrushProperty);
        UpdateErrorBanner();
    }

    private void ShowPositionError(string message)
    {
        positionErrorMessage = message;
        PositionInput.SetResourceReference(BorderBrushProperty, "Error");
        UpdateErrorBanner();
    }

    private void ClearOffsetError()
    {
        offsetErrorMessage = null;
        OffsetInput.ClearValue(BorderBrushProperty);
        UpdateErrorBanner();
    }

    private void ShowOffsetError(string message)
    {
        offsetErrorMessage = message;
        OffsetInput.SetResourceReference(BorderBrushProperty, "Error");
        UpdateErrorBanner();
    }

    private void UpdateErrorBanner()
    {
        string? message = positionErrorMessage ?? offsetErrorMessage;
        if (message is { Length: > 0 })
        {
            PositionError.Text = message;
            PositionError.Visibility = Visibility.Visible;
        }
        else
        {
            PositionError.Text = "";
            PositionError.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateResetOffsetButton() =>
        ResetOffsetButton.Visibility = OffsetInput.Text.Length > 0 || offsetMilliseconds != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void ApplySubtitleOffset(long milliseconds)
    {
        if (offsetMilliseconds == milliseconds)
        {
            UpdateResetOffsetButton();
            return;
        }

        CompleteMarkerDrag(commit: false);
        offsetMilliseconds = milliseconds;
        UpdateResetOffsetButton();
        WaveDisplay.SetMarkers(BuildMarkers(currentCues, offsetMilliseconds));
        playback.SetSubtitleOffset(offsetMilliseconds);
    }

    private void MoveFocusOutOfOffsetInput()
    {
        if (PositionSlider.IsEnabled)
            PositionSlider.Focus();
        else
            Keyboard.ClearFocus();
    }

    private static bool IsPartialOffsetInput(string text)
    {
        var span = text.AsSpan().Trim();
        if (span.IsEmpty)
            return true;

        if (span[0] is '+' or '-' or '−')
        {
            span = span[1..];
            if (span.IsEmpty)
                return true;
            if (char.IsWhiteSpace(span[0]))
                return false;
        }

        int colons = 0;
        int decimals = 0;
        int digitsAfterDecimal = 0;
        foreach (char ch in span)
        {
            if (ch is >= '0' and <= '9')
            {
                if (decimals > 0 && ++digitsAfterDecimal > 3)
                    return false;
            }
            else if (ch == ':')
            {
                if (decimals > 0 || ++colons > 2)
                    return false;
            }
            else if (ch is '.' or ',')
            {
                if (++decimals > 1)
                    return false;
            }
            else
            {
                return false;
            }
        }
        return true;
    }

    private void OffsetInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (updatingOffsetInput)
            return;

        UpdateResetOffsetButton();
        if (TryParseOffsetMilliseconds(OffsetInput.Text, out long parsed))
        {
            lastValidOffsetText = OffsetInput.Text;
            ClearOffsetError();
            ApplySubtitleOffset(parsed);
            return;
        }

        if (OffsetInput.IsKeyboardFocused && IsPartialOffsetInput(OffsetInput.Text))
            ClearOffsetError();
        else
            OffsetInput.SetResourceReference(BorderBrushProperty, "Error");
    }

    private void OffsetInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape))
            return;

        e.Handled = true;
        if (e.Key == Key.Enter)
        {
            if (!TryParseOffsetMilliseconds(OffsetInput.Text, out long parsed))
            {
                ShowOffsetError("Поправка: секунды (например, 1.5 или -0.5) или 00:00:01,500.");
                return;
            }

            lastValidOffsetText = OffsetInput.Text;
            ClearOffsetError();
            ApplySubtitleOffset(parsed);
            MoveFocusOutOfOffsetInput();
            return;
        }

        updatingOffsetInput = true;
        try
        {
            OffsetInput.Text = lastValidOffsetText;
        }
        finally
        {
            updatingOffsetInput = false;
        }

        ClearOffsetError();
        UpdateResetOffsetButton();
        MoveFocusOutOfOffsetInput();
    }

    private void OffsetInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (TryParseOffsetMilliseconds(OffsetInput.Text, out long parsed))
        {
            lastValidOffsetText = OffsetInput.Text;
            ClearOffsetError();
            ApplySubtitleOffset(parsed);
            return;
        }

        ShowOffsetError("Поправка: секунды (например, 1.5 или -0.5) или 00:00:01,500.");
    }

    private void ResetOffset_Click(object sender, RoutedEventArgs e)
    {
        SetSubtitleOffset(0);
        if (PositionSlider.IsEnabled)
            PositionSlider.Focus();
    }

    private void EndPositionEdit()
    {
        if (PositionInput.Visibility == Visibility.Collapsed)
            return;

        PositionInput.Visibility = Visibility.Collapsed;
        PositionReadout.Visibility = Visibility.Visible;
        PositionInput.Clear();
        ClearPositionError();
    }

    private void PositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updatingPositionSlider && e.NewValue != playback.Position)
            playback.Seek(e.NewValue);
    }

    internal bool TryBeginMarkerDragAt(Point wavePoint)
    {
        if (!playback.CanSeek || waveformPan is not null || markerDrag is not null)
            return false;

        if (WaveDisplay.HitTestMarkerHandle(wavePoint) is not { } hit)
            return false;

        WaveformCueMarker? targetMarker = null;
        foreach (var marker in WaveDisplay.Markers)
        {
            if (marker.Id == hit.CueId)
            {
                targetMarker = marker;
                break;
            }
        }

        if (targetMarker is not { } cueMarker)
            return false;

        const double MinCueDurationMs = 10;
        double minAudioStartMs = Math.Max(0.0, offsetMilliseconds);
        double minMs;
        double maxMs;
        DragNeighbor? neighbor = null;
        var markers = WaveDisplay.Markers;

        if (hit.Edge == WaveformMarkerEdge.End)
        {
            minMs = Math.Max(0.0, Math.Min(playback.TimelineLength, cueMarker.StartMs + MinCueDurationMs));
            maxMs = playback.TimelineLength;

            WaveformCueMarker? next = FindNextMarker(markers, cueMarker, cueMarker.StartMs + 2 * MinCueDurationMs);
            if (next is { } nb)
            {
                neighbor = new DragNeighbor(nb.Id, WaveformMarkerEdge.Start, (long)Math.Round(nb.StartMs));
                if (nb.EndMs is { } nextEnd)
                {
                    maxMs = Math.Min(playback.TimelineLength, nextEnd - MinCueDurationMs);
                }
                else if (FindEarliestAfter(markers, cueMarker.Id, nb) is { } afterNext &&
                         afterNext.StartMs - MinCueDurationMs >= minMs)
                {
                    maxMs = Math.Min(playback.TimelineLength, afterNext.StartMs - MinCueDurationMs);
                }
            }
        }
        else
        {
            maxMs = cueMarker.EndMs is { } end ? Math.Max(minAudioStartMs, end - MinCueDurationMs) : playback.TimelineLength;
            minMs = minAudioStartMs;

            WaveformCueMarker? prev = FindPreviousMarker(markers, cueMarker, maxMs, MinCueDurationMs);
            if (prev is { } nb)
            {
                neighbor = new DragNeighbor(nb.Id, WaveformMarkerEdge.End, (long)Math.Round(nb.EndMs!.Value));
                minMs = Math.Max(minAudioStartMs, nb.StartMs + MinCueDurationMs);
            }
        }

        if (minMs > maxMs || minMs > playback.TimelineLength)
            return false;

        if (MarkerDragStarted?.Invoke(hit.CueId) != true)
            return false;

        double initialEdgeMs = hit.Edge == WaveformMarkerEdge.End
            ? cueMarker.EndMs ?? cueMarker.StartMs
            : cueMarker.StartMs;
        bool startedAtNeighbor = neighbor is { } nbInitial &&
                                 Math.Abs(initialEdgeMs - nbInitial.OriginalMs) <= 1.0;

        markerDrag = new MarkerDragState(hit, minMs, maxMs, neighbor, wavePoint.X,
            HasMoved: false, StartedAtNeighbor: startedAtNeighbor, DetentBroken: false);
        WaveDisplay.SetSnapGuideMs(null);
        WaveDisplay.SetActiveHandle(hit);
        WaveDisplay.SetHoveredHandle(hit);
        WaveSurface.Cursor = Cursors.SizeWE;
        return true;
    }

    private static WaveformCueMarker? FindNextMarker(IReadOnlyList<WaveformCueMarker> markers,
        WaveformCueMarker current, double minRequiredEndMs)
    {
        WaveformCueMarker? best = null;
        foreach (var candidate in markers)
        {
            if (candidate.Id == current.Id)
                continue;
            if (candidate.StartMs < current.StartMs ||
                (candidate.StartMs == current.StartMs && candidate.Number <= current.Number))
                continue;
            if (candidate.EndMs is { } candidateEnd && candidateEnd < minRequiredEndMs)
                continue;

            if (best is not { } b || candidate.StartMs < b.StartMs ||
                (candidate.StartMs == b.StartMs && candidate.Number < b.Number))
                best = candidate;
        }
        return best;
    }

    private static WaveformCueMarker? FindEarliestAfter(IReadOnlyList<WaveformCueMarker> markers,
        Guid primaryId, WaveformCueMarker anchor)
    {
        WaveformCueMarker? best = null;
        foreach (var candidate in markers)
        {
            if (candidate.Id == primaryId || candidate.Id == anchor.Id)
                continue;
            if (candidate.StartMs < anchor.StartMs ||
                (candidate.StartMs == anchor.StartMs && candidate.Number <= anchor.Number))
                continue;

            if (best is not { } b || candidate.StartMs < b.StartMs ||
                (candidate.StartMs == b.StartMs && candidate.Number < b.Number))
                best = candidate;
        }
        return best;
    }

    private static WaveformCueMarker? FindPreviousMarker(IReadOnlyList<WaveformCueMarker> markers,
        WaveformCueMarker current, double maxMs, double minCueDurationMs)
    {
        WaveformCueMarker? best = null;
        foreach (var candidate in markers)
        {
            if (candidate.Id == current.Id || candidate.EndMs is not { } candidateEnd)
                continue;
            if (candidate.StartMs > current.StartMs ||
                (candidate.StartMs == current.StartMs && candidate.Number >= current.Number))
                continue;
            if (candidate.StartMs + minCueDurationMs > maxMs)
                continue;

            if (best is not { } b || candidateEnd > b.EndMs!.Value ||
                (candidateEnd == b.EndMs!.Value && candidate.Number > b.Number))
                best = candidate;
        }
        return best;
    }

    internal void MoveMarkerDragTo(double waveX)
    {
        double width = WaveDisplay.ActualWidth;
        if (markerDrag is not { } drag || width <= 0)
            return;

        double fraction = Math.Clamp(waveX / width, 0, 1);
        double rawMs = viewport.ToTrack(fraction) * playback.TimelineLength;
        long clampedMs = (long)Math.Round(Math.Clamp(rawMs,
            Math.Min(drag.MinMs, drag.MaxMs), Math.Max(drag.MinMs, drag.MaxMs)));

        if (drag.Neighbor is { } nb)
        {
            bool isEnd = drag.Hit.Edge == WaveformMarkerEdge.End;
            bool neighborSnapped = false;
            bool startedAtNeighbor = drag.StartedAtNeighbor;
            bool detentBroken = drag.DetentBroken;

            if (magneticSnapEnabled && playback.TimelineLength > 0)
            {
                double neighborX = viewport.ToView(nb.OriginalMs / playback.TimelineLength) * width;
                double signedPx = isEnd ? waveX - neighborX : neighborX - waveX;

                if (startedAtNeighbor && signedPx < -SnapApproachPixels)
                    startedAtNeighbor = false;

                if (detentBroken)
                {
                    if (signedPx < -SnapRearmPixels)
                        detentBroken = false;
                }
                else
                {
                    bool approachingSnap = !startedAtNeighbor && signedPx >= -SnapApproachPixels && signedPx < 0;
                    bool holdingDetent = signedPx >= 0 && signedPx < SnapBreakawayPixels;
                    if (approachingSnap || holdingDetent)
                    {
                        clampedMs = (long)Math.Round(Math.Clamp(nb.OriginalMs,
                            Math.Min(drag.MinMs, drag.MaxMs), Math.Max(drag.MinMs, drag.MaxMs)));
                        neighborSnapped = clampedMs == nb.OriginalMs;
                    }
                    else if (signedPx >= SnapBreakawayPixels)
                    {
                        detentBroken = true;
                    }
                }
            }

            markerDrag = drag with
            {
                HasMoved = true,
                StartedAtNeighbor = startedAtNeighbor,
                DetentBroken = detentBroken
            };

            long neighborMs = isEnd
                ? Math.Max(nb.OriginalMs, clampedMs)
                : Math.Min(nb.OriginalMs, clampedMs);
            bool neighborPushed = isEnd ? clampedMs > nb.OriginalMs : clampedMs < nb.OriginalMs;

            WaveDisplay.SetSnapGuideMs(neighborSnapped ? nb.OriginalMs : null);
            WaveDisplay.UpdateMarkerTimes(drag.Hit.CueId, drag.Hit.Edge, clampedMs, nb.CueId, nb.Edge, neighborMs);
            MarkerDragMoved?.Invoke(drag.Hit.CueId, drag.Hit.Edge, ToSubtitleMilliseconds(clampedMs),
                nb.CueId, nb.Edge, ToSubtitleMilliseconds(neighborMs), neighborPushed, neighborSnapped);
        }
        else
        {
            markerDrag = drag with { HasMoved = true };
            WaveDisplay.SetSnapGuideMs(null);
            WaveDisplay.UpdateMarkerTimes(drag.Hit.CueId, drag.Hit.Edge, clampedMs);
            MarkerDragMoved?.Invoke(drag.Hit.CueId, drag.Hit.Edge, ToSubtitleMilliseconds(clampedMs), null, default, 0, false, false);
        }
    }

    private long ToSubtitleMilliseconds(long audioMilliseconds) =>
        Math.Max(0L, audioMilliseconds - offsetMilliseconds);

    internal void CompleteMarkerDrag(bool commit)
    {
        if (markerDrag is null)
            return;

        markerDrag = null;
        WaveDisplay.SetSnapGuideMs(null);
        WaveDisplay.SetActiveHandle(null);
        if (WaveSurface.IsMouseCaptured)
            WaveSurface.ReleaseMouseCapture();
        WaveSurface.Cursor = Cursors.Hand;
        MarkerDragFinished?.Invoke(commit);
    }

    internal bool CancelActiveMarkerDrag()
    {
        if (markerDrag is null)
            return false;

        CompleteMarkerDrag(commit: false);
        return true;
    }

    private void Scrub_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (waveformPan is not null || markerDrag is not null || !playback.CanSeek)
            return;

        if (sender == WaveSurface)
        {
            Point wavePoint = e.GetPosition(WaveDisplay);
            if (WaveDisplay.HitTestMarkerHandle(wavePoint) is not null)
            {
                if (!WaveSurface.CaptureMouse())
                    return;

                if (TryBeginMarkerDragAt(wavePoint))
                {
                    e.Handled = true;
                    return;
                }

                if (WaveSurface.IsMouseCaptured)
                    WaveSurface.ReleaseMouseCapture();
            }
        }

        if (!((UIElement)sender).CaptureMouse())
            return;

        PositionSlider.Focus();
        playback.BeginScrub();
        SeekOnTimeline(e);
        e.Handled = true;
    }

    private void Scrub_MouseMove(object sender, MouseEventArgs e)
    {
        if (Mouse.Captured == sender && e.LeftButton == MouseButtonState.Pressed)
            SeekOnTimeline(e);
    }

    private void Scrub_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (markerDrag is { } drag && sender == WaveSurface)
        {
            if (drag.HasMoved)
                MoveMarkerDragTo(e.GetPosition(WaveDisplay).X);
            CompleteMarkerDrag(commit: true);
            e.Handled = true;
            return;
        }

        if (waveformPan is not null || Mouse.Captured != sender)
            return;

        SeekOnTimeline(e);
        playback.EndScrub(canceled: false);
        ((UIElement)sender).ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Timeline_LostCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource != sender)
            return;

        if (markerDrag is not null && sender == WaveSurface)
            CompleteMarkerDrag(commit: false);
        else if (waveformPan is not null && sender == WaveSurface)
            EndWaveformPan();
        else
            playback.EndScrub(canceled: true);
    }

    private void Waveform_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!playback.CanSeek || markerDrag is not null || viewport.MaximumStart == 0 ||
            WaveDisplay.ActualWidth <= 0 || Mouse.Captured is not null || !WaveSurface.CaptureMouse())
            return;

        waveformPan = (e.GetPosition(WaveDisplay).X, viewport);
        WaveSurface.Cursor = Cursors.SizeWE;
        e.Handled = true;
    }

    private void Waveform_MouseMove(object sender, MouseEventArgs e)
    {
        if (markerDrag is { } drag)
        {
            if (WaveSurface.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            {
                double x = e.GetPosition(WaveDisplay).X;
                if (drag.HasMoved || Math.Abs(x - drag.OriginX) >= 2.0)
                    MoveMarkerDragTo(x);
            }
            return;
        }

        if (waveformPan is not null)
        {
            if (WaveSurface.IsMouseCaptured && e.RightButton == MouseButtonState.Pressed)
                PanWaveform(e.GetPosition(WaveDisplay).X);
            return;
        }

        if (Mouse.Captured == sender && e.LeftButton == MouseButtonState.Pressed)
        {
            Scrub_MouseMove(sender, e);
            return;
        }

        if (sender == WaveSurface)
        {
            var hit = playback.CanSeek ? WaveDisplay.HitTestMarkerHandle(e.GetPosition(WaveDisplay)) : null;
            WaveDisplay.SetHoveredHandle(hit);
            WaveSurface.Cursor = hit is not null ? Cursors.SizeWE : Cursors.Hand;
        }
    }

    private void WaveSurface_MouseLeave(object sender, MouseEventArgs e)
    {
        if (markerDrag is null && waveformPan is null)
        {
            WaveDisplay.SetHoveredHandle(null);
            WaveSurface.Cursor = Cursors.Hand;
        }
    }

    private void Waveform_RightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (waveformPan is null || !WaveSurface.IsMouseCaptured)
            return;

        PanWaveform(e.GetPosition(WaveDisplay).X);
        EndWaveformPan();
        e.Handled = true;
    }

    private void PanWaveform(double pointerX)
    {
        if (waveformPan is not { } origin || WaveDisplay.ActualWidth <= 0)
            return;

        double fraction = (pointerX - origin.PointerX) / WaveDisplay.ActualWidth;
        SetViewport(origin.Viewport.PanTo(origin.Viewport.Start - fraction * origin.Viewport.Length));
    }

    private void EndWaveformPan()
    {
        if (waveformPan is null)
            return;

        waveformPan = null;
        WaveSurface.Cursor = Cursors.Hand;
        if (WaveSurface.IsMouseCaptured)
            WaveSurface.ReleaseMouseCapture();
    }

    private void SeekOnTimeline(MouseEventArgs e)
    {
        if (WaveDisplay.ActualWidth > 0)
        {
            double fraction = e.GetPosition(WaveDisplay).X / WaveDisplay.ActualWidth;
            playback.Seek(viewport.ToTrack(fraction) * playback.TimelineLength);
        }
    }
}
