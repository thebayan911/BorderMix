using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BorderMix.Battery;

namespace BorderMix.UI;

/// <summary>
/// Charge chart for 24 hours or 7 days. Line = level. Theme charge colour = was charging.
/// Dashed line = the device was silent (off, PC asleep), so what happened between the points is unknown.
/// </summary>
public sealed class HistoryChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points),
        typeof(IReadOnlyList<HistoryPoint>), typeof(HistoryChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RangeHoursProperty = DependencyProperty.Register(nameof(RangeHours),
        typeof(int), typeof(HistoryChart),
        new FrameworkPropertyMetadata(24, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<HistoryPoint>? Points
    {
        get => (IReadOnlyList<HistoryPoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public int RangeHours { get => (int)GetValue(RangeHoursProperty); set => SetValue(RangeHoursProperty, value); }

    const double AxisW = 28, AxisH = 17, TopPad = 6;

    static readonly Brush GridBrush = Palette.Frozen(Color.FromRgb(0x2C, 0x2D, 0x32));
    static readonly Brush LabelBrush = Palette.Frozen(Color.FromRgb(0x6E, 0x6F, 0x76));
    static readonly Brush Text2Brush = Palette.Frozen(Color.FromRgb(0xA1, 0xA1, 0xA8));
    static readonly Brush InkBrush = Palette.Frozen(Palette.Ink);
    static readonly Brush TipBrush = Palette.Frozen(Color.FromRgb(0x2E, 0x2F, 0x34));
    static readonly Brush SurfaceBrush = Palette.Frozen(Color.FromRgb(0x1F, 0x20, 0x23));
    static readonly Pen GridPen = Freeze(new Pen(GridBrush, 1));
    static readonly Pen LinePen = Freeze(Round(new Pen(InkBrush, 1.6)));
    static readonly Pen GapPen = Freeze(new Pen(Palette.Frozen(Palette.Muted, 0x90), 1) { DashStyle = new DashStyle([2, 3], 0) });
    static readonly Pen CursorPen = Freeze(new Pen(Palette.Frozen(Palette.Muted, 0x80), 1));
    static readonly Pen RimPen = Freeze(new Pen(SurfaceBrush, 2));
    static readonly FontFamily Fonts = new("Segoe UI Variable Text, Segoe UI, Yu Gothic UI, Microsoft YaHei UI");
    static readonly Typeface Face = new(Fonts, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface FaceBold = new(Fonts, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    // Charging is drawn in the theme's charge colour; rebuilt only when the theme changes.
    static ThemeDef? _for;
    static Brush ChargeBrush = Brushes.White, BandBrush = Brushes.Transparent;
    static Pen ChargePen = new();

    static void EnsureBrushes()
    {
        var t = Theme.Current;
        if (ReferenceEquals(_for, t)) return;
        _for = t;
        ChargeBrush = Palette.Frozen(t.Charge);
        BandBrush = Palette.Frozen(t.Charge, 0x1C);
        ChargePen = Freeze(Round(new Pen(ChargeBrush, 1.6)));
    }

    static Pen Round(Pen p)
    {
        p.StartLineCap = p.EndLineCap = PenLineCap.Round;
        p.LineJoin = PenLineJoin.Round;
        return p;
    }

    static Pen Freeze(Pen p)
    {
        p.Freeze();
        return p;
    }

    Point? _mouse;

    public HistoryChart()
    {
        Focusable = false;
        SnapsToDevicePixels = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _mouse = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouse = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        EnsureBrushes();
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // the whole area catches the mouse
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var plot = new Rect(0, TopPad, w - AxisW, h - TopPad - AxisH);
        var end = DateTime.Now;
        var start = end.AddHours(-Math.Max(1, RangeHours));
        double span = (end - start).TotalSeconds;
        double X(DateTime t) => plot.Left + (t - start).TotalSeconds / span * plot.Width;
        double Y(int pc) => plot.Top + (100 - Math.Clamp(pc, 0, 100)) / 100.0 * plot.Height;

        // Grid at 0, 50 and 100% with labels on the right.
        foreach (int lvl in new[] { 100, 50, 0 })
        {
            double y = Snap(Y(lvl));
            dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var ft = Text(lvl.ToString(CultureInfo.InvariantCulture), 10, LabelBrush, ppd);
            dc.DrawText(ft, new Point(w - ft.Width, y - ft.Height / 2));
        }

        // Time labels at the bottom.
        foreach (var (t, label) in Ticks(start, end))
        {
            double x = X(t);
            double sx = Snap(x);
            dc.DrawLine(GridPen, new Point(sx, plot.Bottom), new Point(sx, plot.Bottom + 3));
            var ft = Text(label, 10, LabelBrush, ppd);
            dc.DrawText(ft, new Point(Math.Clamp(x - ft.Width / 2, plot.Left, plot.Right - ft.Width), plot.Bottom + 4));
        }

        var all = Points ?? Array.Empty<HistoryPoint>();
        int first = 0;
        while (first < all.Count && all[first].Time < start) first++;
        int from = Math.Max(0, first - 1); // the point before the start keeps the line from the left edge
        bool any = first < all.Count;

        if (!any)
        {
            var ft = Text(Loc.T("chartNoData"), 11, LabelBrush, ppd);
            dc.DrawText(ft, new Point(plot.Left + (plot.Width - ft.Width) / 2, plot.Top + (plot.Height - ft.Height) / 2));
            return;
        }

        dc.PushClip(new RectangleGeometry(new Rect(plot.Left, 0, plot.Width, h)));

        // Full-height charging bands; adjacent segments merge into one band.
        double? bandStart = null, bandEnd = null;
        for (int i = from; i < all.Count; i++)
        {
            var a = all[i];
            bool open = i + 1 < all.Count
                ? a.Charging && all[i + 1].Time - a.Time <= BatteryAnalysis.MaxGap
                : a.Charging && end - a.Time <= BatteryAnalysis.MaxGap;
            if (!open) continue;
            double x1 = X(a.Time), x2 = X(i + 1 < all.Count ? all[i + 1].Time : end);
            if (bandEnd.HasValue && Math.Abs(bandEnd.Value - x1) < 0.01) bandEnd = x2;
            else
            {
                if (bandStart.HasValue) dc.DrawRectangle(BandBrush, null, new Rect(bandStart.Value, plot.Top, bandEnd!.Value - bandStart.Value, plot.Height));
                bandStart = x1;
                bandEnd = x2;
            }
        }
        if (bandStart.HasValue) dc.DrawRectangle(BandBrush, null, new Rect(bandStart.Value, plot.Top, bandEnd!.Value - bandStart.Value, plot.Height));

        // Level line: continuous polylines, one per run with the same pen, so the joins are smooth.
        StreamGeometry? geo = null;
        StreamGeometryContext? ctx = null;
        Pen? cur = null;
        void Flush()
        {
            if (ctx == null) return;
            ctx.Close();
            geo!.Freeze();
            dc.DrawGeometry(null, cur, geo);
            geo = null;
            ctx = null;
            cur = null;
        }
        // Charge is an integer, so raw points give 1% steps. Keep only the points where the level changed,
        // plus the edges of gaps and charging: then the slope is smooth.
        bool Gap(int i) => all[i].Time - all[i - 1].Time > BatteryAnalysis.MaxGap;
        bool Keep(int i) =>
            i == from || i == all.Count - 1
            || all[i].Percent != all[i - 1].Percent || all[i].Charging != all[i - 1].Charging || Gap(i)
            || all[i + 1].Charging != all[i].Charging || Gap(i + 1);
        int prev = from;
        for (int i = from + 1; i < all.Count; i++)
        {
            if (!Keep(i)) continue;
            var a = all[prev];
            var b = all[i];
            prev = i;
            var pen = b.Time - a.Time > BatteryAnalysis.MaxGap ? GapPen : a.Charging || b.Charging ? ChargePen : LinePen;
            if (pen != cur)
            {
                Flush();
                geo = new StreamGeometry();
                ctx = geo.Open();
                ctx.BeginFigure(new Point(X(a.Time), Y(a.Percent)), false, false);
                cur = pen;
            }
            ctx!.LineTo(new Point(X(b.Time), Y(b.Percent)), true, true);
        }
        Flush();
        var last = all[^1];
        dc.DrawEllipse(last.Charging ? ChargeBrush : InkBrush, null, new Point(X(last.Time), Y(last.Percent)), 2.6, 2.6);
        dc.Pop();

        // Hover: nearest point, vertical line, and a tooltip box with time and level.
        if (_mouse is { } m && m.X >= plot.Left && m.X <= plot.Right)
        {
            var at = start.AddSeconds((m.X - plot.Left) / plot.Width * span);
            int best = -1;
            double bestD = double.MaxValue;
            for (int i = first; i < all.Count; i++)
            {
                double d = Math.Abs((all[i].Time - at).TotalSeconds);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best < 0) return;
            var p = all[best];
            double px = X(p.Time), py = Y(p.Percent);
            double sx = Snap(px);
            dc.DrawLine(CursorPen, new Point(sx, plot.Top), new Point(sx, plot.Bottom));
            dc.DrawEllipse(p.Charging ? ChargeBrush : InkBrush, RimPen, new Point(px, py), 3.5, 3.5);

            var lines = new List<FormattedText>
            {
                Text(BatteryAnalysis.When(p.Time), 11, Text2Brush, ppd),
                Text($"{p.Percent}%", 12, InkBrush, ppd, bold: true),
            };
            if (p.Charging) lines.Add(Text(Loc.T("chartCharging"), 11, ChargeBrush, ppd));
            double tw = lines.Max(l => l.Width) + 16;
            double th = lines.Sum(l => l.Height) + 10;
            double tx = px + 10 + tw <= plot.Right ? px + 10 : px - 10 - tw;
            tx = Math.Max(plot.Left, tx);
            double ty = plot.Top;
            dc.DrawRoundedRectangle(TipBrush, null, new Rect(tx, ty, tw, th), 6, 6);
            double ly = ty + 5;
            foreach (var l in lines)
            {
                dc.DrawText(l, new Point(tx + 8, ly));
                ly += l.Height;
            }
        }
    }

    /// <summary>24 h: every 6 clock hours. 7 days: every midnight.</summary>
    static IEnumerable<(DateTime, string)> Ticks(DateTime start, DateTime end)
    {
        if ((end - start).TotalHours <= 48)
        {
            var t = start.Date.AddHours(Math.Ceiling(start.TimeOfDay.TotalHours / 6) * 6);
            for (; t < end; t = t.AddHours(6)) yield return (t, t.ToString("HH:mm", CultureInfo.InvariantCulture));
        }
        else
        {
            for (var t = start.Date.AddDays(1); t < end; t = t.AddDays(1)) yield return (t, t.ToString(Loc.T("dateShort"), Loc.Instance.Culture));
        }
    }

    static double Snap(double v) => Math.Round(v) + 0.5;

    static FormattedText Text(string s, double size, Brush b, double ppd, bool bold = false) =>
        new(s, Loc.Instance.Culture, FlowDirection.LeftToRight, bold ? FaceBold : Face, size, b, ppd);
}
