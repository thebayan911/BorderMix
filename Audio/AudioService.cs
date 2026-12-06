using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BorderMix.Audio;

public enum OutputKind { Headphones, Monitor, Speakers }

public sealed record OutputInfo(string Id, string Title, string Name, OutputKind Kind, bool IsDefault);

/// <summary>Sound of one app (all its audio sessions together).</summary>
public sealed class SessionGroup
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? ExePath { get; init; }
    public bool IsSystem { get; init; }
    public float Volume { get; set; }
    public bool Muted { get; set; }
    internal List<object> Sessions { get; } = new();
}

/// <summary>
/// Wrapper over Windows Core Audio. Call only from the UI thread.
/// Registers nothing in the system: only reads and changes volume, like the Windows mixer.
/// </summary>
internal sealed partial class AudioService
{
    static Guid _ctx = Guid.NewGuid();

    readonly IMMDeviceEnumerator _en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
    readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    string? _boundId;
    IMMDevice? _device;
    IAudioEndpointVolume? _vol;
    IAudioMeterInformation? _meter;
    IAudioSessionManager2? _mgr;
    Dictionary<string, SessionGroup> _groups = new();

    public string? DefaultId
    {
        get
        {
            if (_en.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var d) != 0 || d == null) return null;
            try { d.GetId(out var id); return id; }
            finally { Marshal.ReleaseComObject(d); }
        }
    }

    /// <summary>Rebinds to the default device if it changed. true = changed.</summary>
    public bool EnsureBound()
    {
        string? id = DefaultId;
        if (id == _boundId && _vol != null) return false;
        Unbind();
        _boundId = id;
        if (id == null || _en.GetDevice(id, out var dev) != 0) return true;
        _device = dev;
        _vol = Activate<IAudioEndpointVolume>(dev, CoreAudioNative.IidEndpointVolume);
        _meter = Activate<IAudioMeterInformation>(dev, CoreAudioNative.IidMeter);
        _mgr = Activate<IAudioSessionManager2>(dev, CoreAudioNative.IidSessionManager2);
        return true;
    }

    static T? Activate<T>(IMMDevice dev, Guid iid) where T : class
    {
        try { return dev.Activate(ref iid, CoreAudioNative.ClsctxAll, IntPtr.Zero, out var o) == 0 ? o as T : null; }
        catch { return null; }
    }

    void Unbind()
    {
        ReleaseGroups(_groups);
        _groups = new();
        foreach (var o in new object?[] { _vol, _meter, _mgr, _device })
            if (o != null) try { Marshal.ReleaseComObject(o); } catch { }
        _vol = null; _meter = null; _mgr = null; _device = null;
    }

    // ---------- Output devices ----------

    public List<OutputInfo> GetOutputs()
    {
        var list = new List<OutputInfo>();
        string? def = DefaultId;
        if (_en.EnumAudioEndpoints(EDataFlow.Render, CoreAudioNative.DeviceStateActive, out var col) != 0) return list;
        try
        {
            col.GetCount(out int n);
            for (int i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                try
                {
                    dev.GetId(out var id);
                    if (dev.OpenPropertyStore(0, out var store) != 0) continue;
                    try
                    {
                        string desc = CoreAudioNative.GetString(store, CoreAudioNative.DeviceDesc) ?? "";
                        string iface = CoreAudioNative.GetString(store, CoreAudioNative.InterfaceFriendlyName) ?? "";
                        uint ff = CoreAudioNative.GetUInt(store, CoreAudioNative.FormFactor) ?? 10;
                        list.Add(Describe(id, desc, iface, ff, id == def));
                    }
                    finally { Marshal.ReleaseComObject(store); }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
        }
        finally { Marshal.ReleaseComObject(col); }
        return list;
    }

    internal static OutputInfo Describe(string id, string desc, string iface, uint formFactor, bool isDefault)
    {
        string cleanIface = LeadingIndex().Replace(iface, "").Trim();
        string all = desc + " " + cleanIface;
        OutputKind kind =
            formFactor is 3 or 5 || HeadsetWords().IsMatch(all) ? OutputKind.Headphones
            : formFactor == 9 /* DigitalAudioDisplayDevice = HDMI/DP monitor */ ? OutputKind.Monitor
            : OutputKind.Speakers;
        bool genericDesc = GenericWords().IsMatch(desc) || desc.Length == 0;
        string name = kind == OutputKind.Monitor && !genericDesc ? desc : genericDesc ? cleanIface : desc;
        // Windows numbers identical devices ("1 - DELL U2419H"); the number means nothing to the user.
        name = LeadingIndex().Replace(name, "").Replace("Gaming Headset", "").Replace("Logitech ", "").Trim();
        if (name.Length == 0) name = desc;
        string title = Loc.T(kind switch
        {
            OutputKind.Headphones => "outHeadphones",
            OutputKind.Monitor => "outMonitor",
            _ => "outSpeakers",
        });
        return new OutputInfo(id, title, name, kind, isDefault);
    }

    // Windows names devices in its own language, so the words come in every language the app supports.
    [GeneratedRegex(@"^\d+\s*-\s*")] private static partial Regex LeadingIndex();
    [GeneratedRegex(@"headset|headphone|навушн|гарнітур|наушн|гарнитур|kopfhörer|słuchawk|auricular|casque|écouteur|fone|cuffi|kulaklık|ヘッドホン|ヘッドセット|耳机|\bG\d{3}\b",
        RegexOptions.IgnoreCase)] private static partial Regex HeadsetWords();
    [GeneratedRegex(@"^(speakers|headphones|realtek|output|динаміки|навушники|гучномовці|динамики|наушники|lautsprecher|kopfhörer|głośniki|słuchawki|altavoces|auriculares|haut-parleurs|casque|alto-falantes|fones de ouvido|altoparlanti|cuffie|hoparlörler|kulaklık|スピーカー|ヘッドホン|扬声器|耳机)$",
        RegexOptions.IgnoreCase)] private static partial Regex GenericWords();

    public bool SetDefault(string id)
    {
        object? pc = null;
        try
        {
            pc = new PolicyConfigClientCom();
            var cfg = (IPolicyConfig)pc;
            int a = cfg.SetDefaultEndpoint(id, ERole.Console);
            int b = cfg.SetDefaultEndpoint(id, ERole.Multimedia);
            EnsureBound();
            return a == 0 && b == 0;
        }
        catch (Exception ex) { Log.Write("SetDefault: " + ex.Message); return false; }
        finally { if (pc != null) Marshal.ReleaseComObject(pc); }
    }

    // ---------- Master volume ----------

    public float MasterVolume
    {
        get { try { return _vol != null && _vol.GetMasterVolumeLevelScalar(out var v) == 0 ? v : 0; } catch { return 0; } }
        set { try { _vol?.SetMasterVolumeLevelScalar(Math.Clamp(value, 0f, 1f), ref _ctx); } catch { } }
    }

    public bool MasterMuted
    {
        get { try { return _vol != null && _vol.GetMute(out var m) == 0 && m; } catch { return false; } }
        set { try { _vol?.SetMute(value, ref _ctx); } catch { } }
    }

    public float MasterPeak
    {
        get { try { return _meter != null && _meter.GetPeakValue(out var p) == 0 ? p : 0; } catch { return 0; } }
    }

    // ---------- Apps ----------

    public List<SessionGroup> RefreshSessions()
    {
        EnsureBound();
        var fresh = new Dictionary<string, SessionGroup>();
        if (_mgr == null || _mgr.GetSessionEnumerator(out var en) != 0) { ReleaseGroups(_groups); _groups = fresh; return new(); }
        try
        {
            en.GetCount(out int n);
            for (int i = 0; i < n; i++)
            {
                if (en.GetSession(i, out var o) != 0 || o == null) continue;
                bool keep = false;
                try
                {
                    var ctl = (IAudioSessionControl2)o;
                    ctl.GetState(out int state);
                    if (state == 2) continue; // session expired
                    bool sys = ctl.IsSystemSoundsSession() == 0;
                    ctl.GetProcessId(out int pid);
                    string? exe = sys ? null : ProcessPath(pid);
                    if (!sys && exe == null && !ProcessAlive(pid)) continue;
                    string key = sys ? "system" : exe?.ToLowerInvariant() ?? $"pid:{pid}";
                    if (!fresh.TryGetValue(key, out var g))
                    {
                        g = new SessionGroup { Key = key, Name = NameFor(ctl, pid, exe, sys), ExePath = exe, IsSystem = sys };
                        fresh[key] = g;
                    }
                    var vol = (ISimpleAudioVolume)o;
                    vol.GetMasterVolume(out float v);
                    vol.GetMute(out bool m);
                    if (g.Sessions.Count == 0) { g.Volume = v; g.Muted = m; }
                    else { g.Volume = Math.Max(g.Volume, v); g.Muted &= m; }
                    g.Sessions.Add(o);
                    keep = true;
                }
                catch (Exception ex) { Log.Write("session: " + ex.Message); }
                finally { if (!keep) Marshal.ReleaseComObject(o); }
            }
        }
        finally { Marshal.ReleaseComObject(en); }

        ReleaseGroups(_groups);
        _groups = fresh;
        return fresh.Values
            .OrderBy(g => g.IsSystem)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static void ReleaseGroups(Dictionary<string, SessionGroup> groups)
    {
        foreach (var g in groups.Values)
            foreach (var s in g.Sessions)
                try { Marshal.ReleaseComObject(s); } catch { }
    }

    public void SetGroupVolume(string key, float v)
    {
        if (!_groups.TryGetValue(key, out var g)) return;
        foreach (var s in g.Sessions)
            try { ((ISimpleAudioVolume)s).SetMasterVolume(Math.Clamp(v, 0f, 1f), ref _ctx); } catch { }
        g.Volume = v;
    }

    public void SetGroupMute(string key, bool muted)
    {
        if (!_groups.TryGetValue(key, out var g)) return;
        foreach (var s in g.Sessions)
            try { ((ISimpleAudioVolume)s).SetMute(muted, ref _ctx); } catch { }
        g.Muted = muted;
    }

    public float GroupPeak(string key)
    {
        if (!_groups.TryGetValue(key, out var g)) return 0;
        float max = 0;
        foreach (var s in g.Sessions)
            try { if (s is IAudioMeterInformation m && m.GetPeakValue(out var p) == 0) max = Math.Max(max, p); } catch { }
        return max;
    }

    public ImageSource? IconFor(SessionGroup g)
    {
        if (g.ExePath == null) return null;
        if (_icons.TryGetValue(g.ExePath, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(g.ExePath);
            if (ico != null)
            {
                var bs = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bs.Freeze();
                img = bs;
            }
        }
        catch { }
        _icons[g.ExePath] = img;
        return img;
    }

    static string NameFor(IAudioSessionControl2 ctl, int pid, string? exe, bool sys)
    {
        if (sys) return Loc.T("systemSounds");
        try
        {
            if (ctl.GetDisplayName(out var dn) == 0 && !string.IsNullOrWhiteSpace(dn) && !dn.StartsWith('@')) return dn.Trim();
        }
        catch { }
        if (exe != null)
        {
            try
            {
                var d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(exe);
        }
        try { return Process.GetProcessById(pid).ProcessName; } catch { return Loc.T("appUnknown"); }
    }

    // ---------- Processes ----------

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);

    static string? ProcessPath(int pid)
    {
        if (pid <= 0) return null;
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    static bool ProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return GetExitCodeProcess(h, out int code) && code == 259 /* STILL_ACTIVE */; }
        finally { CloseHandle(h); }
    }
}
