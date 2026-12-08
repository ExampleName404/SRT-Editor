using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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

internal sealed record FlyingLogoSprite(int Width, int Height, byte[] Pixels);

internal sealed class FlyingLogoSession
{
    private int aborted;
    private int pendingBonks;

    internal bool IsAborted => Volatile.Read(ref aborted) != 0;

    public void BonkMidAir()
    {
        if (!IsAborted)
            Interlocked.Increment(ref pendingBonks);
    }

    internal int TakePendingBonks() => Interlocked.Exchange(ref pendingBonks, 0);

    public void AbortAndClose()
    {
        if (Interlocked.Exchange(ref aborted, 1) == 0)
            Interlocked.Exchange(ref pendingBonks, 0);
    }
}

internal sealed class FlyingLogoWindow
{
    internal const double WindowSize = 128.0;
    internal const double BadgeSize = 56.0;
    internal const double BadgeInset = (WindowSize - BadgeSize) / 2.0;
    internal const double FreeFlightDurationSeconds = 5.6;

    private const double ReturnDurationSeconds = 0.65;
    private const double MaxFlightDurationSeconds = 9.5;
    private const double MinSpeedPxPerSec = 2100.0;
    private const double MaxSpeedPxPerSec = 3800.0;
    private const double SquashPeakSeconds = 0.055;
    private const double SquashDurationSeconds = 0.185;
    private const int MaxSparks = 48;

    private const string WindowClassName = "SrtEditor.FlyingLogoOverlay";
    private const uint WsExTopMost = 0x00000008;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExNoActivate = 0x08000000;
    private const uint WsPopup = 0x80000000;
    private const uint UlwAlpha = 0x00000002;
    private const uint PmRemove = 0x0001;
    private const uint WmQuit = 0x0012;
    private const uint WmClose = 0x0010;
    private const uint WmSetCursor = 0x0020;
    private const uint WmMouseActivate = 0x0021;
    private const uint WmLButtonDown = 0x0201;
    private const int SwShowNoActivate = 4;
    private const int MaNoActivate = 3;
    private const int HtClient = 1;
    private const int IdcHand = 32649;
    private const int ErrorClassAlreadyExists = 1410;
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;

    private struct Spark
    {
        public double AngleRad;
        public double MaxDistance;
        public double Duration;
        public double Elapsed;
        public double Radius;
        public byte B;
        public byte G;
        public byte R;
    }

    private readonly FlyingLogoSprite sprite;
    private readonly Rect workArea;
    private readonly Func<Point?>? resolveHomeOrigin;
    private readonly double dpiScaleX;
    private readonly double dpiScaleY;
    private readonly (byte B, byte G, byte R)[] sparkColors;
    private readonly Spark[] sparks = new Spark[MaxSparks];

    private double posX;
    private double posY;
    private double velX;
    private double velY;
    private double spinVelocity;
    private double currentAngle;
    private double currentOpacity = 1.0;
    private double currentScaleX = 1.0;
    private double currentScaleY = 1.0;
    private double freeFlightDuration = FreeFlightDurationSeconds;
    private double elapsedSeconds;
    private double returnElapsed;
    private double returnStartX;
    private double returnStartY;
    private double returnStartAngle;
    private double returnTargetAngle;
    private bool squashActive;
    private bool squashHorizontal;
    private double squashElapsed;
    private int sparkCount;
    private bool returning;
    private bool finishedOrAborted;
    private int localAbortRequested;

    private static readonly object WindowClassGate = new();
    private static bool windowClassRegistered;
    private static readonly WndProcDelegate WindowProc = StaticWndProc;
    private static readonly ConcurrentDictionary<IntPtr, FlyingLogoWindow> ActiveInstances = new();

    public int BounceCount { get; private set; }

    internal double CurrentOpacityCore => currentOpacity;

