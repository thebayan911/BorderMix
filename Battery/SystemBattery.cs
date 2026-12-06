using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BorderMix.Battery;

/// <summary>
/// Bluetooth devices whose level Windows itself knows (the one shown in Settings, Bluetooth &amp; devices):
/// headphones that report it over the hands-free profile, and BLE devices with the battery service.
/// The level is the device property {104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2, one byte in percent,
/// on one of the device's BTHENUM / BTHLE nodes. Classic devices are online when the Bluetooth API
/// says "connected"; for BLE devices Windows gives no such flag here, so they count as online.
/// </summary>
internal static partial class BluetoothBattery
{
    public static List<BatteryReading> Poll(Action<string>? log = null)
    {
        var result = new List<BatteryReading>();
        var classic = ClassicDevices(log);
        var levels = new Dictionary<string, (int Level, string? Name, bool Le)>();

        foreach (string enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
        {
            foreach (string id in DeviceIds(enumerator))
            {
                string? addr = Address(id);
                if (addr == null) continue;
                if (CM_Locate_DevNodeW(out uint node, id, 0) != 0) continue;
                var bytes = Property(node, BatteryKey, out uint type);
                if (bytes == null || bytes.Length < 1 || type != DevpropTypeByte) continue;
                int level = bytes[0];
                if (level > 100) continue;
                string? name = String(node, FriendlyNameKey) ?? String(node, NameKey);
                bool le = enumerator != "BTHENUM";
                log?.Invoke($"BT {addr} {id[..Math.Min(id.Length, 60)]}: {level}% name={name}");
                // Prefer the device node's own name (BTHENUM\DEV_..., BTHLE\DEV_...) over service names.
                bool deviceNode = id.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase);
                if (!levels.TryGetValue(addr, out var old) || deviceNode)
                    levels[addr] = (level, deviceNode || old.Name == null ? name : old.Name, le);
            }
        }

        foreach (var (addr, v) in levels)
        {
            classic.TryGetValue(addr, out var c);
            string name = c.Name is { Length: > 0 } ? c.Name : v.Name ?? "Bluetooth " + addr;
            var kind = c.Cod != 0 ? KindFromClass(c.Cod) : KindFromName(name);
            bool online = c.Name != null ? c.Connected : true;
            result.Add(new BatteryReading($"bt:{addr}", name, kind, v.Level, false, online, DateTime.Now));
        }
        return result;
    }

    /// <summary>Bluetooth class of device: major 4 = audio, 5 = peripheral (keyboard, mouse, gamepad).</summary>
    internal static DeviceKind KindFromClass(uint cod)
    {
        uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
        if (major == 4) return DeviceKind.Headset;
        if (major != 5) return DeviceKind.Other;
        if ((minor & 0x0F) is 1 or 2) return DeviceKind.Gamepad;
        return ((minor >> 4) & 3) switch { 1 or 3 => DeviceKind.Keyboard, 2 => DeviceKind.Mouse, _ => DeviceKind.Other };
    }

    internal static DeviceKind KindFromName(string name) =>
        HeadsetName().IsMatch(name) ? DeviceKind.Headset
        : MouseName().IsMatch(name) ? DeviceKind.Mouse
        : KeyboardName().IsMatch(name) ? DeviceKind.Keyboard
        : GamepadName().IsMatch(name) ? DeviceKind.Gamepad
        : DeviceKind.Other;

    [GeneratedRegex(@"head|buds|pods|earphone|tune|wh-|wf-|jbl|bose|beats|sennheiser|jabra|навушн|гарнітур", RegexOptions.IgnoreCase)]
    private static partial Regex HeadsetName();
    [GeneratedRegex(@"mouse|mx master|mx anywhere|trackball|миш", RegexOptions.IgnoreCase)]
    private static partial Regex MouseName();
    [GeneratedRegex(@"keyboard|keys|клавіат", RegexOptions.IgnoreCase)]
    private static partial Regex KeyboardName();
    [GeneratedRegex(@"controller|gamepad|xbox|dualsense|dualshock|joy-con|pro controller|геймпад", RegexOptions.IgnoreCase)]
    private static partial Regex GamepadName();

    /// <summary>The 12-digit Bluetooth address in an instance id (DEV_001122334455, ...&amp;001122334455_C00000000).</summary>
    internal static string? Address(string instanceId)
    {
        var m = AddressRegex().Matches(instanceId);
        return m.Count > 0 ? m[^1].Groups[1].Value.ToUpperInvariant() : null;
    }

    [GeneratedRegex(@"(?<=[_&])([0-9A-Fa-f]{12})(?=_|\\|$)")]
    private static partial Regex AddressRegex();

    // ---------- Classic Bluetooth: names, class of device, connected flag ----------

