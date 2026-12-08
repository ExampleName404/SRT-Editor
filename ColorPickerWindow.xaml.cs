using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SrtEditor;

public partial class ColorPickerWindow : Window
{
    private enum DragTarget
    {
        None,
        Sv,
        Hue,
        Alpha
    }

    private static readonly string[] QuickSwatchHexes =
    [
        "#09090B", "#18181B", "#201F1D", "#2B2724", "#3F3B3A",
        "#6E6E73", "#A1A1AA", "#D0D7E2", "#EEF1F5", "#FFFFFF",

        "#D97757", "#FF453A", "#FF9F0A", "#FFD60A", "#30D158",
        "#4EC9B0", "#0A84FF", "#5E5CE6", "#BF5AF2", "#FF375F"
    ];

    private readonly Color initialColor;
    private readonly Color baseColor;
    private readonly bool initialIsOverridden;
    private readonly Action<Color?>? onLiveColorChanged;

    private double hue;
    private double saturation;
    private double value;
    private byte alpha;
    private DragTarget activeDrag;
    private bool suppressHexSync;
    private bool committed;
    private long lastLiveNotifyTick;

    public Color SelectedColor { get; private set; }
    public bool ResetToBaseRequested { get; private set; }

    internal ColorPickerWindow(
        string colorTitle,
        Color initialColor,
        Color baseColor,
        bool isOverridden,
        Action<Color?>? onLiveColorChanged = null)
    {
        this.initialColor = initialColor;
        this.baseColor = baseColor;
        initialIsOverridden = isOverridden;
        this.onLiveColorChanged = onLiveColorChanged;
        SelectedColor = initialColor;

        InitializeComponent();
        LiquidGlassWindow.Apply(this);

        Title = $"Цвет: {colorTitle}";
        TitleLabel.Text = colorTitle;
        OriginalSwatchButton.Background = MakeSolidBrush(initialColor);

        BuildQuickSwatches();
        ApplyColorToState(initialColor, preserveHueWhenAchromatic: false);
        UpdatePickerVisuals(syncHexBox: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!committed)
            onLiveColorChanged?.Invoke(initialIsOverridden ? initialColor : null);

        base.OnClosed(e);
    }

    internal static (double H, double S, double V) RgbToHsv(Color color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double s = max <= 0 ? 0 : delta / max;
        double v = max;

        double h = 0;
        if (delta > 1e-6)
        {
            if (max == r)
                h = 60.0 * (((g - b) / delta) % 6.0);
            else if (max == g)
                h = 60.0 * (((b - r) / delta) + 2.0);
            else
                h = 60.0 * (((r - g) / delta) + 4.0);

            if (h < 0)
                h += 360.0;
        }

        return (h, s, v);
    }