    internal static FlyingLogoSprite RenderBadgeSprite(
        BitmapSource? iconSource,
        FlyingLogoPalette palette,
        double dpiScale)
    {
        double safeDpi = Math.Clamp(double.IsFinite(dpiScale) ? dpiScale : 1.0, 1.0, 4.0);
        int spritePixels = Math.Max(1, (int)Math.Round(BadgeSize * safeDpi));

        var logoImage = new Image
        {
            Source = iconSource,
            Width = 46,
            Height = 46,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(logoImage, BitmapScalingMode.Fant);

        var badge = new Border
        {
            Width = BadgeSize,
            Height = BadgeSize,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(4),
            Background = CreateFrozenBrush(palette.Card),
            BorderBrush = CreateFrozenBrush(palette.Accent),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Child = logoImage
        };

        var dipSize = new Size(BadgeSize, BadgeSize);
        badge.Measure(dipSize);
        badge.Arrange(new Rect(dipSize));
        badge.UpdateLayout();

        var renderTarget = new RenderTargetBitmap(
            spritePixels,
            spritePixels,
            96.0 * safeDpi,
            96.0 * safeDpi,
            PixelFormats.Pbgra32);
        renderTarget.Render(badge);

        byte[] pixels = new byte[spritePixels * spritePixels * 4];
        renderTarget.CopyPixels(pixels, spritePixels * 4, 0);
        return new FlyingLogoSprite(spritePixels, spritePixels, pixels);
    }

    internal static FlyingLogoSession LaunchDetached(
        FlyingLogoSprite sprite,
        Point initialBadgeOrigin,
        double initialAngle,
        double initialAngularVelocity,
        Rect monitorWorkArea,
        double dpiScaleX,
        double dpiScaleY,
        FlyingLogoPalette palette,
        Func<Point?>? resolveHomeOrigin,
        Action<FlyingLogoSession, int>? onCompleted)
    {
        var session = new FlyingLogoSession();
        var thread = new Thread(() =>
        {
            if (session.IsAborted)
                return;

            var overlay = new FlyingLogoWindow(
                sprite,
                initialBadgeOrigin,
                initialAngle,
                initialAngularVelocity,
                monitorWorkArea,
                dpiScaleX,
                dpiScaleY,
                resolveHomeOrigin,
                palette);

            if (overlay.RunNativeLoop(session))
                onCompleted?.Invoke(session, overlay.BounceCount);
        })
        {
            IsBackground = true,
            Name = "SrtEditor.FlyingLogo"
        };
        thread.Start();
        return session;
    }

    internal FlyingLogoWindow(
        FlyingLogoSprite? sprite,
        Point initialBadgeOrigin,
        double initialAngle,
        double initialAngularVelocity,
        Rect monitorWorkArea,
        double dpiScaleX = 1.0,
        double dpiScaleY = 1.0,
        Func<Point?>? resolveHomeOrigin = null,
        FlyingLogoPalette? palette = null)
    {
        this.dpiScaleX = dpiScaleX > 0 && double.IsFinite(dpiScaleX) ? dpiScaleX : 1.0;
        this.dpiScaleY = dpiScaleY > 0 && double.IsFinite(dpiScaleY) ? dpiScaleY : 1.0;
        this.resolveHomeOrigin = resolveHomeOrigin;
        workArea = monitorWorkArea.Width > BadgeSize && monitorWorkArea.Height > BadgeSize
            ? monitorWorkArea
            : SystemParameters.WorkArea;

        FlyingLogoPalette resolvedPalette = palette ?? FlyingLogoPalette.Default;
        this.sprite = sprite is { Width: > 0, Height: > 0, Pixels.Length: > 0 }
            ? sprite
            : CreateFallbackSprite(resolvedPalette);

        sparkColors =
        [
            (resolvedPalette.Accent.B, resolvedPalette.Accent.G, resolvedPalette.Accent.R),
            (resolvedPalette.AccentHover.B, resolvedPalette.AccentHover.G, resolvedPalette.AccentHover.R),
            (resolvedPalette.Warning.B, resolvedPalette.Warning.G, resolvedPalette.Warning.R),
            (resolvedPalette.Success.B, resolvedPalette.Success.G, resolvedPalette.Success.R)
        ];

        posX = initialBadgeOrigin.X - BadgeInset;
        posY = initialBadgeOrigin.Y - BadgeInset;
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
                currentOpacity = 1.0;
            }
            else
            {
                posX += velX * dt * (1.0 - ease) * 0.25;
                posY += velY * dt * (1.0 - ease) * 0.25;
                currentOpacity = Math.Max(0.0, 1.0 - ease);
            }

            if (progress >= 1.0)
            {
                finishedOrAborted = true;
                return false;
            }
        }

