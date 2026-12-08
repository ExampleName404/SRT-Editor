using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SrtEditor;

internal readonly record struct FlyingLogoPalette(
    Color Card,
    Color Accent,
    Color AccentHover,
    Color Warning,
    Color Success)
{
    public static FlyingLogoPalette Default { get; } = new(
        Color.FromRgb(28, 34, 48),
        Colors.DeepSkyBlue,
        Colors.LightSkyBlue,
        Colors.Gold,
        Colors.LightGreen);
}

internal sealed class FlyingLogoSession
{
    private readonly object gate = new();
    private Dispatcher? dispatcher;
    private FlyingLogoWindow? window;
    private bool aborted;

    internal bool IsAborted
    {
        get
        {
            lock (gate)
                return aborted;
        }
    }

    internal bool Attach(Dispatcher windowDispatcher, FlyingLogoWindow flyingWindow)
    {
        lock (gate)
        {
            if (aborted)
                return false;

            dispatcher = windowDispatcher;
            window = flyingWindow;
            return true;
        }
    }

    public void BonkMidAir()
    {
        Dispatcher? targetDispatcher;
        FlyingLogoWindow? targetWindow;
        lock (gate)
        {
            if (aborted || dispatcher is null || window is null)
                return;

            targetDispatcher = dispatcher;
            targetWindow = window;
        }

        if (targetDispatcher.HasShutdownStarted || targetDispatcher.HasShutdownFinished)
            return;

        _ = targetDispatcher.BeginInvoke(() => targetWindow.BonkMidAir());
    }

    public void AbortAndClose()
    {
        Dispatcher? targetDispatcher;
        FlyingLogoWindow? targetWindow;
        lock (gate)
        {
            if (aborted)
                return;

            aborted = true;
            targetDispatcher = dispatcher;
            targetWindow = window;
            dispatcher = null;
            window = null;
        }

        if (targetDispatcher is null || targetWindow is null ||
            targetDispatcher.HasShutdownStarted || targetDispatcher.HasShutdownFinished)
        {
            return;
        }

        _ = targetDispatcher.BeginInvoke(() => targetWindow.AbortAndClose());
    }

    internal void Clear()
    {
        lock (gate)
        {
            dispatcher = null;
            window = null;
        }
    }
}

internal sealed class FlyingLogoWindow : Window
{
    internal const double WindowSize = 104.0;
    internal const double BadgeSize = 56.0;
    internal const double BadgeInset = (WindowSize - BadgeSize) / 2.0;
    internal const double FreeFlightDurationSeconds = 5.6;

    private const double ReturnDurationSeconds = 0.65;
    private const double MaxFlightDurationSeconds = 9.5;
    private const double MinSpeedPxPerSec = 2100.0;
    private const double MaxSpeedPxPerSec = 3800.0;

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private static readonly IEasingFunction BounceEase = CreateEase();

    private readonly Canvas sparkleCanvas;
    private readonly Border badgeBorder;
    private readonly ScaleTransform badgeScale;
    private readonly RotateTransform badgeRotate;
    private readonly Brush badgeBackgroundBrush;
    private readonly Brush badgeBorderBrush;
    private readonly Brush[] sparkPalette;
    private readonly DispatcherTimer frameTimer;
    private readonly Func<Point?>? resolveHomeOrigin;
    private readonly Rect workArea;

    private IntPtr cachedHwnd;
    private double cachedDpiScaleX = 1.0;
    private double cachedDpiScaleY = 1.0;
    private bool ownsThreadDispatcher;
    private double posX;
    private double posY;
    private double velX;
    private double velY;
    private double spinVelocity;
    private double currentAngle;
    private double freeFlightDuration = FreeFlightDurationSeconds;
    private double elapsedSeconds;
    private double returnElapsed;
    private double returnStartX;
    private double returnStartY;
    private double returnStartAngle;
    private double returnTargetAngle;
    private long lastTickTimestamp;
    private bool returning;
    private bool timerRunning;
    private bool finishedOrAborted;

    public int BounceCount { get; private set; }

    public event Action<int>? FlightCompleted;

