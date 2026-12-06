using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BorderMix.Hid;

/// <summary>One HID collection (a separate path in Windows) with its report sizes.</summary>
internal sealed record HidCollection(string Path, ushort Vid, ushort Pid, ushort UsagePage, ushort Usage, int InLen, int OutLen, int FeatureLen)
{
    public override string ToString() =>
        $"{Vid:X4}:{Pid:X4} page={UsagePage:X4} usage={Usage:X4} in={InLen} out={OutLen} feat={FeatureLen}";
}

/// <summary>Finds HID devices via SetupAPI and hid.dll. Installs nothing, only reads.</summary>
internal static unsafe class HidNative
{
    internal const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    internal const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3, FileFlagOverlapped = 0x40000000;
    const int DigcfPresent = 0x2, DigcfDeviceInterface = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct SpDeviceInterfaceData { public int CbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HiddAttributes { public int Size; public ushort VendorId; public ushort ProductId; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    struct HidpCaps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        public fixed ushort Reserved[17];
        public fixed ushort Counts[10];
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HiddAttributes a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pd);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pd);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pd, out HidpCaps caps);
    [DllImport("hid.dll")] internal static extern bool HidD_FlushQueue(SafeFileHandle h);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr enumerator, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SpDeviceInterfaceData d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SpDeviceInterfaceData d, IntPtr detail, int size, out int required, IntPtr devInfo);
    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] buf, int len);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buf, int len);

    /// <summary>
    /// A handle without read or write access. Enough for feature reports, also on mice and keyboards
    /// that Windows keeps for itself.
    /// </summary>
    internal static SafeFileHandle OpenForFeatures(string path) =>
        CreateFileW(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

    /// <summary>Sends a feature report, waits, then reads the feature report with the same id. null = failed.</summary>
    internal static byte[]? FeatureExchange(SafeFileHandle h, byte[] request, int waitMs)
    {
        if (!HidD_SetFeature(h, request, request.Length)) return null;
        if (waitMs > 0) Thread.Sleep(waitMs);
        var reply = new byte[request.Length];
        reply[0] = request[0];
        return HidD_GetFeature(h, reply, reply.Length) ? reply : null;
    }

    /// <summary>USB interface number from the path ("...&amp;mi_03#..."), or null for devices with one interface.</summary>
    internal static int? Interface(string path)
    {
        int i = path.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        return i >= 0 && i + 6 <= path.Length && int.TryParse(path.AsSpan(i + 4, 2), System.Globalization.NumberStyles.HexNumber, null, out int n) ? n : null;
    }

    /// <summary>The USB product string, or "" if the device has none.</summary>
    internal static string ProductName(string path)
    {
        using var h = OpenForFeatures(path);
        if (h.IsInvalid) return "";
        var buf = new byte[256];
        if (!HidD_GetProductString(h, buf, buf.Length)) return "";
        return System.Text.Encoding.Unicode.GetString(buf).Split('\0')[0].Trim();
    }

    /// <summary>All HID collections with the given VID (0 = all).</summary>
    public static List<HidCollection> Enumerate(ushort vid = 0)
    {
        var list = new List<HidCollection>();
        HidD_GetHidGuid(out var guid);
        IntPtr set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == new IntPtr(-1)) return list;
        try
        {
            var data = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, buf, size, out _, IntPtr.Zero)) continue;
                    string? path = Marshal.PtrToStringUni(buf + 4);
                    if (path == null) continue;
                    var c = Describe(path);
                    if (c != null && (vid == 0 || c.Vid == vid)) list.Add(c);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    static HidCollection? Describe(string path)
    {
        // Access 0 = query attributes only: works even for keyboards and mice that the system holds itself.
        using var h = CreateFileW(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var a = new HiddAttributes { Size = sizeof(HiddAttributes) };
        if (!HidD_GetAttributes(h, ref a)) return null;
        if (!HidD_GetPreparsedData(h, out var pd)) return null;
        try
        {
            HidP_GetCaps(pd, out var caps);
            return new HidCollection(path, a.VendorId, a.ProductId, caps.UsagePage, caps.Usage,
                caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength);
        }
        finally { HidD_FreePreparsedData(pd); }
    }
}

