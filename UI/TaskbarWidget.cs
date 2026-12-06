using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using BorderMix.Battery;

namespace BorderMix.UI;

/// <summary>
/// Charge right on the taskbar, directly to the left of the tray.
/// Windows 11 does not allow third-party elements inside the taskbar, so this is a transparent window on top of it.
/// Tracks the taskbar position and hides when a game or video is fullscreen or the taskbar is auto-hidden.
/// Recalculates the position on Windows events (focus, taskbar or tray movement, fullscreen, Explorer restart),
/// not by constant polling; every 5 s a backup check runs in case an event did not arrive.
/// </summary>
internal sealed class TaskbarWidget : Window
{
    readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _plate;
    readonly DispatcherTimer _safety, _settle;
    readonly WinEventProc _onForeground, _onLocation;
    readonly uint _appbarMsg = RegisterWindowMessage("BorderMix.TaskbarWidget.AppBar");
    readonly uint _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
    IntPtr _hwnd, _fgHook, _locHook, _taskbar, _tray;
    bool _enabled, _hooked, _appbar, _queued;
    IReadOnlyList<BatteryReading> _readings = [];
    Func<string, int> _lowAt = _ => 20;
    Brush _idle = Brushes.Transparent, _hover = Brushes.Transparent;

    static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public event Action? Clicked;

    public TaskbarWidget()
    {
        Title = "BorderMix widget";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.Width;
        Height = 48;
        Left = -32000;
        Top = -32000;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Yu Gothic UI, Microsoft YaHei UI");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

        _plate = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(0, 4, 0, 4),
            Child = _row,
        };
        Content = _plate;
        _plate.MouseEnter += (_, _) => _plate.Background = _hover;
        _plate.MouseLeave += (_, _) => _plate.Background = _idle;
        _plate.MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        ToolTipService.SetInitialShowDelay(_plate, 300);
        ToolTipService.SetPlacement(_plate, System.Windows.Controls.Primitives.PlacementMode.Top);

        _safety = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _safety.Tick += (_, _) => Place();
        // Fullscreen and taskbar animations do not finish instantly: check again once everything settles.
        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _settle.Tick += (_, _) => { _settle.Stop(); Place(); };

