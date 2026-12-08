using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace SrtEditor;

internal sealed class WindowPlacementTracker
{
    private readonly Window window;
    private readonly bool allowResize;
    private WindowBounds? lastNormalBounds;

    internal WindowPlacementTracker(Window window, bool allowResize, WindowBounds? initialNormalBounds)
    {
        this.window = window;
        this.allowResize = allowResize;
        lastNormalBounds = initialNormalBounds;
        window.LocationChanged += (_, _) => RecordNormalBounds();
        window.SizeChanged += (_, _) => RecordNormalBounds();
        window.StateChanged += (_, _) => RecordNormalBounds();
    }

    internal WindowBounds? CaptureBounds()
    {
        if (window.WindowState == WindowState.Normal)
        {
            if (!double.IsFinite(window.Left) || !double.IsFinite(window.Top) ||
                !TryReadCurrentSize(out double width, out double height))
                return null;

            var normal = new WindowBounds(window.Left, window.Top, width, height, false);
            lastNormalBounds = normal;
            return normal;
        }

        bool maximized = allowResize && window.WindowState == WindowState.Maximized;
        Rect restore = window.RestoreBounds;
        if (!restore.IsEmpty &&
            double.IsFinite(restore.Left) && double.IsFinite(restore.Top) &&
            double.IsFinite(restore.Width) && double.IsFinite(restore.Height) &&
            restore.Width > 0 && restore.Height > 0)
        {
            return new WindowBounds(restore.Left, restore.Top, restore.Width, restore.Height, maximized);
        }

        return lastNormalBounds is { } fallback
            ? fallback with { IsMaximized = maximized }
            : null;
    }

    private void RecordNormalBounds()
    {
        if (window.WindowState != WindowState.Normal ||
            !double.IsFinite(window.Left) || !double.IsFinite(window.Top))
            return;

        if (TryReadCurrentSize(out double width, out double height))
            lastNormalBounds = new WindowBounds(window.Left, window.Top, width, height, false);
    }

    private bool TryReadCurrentSize(out double width, out double height)
    {
        width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        if (window.Content is FrameworkElement content)
        {
            if ((!double.IsFinite(width) || width <= 0) && content.ActualWidth > 0)
                width = content.ActualWidth;
            if ((!double.IsFinite(height) || height <= 0) && content.ActualHeight > 0)
                height = content.ActualHeight;
        }

        return double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0;
    }
}

internal static class WindowPlacement
{
    internal const string MainKey = "main";
    internal const string SettingsKey = "settings";
    internal const string VersionsKey = "versions";
    internal const string TranscriptionKey = "transcription";

    private const int MonitorInfoPrimary = 1;

    internal static WindowPlacementTracker Attach(
        Window window,
        string key,
        bool allowResize,
        bool saveOnClose = true,
        Func<bool>? shouldSave = null)
    {
        WindowBounds? initialNormal = null;
        if (EditorPreferences.ReadWindowBounds(key) is { } saved)
        {
            double fallbackWidth = double.IsFinite(window.Width) && window.Width > 0
                ? window.Width
                : !allowResize && double.IsFinite(saved.Width) && saved.Width > 0
                    ? saved.Width
                    : Math.Max(window.MinWidth, 520);
            double fallbackHeight;
            if (double.IsFinite(window.Height) && window.Height > 0)
            {
                fallbackHeight = window.Height;
            }
            else if (!allowResize && double.IsFinite(saved.Height) && saved.Height > 0)
            {
                fallbackHeight = saved.Height;
            }
            else
            {
                double maxHeight = double.IsFinite(window.MaxHeight) && window.MaxHeight > 0 ? window.MaxHeight : 680;
                fallbackHeight = Math.Min(maxHeight, 680);
            }

            var clamped = ClampToWorkAreas(
                saved,
                GetMonitorWorkAreas(window),
                window.MinWidth,
                window.MinHeight,
                fallbackWidth,
                fallbackHeight,
                allowResize);

            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = clamped.Left;
            window.Top = clamped.Top;
            if (allowResize)
            {
                window.Width = clamped.Width;
                window.Height = clamped.Height;
                if (clamped.IsMaximized)
                {
                    void ApplyMaximized(object? sender, EventArgs args)
                    {
                        window.SourceInitialized -= ApplyMaximized;
                        window.WindowState = WindowState.Maximized;
                    }
                    window.SourceInitialized += ApplyMaximized;
                }
            }
            else
            {
                void ClampAutoSizedPosition(object? sender, EventArgs args)
                {
                    window.ContentRendered -= ClampAutoSizedPosition;
                    if (!double.IsFinite(window.Left) || !double.IsFinite(window.Top) ||
                        window.ActualWidth <= 0 || window.ActualHeight <= 0)
                        return;

                    var current = new WindowBounds(window.Left, window.Top, window.ActualWidth, window.ActualHeight, false);
                    var adjusted = ClampToWorkAreas(
                        current,
                        GetMonitorWorkAreas(window),
                        window.MinWidth,
                        window.MinHeight,
                        window.ActualWidth,
                        window.ActualHeight,
                        allowResize: false);
                    window.Left = adjusted.Left;
                    window.Top = adjusted.Top;
                }
                window.ContentRendered += ClampAutoSizedPosition;
            }

            initialNormal = clamped with { IsMaximized = false };
        }

        var tracker = new WindowPlacementTracker(window, allowResize, initialNormal);

        if (saveOnClose)
        {
            WindowBounds? closingBounds = null;

            void OnClosing(object? sender, CancelEventArgs args)
            {
                if (!args.Cancel)
                    closingBounds = tracker.CaptureBounds();
            }

            void OnClosed(object? sender, EventArgs args)
            {
                window.Closing -= OnClosing;
                window.Closed -= OnClosed;
                if (shouldSave?.Invoke() == false)
                    return;

                if ((closingBounds ?? tracker.CaptureBounds()) is { } bounds)
                    EditorPreferences.SaveWindowBounds(key, bounds);
            }

            window.Closing += OnClosing;
            window.Closed += OnClosed;
        }

        return tracker;
    }