    internal static FlyingLogoSession LaunchDetached(
        BitmapSource? iconSource,
        Point initialBadgeOrigin,
        double initialAngle,
        double initialAngularVelocity,
        Rect monitorWorkArea,
        FlyingLogoPalette palette,
        Func<Point?>? resolveHomeOrigin,
        Action<FlyingLogoSession, int>? onCompleted)
    {
        var session = new FlyingLogoSession();
        BitmapSource? safeIcon = iconSource is { IsFrozen: true } ? iconSource : null;
        var thread = new Thread(() =>
        {
            Dispatcher threadDispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                if (session.IsAborted)
                    return;

                var overlay = new FlyingLogoWindow(
                    safeIcon,
                    initialBadgeOrigin,
                    initialAngle,
                    initialAngularVelocity,
                    monitorWorkArea,
                    resolveHomeOrigin,
                    palette)
                {
                    ownsThreadDispatcher = true
                };

                overlay.FlightCompleted += bounces =>
                {
                    session.Clear();
                    onCompleted?.Invoke(session, bounces);
                };

                if (!session.Attach(threadDispatcher, overlay))
                {
                    overlay.AbortAndClose();
                    return;
                }

                overlay.StartFlight();
                Dispatcher.Run();
            }
            finally
            {
                session.Clear();
            }
        })
        {
            IsBackground = true,
            Name = "SrtEditor.FlyingLogo"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return session;
    }

