using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace SrtEditor;

public partial class AudioPanel : UserControl
{
    private readonly AudioPlayback playback = new();
    private WaveformViewport viewport = WaveformViewport.Full;
    private (double PointerX, WaveformViewport Viewport)? waveformPan;
    private (WaveformMarkerHit Hit, double? MinMs, double? MaxMs)? markerDrag;
    private double previousProgress;
    private bool updatingPositionSlider;
    private Guid? selectedCueId;

    internal event Action? OpenAudioRequested;
    internal event Action<string>? TranscriptionRequested;
    internal event Func<Guid, bool>? MarkerDragStarted;
    internal event Action<Guid, WaveformMarkerEdge, long>? MarkerDragMoved;
    internal event Action<bool>? MarkerDragFinished;

    public AudioPanel()
    {
        InitializeComponent();
        PositionInput.TextChanged += (_, _) => ClearPositionError();
        playback.PropertyChanged += Playback_PropertyChanged;
        DataContext = playback;
        WaveDisplay.SetDuration(0);
        UpdateZoomControls();
    }

    internal bool CanTogglePlayback => playback.IsReady;
    internal long CapturePositionMilliseconds() => playback.CapturePositionMilliseconds();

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
        SetViewport(WaveformViewport.Full);
        WaveDisplay.SetMarkers(BuildMarkers(cues));
        WaveDisplay.SetSelectedMarker(selectedCueId);
        WaveDisplay.SetDuration(0);
        playback.Open(path, cues);
    }

    internal void UpdateCues(IEnumerable<Cue> cues)
    {
        var materialized = cues as IReadOnlyCollection<Cue> ?? cues.ToArray();
        WaveDisplay.SetMarkers(BuildMarkers(materialized));
        playback.ReplaceCues(materialized);
    }

    internal void Close()
    {
        CompleteMarkerDrag(commit: false);
        EndPositionEdit();
        EndWaveformPan();
        WaveDisplay.SetHoveredHandle(null);
        SetViewport(WaveformViewport.Full);
        WaveDisplay.SetDuration(0);
        playback.Close();
    }

    private static WaveformCueMarker[] BuildMarkers(IEnumerable<Cue> cues)
    {
        var result = new List<WaveformCueMarker>();
        int number = 0;
        foreach (var cue in cues)
        {
            number++;
            if (!SubtitleTime.TryParse(cue.Start, out long startMs))
                continue;

            double? endMs = SubtitleTime.TryParse(cue.End, out long end) && end > startMs ? end : null;
            result.Add(new WaveformCueMarker(cue.Id, number, startMs, endMs));
        }

        return result.ToArray();
    }

    internal void TogglePlaybackFromKeyboard() => TogglePlay(rewindOnPause: true);

    private void OpenAudio_Click(object sender, RoutedEventArgs e) => OpenAudioRequested?.Invoke();
    private void Transcribe_Click(object sender, RoutedEventArgs e)
    {
        if (playback.IsReady && playback.FilePath is { } audioPath)
            TranscriptionRequested?.Invoke(audioPath);
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay(rewindOnPause: false);
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        playback.Stop();
        RevealPlayhead();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void TogglePlay(bool rewindOnPause)
    {
        playback.TogglePlay(rewindOnPause);
        RevealPlayhead();
    }

    private void Playback_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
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
        PositionError.Visibility = Visibility.Collapsed;
        PositionInput.ClearValue(BorderBrushProperty);
    }

    private void ShowPositionError(string message)
    {
        PositionError.Text = message;
        PositionError.Visibility = Visibility.Visible;
        PositionInput.SetResourceReference(BorderBrushProperty, "Error");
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
        double minMs;
        double maxMs;
        if (hit.Edge == WaveformMarkerEdge.Start)
        {
            minMs = 0;
            maxMs = cueMarker.EndMs is { } end ? Math.Max(0, end - MinCueDurationMs) : playback.TimelineLength;
        }
        else
        {
            minMs = Math.Min(playback.TimelineLength, cueMarker.StartMs + MinCueDurationMs);
            maxMs = playback.TimelineLength;
        }

        if (MarkerDragStarted?.Invoke(hit.CueId) != true)
            return false;

        markerDrag = (hit, minMs, maxMs);
        WaveDisplay.SetActiveHandle(hit);
        WaveDisplay.SetHoveredHandle(hit);
        WaveSurface.Cursor = Cursors.SizeWE;
        return true;
    }

    internal void MoveMarkerDragTo(double waveX)
    {
        if (markerDrag is not { } drag || WaveDisplay.ActualWidth <= 0)
            return;

        double fraction = Math.Clamp(waveX / WaveDisplay.ActualWidth, 0, 1);
        double rawMs = viewport.ToTrack(fraction) * playback.TimelineLength;
        double min = drag.MinMs ?? 0;
        double max = drag.MaxMs ?? playback.TimelineLength;
        long clampedMs = (long)Math.Round(Math.Clamp(rawMs, Math.Min(min, max), Math.Max(min, max)));
        WaveDisplay.UpdateMarkerTime(drag.Hit.CueId, drag.Hit.Edge, clampedMs);
        MarkerDragMoved?.Invoke(drag.Hit.CueId, drag.Hit.Edge, clampedMs);
    }

    internal void CompleteMarkerDrag(bool commit)
    {
        if (markerDrag is null)
            return;

        markerDrag = null;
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
        if (markerDrag is not null && sender == WaveSurface)
        {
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
        if (markerDrag is not null)
        {
            if (WaveSurface.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
                MoveMarkerDragTo(e.GetPosition(WaveDisplay).X);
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
