using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SrtEditor;

public readonly record struct WaveformCueMarker(Guid Id, int Number, double StartMs, double? EndMs);
internal enum WaveformMarkerEdge { Start, End }
internal readonly record struct WaveformMarkerHit(Guid CueId, int Number, WaveformMarkerEdge Edge);

public sealed class WaveformView : FrameworkElement
{
    public static readonly DependencyProperty WaveformProperty = DependencyProperty.Register(
        nameof(Waveform), typeof(AudioWaveform), typeof(WaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(WaveformView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double MarkerStripHeight = 21;
    private const double StripTop = 2.5;
    private const double StripBottom = 17.5;
    private const double StripHeight = StripBottom - StripTop;
    private const double StripMidY = (StripTop + StripBottom) / 2.0;

    private static readonly Typeface MarkerTypeface = new(new FontFamily("Segoe UI Variable, Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface SelectedMarkerTypeface = new(new FontFamily("Segoe UI Variable, Segoe UI"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static readonly Brush WaveBrush = MakeBrush(255, 90, 200, 250);
    private static readonly Brush PlayedBrush = MakeBrush(42, 10, 132, 255);
    private static readonly Pen CenterLine = MakePen(255, 90, 88, 98, 1);
    private static readonly Pen LaneDivider = MakePen(255, 54, 52, 60, 1);
    private static readonly Brush PlayheadBrush = MakeBrush(255, 245, 245, 247);

    private static readonly Pen MarkerHeaderDivider = MakePen(36, 255, 255, 255, 1);
    private static readonly Brush FlagTextBrush = MakeBrush(244, 248, 255, 255);
    private static readonly Brush SelectedFlagTextBrush = MakeBrush(255, 255, 255, 255);
    private static readonly Brush ActiveFlagOverlay = MakeBrush(40, 255, 255, 255);
    private static readonly Pen ActiveFlagBorder = MakePen(255, 255, 255, 255, 1.55);
    private static readonly Brush EndChevronBrush = MakeBrush(225, 244, 248, 255);
    private static readonly Pen SnapGuideGlowPen = MakePen(95, 90, 200, 250, 4.2);
    private static readonly Pen SnapGuidePen = MakePen(245, 130, 220, 255, 1.35);
    private static readonly Brush SnapDiamondBrush = MakeBrush(255, 224, 246, 255);
    private static readonly Pen SnapDiamondBorder = MakePen(255, 10, 132, 255, 1.0);

    private sealed class MarkerTheme
    {
        public MarkerTheme(byte red, byte green, byte blue, byte selRed, byte selGreen, byte selBlue)
        {
            LinePen = MakePen(205, red, green, blue, 1.1);
            SelectedLinePen = MakePen(255, red, green, blue, 1.65);
            EndPen = MakePen(165, red, green, blue, 1.0, DashStyles.Dash);
            SelectedEndPen = MakePen(235, red, green, blue, 1.35, DashStyles.Dash);
            WaveSpanBrush = MakeBrush(18, red, green, blue);
            SelectedWaveSpanBrush = MakeBrush(40, red, green, blue);
            StripFillBrush = MakeBrush(28, red, green, blue);
            SelectedStripFillBrush = MakeBrush(52, red, green, blue);
            StripBorderPen = MakePen(95, red, green, blue, 0.8);
            SelectedStripBorderPen = MakePen(180, red, green, blue, 1.0);
            HatchBrush = CreateHatchBrush(120, red, green, blue, 1.0);
            SelectedHatchBrush = CreateHatchBrush(195, red, green, blue, 1.2);
            FlagFill = MakeBrush(228,
                (byte)Math.Min(255, 20 + red * 0.25),
                (byte)Math.Min(255, 24 + green * 0.25),
                (byte)Math.Min(255, 34 + blue * 0.25));
            FlagBorder = MakePen(220, red, green, blue, 1.0);
            SelectedFlagFill = MakeBrush(242, selRed, selGreen, selBlue);
            SelectedFlagBorder = MakePen(230, 255, 255, 255, 1.15);
            EndAccent = MakeBrush(215, red, green, blue);
        }

        public Pen LinePen { get; }
        public Pen SelectedLinePen { get; }
        public Pen EndPen { get; }
        public Pen SelectedEndPen { get; }
        public Brush WaveSpanBrush { get; }
        public Brush SelectedWaveSpanBrush { get; }
        public Brush StripFillBrush { get; }
        public Brush SelectedStripFillBrush { get; }
        public Pen StripBorderPen { get; }
        public Pen SelectedStripBorderPen { get; }
        public DrawingBrush HatchBrush { get; }
        public DrawingBrush SelectedHatchBrush { get; }
        public Brush FlagFill { get; }
        public Pen FlagBorder { get; }
        public Brush SelectedFlagFill { get; }
        public Pen SelectedFlagBorder { get; }
        public Brush EndAccent { get; }
    }

    private static readonly MarkerTheme[] Palette =
    [
        new(90, 200, 250, 14, 138, 212),  // Sky Cyan
        new(52, 211, 153, 16, 154, 108),  // Mint Teal
        new(167, 139, 250, 118, 90, 214), // Soft Violet
        new(251, 191, 36, 198, 132, 12),  // Warm Amber
        new(251, 113, 133, 212, 68, 94),  // Coral Rose
        new(96, 165, 250, 48, 118, 224)   // Periwinkle Blue
    ];

    private AudioWaveform? renderedWave;
    private Size renderedSize;
    private double renderedTopInset;
    private WaveformViewport viewport = WaveformViewport.Full;
    private DrawingGroup? cachedDrawing;

    private WaveformCueMarker[] markers = [];
    private double durationMs;
    private Guid? selectedMarkerId;
    private WaveformMarkerHit? hoveredHandle;
    private WaveformMarkerHit? activeHandle;
    private double? snapGuideMs;
    private Size renderedMarkerSize;
    private double renderedMarkerDpi;
    private DrawingGroup? cachedMarkers;
    private List<(Rect Bounds, WaveformMarkerHit Hit)> handleHitBoxes = [];

    public WaveformView() => IsEnabledChanged += (_, _) => InvalidateVisual();

    internal IReadOnlyList<WaveformCueMarker> Markers => markers;
    internal Guid? SelectedMarkerId => selectedMarkerId;
    internal double DurationMs => durationMs;
    internal double? SnapGuideMs => snapGuideMs;

    public AudioWaveform? Waveform
    {
        get => (AudioWaveform?)GetValue(WaveformProperty);
        set => SetValue(WaveformProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    internal void SetViewport(WaveformViewport value)
    {
        if (viewport == value)
            return;

        viewport = value;
        cachedDrawing = null;
        cachedMarkers = null;
        InvalidateVisual();
    }

    internal void SetMarkers(WaveformCueMarker[] value)
    {
        if (markers.AsSpan().SequenceEqual(value))
            return;

        markers = value;
        cachedMarkers = null;
        InvalidateVisual();
    }

    internal void SetDuration(double milliseconds)
    {
        double clamped = milliseconds > 0 ? milliseconds : 0;
        if (durationMs == clamped)
            return;

        durationMs = clamped;
        cachedMarkers = null;
        InvalidateVisual();
    }

    internal void SetSelectedMarker(Guid? id)
    {
        if (selectedMarkerId == id)
            return;

        selectedMarkerId = id;
        cachedMarkers = null;
        InvalidateVisual();
    }

    internal void SetHoveredHandle(WaveformMarkerHit? value)
    {
        if (hoveredHandle == value)
            return;

        hoveredHandle = value;
        cachedMarkers = null;
        InvalidateVisual();
    }

    internal void SetActiveHandle(WaveformMarkerHit? value)
    {
        if (activeHandle == value)
            return;

        activeHandle = value;
        cachedMarkers = null;
        InvalidateVisual();
    }

    internal void SetSnapGuideMs(double? milliseconds)
    {
        if (snapGuideMs == milliseconds)
            return;

        snapGuideMs = milliseconds;
        cachedMarkers = null;
        InvalidateVisual();
    }

    internal bool UpdateMarkerTime(Guid cueId, WaveformMarkerEdge edge, double milliseconds) =>
        UpdateMarkerTimes(cueId, edge, milliseconds);

    internal bool UpdateMarkerTimes(Guid cueId, WaveformMarkerEdge edge, double milliseconds,
        Guid? neighborCueId = null, WaveformMarkerEdge neighborEdge = default, double neighborMilliseconds = 0)
    {
        int primaryIndex = -1;
        int neighborIndex = -1;
        for (int index = 0; index < markers.Length; index++)
        {
            if (markers[index].Id == cueId)
                primaryIndex = index;
            else if (neighborCueId.HasValue && markers[index].Id == neighborCueId.Value)
                neighborIndex = index;
        }

        if (primaryIndex < 0)
            return false;

        var updated = markers.ToArray();
        updated[primaryIndex] = edge == WaveformMarkerEdge.End
            ? updated[primaryIndex] with { EndMs = milliseconds }
            : updated[primaryIndex] with { StartMs = milliseconds };

        if (neighborIndex >= 0)
        {
            updated[neighborIndex] = neighborEdge == WaveformMarkerEdge.End
                ? updated[neighborIndex] with { EndMs = neighborMilliseconds }
                : updated[neighborIndex] with { StartMs = neighborMilliseconds };
        }

        markers = updated;
        cachedMarkers = null;
        InvalidateVisual();
        return true;
    }

    internal WaveformMarkerHit? HitTestMarkerHandle(Point position)
    {
        var size = RenderSize;
        if (markers.Length == 0 || durationMs <= 0 || size.Height < 36 || size.Width < 1 ||
            position.Y < 0 || position.Y > MarkerStripHeight + 3)
            return null;

        double topInset = MarkerStripHeight;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (cachedMarkers is null || renderedMarkerSize != size || Math.Abs(renderedMarkerDpi - dpi) > 0.001)
            EnsureMarkersCache(size, topInset, dpi);

        for (int index = handleHitBoxes.Count - 1; index >= 0; index--)
        {
            if (handleHitBoxes[index].Bounds.Contains(position))
                return handleHitBoxes[index].Hit;
        }

        return null;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        cachedMarkers = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        var size = RenderSize;
        if (size.Width < 1 || size.Height < 1)
            return;

        double topInset = markers.Length > 0 && durationMs > 0 && size.Height >= 36 ? MarkerStripHeight : 0;
        if (!ReferenceEquals(renderedWave, Waveform) || renderedSize != size || renderedTopInset != topInset || cachedDrawing is null)
        {
            renderedWave = Waveform;
            renderedSize = size;
            renderedTopInset = topInset;
            cachedDrawing = DrawWaveform(Waveform, size, viewport, topInset);
        }
        context.DrawDrawing(cachedDrawing);

        double x = Math.Clamp(viewport.ToView(Progress), 0, 1) * size.Width;
        if (x > 0)
            context.DrawRectangle(PlayedBrush, null, new Rect(0, topInset, x, Math.Max(0, size.Height - topInset)));

        if (markers.Length > 0 && durationMs > 0)
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (cachedMarkers is null || renderedMarkerSize != size || Math.Abs(renderedMarkerDpi - dpi) > 0.001)
                EnsureMarkersCache(size, topInset, dpi);
            context.DrawDrawing(cachedMarkers);
        }
        else
        {
            handleHitBoxes = [];
        }

        if (IsEnabled && viewport.Contains(Progress))
            DrawPlayhead(context, x, size.Height);
    }

    private void EnsureMarkersCache(Size size, double topInset, double dpi)
    {
        renderedMarkerSize = size;
        renderedMarkerDpi = dpi;
        cachedMarkers = DrawMarkers(markers, durationMs, selectedMarkerId, hoveredHandle, activeHandle,
            snapGuideMs, size, viewport, topInset, dpi, out var hitBoxes);
        handleHitBoxes = hitBoxes;
    }

    private static void DrawPlayhead(DrawingContext context, double x, double waveHeight)
    {
        const double lineHalfWidth = 0.75;
        const double markerHalfWidth = 5.5;
        const double markerHeight = 10;
        double tip = waveHeight + 1;
        double join = tip + markerHeight * lineHalfWidth / markerHalfWidth;
        double bottom = tip + markerHeight;

        // The line and marker share one outline and center, including across the frame border.
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(x - lineHalfWidth, 0), isFilled: true, isClosed: true);
            path.PolyLineTo([
                new Point(x + lineHalfWidth, 0),
                new Point(x + lineHalfWidth, join),
                new Point(x + markerHalfWidth, bottom),
                new Point(x - markerHalfWidth, bottom),
                new Point(x - lineHalfWidth, join)
            ], isStroked: false, isSmoothJoin: false);
        }
        shape.Freeze();
        context.DrawGeometry(PlayheadBrush, null, shape);
    }

    private static DrawingGroup DrawWaveform(AudioWaveform? wave, Size size, WaveformViewport viewport, double topInset)
    {
        var result = new DrawingGroup();
        using (var drawing = result.Open())
        {
            if (wave is { Count: > 0 })
            {
                int lanes = wave.Minimum.Length;
                double waveHeight = Math.Max(1, size.Height - topInset);
                double laneHeight = waveHeight / lanes;
                double extent = Math.Max(0, laneHeight / 2 - 3);
                double scale = extent / Math.Max(0.08, wave.Peak);
                for (int lane = 0; lane < lanes; lane++)
                {
                    double top = topInset + lane * laneHeight;
                    double middle = top + laneHeight / 2;
                    if (lane > 0)
                        drawing.DrawLine(LaneDivider, new Point(0, top), new Point(size.Width, top));

                    drawing.DrawLine(CenterLine, new Point(0, middle), new Point(size.Width, middle));
                    var envelope = BuildEnvelope(wave, lane, size.Width, middle, scale, viewport);
                    drawing.DrawGeometry(WaveBrush, null, envelope);
                }
            }
        }
        result.Freeze();
        return result;
    }

    private static DrawingGroup DrawMarkers(WaveformCueMarker[] markers, double durationMs, Guid? selectedId,
        WaveformMarkerHit? hovered, WaveformMarkerHit? active, double? snapGuideMs, Size size,
        WaveformViewport viewport, double topInset, double dpi, out List<(Rect Bounds, WaveformMarkerHit Hit)> hitBoxes)
    {
        var result = new DrawingGroup();
        var clip = new RectangleGeometry(new Rect(size));
        clip.Freeze();
        hitBoxes = [];

        using (var drawing = result.Open())
        {
            drawing.PushClip(clip);
            if (topInset > 0)
                drawing.DrawLine(MarkerHeaderDivider, new Point(0, topInset - 0.5), new Point(size.Width, topInset - 0.5));

            var startPixels = new HashSet<int>();
            foreach (var marker in markers)
            {
                double sx = viewport.ToView(marker.StartMs / durationMs) * size.Width;
                if (sx >= -2 && sx <= size.Width + 2)
                    startPixels.Add((int)Math.Round(sx));
            }

            WaveformCueMarker? selected = null;
            foreach (var marker in markers)
            {
                if (selectedId.HasValue && marker.Id == selectedId.Value)
                {
                    selected = marker;
                    continue;
                }

                DrawCueBackdropAndLines(drawing, marker, selected: false, durationMs, size, viewport, topInset, startPixels);
            }

            if (selected is { } activeBackdrop)
                DrawCueBackdropAndLines(drawing, activeBackdrop, selected: true, durationMs, size, viewport, topInset, startPixels);

            if (topInset > 0)
            {
                var ordered = new WaveformCueMarker[markers.Length];
                Array.Copy(markers, ordered, markers.Length);
                Array.Sort(ordered, static (a, b) =>
                {
                    int cmp = a.StartMs.CompareTo(b.StartMs);
                    return cmp != 0 ? cmp : a.Number.CompareTo(b.Number);
                });

                var occupied = new List<(double Left, double Right)>(ordered.Length * 2);
                for (int index = 0; index < ordered.Length; index++)
                {
                    var marker = ordered[index];
                    if (selectedId.HasValue && marker.Id == selectedId.Value)
                        continue;

                    double? nextStartX = null;
                    for (int next = index + 1; next < ordered.Length; next++)
                    {
                        if (ordered[next].StartMs > marker.StartMs)
                        {
                            nextStartX = viewport.ToView(ordered[next].StartMs / durationMs) * size.Width;
                            break;
                        }
                    }

                    DrawCueFlags(drawing, marker, selected: false, hovered, active, durationMs, size, viewport,
                        dpi, nextStartX, occupied, hitBoxes);
                }

                if (selected is { } selectedCue)
                {
                    DrawCueFlags(drawing, selectedCue, selected: true, hovered, active, durationMs, size, viewport,
                        dpi, nextStartX: null, occupied: null, hitBoxes);
                }
            }

            if (snapGuideMs is { } guideMs)
                DrawSnapGuide(drawing, guideMs, durationMs, size, viewport, topInset);

            drawing.Pop();
        }

        result.Freeze();
        return result;
    }

    private static void DrawSnapGuide(DrawingContext drawing, double guideMs, double durationMs,
        Size size, WaveformViewport viewport, double topInset)
    {
        if (durationMs <= 0)
            return;

        double gx = viewport.ToView(guideMs / durationMs) * size.Width;
        if (gx < 0 || gx > size.Width)
            return;

        drawing.DrawLine(SnapGuideGlowPen, new Point(gx, 0), new Point(gx, size.Height));
        drawing.DrawLine(SnapGuidePen, new Point(gx, 0), new Point(gx, size.Height));

        if (topInset <= 0)
            return;

        const double radius = 3.4;
        var diamond = new StreamGeometry();
        using (var path = diamond.Open())
        {
            path.BeginFigure(new Point(gx, StripMidY - radius), isFilled: true, isClosed: true);
            path.PolyLineTo([
                new Point(gx + radius, StripMidY),
                new Point(gx, StripMidY + radius),
                new Point(gx - radius, StripMidY)
            ], isStroked: true, isSmoothJoin: false);
        }
        diamond.Freeze();
        drawing.DrawGeometry(SnapDiamondBrush, SnapDiamondBorder, diamond);
    }

    private static void DrawCueBackdropAndLines(DrawingContext drawing, WaveformCueMarker marker, bool selected,
        double durationMs, Size size, WaveformViewport viewport, double topInset, HashSet<int> startPixels)
    {
        double startX = viewport.ToView(marker.StartMs / durationMs) * size.Width;
        double? endX = marker.EndMs is { } endMs
            ? viewport.ToView(endMs / durationMs) * size.Width
            : null;

        if (!IsMarkerVisible(startX, endX, size.Width))
            return;

        var theme = Palette[(Math.Max(1, marker.Number) - 1) % Palette.Length];
        double lineTop = topInset > 0 ? StripBottom : 0;

        if (endX is { } ex)
        {
            double left = Math.Clamp(startX, 0, size.Width);
            double right = Math.Clamp(ex, 0, size.Width);
            if (right > left)
            {
                double spanWidth = right - left;
                drawing.DrawRectangle(selected ? theme.SelectedWaveSpanBrush : theme.WaveSpanBrush, null,
                    new Rect(left, topInset, spanWidth, Math.Max(0, size.Height - topInset)));

                if (topInset > 0)
                {
                    var stripRect = new Rect(left, StripTop, spanWidth, StripHeight);
                    drawing.DrawRectangle(selected ? theme.SelectedStripFillBrush : theme.StripFillBrush, null, stripRect);
                    drawing.DrawRectangle(selected ? theme.SelectedHatchBrush : theme.HatchBrush, null, stripRect);
                    var borderPen = selected ? theme.SelectedStripBorderPen : theme.StripBorderPen;
                    drawing.DrawLine(borderPen, new Point(left, StripTop), new Point(right, StripTop));
                    drawing.DrawLine(borderPen, new Point(left, StripBottom), new Point(right, StripBottom));
                }
            }

            if (ex >= 0 && ex <= size.Width && (selected || !HasNearbyStart(startPixels, ex)))
                drawing.DrawLine(selected ? theme.SelectedEndPen : theme.EndPen, new Point(ex, lineTop), new Point(ex, size.Height));
        }

        if (startX >= 0 && startX <= size.Width)
            drawing.DrawLine(selected ? theme.SelectedLinePen : theme.LinePen, new Point(startX, lineTop), new Point(startX, size.Height));
    }

    private static void DrawCueFlags(DrawingContext drawing, WaveformCueMarker marker, bool selected,
        WaveformMarkerHit? hovered, WaveformMarkerHit? active, double durationMs, Size size,
        WaveformViewport viewport, double dpi, double? nextStartX, List<(double Left, double Right)>? occupied,
        List<(Rect Bounds, WaveformMarkerHit Hit)> hitBoxes)
    {
        double startX = viewport.ToView(marker.StartMs / durationMs) * size.Width;
        double? endX = marker.EndMs is { } endMs
            ? viewport.ToView(endMs / durationMs) * size.Width
            : null;

        if (!IsMarkerVisible(startX, endX, size.Width))
            return;

        var theme = Palette[(Math.Max(1, marker.Number) - 1) % Palette.Length];
        var typeface = selected ? SelectedMarkerTypeface : MarkerTypeface;
        var text = CreateBadgeText(marker.Number, typeface, selected ? SelectedFlagTextBrush : FlagTextBrush, dpi);
        double desiredStartW = Math.Max(18, text.Width + 12);

        double startFlagW = 0;
        double endFlagW = 0;
        bool drawStart = startX >= 0 && startX <= size.Width;
        bool drawEnd = endX is { } exPos && exPos >= 0 && exPos <= size.Width;

        if (endX is { } ex)
        {
            double spanW = ex - startX;
            if (!selected && nextStartX is { } nx)
                spanW = Math.Min(spanW, Math.Max(0, nx - startX));

            if (spanW >= desiredStartW + 10)
            {
                startFlagW = desiredStartW;
                endFlagW = 10;
            }
            else if (spanW >= 18)
            {
                startFlagW = spanW - 7;
                endFlagW = 7;
            }
            else if (spanW >= 9)
            {
                startFlagW = Math.Max(5, spanW - 5);
                endFlagW = Math.Max(4, spanW - startFlagW);
            }
            else if (selected)
            {
                startFlagW = Math.Clamp((ex - startX) * 0.55, 6, 12);
                endFlagW = Math.Clamp((ex - startX) - startFlagW, 5, 9);
            }
            else
            {
                startFlagW = Math.Clamp(spanW > 1 ? spanW - 0.5 : 4.5, 3.5, 7);
                drawEnd = false;
            }
        }
        else
        {
            double room = !selected && nextStartX is { } nx ? Math.Max(0, nx - startX) : desiredStartW;
            startFlagW = !selected && nextStartX.HasValue
                ? Math.Clamp(room - 0.5, 3.5, desiredStartW)
                : desiredStartW;
            drawEnd = false;
        }

        if (drawStart && !selected && occupied is not null &&
            HasFlagConflict(occupied, startX, startX + startFlagW))
            drawStart = false;

        if (drawEnd && !selected && endX is { } checkEnd && occupied is not null &&
            HasFlagConflict(occupied, checkEnd - endFlagW, checkEnd))
            drawEnd = false;

        bool highlightStart = IsHandleEmphasized(marker.Id, WaveformMarkerEdge.Start, hovered, active);
        bool highlightEnd = IsHandleEmphasized(marker.Id, WaveformMarkerEdge.End, hovered, active);

        if (drawEnd && endX is { } endRight)
        {
            DrawLeftFlag(drawing, endRight, endFlagW, theme, selected, highlightEnd);
            double endHitLeftPad = drawStart && endRight - startX < endFlagW + startFlagW + 2
                ? Math.Max(0, (endRight - endFlagW) - (startX + startFlagW))
                : 2;
            hitBoxes.Add((new Rect(endRight - endFlagW - endHitLeftPad, 0, endFlagW + endHitLeftPad, MarkerStripHeight + 2),
                new WaveformMarkerHit(marker.Id, marker.Number, WaveformMarkerEdge.End)));
            occupied?.Add((endRight - endFlagW, endRight));
        }

        if (drawStart)
        {
            bool showNumber = startFlagW >= text.Width + 5.5;
            DrawRightFlag(drawing, startX, startFlagW, showNumber ? text : null, theme, selected, highlightStart);
            double startHitRightPad = drawEnd && endX is { } ex2 && ex2 - startX < endFlagW + startFlagW + 2
                ? Math.Max(0, (ex2 - endFlagW) - (startX + startFlagW))
                : 2;
            hitBoxes.Add((new Rect(startX, 0, startFlagW + startHitRightPad, MarkerStripHeight + 2),
                new WaveformMarkerHit(marker.Id, marker.Number, WaveformMarkerEdge.Start)));
            occupied?.Add((startX, startX + startFlagW));
        }
    }

    private static bool HasFlagConflict(List<(double Left, double Right)> occupied, double left, double right)
    {
        for (int index = occupied.Count - 1; index >= 0; index--)
        {
            var band = occupied[index];
            if (Math.Min(band.Right, right) - Math.Max(band.Left, left) > 0.5)
                return true;
        }
        return false;
    }

    private static bool IsHandleEmphasized(Guid cueId, WaveformMarkerEdge edge,
        WaveformMarkerHit? hovered, WaveformMarkerHit? active) =>
        (hovered is { } h && h.CueId == cueId && h.Edge == edge) ||
        (active is { } a && a.CueId == cueId && a.Edge == edge);

    private static void DrawRightFlag(DrawingContext drawing, double startX, double width, FormattedText? text,
        MarkerTheme theme, bool selected, bool emphasized)
    {
        double tipWidth = Math.Min(4.5, width * 0.36);
        double tipBaseX = Math.Max(startX + 1.5, startX + width - tipWidth);
        double tipX = startX + width;

        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(startX, StripTop), isFilled: true, isClosed: true);
            path.PolyLineTo([
                new Point(tipBaseX, StripTop),
                new Point(tipX, StripMidY),
                new Point(tipBaseX, StripBottom),
                new Point(startX, StripBottom)
            ], isStroked: true, isSmoothJoin: false);
        }
        shape.Freeze();

        var fill = selected ? theme.SelectedFlagFill : theme.FlagFill;
        var border = emphasized ? ActiveFlagBorder : (selected ? theme.SelectedFlagBorder : theme.FlagBorder);
        drawing.DrawGeometry(fill, border, shape);
        if (emphasized)
            drawing.DrawGeometry(ActiveFlagOverlay, null, shape);

        if (text is not null)
        {
            double contentW = Math.Max(0, tipBaseX - startX);
            double textX = startX + Math.Max(1.5, (contentW - text.Width) / 2.0 + 0.5);
            double textY = StripTop + Math.Max(0, (StripHeight - text.Height) / 2.0) - 0.5;
            drawing.DrawText(text, new Point(textX, textY));
        }
    }

    private static void DrawLeftFlag(DrawingContext drawing, double endX, double width,
        MarkerTheme theme, bool selected, bool emphasized)
    {
        double tipWidth = Math.Min(4.0, width * 0.45);
        double tipX = endX - width;
        double tipBaseX = Math.Min(endX - 1.5, tipX + tipWidth);

        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(endX, StripTop), isFilled: true, isClosed: true);
            path.PolyLineTo([
                new Point(tipBaseX, StripTop),
                new Point(tipX, StripMidY),
                new Point(tipBaseX, StripBottom),
                new Point(endX, StripBottom)
            ], isStroked: true, isSmoothJoin: false);
        }
        shape.Freeze();

        var fill = selected ? theme.SelectedFlagFill : theme.FlagFill;
        var border = emphasized ? ActiveFlagBorder : (selected ? theme.SelectedFlagBorder : theme.FlagBorder);
        drawing.DrawGeometry(fill, border, shape);
        if (emphasized)
            drawing.DrawGeometry(ActiveFlagOverlay, null, shape);

        if (width >= 9)
        {
            double cx = (endX + tipBaseX) / 2.0;
            var chevron = new StreamGeometry();
            using (var path = chevron.Open())
            {
                path.BeginFigure(new Point(cx + 1.2, StripMidY - 2.6), isFilled: false, isClosed: false);
                path.PolyLineTo([
                    new Point(cx - 1.6, StripMidY),
                    new Point(cx + 1.2, StripMidY + 2.6)
                ], isStroked: true, isSmoothJoin: false);
            }
            chevron.Freeze();
            var chevronPen = new Pen(selected ? EndChevronBrush : theme.EndAccent, 1.3);
            chevronPen.Freeze();
            drawing.DrawGeometry(null, chevronPen, chevron);
        }
    }

