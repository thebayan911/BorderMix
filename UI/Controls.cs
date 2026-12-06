using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace BorderMix.UI;

/// <summary>Graphite neutrals plus the three theme colours (accent, charging, low battery).</summary>
internal static class Palette
{
    public static readonly Color Bg = Color.FromRgb(0x16, 0x17, 0x19);       // panel background
    public static readonly Color Ink = Color.FromRgb(0xEC, 0xEC, 0xEE);      // main text and levels
    public static readonly Color Muted = Color.FromRgb(0x8A, 0x8A, 0x90);    // secondary text
    public static readonly Color Line = Color.FromRgb(0x2D, 0x2E, 0x32);     // tracks, unlit segments
    public static readonly Color Off = Color.FromRgb(0x4A, 0x4B, 0x50);      // disabled, muted

    public static Color Accent => Theme.Current.Accent;
    public static Color Charge => Theme.Current.Charge;
    public static Color Low => Theme.Current.Low;

    /// <summary>Battery colour, the same rule for the panel, tray icon and widget. lowAt = the device's alert level.</summary>
    public static Color ForLevel(int percent, bool charging, bool online, int lowAt = 20) =>
        !online || percent < 0 ? Off : charging ? Charge : percent <= lowAt ? Low : Ink;

    public static SolidColorBrush Frozen(Color c, byte alpha = 0xFF)
    {
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    /// <summary>a blended towards b; t = share of b.</summary>
    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>The same hue, dark enough to read on a light taskbar.</summary>
    public static Color OnLight(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double l = (max + min) / 2;
        if (d < 0.08) return Color.FromRgb(0x1C, 0x1D, 0x20);
        double s = d / (1 - Math.Abs(2 * l - 1));
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h = (h * 60 + 360) % 360;
        l = Math.Min(l, 0.36);
        double cc = (1 - Math.Abs(2 * l - 1)) * s, x = cc * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - cc / 2;
        var (r1, g1, b1) = h < 60 ? (cc, x, 0.0) : h < 120 ? (x, cc, 0.0) : h < 180 ? (0.0, cc, x)
            : h < 240 ? (0.0, x, cc) : h < 300 ? (x, 0.0, cc) : (cc, 0.0, x);
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Color.FromRgb(B(r1 + m), B(g1 + m), B(b1 + m));
    }
}

/// <summary>
/// Volume slider: a thin track, the level in a dimmed theme colour, the live signal on top in the full theme colour,
/// and a pill-shaped handle in the theme colour, outlined with the background so it stands off the track.
/// </summary>
public sealed class VolumeBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(VolumeBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty PeakProperty = DependencyProperty.Register(nameof(Peak), typeof(double), typeof(VolumeBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(nameof(IsMuted), typeof(bool), typeof(VolumeBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackHeightProperty = DependencyProperty.Register(nameof(TrackHeight), typeof(double), typeof(VolumeBar),
        new FrameworkPropertyMetadata(4.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThumbHeightProperty = DependencyProperty.Register(nameof(ThumbHeight), typeof(double), typeof(VolumeBar),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsArrange));
    public static readonly DependencyProperty ShowTicksProperty = DependencyProperty.Register(nameof(ShowTicks), typeof(bool), typeof(VolumeBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Peak { get => (double)GetValue(PeakProperty); set => SetValue(PeakProperty, value); }
    public bool IsMuted { get => (bool)GetValue(IsMutedProperty); set => SetValue(IsMutedProperty, value); }
    public double TrackHeight { get => (double)GetValue(TrackHeightProperty); set => SetValue(TrackHeightProperty, value); }
    /// <summary>Height of the pill handle; its width is about twice that.</summary>
    public double ThumbHeight { get => (double)GetValue(ThumbHeightProperty); set => SetValue(ThumbHeightProperty, value); }
    /// <summary>Scale marks at 0, 25, 50, 75 and 100% under the track.</summary>
    public bool ShowTicks { get => (bool)GetValue(ShowTicksProperty); set => SetValue(ShowTicksProperty, value); }

    const double Rim = 2.5;
    static readonly Brush TrackBrush = Palette.Frozen(Palette.Line);
    static readonly Brush MutedBrush = Palette.Frozen(Palette.Off);
    static readonly Brush TickBrush = Palette.Frozen(Palette.Off);
    static readonly Pen RimPen = MakeRim();

    // Theme brushes, rebuilt only when the theme changes.
    static ThemeDef? _for;
    static Brush _accent = Brushes.White, _fill = Brushes.Gray, _shine = Brushes.White;

    static Pen MakeRim()
    {
        var p = new Pen(Palette.Frozen(Palette.Bg), Rim);
        p.Freeze();
        return p;
    }

    static void EnsureBrushes()
    {
        var t = Theme.Current;
        if (ReferenceEquals(_for, t)) return;
        _for = t;
        _accent = Palette.Frozen(t.Accent);
        _fill = Palette.Frozen(Palette.Mix(t.Accent, Palette.Bg, 0.3));
        _shine = Palette.Frozen(Colors.White, 0x40);
    }

    double ThumbW => Math.Round(ThumbHeight * 1.9);
    /// <summary>Space at each end, so the handle stays inside the control at 0 and 100%.</summary>
    double Inset => Math.Ceiling(ThumbW / 2 + Rim / 2);

    public VolumeBar()
    {
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    protected override void OnMouseEnter(MouseEventArgs e) => InvalidateVisual();
    protected override void OnMouseLeave(MouseEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        EnsureBrushes();
        double w = ActualWidth, h = ActualHeight, th = TrackHeight;
        double x0 = Inset, usable = Math.Max(0, w - 2 * x0), cy = h / 2, y = Math.Round(cy - th / 2);
        bool hot = IsMouseOver || IsMouseCaptured;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // the whole area takes the mouse

        if (ShowTicks)
            for (int i = 0; i <= 4; i++)
                dc.DrawEllipse(TickBrush, null, new Point(x0 + usable * i / 4, y + th + 5), 1.1, 1.1);

        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(x0, y, usable, th), th / 2, th / 2);
        double fw = usable * Math.Clamp(Value, 0, 1);
        if (fw > 0.5)
        {
            dc.DrawRoundedRectangle(IsMuted ? MutedBrush : _fill, null, new Rect(x0, y, fw, th), th / 2, th / 2);
            double pw = fw * Math.Clamp(Peak, 0, 1);
            if (!IsMuted && pw > 1) dc.DrawRoundedRectangle(_accent, null, new Rect(x0, y, pw, th), th / 2, th / 2);
        }

        // Pill handle; a touch bigger under the mouse.
        double ph = ThumbHeight + (hot ? 2 : 0), pwid = ThumbW + (hot ? 2 : 0);
        var pill = new Rect(Math.Round(x0 + fw - pwid / 2), Math.Round(cy - ph / 2), pwid, ph);
        dc.DrawRoundedRectangle(IsMuted ? MutedBrush : _accent, RimPen, pill, ph / 2, ph / 2);
        // A soft highlight along the top edge gives the pill some volume.
        if (!IsMuted)
        {
            double hw = pwid - ph, hy = pill.Y + Math.Max(2, ph * 0.22);
            if (hw > 2) dc.DrawRoundedRectangle(_shine, null, new Rect(pill.X + ph / 2, hy, hw, 1.5), 0.75, 0.75);
        }
    }

    void SetFromX(double x)
    {
        double x0 = Inset, usable = Math.Max(1, ActualWidth - 2 * x0);
        double v = Math.Clamp((x - x0) / usable, 0, 1);
        SetCurrentValue(ValueProperty, Math.Round(v * 100) / 100);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        SetFromX(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) SetFromX(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double v = Math.Round((Value + Math.Sign(e.Delta) * 0.02) * 100) / 100;
        SetCurrentValue(ValueProperty, Math.Clamp(v, 0, 1));
        e.Handled = true;
    }
}

/// <summary>Charge level as 10 segments, like the LEDs on hardware.</summary>
public sealed class SegmentBar : FrameworkElement
{
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(nameof(Percent), typeof(int), typeof(SegmentBar),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LitColorProperty = DependencyProperty.Register(nameof(LitColor), typeof(Color), typeof(SegmentBar),
        new FrameworkPropertyMetadata(Palette.Ink, FrameworkPropertyMetadataOptions.AffectsRender));

    public int Percent { get => (int)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public Color LitColor { get => (Color)GetValue(LitColorProperty); set => SetValue(LitColorProperty, value); }

    const int Count = 10;
    const double Gap = 2.5;
    static readonly Brush DarkBrush = Palette.Frozen(Palette.Line);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double seg = (w - Gap * (Count - 1)) / Count;
        if (seg <= 0) return;
        int lit = Percent < 0 ? 0 : Math.Clamp((int)Math.Round(Percent / 10.0), Percent > 0 ? 1 : 0, Count);
        var litBrush = Palette.Frozen(LitColor);
        for (int i = 0; i < Count; i++)
            dc.DrawRoundedRectangle(i < lit ? litBrush : DarkBrush, null, new Rect(i * (seg + Gap), 0, seg, h), 1.5, 1.5);
    }
}
