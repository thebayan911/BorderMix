using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using BorderMix.Battery;
using WF = System.Windows.Forms;

namespace BorderMix.UI;

/// <summary>Tray icon: number = lowest charge, bar at the bottom = level and colour.</summary>
internal sealed class TrayIcon : IDisposable
{
    readonly WF.NotifyIcon _icon = new();
    readonly WF.ToolStripMenuItem _open, _refresh, _autostart, _widget, _settings, _sound, _exit;
    bool _syncing;
    IntPtr _hIcon;

    /// <summary>The "Battery on the taskbar" check mark; App holds the real value.</summary>
    public bool WidgetOn
    {
        get => _widget.Checked;
        set { _syncing = true; _widget.Checked = value; _syncing = false; }
    }
    public event Action<bool>? WidgetToggled;

    public event Action? Clicked;
    public event Action? OpenRequested;
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action? SoundSettingsRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        var font = new Font("Segoe UI", 9.5f);
        var menu = new WF.ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = font };
        _open = new WF.ToolStripMenuItem("", null, (_, _) => OpenRequested?.Invoke()) { Font = new Font(font, FontStyle.Bold) };
        _refresh = new WF.ToolStripMenuItem("", null, (_, _) => RefreshRequested?.Invoke());
        _autostart = new WF.ToolStripMenuItem("") { Checked = SafeAutostart(), CheckOnClick = true };
        _autostart.CheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            try { Autostart.Set(_autostart.Checked); }
            catch (Exception ex) { Log.Write("autostart: " + ex.Message); }
        };
        _widget = new WF.ToolStripMenuItem("") { CheckOnClick = true };
        _widget.Click += (_, _) => WidgetToggled?.Invoke(_widget.Checked);
        _settings = new WF.ToolStripMenuItem("", null, (_, _) => SettingsRequested?.Invoke());
        _sound = new WF.ToolStripMenuItem("", null, (_, _) => SoundSettingsRequested?.Invoke());
        _exit = new WF.ToolStripMenuItem("", null, (_, _) => ExitRequested?.Invoke());
        menu.Items.AddRange([
            _open, _refresh, new WF.ToolStripSeparator(),
            _autostart, _widget, _settings, _sound, new WF.ToolStripSeparator(),
            _exit,
        ]);
        menu.Opening += (_, _) =>
        {
            _syncing = true;
            _autostart.Checked = SafeAutostart();
            _syncing = false;
        };
        Relabel();
        Loc.Instance.Changed += Relabel;

        _icon.ContextMenuStrip = menu;
        _icon.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) Clicked?.Invoke(); };
        _icon.Text = "BorderMix";
        SetIcon(null);
        _icon.Visible = true;
    }

    /// <summary>Menu texts in the current language.</summary>
    void Relabel()
    {
        _open.Text = Loc.T("menuOpen");
        _refresh.Text = Loc.T("menuRefresh");
        _autostart.Text = Loc.T("menuAutostart");
        _widget.Text = Loc.T("menuWidget");
        _settings.Text = Loc.T("settings");
        _sound.Text = Loc.T("menuSound");
        _exit.Text = Loc.T("menuExit");
    }

    static bool SafeAutostart()
    {
        try { return Autostart.IsEnabled; } catch { return false; }
    }

    public void Update(IReadOnlyList<BatteryReading> readings, Func<string, int> lowAt)
    {
        var lowest = readings.Where(r => r.Online && r.Percent >= 0).OrderBy(r => r.Percent).FirstOrDefault();
        SetIcon(lowest, lowest != null ? lowAt(lowest.Key) : 20);

        // Tooltip: one line per device, "name: value"; charging is part of the label.
        var lines = new List<string> { "BorderMix" };
        foreach (var r in readings)
        {
            if (!r.Online || r.Percent < 0) lines.Add(Loc.F("trayNotResponding", r.Name));
            else if (r.Charging) lines.Add(Loc.F("trayCharging", r.Name, r.Percent));
            else lines.Add($"{r.Name}: {r.Percent}%");
        }
        string text = string.Join("\n", lines);
        _icon.Text = text.Length > 127 ? text[..127] : text;
    }

    public void Notify(string title, string text) =>
        _icon.ShowBalloonTip(5000, title, text, WF.ToolTipIcon.Warning);

    void SetIcon(BatteryReading? r, int lowAt = 20)
    {
        using var bmp = Draw(r, Math.Max(16, WF.SystemInformation.SmallIconSize.Width), lowAt);
        IntPtr h = bmp.GetHicon();
        _icon.Icon = Icon.FromHandle(h);
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        _hIcon = h;
    }

    /// <summary>Light taskbar → dark icon text, otherwise white.</summary>
    internal static Color InkForTaskbar()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (k?.GetValue("SystemUsesLightTheme") is int light && light == 1) return Color.FromArgb(0x1C, 0x1D, 0x20);
        }
        catch { }
        return Color.White;
    }

    /// <summary>Draws the icon at the given size (separate, so it can be saved for checking).</summary>
    internal static Bitmap Draw(BatteryReading? r, int size, int lowAt = 20)
    {
        float s = size / 16f;
        var ink = InkForTaskbar();
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            if (r == null)
            {
                using var f = new Font("Segoe Fluent Icons", 13f * s, GraphicsUnit.Pixel);
                using var inkBrush = new SolidBrush(ink);
                DrawCentered(g, "", f, inkBrush, new RectangleF(0, 0, size, size));
            }
            else
            {
                var c = Palette.ForLevel(r.Percent, r.Charging, r.Online, lowAt);
                if (ink.R < 0x80 && c != Palette.Off) c = Palette.OnLight(c); // light taskbar
                var color = c == Palette.Ink ? ink : Color.FromArgb(c.R, c.G, c.B);
                float barH = Math.Max(2f, 3f * s);
                var track = new RectangleF(1 * s, size - barH, size - 2 * s, barH);
                using (var dim = new SolidBrush(Color.FromArgb(90, ink))) g.FillRectangle(dim, track);
                using (var fill = new SolidBrush(color))
                    g.FillRectangle(fill, track with { Width = Math.Max(1, track.Width * Math.Clamp(r.Percent, 0, 100) / 100f) });

                string t = r.Percent >= 100 ? "100" : r.Percent.ToString();
                float fs = (t.Length >= 3 ? 8f : 11.5f) * s;
                using var f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel);
                using var textBrush = new SolidBrush(r.Percent <= lowAt && !r.Charging ? color : ink);
                DrawCentered(g, t, f, textBrush, new RectangleF(0, -0.5f * s, size, size - barH));
            }
        }
        return bmp;
    }

    static void DrawCentered(Graphics g, string text, Font f, Brush b, RectangleF area)
    {
        using var fmt = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        };
        g.DrawString(text, f, b, area, fmt);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    sealed class DarkColors : WF.ProfessionalColorTable
    {
        static readonly Color Bg = Color.FromArgb(0x1C, 0x1D, 0x20);
        static readonly Color Sel = Color.FromArgb(0x2E, 0x2F, 0x34);
        static readonly Color Line = Color.FromArgb(0x33, 0x34, 0x38);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Sel;
        public override Color MenuItemSelected => Sel;
        public override Color MenuItemSelectedGradientBegin => Sel;
        public override Color MenuItemSelectedGradientEnd => Sel;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Bg;
        public override Color CheckSelectedBackground => Sel;
        public override Color CheckPressedBackground => Sel;
    }

    internal sealed class DarkRenderer : WF.ToolStripProfessionalRenderer
    {
        static readonly Color Selected = Color.FromArgb(0x2E, 0x2F, 0x34);

        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        /// <summary>
        /// Draws the item highlight itself. In a WPF app, WinForms thinks visual styles are off,
        /// and instead of the DarkColors colours it uses the system light blue, where white text is not visible.
        /// </summary>
        protected override void OnRenderMenuItemBackground(WF.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.IsOnDropDown) { base.OnRenderMenuItemBackground(e); return; }
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
            var r = new RectangleF(4 * s, 1 * s, e.Item.Width - 8 * s, e.Item.Height - 2 * s);
            using (var path = Rounded(r, 4 * s))
            using (var b = new SolidBrush(Selected))
                g.FillPath(b, path);
            g.SmoothingMode = mode;
        }

        static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnRenderItemText(WF.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Color.FromArgb(0xE8, 0xEC, 0xF3);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(WF.ToolStripItemImageRenderEventArgs e)
        {
            using var f = new Font("Segoe Fluent Icons", 10f);
            var a = Palette.Accent;
            using var b = new SolidBrush(Color.FromArgb(a.R, a.G, a.B));
            DrawCentered(e.Graphics, "", f, b, e.ImageRectangle);
        }
    }
}