    internal FlyingLogoWindow(
        BitmapSource? iconSource,
        Point initialBadgeOrigin,
        double initialAngle,
        double initialAngularVelocity,
        Rect monitorWorkArea,
        Func<Point?>? resolveHomeOrigin = null,
        FlyingLogoPalette? palette = null)
    {
        this.resolveHomeOrigin = resolveHomeOrigin;
        workArea = monitorWorkArea.Width > BadgeSize && monitorWorkArea.Height > BadgeSize
            ? monitorWorkArea
            : SystemParameters.WorkArea;

        FlyingLogoPalette resolvedPalette = palette ?? FlyingLogoPalette.Default;
        badgeBackgroundBrush = CreateFrozenBrush(resolvedPalette.Card);
        badgeBorderBrush = CreateFrozenBrush(resolvedPalette.Accent);
        sparkPalette =
        [
            badgeBorderBrush,
            CreateFrozenBrush(resolvedPalette.AccentHover),
            CreateFrozenBrush(resolvedPalette.Warning),
            CreateFrozenBrush(resolvedPalette.Success)
        ];

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = WindowSize;
        Height = WindowSize;

        posX = initialBadgeOrigin.X - BadgeInset;
        posY = initialBadgeOrigin.Y - BadgeInset;
        Left = posX;
        Top = posY;

        currentAngle = initialAngle;
        spinVelocity = Math.Max(Math.Abs(initialAngularVelocity) * 1.15, 2600.0);

        // Launch at high speed scaled by spin energy so desktop flight matches the furious spin.
        var random = Random.Shared;
        double dirX = initialBadgeOrigin.X > workArea.Left + workArea.Width * 0.55 ? -1.0 : 1.0;
        double dirY = initialBadgeOrigin.Y > workArea.Top + workArea.Height * 0.45 ? -1.0 : 0.85;
        double spinScale = Math.Clamp(Math.Abs(initialAngularVelocity) / 2200.0, 1.0, 1.45);
        velX = dirX * random.Next(1750, 2200) * spinScale;
        velY = dirY * random.Next(1450, 1900) * spinScale;
        ClampSpeed();

        sparkleCanvas = new Canvas
        {
            IsHitTestVisible = false,
            ClipToBounds = false
        };

        badgeScale = new ScaleTransform(1.0, 1.0);
        badgeRotate = new RotateTransform(currentAngle);
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(badgeScale);
        transformGroup.Children.Add(badgeRotate);

        var logoImage = new Image
        {
            Source = iconSource is { IsFrozen: true } ? iconSource : null,
            Width = 46,
            Height = 46,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(logoImage, BitmapScalingMode.Fant);

        badgeBorder = new Border
        {
            Width = BadgeSize,
            Height = BadgeSize,
            Margin = new Thickness(BadgeInset),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(4),
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = transformGroup,
            Background = badgeBackgroundBrush,
            BorderBrush = badgeBorderBrush,
            Child = logoImage,
            ToolTip = "Кликни, чтобы подбить на лету!"
        };
        badgeBorder.MouseLeftButtonDown += (_, e) =>
        {
            BonkMidAir();
            e.Handled = true;
        };

        var root = new Grid();
        root.Children.Add(sparkleCanvas);
        root.Children.Add(badgeBorder);
        Content = root;

        frameTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        frameTimer.Tick += OnFrameTick;
    }

    public void StartFlight()
    {
        if (finishedOrAborted || timerRunning)
            return;

        Show();
        lastTickTimestamp = Stopwatch.GetTimestamp();
        frameTimer.Start();
        timerRunning = true;
    }

    public void BonkMidAir()
    {
        if (finishedOrAborted)
            return;

        var random = Random.Shared;
        velX = (velX >= 0 ? -1.0 : 1.0) * random.Next(1950, 2650);
        velY = -Math.Max(1750.0, Math.Abs(velY) + 380.0);
        ClampSpeed();
        spinVelocity = Math.Min(spinVelocity + 720.0, 5400.0);

        if (!returning)
            freeFlightDuration = Math.Min(MaxFlightDurationSeconds, Math.Max(freeFlightDuration, elapsedSeconds + 1.35));

        TriggerSquash(horizontalImpact: false);
        SpawnImpactSparks();
    }

    public void AbortAndClose()
    {
        if (finishedOrAborted)
            return;

        finishedOrAborted = true;
        StopFrameTimer();
        sparkleCanvas.Children.Clear();
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        cachedHwnd = new WindowInteropHelper(this).Handle;
        if (cachedHwnd == IntPtr.Zero)
            return;

        nint currentStyle = GetWindowLongPtr(cachedHwnd, GwlExStyle);
        SetWindowLongPtr(cachedHwnd, GwlExStyle, currentStyle | WsExToolWindow | WsExNoActivate);
        UpdateDpiScale(VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateDpiScale(newDpi);
    }

    protected override void OnClosed(EventArgs e)
    {
        StopFrameTimer();
        sparkleCanvas.Children.Clear();
        cachedHwnd = IntPtr.Zero;
        base.OnClosed(e);

        if (ownsThreadDispatcher && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
    }

    internal bool StepPhysicsCore(double dtSeconds, Rect bounds, Func<Point?>? homeResolver = null)
    {
        if (finishedOrAborted || dtSeconds <= 0)
            return !finishedOrAborted;

        double dt = Math.Min(dtSeconds, 0.05);

        if (!returning)
        {
            elapsedSeconds += dt;
            posX += velX * dt;
            posY += velY * dt;

            currentAngle += spinVelocity * dt;
            spinVelocity = Math.Max(1850.0, spinVelocity * Math.Exp(-0.14 * dt));

            double minX = bounds.Left - BadgeInset;
            double maxX = Math.Max(minX, bounds.Right - BadgeInset - BadgeSize);
            double minY = bounds.Top - BadgeInset;
            double maxY = Math.Max(minY, bounds.Bottom - BadgeInset - BadgeSize);

            bool bouncedX = false;
            bool bouncedY = false;

            if (posX <= minX)
            {
                posX = minX;
                velX = Math.Abs(velX);
                bouncedX = true;
            }
            else if (posX >= maxX)
            {
                posX = maxX;
                velX = -Math.Abs(velX);
                bouncedX = true;
            }

            if (posY <= minY)
            {
                posY = minY;
                velY = Math.Abs(velY);
                bouncedY = true;
            }
            else if (posY >= maxY)
            {
                posY = maxY;
                velY = -Math.Abs(velY);
                bouncedY = true;
            }

            if (bouncedX || bouncedY)
            {
                BounceCount++;
                var random = Random.Shared;
                if (bouncedX)
                    velY += random.Next(-220, 221);
                if (bouncedY)
                    velX += random.Next(-220, 221);
                velX *= 1.03;
                velY *= 1.03;
                ClampSpeed();
                spinVelocity = Math.Min(spinVelocity + 260.0, 5400.0);

                TriggerSquash(horizontalImpact: bouncedX && !bouncedY);
                SpawnImpactSparks();
            }

            if (elapsedSeconds >= freeFlightDuration)
            {
                returning = true;
                returnElapsed = 0.0;
                returnStartX = posX;
                returnStartY = posY;
                returnStartAngle = currentAngle;
                double turns = Math.Ceiling(currentAngle / 360.0);
                returnTargetAngle = Math.Max(currentAngle + 180.0, turns * 360.0);
            }
        }
        else
        {
            returnElapsed += dt;
            double progress = Math.Clamp(returnElapsed / ReturnDurationSeconds, 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - progress, 3.0);

            currentAngle = returnStartAngle + (returnTargetAngle - returnStartAngle) * ease;
            if ((homeResolver ?? resolveHomeOrigin)?.Invoke() is { } homeOrigin)
            {
                double targetX = homeOrigin.X - BadgeInset;
                double targetY = homeOrigin.Y - BadgeInset;
                posX = returnStartX + (targetX - returnStartX) * ease;
                posY = returnStartY + (targetY - returnStartY) * ease;
                Opacity = 1.0;
            }
            else
            {
                posX += velX * dt * (1.0 - ease) * 0.25;
                posY += velY * dt * (1.0 - ease) * 0.25;
                Opacity = Math.Max(0.0, 1.0 - ease);
            }

            if (progress >= 1.0)
            {
                finishedOrAborted = true;
                return false;
            }
        }

        badgeRotate.Angle = currentAngle % 360.0;
        ApplyWindowPosition(posX, posY);

        return true;
    }

    private void OnFrameTick(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (double)(now - lastTickTimestamp) / Stopwatch.Frequency;
        lastTickTimestamp = now;

        if (!StepPhysicsCore(dt, workArea, resolveHomeOrigin))
        {
            StopFrameTimer();
            int bounces = BounceCount;
            Close();
            FlightCompleted?.Invoke(bounces);
        }
    }

    private void StopFrameTimer()
    {
        if (!timerRunning)
            return;

        frameTimer.Stop();
        timerRunning = false;
    }

    private void UpdateDpiScale(DpiScale dpi)
    {
        cachedDpiScaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        cachedDpiScaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
    }

    private void ApplyWindowPosition(double dipX, double dipY)
    {
        if (!IsLoaded || !IsVisible)
            return;

        if (cachedHwnd != IntPtr.Zero)
        {
            int deviceX = (int)Math.Round(dipX * cachedDpiScaleX);
            int deviceY = (int)Math.Round(dipY * cachedDpiScaleY);
            _ = SetWindowPos(cachedHwnd, IntPtr.Zero, deviceX, deviceY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            return;
        }

        Left = dipX;
        Top = dipY;
    }

    private void ClampSpeed()
    {
        double speed = Math.Sqrt(velX * velX + velY * velY);
        if (speed <= 1e-6)
        {
            velX = MinSpeedPxPerSec;
            velY = -MinSpeedPxPerSec * 0.7;
            return;
        }

        if (speed < MinSpeedPxPerSec || speed > MaxSpeedPxPerSec)
        {
            double clamped = Math.Clamp(speed, MinSpeedPxPerSec, MaxSpeedPxPerSec);
            double scale = clamped / speed;
            velX *= scale;
            velY *= scale;
        }
    }

    private void TriggerSquash(bool horizontalImpact)
    {
        if (!IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation)
            return;

        double targetX = horizontalImpact ? 0.74 : 1.28;
        double targetY = horizontalImpact ? 1.28 : 0.74;

        var animX = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animX.KeyFrames.Add(new EasingDoubleKeyFrame(targetX, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55)), BounceEase));
        animX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(185)), BounceEase));

