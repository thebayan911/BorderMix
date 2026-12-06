using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace BorderMix.UI;

public partial class FlyoutWindow : Window
{
    readonly FlyoutVm _vm;
    readonly DispatcherTimer _peaks, _refresh;
    DateTime _hiddenAt = DateTime.MinValue;
    int _ticks;

    internal event Action? Opened;
    internal event Action? RefreshRequested;

    internal FlyoutWindow(FlyoutVm vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        ApplyTheme();
        Theme.Changed += ApplyTheme;
        _vm.SoundSettingsRequested += OpenSoundSettings;

        _peaks = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _peaks.Tick += (_, _) => _vm.RefreshPeaks();
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refresh.Tick += (_, _) =>
        {
            _vm.RefreshAudio();
            // While the panel is open, refresh the charge more often than in the background (once a minute).
            if (++_ticks % 15 == 0) RefreshRequested?.Invoke();
        };

        Deactivated += (_, _) => HideFlyout();
        SizeChanged += (_, _) => Anchor();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) HideFlyout();
            // Enter in the name field = done: clear focus, the name is already saved.
            else if (e.Key == Key.Enter && Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            {
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        };

        new WindowInteropHelper(this).EnsureHandle();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;

        // Do not show in Alt+Tab.
        int ex = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, (ex | WsExToolWindow) & ~WsExAppWindow);

        // Dark border, rounded corners and shadow come from Windows 11 itself; the background is solid graphite.
        int on = 1, round = 2, none = 1, border = 0x00332F2E; // COLORREF 0x00BBGGRR = #2E2F33
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));     // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));  // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
        DwmSetWindowAttribute(hwnd, 38, ref none, sizeof(int));   // DWMWA_SYSTEMBACKDROP_TYPE = NONE
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
    }

    public void Toggle()
    {
        if (IsVisible) { HideFlyout(); return; }
        // A click on the tray icon first takes focus from the panel and hides it; do not reopen it.
        if ((DateTime.Now - _hiddenAt).TotalMilliseconds < 300) return;
        ShowFlyout();
    }

    public void ShowFlyout()
    {
        _vm.RefreshAudio();
        Opened?.Invoke();
        if (!IsVisible)
        {
            Show();
            UpdateLayout();
            Anchor();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Slide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }
        Activate();
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
        _peaks.Start();
        _refresh.Start();
    }

    public void HideFlyout()
    {
        if (!IsVisible) return;
        _hiddenAt = DateTime.Now;
        _peaks.Stop();
        _refresh.Stop();
        Keyboard.ClearFocus();
        Hide();
        _vm.CollapseAll();
    }

    /// <summary>For the --shot screenshot: the window stays where it was placed.</summary>
    internal bool Pinned { get; set; }

    void Anchor()
    {
        if (!IsVisible || Pinned) return;
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth - 12;
        Top = wa.Bottom - ActualHeight - 12;
    }

    void OpenSoundSettings()
    {
        HideFlyout();
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("settings: " + ex.Message); }
    }

    /// <summary>Theme brushes for the XAML (DynamicResource) and a repaint of the hand-drawn controls.</summary>
    void ApplyTheme()
    {
        var t = Theme.Current;
        Resources["AccentBrush"] = Palette.Frozen(t.Accent);
        Resources["ChargeBrush"] = Palette.Frozen(t.Charge);
        Repaint(this);
    }

    static void Repaint(DependencyObject d)
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is VolumeBar or HistoryChart) ((UIElement)c).InvalidateVisual();
            Repaint(c);
        }
    }

    const int GwlExStyle = -20, WsExToolWindow = 0x80, WsExAppWindow = 0x40000;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
}