    internal static WindowBounds ClampToWorkAreas(
        WindowBounds saved,
        IReadOnlyList<Rect> workAreas,
        double minWidth,
        double minHeight,
        double fallbackWidth,
        double fallbackHeight,
        bool allowResize)
    {
        double safeMinWidth = double.IsFinite(minWidth) && minWidth > 0 ? minWidth : 0;
        double safeMinHeight = double.IsFinite(minHeight) && minHeight > 0 ? minHeight : 0;
        double safeFallbackWidth = double.IsFinite(fallbackWidth) && fallbackWidth > 0
            ? Math.Max(safeMinWidth, fallbackWidth)
            : Math.Max(safeMinWidth, 400);
        double safeFallbackHeight = double.IsFinite(fallbackHeight) && fallbackHeight > 0
            ? Math.Max(safeMinHeight, fallbackHeight)
            : Math.Max(safeMinHeight, 300);

        double width;
        double height;
        bool maximized;
        if (allowResize)
        {
            width = double.IsFinite(saved.Width) && saved.Width > 0
                ? Math.Max(safeMinWidth, saved.Width)
                : safeFallbackWidth;
            height = double.IsFinite(saved.Height) && saved.Height > 0
                ? Math.Max(safeMinHeight, saved.Height)
                : safeFallbackHeight;
            maximized = saved.IsMaximized;
        }
        else
        {
            width = safeFallbackWidth;
            height = safeFallbackHeight;
            maximized = false;
        }

        bool hasFiniteOrigin = double.IsFinite(saved.Left) && double.IsFinite(saved.Top);
        if (workAreas.Count == 0)
            return new WindowBounds(hasFiniteOrigin ? saved.Left : 0, hasFiniteOrigin ? saved.Top : 0, width, height, maximized);

        Rect primary = default;
        bool hasValidArea = false;
        Rect? bestArea = null;
        double bestIntersectionArea = 0;
        Rect candidate = hasFiniteOrigin ? new Rect(saved.Left, saved.Top, width, height) : Rect.Empty;

        foreach (Rect area in workAreas)
        {
            if (area.Width <= 0 || area.Height <= 0)
                continue;

            if (!hasValidArea)
            {
                primary = area;
                hasValidArea = true;
            }

            if (!candidate.IsEmpty)
            {
                Rect intersection = Rect.Intersect(candidate, area);
                if (!intersection.IsEmpty)
                {
                    double intersectionArea = intersection.Width * intersection.Height;
                    if (intersectionArea > bestIntersectionArea)
                    {
                        bestIntersectionArea = intersectionArea;
                        bestArea = area;
                    }
                }
            }
        }

        if (!hasValidArea)
            return new WindowBounds(hasFiniteOrigin ? saved.Left : 0, hasFiniteOrigin ? saved.Top : 0, width, height, maximized);

        Rect target = bestArea ?? primary;
        if (allowResize)
        {
            double effectiveMinWidth = Math.Min(safeMinWidth, target.Width);
            double effectiveMinHeight = Math.Min(safeMinHeight, target.Height);
            width = Math.Clamp(width, effectiveMinWidth, target.Width);
            height = Math.Clamp(height, effectiveMinHeight, target.Height);
        }

        double left;
        double top;
        if (bestArea is null)
        {
            left = target.Left + Math.Max(0, (target.Width - width) / 2.0);
            top = target.Top + Math.Max(0, (target.Height - height) / 2.0);
        }
        else
        {
            double maxLeft = Math.Max(target.Left, target.Right - width);
            double maxTop = Math.Max(target.Top, target.Bottom - height);
            left = Math.Clamp(saved.Left, target.Left, maxLeft);
            top = Math.Clamp(saved.Top, target.Top, maxTop);
        }

        return new WindowBounds(left, top, width, height, maximized);
    }

    internal static IReadOnlyList<Rect> GetMonitorWorkAreas(Visual visual)
    {
        var dpi = VisualTreeHelper.GetDpi(visual);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var areas = new List<Rect>();
        try
        {
            MonitorEnumProc callback = (IntPtr hMonitor, IntPtr _, ref Win32Rect _, IntPtr _) =>
            {
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    var rc = info.rcWork;
                    double width = (rc.Right - rc.Left) / scaleX;
                    double height = (rc.Bottom - rc.Top) / scaleY;
                    if (width > 0 && height > 0)
                    {
                        var rect = new Rect(rc.Left / scaleX, rc.Top / scaleY, width, height);
                        if ((info.dwFlags & MonitorInfoPrimary) != 0)
                            areas.Insert(0, rect);
                        else
                            areas.Add(rect);
                    }
                }
                return true;
            };

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        if (areas.Count == 0)
            areas.Add(SystemParameters.WorkArea);

        return areas;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Win32Rect rcMonitor;
        public Win32Rect rcWork;
        public int dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Win32Rect lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
}