        // A click on the taskbar raises it above everything; switching to a game can open fullscreen.
        _onForeground = (_, _, _, _, _, _, _) => Queue();
        // Movement of the taskbar itself (auto-hide) or of the tray (the number of icons changed).
        _onLocation = (_, _, hwnd, obj, _, _, _) =>
        {
            if (obj == 0 && hwnd != IntPtr.Zero && (hwnd == _taskbar || hwnd == _tray)) Queue();
        };
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        // The window is needed at once, even hidden: taskbar messages arrive at it.
        new WindowInteropHelper(this).EnsureHandle();
    }

    void OnPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => { Rebuild(); Queue(); });

    void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Queue);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        int ex = GetWindowLong(_hwnd, GwlExStyle);
        SetWindowLong(_hwnd, GwlExStyle, ex | WsExToolWindow | WsExNoActivate);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // ABN_STATECHANGE, ABN_POSCHANGED, ABN_FULLSCREENAPP: the taskbar changed, or something opened or closed fullscreen.
        if (msg == (int)_appbarMsg) Queue();
        // Explorer restarted: the old hooks point at dead windows.
        else if (msg == (int)_taskbarCreatedMsg && _hooked)
        {
            Unhook();
            Hook();
            Queue();
        }
        return IntPtr.Zero;
    }

    public void Update(IReadOnlyList<BatteryReading> readings, Func<string, int> lowAt, bool enabled)
    {
        _readings = readings;
        _lowAt = lowAt;
        _enabled = enabled;
        Rebuild();
        if (_enabled) Hook();
        else Unhook();
        Place();
    }

    /// <summary>Merges a burst of events (taskbar animation, dragging) into one recalculation.</summary>
    void Queue()
    {
        _settle.Stop();
        _settle.Start();
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(() => { _queued = false; Place(); }, DispatcherPriority.Background);
    }

    void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        _fgHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _onForeground, 0, 0, WinEventOutOfContext);
        _taskbar = FindWindow("Shell_TrayWnd", null);
        if (_taskbar != IntPtr.Zero)
        {
            _tray = FindWindowEx(_taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            GetWindowThreadProcessId(_taskbar, out uint pid);
            // Explorer windows only: other apps do not get in here.
            _locHook = SetWinEventHook(EventObjectLocationChange, EventObjectLocationChange, IntPtr.Zero, _onLocation, pid, 0,
                WinEventOutOfContext | WinEventSkipOwnProcess);
        }
        var abd = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Hwnd = _hwnd, CallbackMessage = _appbarMsg };
        _appbar = SHAppBarMessage(AbmNew, ref abd) != UIntPtr.Zero;
        _safety.Start();
    }

    void Unhook()
    {
        if (!_hooked) return;
        _hooked = false;
        _safety.Stop();
        _settle.Stop();
        if (_fgHook != IntPtr.Zero) UnhookWinEvent(_fgHook);
        if (_locHook != IntPtr.Zero) UnhookWinEvent(_locHook);
        _fgHook = _locHook = IntPtr.Zero;
        if (_appbar)
        {
            var abd = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Hwnd = _hwnd };
            SHAppBarMessage(AbmRemove, ref abd);
            _appbar = false;
        }
    }

    /// <summary>Colours to match the taskbar theme: light taskbar → dark text.</summary>
    void Rebuild()
    {
        var inkD = TrayIcon.InkForTaskbar();
        bool light = inkD.R < 0x80;
        var ink = Color.FromRgb(inkD.R, inkD.G, inkD.B);
        var charge = light ? Palette.OnLight(Palette.Charge) : Palette.Charge;
        var low = light ? Palette.OnLight(Palette.Low) : Palette.Low;
        // A nearly transparent background catches the mouse over the whole area; hover highlight, like taskbar buttons.
        _idle = Palette.Frozen(light ? Colors.White : Colors.Black, 1);
        _hover = Palette.Frozen(light ? Colors.Black : Colors.White, light ? (byte)0x12 : (byte)0x16);
        _plate.Background = _plate.IsMouseOver ? _hover : _idle;

        _row.Children.Clear();
        var tip = new Grid();
        tip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        foreach (var r in _readings)
        {
            if (r.Percent < 0) continue;
            bool charging = r.Online && r.Charging;
            bool isLow = r.Online && !charging && r.Percent <= _lowAt(r.Key);
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(_row.Children.Count == 0 ? 0 : 12, 0, 0, 0),
                Opacity = r.Online ? 1 : 0.45,
            };
            item.Children.Add(new TextBlock
            {
                Text = Glyph(r.Kind), FontFamily = Icons, FontSize = 14, Foreground = Palette.Frozen(ink),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 5, 0),
            });
            item.Children.Add(new TextBlock
            {
                Text = $"{r.Percent}%", FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                Foreground = Palette.Frozen(charging ? charge : isLow ? low : ink),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (charging)
                item.Children.Add(new TextBlock
                {
                    Text = "", FontFamily = Icons, FontSize = 10, Foreground = Palette.Frozen(charge),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1, 0, 0),
                });
            _row.Children.Add(item);

            // Tooltip is a table: name, charge, status.
            int row = tip.RowDefinitions.Count;
            tip.RowDefinitions.Add(new RowDefinition());
            AddCell(tip, row, 0, r.Name, Palette.Ink, new Thickness(0, 1, 14, 1));
            AddCell(tip, row, 1, $"{r.Percent}%", Palette.Ink, new Thickness(0, 1, 14, 1), right: true);
            AddCell(tip, row, 2, Loc.T(!r.Online ? "statusNoResponse" : charging ? "statusCharging" : "statusOnBattery"),
                charging ? Palette.Charge : Palette.Muted, new Thickness(0, 1, 0, 1));
        }

        _plate.ToolTip = tip.RowDefinitions.Count == 0 ? null : new ToolTip
        {
            Content = tip,
            Background = Palette.Frozen(Color.FromRgb(0x1C, 0x1D, 0x20)),
            BorderBrush = Palette.Frozen(Color.FromRgb(0x33, 0x34, 0x38)),
            Padding = new Thickness(10, 6, 10, 6),
            FontFamily = FontFamily,
            FontSize = 12,
        };
    }

    /// <summary>For --shot: the widget content on a dark strip, like on the taskbar, without showing it on screen.</summary>
    internal FrameworkElement Preview(IReadOnlyList<BatteryReading> readings, Func<string, int> lowAt)
    {
        _readings = readings;
        _lowAt = lowAt;
        Rebuild();
        Content = null;
        var host = new Border
        {
            Background = Palette.Frozen(Color.FromRgb(0x1C, 0x1C, 0x1C)),
            Height = 48,
            Padding = new Thickness(8, 0, 8, 0),
            Child = _plate,
        };
        System.Windows.Documents.TextElement.SetFontFamily(host, FontFamily);
        TextOptions.SetTextFormattingMode(host, TextFormattingMode.Display);
        host.Measure(new Size(double.PositiveInfinity, 48));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        return host;
    }

    static void AddCell(Grid g, int row, int col, string text, Color c, Thickness margin, bool right = false)
    {
        var tb = new TextBlock
        {
            Text = text, Foreground = Palette.Frozen(c), Margin = margin,
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        Grid.SetRow(tb, row);
        Grid.SetColumn(tb, col);
        g.Children.Add(tb);
    }

    static string Glyph(DeviceKind k) => k switch { DeviceKind.Headset => "", DeviceKind.Keyboard => "", _ => "" };

    /// <summary>Places the widget on the taskbar, or hides it if the taskbar is not visible.</summary>
    void Place()
    {
        try
        {
            if (!_enabled || _row.Children.Count == 0 || !TryGetSpot(out int right, out RECT bar, out double scale))
            {
                if (IsVisible) Hide();
                return;
            }
            double hDip = (bar.B - bar.T) / scale;
            if (Math.Abs(Height - hDip) > 0.5) Height = hDip;
            if (!IsVisible) Show();
            UpdateLayout();
            int wPx = (int)Math.Ceiling(ActualWidth * scale);
            int x = right - wPx - (int)Math.Round(4 * scale);
            SetWindowPos(_hwnd, HwndTopmost, x, bar.T, 0, 0, SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        }
        catch (Exception ex) { Log.Write("widget: " + ex.Message); }
    }

    bool TryGetSpot(out int right, out RECT bar, out double scale)
    {
        right = 0;
        scale = 1;
        var tb = FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero || !GetWindowRect(tb, out bar)) { bar = default; return false; }
        // The taskbar appeared later than us (Windows sign-in) or changed without a message: reinstall the hooks.
        if (_hooked && tb != _taskbar)
        {
            Unhook();
            Hook();
        }
        var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(tb, 2), ref mi)) return false;
        var mon = mi.Monitor;

        // Only a horizontal taskbar at the bottom (Windows 11 has no other kind), and only when it is fully on screen.
        if (bar.R - bar.L <= bar.B - bar.T || bar.B < mon.B - 2 || bar.B > mon.B + 1) return false;
        if (FullscreenApp(mon)) return false;

        right = bar.R - 300;
        var tray = FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && GetWindowRect(tray, out var tr) && tr.R > tr.L) right = tr.L;
        uint dpi = GetDpiForWindow(tb);
        scale = dpi > 0 ? dpi / 96.0 : 1;
        return true;
    }

    /// <summary>A fullscreen game, video or presentation: the widget must not cover it.</summary>
    bool FullscreenApp(RECT mon)
    {
        if (SHQueryUserNotificationState(out int st) == 0 && st is 2 or 3 or 4) return true; // BUSY, D3D_FULL_SCREEN, PRESENTATION_MODE
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd) return false;
        var cls = new StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        return GetWindowRect(fg, out var r) && r.L <= mon.L && r.T <= mon.T && r.R >= mon.R && r.B >= mon.B;
    }

    protected override void OnClosed(EventArgs e)
    {
        Unhook();
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        base.OnClosed(e);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AppBarData { public int Size; public IntPtr Hwnd; public uint CallbackMessage; public uint Edge; public RECT Rect; public IntPtr LParam; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int L, T, R, B; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public RECT Monitor; public RECT Work; public uint Flags; }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    const int GwlExStyle = -20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
    const uint SwpNoSize = 0x1, SwpNoActivate = 0x10, SwpNoOwnerZOrder = 0x200;
    const uint EventSystemForeground = 0x3, EventObjectLocationChange = 0x800B, WinEventOutOfContext = 0, WinEventSkipOwnProcess = 0x2;
    const uint AbmNew = 0, AbmRemove = 1;
    static readonly IntPtr HwndTopmost = new(-1);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo mi);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg, ref AppBarData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
