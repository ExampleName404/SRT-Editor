using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace SrtEditor;

internal sealed class FlyingLogoWindow : Window
{
    internal const double WindowSize = 104.0;
    internal const double BadgeSize = 56.0;
    internal const double BadgeInset = (WindowSize - BadgeSize) / 2.0;
    internal const double FreeFlightDurationSeconds = 5.6;

    private const double ReturnDurationSeconds = 0.95;
    private const double MaxFlightDurationSeconds = 9.5;
    private const double MinSpeedPxPerSec = 760.0;
    private const double MaxSpeedPxPerSec = 1480.0;

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private static readonly IEasingFunction BounceEase = CreateEase();

    private readonly Canvas sparkleCanvas;
    private readonly Border badgeBorder;
    private readonly ScaleTransform badgeScale;
    private readonly RotateTransform badgeRotate;
    private readonly Func<Point?>? resolveHomeOrigin;
    private readonly Rect workArea;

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
    private bool renderingHooked;
    private bool finishedOrAborted;

    public int BounceCount { get; private set; }

    public event Action<int>? FlightCompleted;

    internal FlyingLogoWindow(
        BitmapSource? iconSource,
        Point initialBadgeOrigin,
        double initialAngle,
        double initialAngularVelocity,
        Rect monitorWorkArea,
        Func<Point?>? resolveHomeOrigin = null)
    {
        this.resolveHomeOrigin = resolveHomeOrigin;
        workArea = monitorWorkArea.Width > BadgeSize && monitorWorkArea.Height > BadgeSize
            ? monitorWorkArea
            : SystemParameters.WorkArea;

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
        spinVelocity = Math.Max(Math.Abs(initialAngularVelocity), 1650.0);

        // Launch slightly biased away from the badge's current side of the screen so it travels across the desktop cleanly.
        var random = Random.Shared;
        double dirX = initialBadgeOrigin.X > workArea.Left + workArea.Width * 0.55 ? -1.0 : 1.0;
        double dirY = initialBadgeOrigin.Y > workArea.Top + workArea.Height * 0.45 ? -1.0 : 0.85;
        velX = dirX * random.Next(840, 1080);
        velY = dirY * random.Next(680, 940);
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
            Source = iconSource,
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
            Child = logoImage,
            ToolTip = "Кликни, чтобы подбить на лету!"
        };
        badgeBorder.SetResourceReference(Border.BackgroundProperty, "Card");
        badgeBorder.SetResourceReference(Border.BorderBrushProperty, "Accent");
        badgeBorder.MouseLeftButtonDown += (_, e) =>
        {
            BonkMidAir();
            e.Handled = true;
        };

        var root = new Grid();
        root.Children.Add(sparkleCanvas);
        root.Children.Add(badgeBorder);
        Content = root;
    }

    public void StartFlight()
    {
        if (finishedOrAborted || renderingHooked)
            return;

        Show();
        lastTickTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
        renderingHooked = true;
    }

    public void BonkMidAir()
    {
        if (finishedOrAborted)
            return;

        var random = Random.Shared;
        velX = (velX >= 0 ? -1.0 : 1.0) * random.Next(880, 1240);
        velY = -Math.Max(780.0, Math.Abs(velY) + 220.0);
        ClampSpeed();
        spinVelocity = Math.Min(spinVelocity + 520.0, 4200.0);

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
        UnhookRendering();
        sparkleCanvas.Children.Clear();
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        nint currentStyle = GetWindowLongPtr(hwnd, GwlExStyle);
        SetWindowLongPtr(hwnd, GwlExStyle, currentStyle | WsExToolWindow | WsExNoActivate);
    }

    protected override void OnClosed(EventArgs e)
    {
        UnhookRendering();
        sparkleCanvas.Children.Clear();
        base.OnClosed(e);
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
            spinVelocity = Math.Max(920.0, spinVelocity * Math.Exp(-0.18 * dt));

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
                    velY += random.Next(-110, 111);
                if (bouncedY)
                    velX += random.Next(-110, 111);
                ClampSpeed();
                spinVelocity = Math.Min(spinVelocity + 130.0, 3800.0);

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
        if (IsLoaded && IsVisible)
        {
            Left = posX;
            Top = posY;
        }

        return true;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (double)(now - lastTickTimestamp) / Stopwatch.Frequency;
        lastTickTimestamp = now;

        if (!StepPhysicsCore(dt, workArea, resolveHomeOrigin))
        {
            UnhookRendering();
            int bounces = BounceCount;
            Close();
            FlightCompleted?.Invoke(bounces);
        }
    }

    private void UnhookRendering()
    {
        if (!renderingHooked)
            return;

        CompositionTarget.Rendering -= OnRendering;
        renderingHooked = false;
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

        double targetX = horizontalImpact ? 0.80 : 1.20;
        double targetY = horizontalImpact ? 1.20 : 0.80;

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

        Brush[] palette =
        [
            TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue,
            TryFindResource("AccentHover") as Brush ?? Brushes.LightSkyBlue,
            TryFindResource("Warning") as Brush ?? Brushes.Gold,
            TryFindResource("Success") as Brush ?? Brushes.LightGreen
        ];

        var random = Random.Shared;
        const int count = 6;
        for (int index = 0; index < count; index++)
        {
            double size = random.Next(4, 7);
            var spark = new System.Windows.Shapes.Ellipse
            {
                Width = size,
                Height = size,
                Fill = palette[(index + BounceCount) % palette.Length],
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern nint GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr64(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern nint SetWindowLong32(IntPtr hWnd, int nIndex, nint dwNewLong);
}