/// <summary>An open HID channel with reads and writes via overlapped I/O with a timeout.</summary>
internal sealed unsafe class HidDevice : IDisposable
{
    const int ErrorIoPending = 997;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, NativeOverlapped* ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, NativeOverlapped* ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetOverlappedResult(SafeFileHandle h, NativeOverlapped* ov, out int transferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(SafeFileHandle h, NativeOverlapped* ov);

    readonly SafeFileHandle _h;
    readonly IntPtr _readBuf, _writeBuf;
    readonly NativeOverlapped* _readOv, _writeOv;
    readonly ManualResetEvent _readEvt = new(false), _writeEvt = new(false);
    bool _disposed;

    public HidCollection Info { get; }

    HidDevice(SafeFileHandle h, HidCollection info)
    {
        _h = h;
        Info = info;
        _readBuf = Marshal.AllocHGlobal(Math.Max(info.InLen, 1));
        _writeBuf = Marshal.AllocHGlobal(Math.Max(info.OutLen, 1));
        _readOv = (NativeOverlapped*)Marshal.AllocHGlobal(sizeof(NativeOverlapped));
        _writeOv = (NativeOverlapped*)Marshal.AllocHGlobal(sizeof(NativeOverlapped));
    }

    public static HidDevice? Open(HidCollection c)
    {
        var h = HidNative.CreateFileW(c.Path, HidNative.GenericRead | HidNative.GenericWrite,
            HidNative.FileShareRead | HidNative.FileShareWrite, IntPtr.Zero, HidNative.OpenExisting,
            HidNative.FileFlagOverlapped, IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); return null; }
        return new HidDevice(h, c);
    }

    /// <summary>Discards input reports that queued up before our request.</summary>
    public void Flush() => HidNative.HidD_FlushQueue(_h);

    public bool Write(ReadOnlySpan<byte> report, int timeoutMs = 300)
    {
        int len = Info.OutLen;
        if (len <= 0 || _disposed) return false;
        var span = new Span<byte>((void*)_writeBuf, len);
        span.Clear();
        report[..Math.Min(report.Length, len)].CopyTo(span);
        *_writeOv = default;
        _writeOv->EventHandle = _writeEvt.SafeWaitHandle.DangerousGetHandle();
        _writeEvt.Reset();
        LastError = 0;
        if (!WriteFile(_h, _writeBuf, len, IntPtr.Zero, _writeOv))
        {
            LastError = Marshal.GetLastWin32Error();
            if (LastError != ErrorIoPending) return false;
            LastError = 0;
            if (!_writeEvt.WaitOne(timeoutMs)) { CancelIoEx(_h, _writeOv); LastError = -1; }
        }
        bool ok = GetOverlappedResult(_h, _writeOv, out int n, true) && n > 0;
        if (!ok && LastError == 0) LastError = Marshal.GetLastWin32Error();
        return ok;
    }

    /// <summary>Win32 error code of the last write (-1 = timeout).</summary>
    public int LastError { get; private set; }

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] buf, int len);

    /// <summary>Writes via a SET_REPORT control transfer instead of interrupt OUT.</summary>
    public bool SetOutputReport(ReadOnlySpan<byte> report)
    {
        var buf = new byte[Info.OutLen];
        report[..Math.Min(report.Length, buf.Length)].CopyTo(buf);
        bool ok = HidD_SetOutputReport(_h, buf, buf.Length);
        LastError = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    /// <summary>One input report, or null if nothing arrived within timeoutMs.</summary>
    public byte[]? Read(int timeoutMs)
    {
        int len = Info.InLen;
        if (len <= 0 || _disposed) return null;
        *_readOv = default;
        _readOv->EventHandle = _readEvt.SafeWaitHandle.DangerousGetHandle();
        _readEvt.Reset();
        if (!ReadFile(_h, _readBuf, len, IntPtr.Zero, _readOv))
        {
            if (Marshal.GetLastWin32Error() != ErrorIoPending) return null;
            if (!_readEvt.WaitOne(Math.Max(timeoutMs, 0))) CancelIoEx(_h, _readOv);
        }
        // Wait for completion even after cancel: the buffer must not be freed while the driver writes to it.
        if (!GetOverlappedResult(_h, _readOv, out int n, true) || n <= 0) return null;
        var result = new byte[n];
        Marshal.Copy(_readBuf, result, 0, n);
        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _h.Dispose();
        Marshal.FreeHGlobal(_readBuf);
        Marshal.FreeHGlobal(_writeBuf);
        Marshal.FreeHGlobal((IntPtr)_readOv);
        Marshal.FreeHGlobal((IntPtr)_writeOv);
        _readEvt.Dispose();
        _writeEvt.Dispose();
    }
}