        StepSquashAndSparks(dt);
        return true;
    }

    internal void RenderFrameCore(byte[] destinationBgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || destinationBgra.Length < width * height * 4)
            return;

        Array.Clear(destinationBgra, 0, width * height * 4);

        double dipToPixelX = width / WindowSize;
        double dipToPixelY = height / WindowSize;
        double centerX = width * 0.5;
        double centerY = height * 0.5;

        DrawSparks(destinationBgra, width, height, centerX, centerY, (dipToPixelX + dipToPixelY) * 0.5);
        BlitSprite(destinationBgra, width, height, centerX, centerY, dipToPixelX, dipToPixelY);
    }

    private bool RunNativeLoop(FlyingLogoSession session)
    {
        if (!EnsureWindowClassRegistered())
            return false;

        int pixelWidth = Math.Max(1, (int)Math.Round(WindowSize * dpiScaleX));
        int pixelHeight = Math.Max(1, (int)Math.Round(WindowSize * dpiScaleY));
        byte[] frameBuffer = new byte[pixelWidth * pixelHeight * 4];

        int initialX = (int)Math.Round(posX * dpiScaleX);
        int initialY = (int)Math.Round(posY * dpiScaleY);

        IntPtr hwnd = CreateWindowExW(
            WsExLayered | WsExTopMost | WsExToolWindow | WsExNoActivate,
            WindowClassName,
            "",
            WsPopup,
            initialX,
            initialY,
            pixelWidth,
            pixelHeight,
            IntPtr.Zero,
            IntPtr.Zero,
            GetModuleHandleW(null),
            IntPtr.Zero);

        if (hwnd == IntPtr.Zero)
            return false;

        ActiveInstances[hwnd] = this;

        IntPtr memDc = CreateCompatibleDC(IntPtr.Zero);
        if (memDc == IntPtr.Zero)
        {
            ActiveInstances.TryRemove(hwnd, out _);
            DestroyWindow(hwnd);
            return false;
        }

        var bmi = new BitmapInfoHeader
        {
            biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            biWidth = pixelWidth,
            biHeight = -pixelHeight, // Negative height produces a top-down DIB matching WPF pixel order.
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        IntPtr hbmp = CreateDIBSection(memDc, ref bmi, 0, out IntPtr dibBits, IntPtr.Zero, 0);
        if (hbmp == IntPtr.Zero || dibBits == IntPtr.Zero)
        {
            if (hbmp != IntPtr.Zero)
                DeleteObject(hbmp);
            DeleteDC(memDc);
            ActiveInstances.TryRemove(hwnd, out _);
            DestroyWindow(hwnd);
            return false;
        }

        IntPtr oldBitmap = SelectObject(memDc, hbmp);
        IntPtr highResTimer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);

        try
        {
            var ptSrc = new NativePoint { X = 0, Y = 0 };
            var size = new NativeSize { Cx = pixelWidth, Cy = pixelHeight };

            RenderAndPresent(hwnd, memDc, dibBits, frameBuffer, pixelWidth, pixelHeight, ref ptSrc, ref size);
            ShowWindow(hwnd, SwShowNoActivate);

            long lastTickTimestamp = Stopwatch.GetTimestamp();
            while (!session.IsAborted && Volatile.Read(ref localAbortRequested) == 0)
            {
                long frameStartTimestamp = Stopwatch.GetTimestamp();
                if (!PumpWindowMessages())
                    break;

                int bonks = session.TakePendingBonks();
                for (int i = 0; i < Math.Min(bonks, 4); i++)
                    BonkMidAir();

                long now = Stopwatch.GetTimestamp();
                double dt = (double)(now - lastTickTimestamp) / Stopwatch.Frequency;
                lastTickTimestamp = now;

                bool alive = StepPhysicsCore(dt, workArea, resolveHomeOrigin);
                RenderAndPresent(hwnd, memDc, dibBits, frameBuffer, pixelWidth, pixelHeight, ref ptSrc, ref size);

                if (!alive)
                    return true;

                int hr = DwmFlush();
                double frameElapsedMs = (Stopwatch.GetTimestamp() - frameStartTimestamp) * 1000.0 / Stopwatch.Frequency;
                if (hr != 0 || frameElapsedMs < 1.5)
                    WaitShortFrameInterval(highResTimer);
            }

            return false;
        }
        finally
        {
            finishedOrAborted = true;
            if (highResTimer != IntPtr.Zero)
                CloseHandle(highResTimer);
            SelectObject(memDc, oldBitmap);
            DeleteObject(hbmp);
            DeleteDC(memDc);
            ActiveInstances.TryRemove(hwnd, out _);
            DestroyWindow(hwnd);
        }
    }

    private void RenderAndPresent(
        IntPtr hwnd,
        IntPtr memDc,
        IntPtr dibBits,
        byte[] frameBuffer,
        int pixelWidth,
        int pixelHeight,
        ref NativePoint ptSrc,
        ref NativeSize size)
    {
        RenderFrameCore(frameBuffer, pixelWidth, pixelHeight);
        Marshal.Copy(frameBuffer, 0, dibBits, frameBuffer.Length);

        var ptDst = new NativePoint
        {
            X = (int)Math.Round(posX * dpiScaleX),
            Y = (int)Math.Round(posY * dpiScaleY)
        };
        var blend = new BlendFunction
        {
            BlendOp = 0,
            BlendFlags = 0,
            SourceConstantAlpha = (byte)Math.Clamp((int)Math.Round(currentOpacity * 255.0), 0, 255),
            AlphaFormat = 1
        };

        UpdateLayeredWindow(hwnd, IntPtr.Zero, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, UlwAlpha);
    }

    private static bool PumpWindowMessages()
    {
        while (PeekMessageW(out NativeMsg msg, IntPtr.Zero, 0, 0, PmRemove))
        {
            if (msg.message == WmQuit)
                return false;

            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        return true;
    }

    private static void WaitShortFrameInterval(IntPtr highResTimer)
    {
        if (highResTimer != IntPtr.Zero)
        {
            long dueTime100Ns = -55000;
            if (SetWaitableTimer(highResTimer, ref dueTime100Ns, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                WaitForSingleObject(highResTimer, 25);
                return;
            }
        }

        Thread.Sleep(5);
    }

    private void StepSquashAndSparks(double dt)
    {
        if (!squashActive)
        {
            currentScaleX = 1.0;
            currentScaleY = 1.0;
        }
        else
        {
            squashElapsed += dt;
            if (squashElapsed >= SquashDurationSeconds)
            {
                squashActive = false;
                currentScaleX = 1.0;
                currentScaleY = 1.0;
            }
            else
            {
                double targetX = squashHorizontal ? 0.74 : 1.28;
                double targetY = squashHorizontal ? 1.28 : 0.74;
                if (squashElapsed <= SquashPeakSeconds)
                {
                    double t = squashElapsed / SquashPeakSeconds;
                    double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                    currentScaleX = 1.0 + (targetX - 1.0) * ease;
                    currentScaleY = 1.0 + (targetY - 1.0) * ease;
                }
                else
                {
                    double t = (squashElapsed - SquashPeakSeconds) / (SquashDurationSeconds - SquashPeakSeconds);
                    double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                    currentScaleX = targetX + (1.0 - targetX) * ease;
                    currentScaleY = targetY + (1.0 - targetY) * ease;
                }
            }
        }

        for (int i = sparkCount - 1; i >= 0; i--)
        {
            sparks[i].Elapsed += dt;
            if (sparks[i].Elapsed >= sparks[i].Duration)
                sparks[i] = sparks[--sparkCount];
        }
    }

    private void TriggerSquash(bool horizontalImpact)
    {
        if (!SystemParameters.ClientAreaAnimation)
            return;

        squashActive = true;
        squashHorizontal = horizontalImpact;
        squashElapsed = 0.0;
    }

    private void SpawnImpactSparks()
    {
        if (!SystemParameters.ClientAreaAnimation)
            return;

        int room = MaxSparks - sparkCount;
        int count = Math.Min(8, room);
        if (count <= 0)
            return;

        var random = Random.Shared;
        for (int index = 0; index < count; index++)
        {
            var color = sparkColors[(index + BounceCount) % sparkColors.Length];
            sparks[sparkCount++] = new Spark
            {
                AngleRad = (Math.PI * 2.0 * index / 8.0) + random.NextDouble() * 0.6,
                MaxDistance = random.Next(26, 46),
                Duration = random.Next(260, 420) / 1000.0,
                Elapsed = 0.0,
                Radius = random.Next(4, 7) * 0.5,
                B = color.B,
                G = color.G,
                R = color.R
            };
        }
    }

    private void DrawSparks(
        byte[] dst,
        int width,
        int height,
        double centerX,
        double centerY,
        double dipToPixel)
    {
        for (int i = 0; i < sparkCount; i++)
        {
            ref readonly Spark s = ref sparks[i];
            double progress = Math.Clamp(s.Elapsed / s.Duration, 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - progress, 3.0);
            double alpha = 0.95 * (1.0 - ease);
            if (alpha <= 0.004)
                continue;

            double distPx = s.MaxDistance * ease * dipToPixel;
            double sx = centerX + Math.Cos(s.AngleRad) * distPx;
            double sy = centerY + Math.Sin(s.AngleRad) * distPx;
            double radiusPx = Math.Max(0.75, s.Radius * dipToPixel);

            int minX = Math.Max(0, (int)Math.Floor(sx - radiusPx - 1.0));
            int maxX = Math.Min(width - 1, (int)Math.Ceiling(sx + radiusPx + 1.0));
            int minY = Math.Max(0, (int)Math.Floor(sy - radiusPx - 1.0));
            int maxY = Math.Min(height - 1, (int)Math.Ceiling(sy + radiusPx + 1.0));

            for (int py = minY; py <= maxY; py++)
            {
                double dy = (py + 0.5) - sy;
                int rowOffset = py * width * 4;
                for (int px = minX; px <= maxX; px++)
                {
                    double dx = (px + 0.5) - sx;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    double cov = radiusPx + 0.5 - dist;
                    if (cov <= 0.0)
                        continue;

                    if (cov > 1.0)
                        cov = 1.0;

                    int srcA = (int)Math.Round(cov * alpha * 255.0);
                    if (srcA <= 0)
                        continue;

                    int srcB = (s.B * srcA + 127) / 255;
                    int srcG = (s.G * srcA + 127) / 255;
                    int srcR = (s.R * srcA + 127) / 255;
                    int invA = 255 - srcA;

                    int offset = rowOffset + px * 4;
                    dst[offset] = (byte)Math.Min(255, srcB + (dst[offset] * invA + 127) / 255);
                    dst[offset + 1] = (byte)Math.Min(255, srcG + (dst[offset + 1] * invA + 127) / 255);
                    dst[offset + 2] = (byte)Math.Min(255, srcR + (dst[offset + 2] * invA + 127) / 255);
                    dst[offset + 3] = (byte)Math.Min(255, srcA + (dst[offset + 3] * invA + 127) / 255);
                }
            }
        }
    }

    private void BlitSprite(
        byte[] dst,
        int width,
        int height,
        double centerX,
        double centerY,
        double dipToPixelX,
        double dipToPixelY)
    {
        int sw = sprite.Width;
        int sh = sprite.Height;
        byte[] sp = sprite.Pixels;

        double targetW = BadgeSize * dipToPixelX * currentScaleX;
        double targetH = BadgeSize * dipToPixelY * currentScaleY;
        if (targetW <= 0.5 || targetH <= 0.5)
            return;

        double sx = targetW / sw;
        double sy = targetH / sh;
        double halfDstW = targetW * 0.5;
        double halfDstH = targetH * 0.5;

        double theta = (currentAngle % 360.0) * (Math.PI / 180.0);
        double cos = Math.Cos(theta);
        double sin = Math.Sin(theta);

        double extentX = Math.Abs(cos * halfDstW) + Math.Abs(sin * halfDstH) + 2.0;
        double extentY = Math.Abs(sin * halfDstW) + Math.Abs(cos * halfDstH) + 2.0;

        int minX = Math.Max(0, (int)Math.Floor(centerX - extentX));
        int maxX = Math.Min(width - 1, (int)Math.Ceiling(centerX + extentX));
        int minY = Math.Max(0, (int)Math.Floor(centerY - extentY));
        int maxY = Math.Min(height - 1, (int)Math.Ceiling(centerY + extentY));

        double invSx = 1.0 / sx;
        double invSy = 1.0 / sy;
        double halfSwOffset = sw * 0.5 - 0.5;
        double halfShOffset = sh * 0.5 - 0.5;
        int stride = sw * 4;

        for (int py = minY; py <= maxY; py++)
        {
            double vy = (py + 0.5) - centerY;
            int rowOffset = py * width * 4;

            for (int px = minX; px <= maxX; px++)
            {
                double vx = (px + 0.5) - centerX;
                double fx = (cos * vx + sin * vy) * invSx + halfSwOffset;
                double fy = (-sin * vx + cos * vy) * invSy + halfShOffset;

                if (fx <= -1.0 || fy <= -1.0 || fx >= sw || fy >= sh)
                    continue;

                int x0 = (int)Math.Floor(fx);
                int y0 = (int)Math.Floor(fy);
                int x1 = x0 + 1;
                int y1 = y0 + 1;

                double tx = fx - x0;
                double ty = fy - y0;
                double w00 = (1.0 - tx) * (1.0 - ty);
                double w10 = tx * (1.0 - ty);
                double w01 = (1.0 - tx) * ty;
                double w11 = tx * ty;

                double b = 0.0, g = 0.0, r = 0.0, a = 0.0;

                if ((uint)x0 < (uint)sw && (uint)y0 < (uint)sh)
                {
                    int idx = y0 * stride + x0 * 4;
                    b += sp[idx] * w00;
                    g += sp[idx + 1] * w00;
                    r += sp[idx + 2] * w00;
                    a += sp[idx + 3] * w00;
                }

                if ((uint)x1 < (uint)sw && (uint)y0 < (uint)sh)
                {
                    int idx = y0 * stride + x1 * 4;
                    b += sp[idx] * w10;
                    g += sp[idx + 1] * w10;
                    r += sp[idx + 2] * w10;
                    a += sp[idx + 3] * w10;
                }

                if ((uint)x0 < (uint)sw && (uint)y1 < (uint)sh)
                {
                    int idx = y1 * stride + x0 * 4;
                    b += sp[idx] * w01;
                    g += sp[idx + 1] * w01;
                    r += sp[idx + 2] * w01;
                    a += sp[idx + 3] * w01;
                }

                if ((uint)x1 < (uint)sw && (uint)y1 < (uint)sh)
                {
                    int idx = y1 * stride + x1 * 4;
                    b += sp[idx] * w11;
                    g += sp[idx + 1] * w11;
                    r += sp[idx + 2] * w11;
                    a += sp[idx + 3] * w11;
                }

                int srcA = (int)(a + 0.5);
                if (srcA <= 0)
                    continue;

                int srcB = Math.Min(srcA, (int)(b + 0.5));
                int srcG = Math.Min(srcA, (int)(g + 0.5));
                int srcR = Math.Min(srcA, (int)(r + 0.5));

                int offset = rowOffset + px * 4;
                if (dst[offset + 3] == 0)
                {
                    dst[offset] = (byte)srcB;
                    dst[offset + 1] = (byte)srcG;
                    dst[offset + 2] = (byte)srcR;
                    dst[offset + 3] = (byte)srcA;
                }
                else
                {
                    int invA = 255 - srcA;
                    dst[offset] = (byte)Math.Min(255, srcB + (dst[offset] * invA + 127) / 255);
                    dst[offset + 1] = (byte)Math.Min(255, srcG + (dst[offset + 1] * invA + 127) / 255);
                    dst[offset + 2] = (byte)Math.Min(255, srcR + (dst[offset + 2] * invA + 127) / 255);
                    dst[offset + 3] = (byte)Math.Min(255, srcA + (dst[offset + 3] * invA + 127) / 255);
                }
            }
        }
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

    private void RequestAbort() => Interlocked.Exchange(ref localAbortRequested, 1);

    private static FlyingLogoSprite CreateFallbackSprite(FlyingLogoPalette palette)
    {
        int size = (int)BadgeSize;
        byte[] pixels = new byte[size * size * 4];
        byte b = palette.Card.B;
        byte g = palette.Card.G;
        byte r = palette.Card.R;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new FlyingLogoSprite(size, size, pixels);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static bool EnsureWindowClassRegistered()
    {
        lock (WindowClassGate)
        {
            if (windowClassRegistered)
                return true;

            var wndClass = new WndClassExW
            {
                cbSize = (uint)Marshal.SizeOf<WndClassExW>(),
                lpfnWndProc = WindowProc,
                hInstance = GetModuleHandleW(null),
                hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)IdcHand),
                lpszClassName = WindowClassName
            };

            ushort atom = RegisterClassExW(ref wndClass);
            if (atom == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
                return false;

            windowClassRegistered = true;
            return true;
        }
    }

    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmMouseActivate)
            return (IntPtr)MaNoActivate;

        if (msg == WmSetCursor && (lParam.ToInt64() & 0xFFFF) == HtClient)
        {
            SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)IdcHand));
            return (IntPtr)1;
        }

        if (ActiveInstances.TryGetValue(hWnd, out FlyingLogoWindow? instance))
        {
            if (msg == WmLButtonDown)
            {
                instance.BonkMidAir();
                return IntPtr.Zero;
            }

            if (msg == WmClose)
            {
                instance.RequestAbort();
                return IntPtr.Zero;
            }
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public NativePoint pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(
        IntPtr lpTimerAttributes,
        string? lpTimerName,
        uint dwFlags,
        uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(
        IntPtr hTimer,
        ref long pDueTime,
        int lPeriod,
        IntPtr pfnCompletionRoutine,
        IntPtr lpArgToCompletionRoutine,
        [MarshalAs(UnmanagedType.Bool)] bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpwcx);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMsg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref NativeMsg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref NativePoint pptDst,
        ref NativeSize psize,
        IntPtr hdcSrc,
        ref NativePoint pptSrc,
        uint crKey,
        ref BlendFunction pblend,
        uint dwFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BitmapInfoHeader pbmi,
        uint iUsage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint dwOffset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
