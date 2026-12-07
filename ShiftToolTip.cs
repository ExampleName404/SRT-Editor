using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace SrtEditor;

internal static class ShiftToolTip
{
    private const int HoldDelayMs = 180;

    private static readonly ConditionalWeakTable<Window, WindowHook> Hooks = new();
    private static readonly DispatcherTimer HoldTimer = CreateHoldTimer();
    private static bool registered;
    private static WeakReference<Window>? pendingWindow;
    private static WeakReference<ToolTip>? activeNativeTip;
    private static ToolTip? manualTip;
    private static DependencyObject? manualOwner;
    private static Window? manualWindow;

    internal static Func<ModifierKeys> ModifiersProvider { get; set; } = static () => Keyboard.Modifiers;

    internal static Func<bool> MouseButtonDownProvider { get; set; } = static () =>
        Mouse.LeftButton == MouseButtonState.Pressed ||
        Mouse.RightButton == MouseButtonState.Pressed ||
        Mouse.MiddleButton == MouseButtonState.Pressed;

    internal static bool HasOpenManualTip => manualTip is { IsOpen: true };

    internal static bool CanOpenToolTip() =>
        ModifiersProvider() == ModifierKeys.Shift && !MouseButtonDownProvider();

    internal static void EnsureRegistered()
    {
        if (registered)
            return;

        registered = true;
        EventManager.RegisterClassHandler(typeof(UIElement), ToolTipService.ToolTipOpeningEvent,
            new ToolTipEventHandler(OnToolTipOpening));
        EventManager.RegisterClassHandler(typeof(ContentElement), ToolTipService.ToolTipOpeningEvent,
            new ToolTipEventHandler(OnToolTipOpening));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent,
            new RoutedEventHandler(OnToolTipOpened));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.ClosedEvent,
            new RoutedEventHandler(OnToolTipClosed));
    }

    internal static void Attach(Window window)
    {
        EnsureRegistered();
        if (!Hooks.TryGetValue(window, out _))
            Hooks.Add(window, new WindowHook(window));
    }

    internal static (DependencyObject Owner, object Content)? FindToolTipOwner(
        DependencyObject? start, DependencyObject boundary)
    {
        DependencyObject? current = start;
        while (current is not null)
        {
            if (ToolTipService.GetIsEnabled(current))
            {
                object? tip = ToolTipService.GetToolTip(current);
                if (IsDisplayableTip(tip) && IsElementEligibleForTip(current))
                    return (current, tip!);
            }

            if (ReferenceEquals(current, boundary))
                break;

            current = GetParent(current);
        }

        return null;
    }

    internal static bool TryShowForElement(DependencyObject? hovered, Window window)
    {
        if (!CanOpenToolTip() || FindToolTipOwner(hovered, window) is not { } found)
            return false;

        ShowManualTip(found.Owner, found.Content, window);
        return true;
    }

    internal static void HideAll()
    {
        StopPendingTimer();
        HideManualTip();
        HideActiveNativeTip();
    }

    private static DispatcherTimer CreateHoldTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(HoldDelayMs)
        };
        timer.Tick += OnHoldTimerTick;
        return timer;
    }

    private static void OnHoldTimerTick(object? sender, EventArgs e)
    {
        HoldTimer.Stop();
        var windowRef = pendingWindow;
        pendingWindow = null;

        if (windowRef is not { } wr || !wr.TryGetTarget(out var window) || !window.IsVisible || !CanOpenToolTip())
            return;

        if (activeNativeTip is { } tipRef && tipRef.TryGetTarget(out var native) && native.IsOpen)
            return;

        TryShowForElement(Mouse.DirectlyOver as DependencyObject, window);
    }

    private static void ScheduleHoldShow(Window window)
    {
        pendingWindow = new WeakReference<Window>(window);
        HoldTimer.Stop();
        HoldTimer.Start();
    }

    private static void StopPendingTimer()
    {
        HoldTimer.Stop();
        pendingWindow = null;
    }

    private static void HideForWindow(Window window)
    {
        if (pendingWindow is { } wr && wr.TryGetTarget(out var pending) && ReferenceEquals(pending, window))
            StopPendingTimer();

        if (ReferenceEquals(manualWindow, window))
            HideManualTip();

        HideActiveNativeTip();
    }

    private static void HideManualTip()
    {
        var tip = manualTip;
        manualTip = null;
        manualOwner = null;
        manualWindow = null;
        if (tip is { IsOpen: true })
            tip.IsOpen = false;
    }

    private static void HideActiveNativeTip()
    {
        if (activeNativeTip is { } tipRef && tipRef.TryGetTarget(out var tip) && tip.IsOpen)
            tip.IsOpen = false;
        activeNativeTip = null;
    }

    private static void ShowManualTip(DependencyObject owner, object content, Window window)
    {
        HideManualTip();
        HideActiveNativeTip();

        UIElement target = owner as UIElement ?? window;
        ToolTip tip = content as ToolTip ?? new ToolTip { Content = content };
        tip.PlacementTarget = target;
        tip.Placement = PlacementMode.Mouse;

        manualTip = tip;
        manualOwner = owner;
        manualWindow = window;
        tip.IsOpen = true;
    }

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (!CanOpenToolTip() || HasOpenManualTip)
            e.Handled = true;
    }

    private static void OnToolTipOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ToolTip tip || ReferenceEquals(tip, manualTip))
            return;

        if (!CanOpenToolTip())
        {
            tip.IsOpen = false;
            return;
        }

        activeNativeTip = new WeakReference<ToolTip>(tip);
    }

    private static void OnToolTipClosed(object sender, RoutedEventArgs e)
    {
        if (sender is not ToolTip tip)
            return;

        if (ReferenceEquals(tip, manualTip))
        {
            manualTip = null;
            manualOwner = null;
            manualWindow = null;
        }

        if (activeNativeTip?.TryGetTarget(out var tracked) == true && ReferenceEquals(tracked, tip))
            activeNativeTip = null;
    }

    private static bool IsDisplayableTip(object? tip) =>
        tip is not null && (tip is not string text || !string.IsNullOrWhiteSpace(text));

    private static bool IsElementEligibleForTip(DependencyObject element) => element switch
    {
        UIElement ui => ui.IsEnabled || ToolTipService.GetShowOnDisabled(ui),
        ContentElement ce => ce.IsEnabled || ToolTipService.GetShowOnDisabled(ce),
        _ => true
    };

    private static DependencyObject? GetParent(DependencyObject element) =>
        element is Visual or Visual3D
            ? VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private sealed class WindowHook
    {
        private readonly Window window;

        public WindowHook(Window window)
        {
            this.window = window;
            window.PreviewKeyDown += OnPreviewKeyDown;
            window.PreviewKeyUp += OnPreviewKeyUp;
            window.PreviewMouseDown += OnPreviewMouseDown;
            window.PreviewMouseMove += OnPreviewMouseMove;
            window.PreviewMouseWheel += OnPreviewMouseWheel;
            window.MouseLeave += OnMouseLeaveOrDeactivated;
            window.Deactivated += OnMouseLeaveOrDeactivated;
            window.Closed += OnClosed;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.LeftShift or Key.RightShift)
            {
                if (!e.IsRepeat && CanOpenToolTip() && !HasOpenManualTip)
                    ScheduleHoldShow(window);
            }
            else
            {
                HideAll();
            }
        }

        private void OnPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (!CanOpenToolTip())
                HideAll();
        }

        private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e) => HideAll();

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e) => HideAll();

        private void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (manualTip is not { IsOpen: true } || !ReferenceEquals(manualWindow, window))
                return;

            if (!CanOpenToolTip())
            {
                HideAll();
                return;
            }

            if (FindToolTipOwner(Mouse.DirectlyOver as DependencyObject, window) is not { } found)
                HideManualTip();
            else if (!ReferenceEquals(found.Owner, manualOwner))
                ShowManualTip(found.Owner, found.Content, window);
        }

        private void OnMouseLeaveOrDeactivated(object? sender, EventArgs e) => HideForWindow(window);

        private void OnClosed(object? sender, EventArgs e)
        {
            window.PreviewKeyDown -= OnPreviewKeyDown;
            window.PreviewKeyUp -= OnPreviewKeyUp;
            window.PreviewMouseDown -= OnPreviewMouseDown;
            window.PreviewMouseMove -= OnPreviewMouseMove;
            window.PreviewMouseWheel -= OnPreviewMouseWheel;
            window.MouseLeave -= OnMouseLeaveOrDeactivated;
            window.Deactivated -= OnMouseLeaveOrDeactivated;
            window.Closed -= OnClosed;
            HideForWindow(window);
            Hooks.Remove(window);
        }
    }
}