    [StructLayout(LayoutKind.Sequential)]
    struct SearchParams
    {
        public int Size;
        public int ReturnAuthenticated, ReturnRemembered, ReturnUnknown, ReturnConnected, IssueInquiry;
        public byte TimeoutMultiplier;
        public IntPtr Radio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DeviceInfo
    {
        public int Size;
        public ulong Address;
        public uint ClassOfDevice;
        public int Connected, Remembered, Authenticated;
        public SystemTime LastSeen, LastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemTime { public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Ms; }

    [DllImport("BluetoothApis.dll", SetLastError = true)] static extern IntPtr BluetoothFindFirstDevice(ref SearchParams p, ref DeviceInfo info);
    [DllImport("BluetoothApis.dll", SetLastError = true)] static extern bool BluetoothFindNextDevice(IntPtr h, ref DeviceInfo info);
    [DllImport("BluetoothApis.dll")] static extern bool BluetoothFindDeviceClose(IntPtr h);

    static Dictionary<string, (string? Name, uint Cod, bool Connected)> ClassicDevices(Action<string>? log)
    {
        var map = new Dictionary<string, (string?, uint, bool)>();
        try
        {
            var p = new SearchParams
            {
                Size = Marshal.SizeOf<SearchParams>(),
                ReturnAuthenticated = 1, ReturnRemembered = 1, ReturnConnected = 1,
            };
            var info = new DeviceInfo { Size = Marshal.SizeOf<DeviceInfo>(), Name = "" };
            IntPtr h = BluetoothFindFirstDevice(ref p, ref info);
            if (h == IntPtr.Zero) return map; // no radio, or no paired devices
            try
            {
                do
                {
                    string addr = info.Address.ToString("X12");
                    map[addr] = (info.Name, info.ClassOfDevice, info.Connected != 0);
                    log?.Invoke($"BT classic {addr}: \"{info.Name}\" class={info.ClassOfDevice:X6} connected={info.Connected != 0}");
                    info = new DeviceInfo { Size = Marshal.SizeOf<DeviceInfo>(), Name = "" };
                }
                while (BluetoothFindNextDevice(h, ref info));
            }
            finally { BluetoothFindDeviceClose(h); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return map;
    }

    // ---------- Device properties via cfgmgr32 ----------

    [StructLayout(LayoutKind.Sequential)]
    struct DevPropKey { public Guid Fmtid; public uint Pid; public DevPropKey(Guid g, uint p) { Fmtid = g; Pid = p; } }

    static readonly DevPropKey BatteryKey = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    static readonly DevPropKey FriendlyNameKey = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    static readonly DevPropKey NameKey = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10);
    const uint DevpropTypeByte = 0x03, DevpropTypeString = 0x12;
    const int FilterEnumerator = 0x1, FilterPresent = 0x100, CrBufferSmall = 0x1A;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int len, string filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, char[] buf, int len, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint node, ref DevPropKey key, out uint type, byte[]? buf, ref int size, int flags);

    static List<string> DeviceIds(string enumerator)
    {
        var list = new List<string>();
        int flags = FilterEnumerator | FilterPresent;
        if (CM_Get_Device_ID_List_SizeW(out int len, enumerator, flags) != 0 || len <= 1) return list;
        var buf = new char[len];
        if (CM_Get_Device_ID_ListW(enumerator, buf, len, flags) != 0) return list;
        foreach (var s in new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries)) list.Add(s);
        return list;
    }

    static byte[]? Property(uint node, DevPropKey key, out uint type)
    {
        int size = 0;
        int cr = CM_Get_DevNode_PropertyW(node, ref key, out type, null, ref size, 0);
        if (cr != CrBufferSmall || size <= 0) return null;
        var buf = new byte[size];
        return CM_Get_DevNode_PropertyW(node, ref key, out type, buf, ref size, 0) == 0 ? buf : null;
    }

    static string? String(uint node, DevPropKey key)
    {
        var b = Property(node, key, out uint type);
        if (b == null || type != DevpropTypeString) return null;
        string s = System.Text.Encoding.Unicode.GetString(b).TrimEnd('\0').Trim();
        return s.Length > 0 ? s : null;
    }
}

/// <summary>
/// Xbox controllers through XInput (Xbox Wireless Adapter, USB, Bluetooth). XInput knows only four steps:
/// empty, low, medium, full; they become 5, 25, 60 and 100 %. A wired controller has no level and is skipped.
/// </summary>
internal static class XInputBattery
{
    [StructLayout(LayoutKind.Sequential)] struct BatteryInformation { public byte Type, Level; }
    [StructLayout(LayoutKind.Sequential)] struct State { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int user, out State s);
    [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int user, byte devType, out BatteryInformation b);

    const byte DevTypeGamepad = 0, TypeDisconnected = 0, TypeWired = 1;

    public static List<BatteryReading> Poll(Action<string>? log = null)
    {
        var result = new List<BatteryReading>();
        try
        {
            for (int i = 0; i < 4; i++)
            {
                if (XInputGetState(i, out _) != 0) continue; // ERROR_DEVICE_NOT_CONNECTED
                if (XInputGetBatteryInformation(i, DevTypeGamepad, out var b) != 0) continue;
                log?.Invoke($"XInput {i}: battery type={b.Type} level={b.Level}");
                if (b.Type is TypeDisconnected or TypeWired) continue;
                int percent = b.Level switch { 0 => 5, 1 => 25, 2 => 60, _ => 100 };
                result.Add(new BatteryReading($"xinput:{i}", $"Xbox controller {i + 1}", DeviceKind.Gamepad, percent, false, true, DateTime.Now));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return result;
    }
}
