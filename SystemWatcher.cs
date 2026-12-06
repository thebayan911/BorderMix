using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;

namespace BorderMix;

/// <summary>
/// Tells when to run an extra charge poll: a HID device (dongle, cable) was plugged in or unplugged,
/// or the PC woke from sleep. Events arrive on different threads: App moves them to the UI thread itself.
/// </summary>
internal sealed class SystemWatcher : IDisposable
{
    readonly HwndSource _window;
    readonly IntPtr _notify;

    public event Action? DevicesChanged;
    public event Action? Resumed;

    public SystemWatcher()
    {
        // A separate invisible top-level window: Windows sends WM_DEVICECHANGE to it.
        _window = new HwndSource(new HwndSourceParameters("BorderMix.SystemWatcher")
        {
            WindowStyle = 0,
            ExtendedWindowStyle = 0x80, // WS_EX_TOOLWINDOW
            PositionX = 0,
            PositionY = 0,
            Width = 0,
            Height = 0,
            ParentWindow = IntPtr.Zero,
        });
        _window.AddHook(Hook);

        var filter = new DevBroadcastDeviceInterface
        {
            Size = Marshal.SizeOf<DevBroadcastDeviceInterface>(),
            DeviceType = DbtDevTypDeviceInterface,
            ClassGuid = HidClass,
        };
        _notify = RegisterDeviceNotification(_window.Handle, ref filter, 0);
        if (_notify == IntPtr.Zero) Log.Write("RegisterDeviceNotification: " + Marshal.GetLastWin32Error());

        SystemEvents.PowerModeChanged += OnPower;
    }

    void OnPower(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Resumed?.Invoke();
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange)
        {
            int ev = (int)wParam;
            if (ev is DbtDeviceArrival or DbtDeviceRemoveComplete or DbtDevNodesChanged) DevicesChanged?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPower;
        if (_notify != IntPtr.Zero) UnregisterDeviceNotification(_notify);
        _window.Dispose();
    }

    const int WmDeviceChange = 0x0219;
    const int DbtDeviceArrival = 0x8000, DbtDeviceRemoveComplete = 0x8004, DbtDevNodesChanged = 0x0007;
    const int DbtDevTypDeviceInterface = 5;
    static readonly Guid HidClass = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevBroadcastDeviceInterface
    {
        public int Size;
        public int DeviceType;
        public int Reserved;
        public Guid ClassGuid;
        public char Name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr RegisterDeviceNotification(IntPtr recipient, ref DevBroadcastDeviceInterface filter, int flags);

    [DllImport("user32.dll")]
    static extern bool UnregisterDeviceNotification(IntPtr handle);
}
