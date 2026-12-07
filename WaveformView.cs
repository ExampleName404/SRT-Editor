using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace SrtEditor;

public readonly record struct WaveformCueMarker(Guid Id, int Number, double StartMs, double? EndMs);

public sealed class WaveformView : FrameworkElement
{
    public static readonly DependencyProperty WaveformProperty = DependencyProperty.Register(
        nameof(Waveform), typeof(AudioWaveform), typeof(WaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(WaveformView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double MarkerStripHeight = 17;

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
    private static readonly Brush CueSpanBrush = MakeBrush(20, 100, 210, 255);
    private static readonly Brush SelectedCueSpanBrush = MakeBrush(44, 10, 132, 255);
    private static readonly Brush SelectedCueTopBarBrush = MakeBrush(230, 56, 189, 248);
    private static readonly Pen CueStartPen = MakePen(185, 139, 216, 255, 1);
    private static readonly Pen SelectedCueStartPen = MakePen(255, 56, 189, 248, 1.5);
    private static readonly Pen CueEndPen = MakePen(95, 174, 174, 188, 1, DashStyles.Dash);
    private static readonly Pen SelectedCueEndPen = MakePen(200, 90, 200, 250, 1.2, DashStyles.Dash);
    private static readonly Brush BadgeFill = MakeBrush(215, 22, 26, 36);
    private static readonly Pen BadgeBorder = MakePen(120, 90, 200, 250, 0.8);
    private static readonly Brush BadgeTextBrush = MakeBrush(240, 245, 248, 255);
    private static readonly Brush SelectedBadgeFill = MakeBrush(242, 10, 132, 255);
    private static readonly Pen SelectedBadgeBorder = MakePen(185, 255, 255, 255, 1);
    private static readonly Brush SelectedBadgeTextBrush = MakeBrush(255, 255, 255, 255);

    private AudioWaveform? renderedWave;
    private Size renderedSize;
    private double renderedTopInset;
    private WaveformViewport viewport = WaveformViewport.Full;
    private DrawingGroup? cachedDrawing;

    private WaveformCueMarker[] markers = [];
    private double durationMs;
    private Guid? selectedMarkerId;
    private Size renderedMarkerSize;
    private double renderedMarkerDpi;
    private DrawingGroup? cachedMarkers;

    public WaveformView() => IsEnabledChanged += (_, _) => InvalidateVisual();

    internal IReadOnlyList<WaveformCueMarker> Markers => markers;
    internal Guid? SelectedMarkerId => selectedMarkerId;
    internal double DurationMs => durationMs;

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
            {
                renderedMarkerSize = size;
                renderedMarkerDpi = dpi;
                cachedMarkers = DrawMarkers(markers, durationMs, selectedMarkerId, size, viewport, topInset, dpi);
            }
            context.DrawDrawing(cachedMarkers);
        }

        if (IsEnabled && viewport.Contains(Progress))
            DrawPlayhead(context, x, size.Height);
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
        Size size, WaveformViewport viewport, double topInset, double dpi)
    {
        var result = new DrawingGroup();
        var clip = new RectangleGeometry(new Rect(size));
        clip.Freeze();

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

            double lastBadgeRight = double.NegativeInfinity;
            WaveformCueMarker? selected = null;

            foreach (var marker in markers)
            {
                if (selectedId.HasValue && marker.Id == selectedId.Value)
                {
                    selected = marker;
                    continue;
                }

                double startX = viewport.ToView(marker.StartMs / durationMs) * size.Width;
                double? endX = marker.EndMs is { } endMs
                    ? viewport.ToView(endMs / durationMs) * size.Width
                    : null;

                if (!IsMarkerVisible(startX, endX, size.Width))
                    continue;

                if (endX is { } ex)
                {
                    double left = Math.Clamp(startX, 0, size.Width);
                    double right = Math.Clamp(ex, 0, size.Width);
                    if (right > left)
                        drawing.DrawRectangle(CueSpanBrush, null, new Rect(left, topInset, right - left, Math.Max(0, size.Height - topInset)));

                    if (ex >= 0 && ex <= size.Width && !HasNearbyStart(startPixels, ex))
                        drawing.DrawLine(CueEndPen, new Point(ex, topInset), new Point(ex, size.Height));
                }

                if (startX >= 0 && startX <= size.Width)
                {
                    double lineTop = topInset > 0 ? topInset - 2 : 0;
                    drawing.DrawLine(CueStartPen, new Point(startX, lineTop), new Point(startX, size.Height));

                    if (topInset > 0)
                    {
                        var text = CreateBadgeText(marker.Number, MarkerTypeface, BadgeTextBrush, dpi);
                        double badgeWidth = Math.Max(14, text.Width + 8);
                        double badgeX = Math.Clamp(startX, 1, Math.Max(1, size.Width - badgeWidth - 1));
                        if (badgeX >= lastBadgeRight + 2)
                        {
                            DrawBadge(drawing, text, badgeX, badgeWidth, BadgeFill, BadgeBorder);
                            lastBadgeRight = badgeX + badgeWidth;
                        }
                    }
                }
            }

            if (selected is { } active)
            {
                double startX = viewport.ToView(active.StartMs / durationMs) * size.Width;
                double? endX = active.EndMs is { } endMs
                    ? viewport.ToView(endMs / durationMs) * size.Width
                    : null;

                if (IsMarkerVisible(startX, endX, size.Width))
                {
                    if (endX is { } ex)
                    {
                        double left = Math.Clamp(startX, 0, size.Width);
                        double right = Math.Clamp(ex, 0, size.Width);
                        if (right > left)
                        {
                            drawing.DrawRectangle(SelectedCueSpanBrush, null,
                                new Rect(left, topInset, right - left, Math.Max(0, size.Height - topInset)));
                            drawing.DrawRectangle(SelectedCueTopBarBrush, null,
                                new Rect(left, topInset, right - left, 2));
                        }

                        if (ex >= 0 && ex <= size.Width)
                            drawing.DrawLine(SelectedCueEndPen, new Point(ex, topInset), new Point(ex, size.Height));
                    }

                    if (startX >= 0 && startX <= size.Width)
                    {
                        double lineTop = topInset > 0 ? topInset - 2 : 0;
                        drawing.DrawLine(SelectedCueStartPen, new Point(startX, lineTop), new Point(startX, size.Height));

                        if (topInset > 0)
                        {
                            var text = CreateBadgeText(active.Number, SelectedMarkerTypeface, SelectedBadgeTextBrush, dpi);
                            double badgeWidth = Math.Max(16, text.Width + 9);
                            double badgeX = Math.Clamp(startX, 1, Math.Max(1, size.Width - badgeWidth - 1));
                            DrawBadge(drawing, text, badgeX, badgeWidth, SelectedBadgeFill, SelectedBadgeBorder);
                        }
                    }
                }
            }

            drawing.Pop();
        }

        result.Freeze();
        return result;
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
            FlowDirection.LeftToRight, typeface, 10, foreground, dpi);

    private static void DrawBadge(DrawingContext drawing, FormattedText text, double badgeX, double badgeWidth,
        Brush fill, Pen border)
    {
        const double badgeY = 1.5;
        const double badgeHeight = 13.5;
        drawing.DrawRoundedRectangle(fill, border, new Rect(badgeX, badgeY, badgeWidth, badgeHeight), 4.5, 4.5);
        double textX = badgeX + (badgeWidth - text.Width) / 2;
        double textY = badgeY + Math.Max(0, (badgeHeight - text.Height) / 2) - 0.5;
        drawing.DrawText(text, new Point(textX, textY));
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