    private static bool IsMarkerVisible(double startX, double? endX, double width)
    {
        double max = endX.HasValue ? Math.Max(startX, endX.Value) : startX;
        double min = endX.HasValue ? Math.Min(startX, endX.Value) : startX;
        return max >= -24 && min <= width + 24;
    }

    private static bool HasNearbyStart(HashSet<int> startPixels, double x)
    {
        int rounded = (int)Math.Round(x);
        return startPixels.Contains(rounded) || startPixels.Contains(rounded - 1) || startPixels.Contains(rounded + 1);
    }

    private static FormattedText CreateBadgeText(int number, Typeface typeface, Brush foreground, double dpi) =>
        new(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, typeface, 9.5, foreground, dpi);

    private static DrawingBrush CreateHatchBrush(byte alpha, byte red, byte green, byte blue, double thickness)
    {
        var pen = MakePen(alpha, red, green, blue, thickness);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawLine(pen, new Point(0, 7), new Point(7, 0));
            dc.DrawLine(pen, new Point(-1, 1), new Point(1, -1));
            dc.DrawLine(pen, new Point(6, 8), new Point(8, 6));
        }
        group.Freeze();

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 7, 7),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 7, 7),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }

    private static StreamGeometry BuildEnvelope(AudioWaveform wave, int lane, double width, double middle, double scale,
        WaveformViewport viewport)
    {
        double firstPeak = viewport.Start * wave.PeakExtent;
        double visiblePeaks = viewport.Length * wave.PeakExtent;
        int columns = Math.Max(1, (int)Math.Ceiling(Math.Min(width, visiblePeaks)));
        var highs = new Point[columns + 1];
        var lows = new Point[columns + 1];
        for (int column = 0; column < columns; column++)
        {
            int first = (int)Math.Floor(firstPeak + visiblePeaks * column / columns);
            int end = Math.Min(wave.Count, (int)Math.Ceiling(firstPeak + visiblePeaks * (column + 1) / columns));
            float upper = 0;
            float lower = 0;
            for (int index = first; index < end; index++)
            {
                upper = Math.Max(upper, wave.Maximum[lane][index]);
                lower = Math.Min(lower, wave.Minimum[lane][index]);
            }

            double x = (double)column / columns * width;
            highs[column] = new Point(x, middle - upper * scale);
            lows[column] = new Point(x, middle - lower * scale);
        }
        highs[columns] = new Point(width, highs[columns - 1].Y);
        lows[columns] = new Point(width, lows[columns - 1].Y);

        var envelope = new StreamGeometry();
        using (var path = envelope.Open())
        {
            path.BeginFigure(highs[0], isFilled: true, isClosed: true);
            for (int index = 1; index <= columns; index++)
                path.LineTo(highs[index], isStroked: false, isSmoothJoin: false);
            for (int index = columns; index >= 0; index--)
                path.LineTo(lows[index], isStroked: false, isSmoothJoin: false);
        }
        envelope.Freeze();
        return envelope;
    }

    private static SolidColorBrush MakeBrush(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(byte alpha, byte red, byte green, byte blue, double thickness, DashStyle? dashStyle = null)
    {
        var pen = new Pen(MakeBrush(alpha, red, green, blue), thickness);
        if (dashStyle is not null)
            pen.DashStyle = dashStyle;
        pen.Freeze();
        return pen;
    }
}
