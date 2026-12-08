using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SrtEditor;

internal static class LiquidGlassWindow
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtTransientWindow = 3; // Frosted Acrylic glass backdrop

    private static readonly IEasingFunction SmoothEase = CreateSmoothEase();

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    private static IEasingFunction CreateSmoothEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    public static void Apply(Window window)
    {
        ShiftToolTip.Attach(window);
        window.SourceInitialized += OnSourceInitialized;
        window.Loaded += OnWindowLoaded;
        ApplyTheme(window, AppTheme.Current);
    }

    internal static void AnimateReveal(UIElement element, double offsetY = 12, int durationMs = 210, double startOpacity = 0.0)
    {
        if (element.RenderTransform is not TranslateTransform translate)
        {
            translate = new TranslateTransform();
            element.RenderTransform = translate;
        }

        if (!SystemParameters.ClientAreaAnimation)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            element.Opacity = 1.0;
            translate.Y = 0.0;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        element.Opacity = 1.0;
        var opacityAnim = new DoubleAnimation(startOpacity, 1.0, new Duration(duration))
        {
            EasingFunction = SmoothEase,
            FillBehavior = FillBehavior.Stop
        };
        element.BeginAnimation(UIElement.OpacityProperty, opacityAnim);

        translate.Y = 0.0;
        var slideAnim = new DoubleAnimation(offsetY, 0.0, new Duration(duration))
        {
            EasingFunction = SmoothEase,
            FillBehavior = FillBehavior.Stop
        };
        translate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window { IsVisible: true, Content: UIElement root })
            AnimateReveal(root, offsetY: 5, durationMs: 200, startOpacity: 0.86);
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window window)
            ApplyTheme(window, AppTheme.Current);
    }

    internal static void ApplyTheme(Window window, AppThemeInfo theme)
    {
        window.SetResourceReference(Window.BackgroundProperty, "Canvas");

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                int dark = theme.IsDark ? 1 : 0;
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
            }

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                int round = DwmwcpRound;
                _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
            }

            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
                return;

            if (theme.UseGlassBackdrop)
            {
                var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                if (DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0)
                    return;

                int backdrop = DwmsbtTransientWindow;
                if (DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int)) != 0)
                    return;

                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                    target.BackgroundColor = Colors.Transparent;

                window.SetResourceReference(Window.BackgroundProperty, "GlassWindowBackdrop");
            }
            else
            {
                int backdrop = DwmsbtNone;
                _ = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));

                var margins = new Margins();
                _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                    target.BackgroundColor = theme.WindowFallbackColor;

                window.SetResourceReference(Window.BackgroundProperty, "Canvas");
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref Margins pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}