    internal static Color HsvToRgb(double h, double s, double v, byte a = 255)
    {
        double normalizedH = ((h % 360.0) + 360.0) % 360.0;
        double clampedS = Math.Clamp(s, 0.0, 1.0);
        double clampedV = Math.Clamp(v, 0.0, 1.0);

        double c = clampedV * clampedS;
        double x = c * (1.0 - Math.Abs((normalizedH / 60.0) % 2.0 - 1.0));
        double m = clampedV - c;

        (double r1, double g1, double b1) = normalizedH switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return Color.FromArgb(
            a,
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }

    internal static bool TryParseFlexibleHex(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        if (!trimmed.StartsWith('#'))
            trimmed = "#" + trimmed;

        if (trimmed.Length is not (4 or 5 or 7 or 9))
            return false;

        for (int index = 1; index < trimmed.Length; index++)
        {
            if (!Uri.IsHexDigit(trimmed[index]))
                return false;
        }

        return AppTheme.TryParseHexColor(trimmed, out color);
    }

    private void BuildQuickSwatches()
    {
        QuickSwatchesPanel.Children.Clear();
        var template = CreateSwatchTemplate();

        foreach (string hex in QuickSwatchHexes)
        {
            if (!AppTheme.TryParseHexColor(hex, out Color swatchColor))
                continue;

            var button = new Button
            {
                Height = 20,
                Margin = new Thickness(1.5),
                Background = MakeSolidBrush(swatchColor),
                Cursor = Cursors.Hand,
                ToolTip = hex,
                Tag = swatchColor,
                Template = template,
                FocusVisualStyle = null
            };
            AutomationProperties.SetName(button, $"Быстрый цвет {hex}");
            button.Click += QuickSwatch_Click;
            QuickSwatchesPanel.Children.Add(button);
        }
    }

    private static ControlTemplate CreateSwatchTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        borderFactory.SetResourceReference(Border.BorderBrushProperty, "Line");
        borderFactory.SetBinding(Border.BackgroundProperty,
            new System.Windows.Data.Binding(nameof(Background))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(
                    System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
        template.VisualTree = borderFactory;
        return template;
    }

    private void ApplyColorToState(Color color, bool preserveHueWhenAchromatic)
    {
        var (h, s, v) = RgbToHsv(color);
        if (!preserveHueWhenAchromatic || s > 1e-4)
            hue = h;

        saturation = s;
        value = v;
        alpha = color.A;
        SelectedColor = color;
    }

    private void UpdateColorFromHsvAndNotify(bool immediate, bool syncHexBox)
    {
        ResetToBaseRequested = false;
        SelectedColor = HsvToRgb(hue, saturation, value, alpha);
        UpdatePickerVisuals(syncHexBox);
        NotifyLiveChange(SelectedColor, immediate);
    }

    private void NotifyLiveChange(Color? color, bool immediate)
    {
        if (onLiveColorChanged is null)
            return;

        long now = Environment.TickCount64;
        if (!immediate && now - lastLiveNotifyTick < 30)
            return;

        lastLiveNotifyTick = now;
        onLiveColorChanged(color);
    }

    private void UpdatePickerVisuals(bool syncHexBox)
    {
        Color pureHue = HsvToRgb(hue, 1.0, 1.0, 255);
        SvHueBackdrop.Background = MakeSolidBrush(pureHue);

        Color opaqueSelected = Color.FromRgb(SelectedColor.R, SelectedColor.G, SelectedColor.B);
        var alphaGradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0, opaqueSelected.R, opaqueSelected.G, opaqueSelected.B), 0),
                new GradientStop(Color.FromArgb(255, opaqueSelected.R, opaqueSelected.G, opaqueSelected.B), 1)
            ]
        };
        alphaGradient.Freeze();
        AlphaGradientBorder.Background = alphaGradient;

        CurrentSwatchFill.Background = MakeSolidBrush(SelectedColor);
        AlphaPercentText.Text = $"{Math.Round(alpha / 255.0 * 100.0):0}%";
        RgbReadout.Text = alpha == 255
            ? $"RGB {SelectedColor.R}, {SelectedColor.G}, {SelectedColor.B}"
            : $"RGBA {SelectedColor.R}, {SelectedColor.G}, {SelectedColor.B}, {alpha}";

        if (syncHexBox)
        {
            suppressHexSync = true;
            try
            {
                HexInput.Text = AppTheme.FormatHexColor(SelectedColor);
            }
            finally
            {
                suppressHexSync = false;
            }
        }

        UpdateThumbPositions();
    }

    private void UpdateThumbPositions()
    {
        if (SvPicker.ActualWidth > 0 && SvPicker.ActualHeight > 0)
        {
            double x = Math.Clamp(saturation, 0.0, 1.0) * SvPicker.ActualWidth;
            double y = (1.0 - Math.Clamp(value, 0.0, 1.0)) * SvPicker.ActualHeight;
            Canvas.SetLeft(SvReticle, x - SvReticle.Width * 0.5);
            Canvas.SetTop(SvReticle, y - SvReticle.Height * 0.5);
        }

        if (HuePicker.ActualWidth > 0)
        {
            double x = Math.Clamp(hue / 360.0, 0.0, 1.0) * HuePicker.ActualWidth;
            double clampedLeft = Math.Clamp(x - HueThumb.Width * 0.5, 0, Math.Max(0, HuePicker.ActualWidth - HueThumb.Width));
            Canvas.SetLeft(HueThumb, clampedLeft);
            Canvas.SetTop(HueThumb, 1);
        }

        if (AlphaPicker.ActualWidth > 0)
        {
            double x = (alpha / 255.0) * AlphaPicker.ActualWidth;
            double clampedLeft = Math.Clamp(x - AlphaThumb.Width * 0.5, 0, Math.Max(0, AlphaPicker.ActualWidth - AlphaThumb.Width));
            Canvas.SetLeft(AlphaThumb, clampedLeft);
            Canvas.SetTop(AlphaThumb, 1);
        }
    }

    private void Picker_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateThumbPositions();

    private void SvPicker_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        activeDrag = DragTarget.Sv;
        SvPicker.CaptureMouse();
        UpdateSvFromPoint(e.GetPosition(SvPicker), immediate: true);
        e.Handled = true;
    }

    private void SvPicker_MouseMove(object sender, MouseEventArgs e)
    {
        if (activeDrag != DragTarget.Sv || e.LeftButton != MouseButtonState.Pressed)
            return;

        UpdateSvFromPoint(e.GetPosition(SvPicker), immediate: false);
    }

    private void SvPicker_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (activeDrag != DragTarget.Sv)
            return;

        UpdateSvFromPoint(e.GetPosition(SvPicker), immediate: true);
        EndDrag(SvPicker);
        e.Handled = true;
    }

    private void HuePicker_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        activeDrag = DragTarget.Hue;
        HuePicker.CaptureMouse();
        UpdateHueFromPoint(e.GetPosition(HuePicker), immediate: true);
        e.Handled = true;
    }

    private void HuePicker_MouseMove(object sender, MouseEventArgs e)
    {
        if (activeDrag != DragTarget.Hue || e.LeftButton != MouseButtonState.Pressed)
            return;

        UpdateHueFromPoint(e.GetPosition(HuePicker), immediate: false);
    }

    private void HuePicker_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (activeDrag != DragTarget.Hue)
            return;

        UpdateHueFromPoint(e.GetPosition(HuePicker), immediate: true);
        EndDrag(HuePicker);
        e.Handled = true;
    }

    private void AlphaPicker_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        activeDrag = DragTarget.Alpha;
        AlphaPicker.CaptureMouse();
        UpdateAlphaFromPoint(e.GetPosition(AlphaPicker), immediate: true);
        e.Handled = true;
    }

    private void AlphaPicker_MouseMove(object sender, MouseEventArgs e)
    {
        if (activeDrag != DragTarget.Alpha || e.LeftButton != MouseButtonState.Pressed)
            return;

        UpdateAlphaFromPoint(e.GetPosition(AlphaPicker), immediate: false);
    }

    private void AlphaPicker_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (activeDrag != DragTarget.Alpha)
            return;

        UpdateAlphaFromPoint(e.GetPosition(AlphaPicker), immediate: true);
        EndDrag(AlphaPicker);
        e.Handled = true;
    }

    private void Picker_LostMouseCapture(object sender, MouseEventArgs e) => activeDrag = DragTarget.None;

    private void EndDrag(UIElement element)
    {
        activeDrag = DragTarget.None;
        if (element.IsMouseCaptured)
            element.ReleaseMouseCapture();
    }

    private void UpdateSvFromPoint(Point point, bool immediate)
    {
        if (SvPicker.ActualWidth <= 0 || SvPicker.ActualHeight <= 0)
            return;

        saturation = Math.Clamp(point.X / SvPicker.ActualWidth, 0.0, 1.0);
        value = 1.0 - Math.Clamp(point.Y / SvPicker.ActualHeight, 0.0, 1.0);
        UpdateColorFromHsvAndNotify(immediate, syncHexBox: true);
    }

    private void UpdateHueFromPoint(Point point, bool immediate)
    {
        if (HuePicker.ActualWidth <= 0)
            return;

        hue = Math.Clamp(point.X / HuePicker.ActualWidth, 0.0, 0.999) * 360.0;
        UpdateColorFromHsvAndNotify(immediate, syncHexBox: true);
    }

    private void UpdateAlphaFromPoint(Point point, bool immediate)
    {
        if (AlphaPicker.ActualWidth <= 0)
            return;

        double ratio = Math.Clamp(point.X / AlphaPicker.ActualWidth, 0.0, 1.0);
        alpha = (byte)Math.Clamp(Math.Round(ratio * 255.0), 0, 255);
        UpdateColorFromHsvAndNotify(immediate, syncHexBox: true);
    }

    private void QuickSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Color color })
            return;

        ResetToBaseRequested = false;
        ApplyColorToState(color, preserveHueWhenAchromatic: true);
        UpdatePickerVisuals(syncHexBox: true);
        NotifyLiveChange(SelectedColor, immediate: true);
    }

    private void OriginalSwatch_Click(object sender, RoutedEventArgs e)
    {
        ResetToBaseRequested = false;
        ApplyColorToState(initialColor, preserveHueWhenAchromatic: true);
        UpdatePickerVisuals(syncHexBox: true);
        NotifyLiveChange(SelectedColor, immediate: true);
    }

    private void HexInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (suppressHexSync || !TryParseFlexibleHex(HexInput.Text, out Color parsed))
            return;

        ResetToBaseRequested = false;
        ApplyColorToState(parsed, preserveHueWhenAchromatic: true);
        UpdatePickerVisuals(syncHexBox: false);
        NotifyLiveChange(SelectedColor, immediate: true);
    }

    private void HexInput_LostFocus(object sender, RoutedEventArgs e)
    {
        suppressHexSync = true;
        try
        {
            HexInput.Text = AppTheme.FormatHexColor(SelectedColor);
        }
        finally
        {
            suppressHexSync = false;
        }
    }

    private void ResetToBase_Click(object sender, RoutedEventArgs e)
    {
        ApplyColorToState(baseColor, preserveHueWhenAchromatic: true);
        ResetToBaseRequested = true;
        UpdatePickerVisuals(syncHexBox: true);
        NotifyLiveChange(null, immediate: true);
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        committed = true;
        DialogResult = true;
    }

    private static SolidColorBrush MakeSolidBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