        var animY = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animY.KeyFrames.Add(new EasingDoubleKeyFrame(targetY, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55)), BounceEase));
        animY.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(185)), BounceEase));

        badgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, animX, HandoffBehavior.SnapshotAndReplace);
        badgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, animY, HandoffBehavior.SnapshotAndReplace);
    }

    private void SpawnImpactSparks()
    {
        if (!IsLoaded || !IsVisible || !SystemParameters.ClientAreaAnimation || sparkleCanvas.Children.Count > 48)
            return;

        var random = Random.Shared;
        const int count = 8;
        for (int index = 0; index < count; index++)
        {
            double size = random.Next(4, 7);
            var spark = new System.Windows.Shapes.Ellipse
            {
                Width = size,
                Height = size,
                Fill = sparkPalette[(index + BounceCount) % sparkPalette.Length],
                IsHitTestVisible = false
            };
            var translate = new TranslateTransform();
            spark.RenderTransform = translate;

            double center = WindowSize * 0.5 - size * 0.5;
            Canvas.SetLeft(spark, center);
            Canvas.SetTop(spark, center);
            sparkleCanvas.Children.Add(spark);

            double angleRad = (Math.PI * 2.0 * index / count) + random.NextDouble() * 0.6;
            double distance = random.Next(26, 46);
            var duration = TimeSpan.FromMilliseconds(random.Next(260, 420));

            translate.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, Math.Cos(angleRad) * distance, duration) { EasingFunction = BounceEase });
            translate.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, Math.Sin(angleRad) * distance, duration) { EasingFunction = BounceEase });

            var fade = new DoubleAnimation(0.95, 0.0, duration) { EasingFunction = BounceEase };
            var captured = spark;
            fade.Completed += (_, _) => sparkleCanvas.Children.Remove(captured);
            spark.BeginAnimation(OpacityProperty, fade);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static IEasingFunction CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static nint GetWindowLongPtr(IntPtr hwnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, nIndex) : GetWindowLong32(hwnd, nIndex);

    private static nint SetWindowLongPtr(IntPtr hwnd, int nIndex, nint dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, nIndex, dwNewLong) : SetWindowLong32(hwnd, nIndex, dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern nint GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr64(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern nint SetWindowLong32(IntPtr hWnd, int nIndex, nint dwNewLong);
}
