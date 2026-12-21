using BorderMix.Hid;

namespace BorderMix.Battery;

// Saved as numbers in state.json: add new kinds at the end only.
public enum DeviceKind { Mouse, Keyboard, Headset, Other, Gamepad }

/// <summary>One charge reading. Percent = -1 if the level is unknown. Online = false: the device does not respond now.</summary>
public sealed record BatteryReading(string Key, string Name, DeviceKind Kind, int Percent, bool Charging, bool Online, DateTime Time, string? Hint = null)
{
    /// <summary>Key that versions before 1.1.1 used for this device: its settings and history move to Key. null = the key did not change.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? OldKey { get; init; }
}

/// <summary>
/// HID++ channel to a Logitech receiver (Lightspeed / Unifying / Bolt).
/// Message: [report][device index][feature index][function &lt;&lt; 4 | software id][parameters].
/// 0x10 = short report (7 bytes), 0x11 = long report (20 bytes).
/// HID++ 2.0 error: [.., 0xFF, feature, fn|sw, code]. HID++ 1.0 error: [.., 0x8F, sub id, address, code].
/// </summary>
internal sealed class HidppLink : IDisposable
{
    // Our own software id: replies for G HUB (0xD) and other apps carry theirs, so we do not mix them up.
    public const byte SwId = 0x0A;

    readonly HidDevice? _short, _long;

    public HidppLink(HidCollection? shortC, HidCollection? longC)
    {
        if (shortC != null) _short = HidDevice.Open(shortC);
        if (longC != null) _long = HidDevice.Open(longC);
    }

    public bool Ok => _short != null || _long != null;

    IEnumerable<HidDevice> Channels
    {
        get
        {
            if (_long != null) yield return _long;
            if (_short != null) yield return _short;
        }
    }

    /// <summary>1 = reply (parameters in p), 0 = error (code in err), -1 = no answer.</summary>
    public int Request(byte idx, byte b2, byte b3, ReadOnlySpan<byte> prms, out byte[] p, out byte err, int timeoutMs = 500)
    {
        p = Array.Empty<byte>();
        err = 0;
        bool useLong = _long != null;
        var msg = new byte[useLong ? 20 : 7];
        msg[0] = useLong ? (byte)0x11 : (byte)0x10;
        msg[1] = idx;
        msg[2] = b2;
        msg[3] = b3;
        prms[..Math.Min(prms.Length, msg.Length - 4)].CopyTo(msg.AsSpan(4));

        _short?.Flush();
        _long?.Flush();
        if (!(useLong ? _long! : _short!).Write(msg)) return -1;

        long end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            foreach (var ch in Channels)
            {
                int left = (int)(end - Environment.TickCount64);
                if (left <= 0) break;
                var r = ch.Read(Math.Min(left, 20));
                if (r == null || r.Length < 7) continue;
                if ((r[0] != 0x10 && r[0] != 0x11) || r[1] != idx) continue;
                if (r[2] == b2 && r[3] == b3) { p = r[4..]; return 1; }
                if ((r[2] == 0xFF || r[2] == 0x8F) && r[3] == b2 && r[4] == b3) { err = r[5]; return 0; }
            }
        }
        return -1;
    }

    public bool Call(byte idx, byte feature, byte fn, ReadOnlySpan<byte> prms, out byte[] p, int timeoutMs = 500) =>
        Request(idx, feature, (byte)((fn << 4) | SwId), prms, out p, out _, timeoutMs) == 1;

    /// <summary>Feature index via the root feature (0x0000, function 0). 0 = no such feature.</summary>
    public byte FeatureIndex(byte idx, ushort featureId) =>
        Call(idx, 0x00, 0, [(byte)(featureId >> 8), (byte)featureId], out var p) && p.Length > 0 ? p[0] : (byte)0;

    /// <summary>Ping via the root feature (function 1). Returns the protocol version or -1.</summary>
    public int Ping(byte idx, int timeoutMs, out byte err)
    {
        int r = Request(idx, 0x00, (byte)(0x10 | SwId), [0, 0, 0x5A], out var p, out err, timeoutMs);
        return r == 1 && p.Length >= 3 ? p[0] : -1;
    }

    public void Dispose()
    {
        _short?.Dispose();
        _long?.Dispose();
    }
}

/// <summary>
/// Logitech devices via HID++ 2.0: mice and keyboards on a receiver (Lightspeed, Unifying, Bolt: every paired slot),
/// devices on a cable or Bluetooth, and G headsets on their own dongle (G533, G633, G733, G933, G935, PRO X, ...),
/// which use the long report on vendor page FF43.
/// </summary>
internal static class LogitechHidpp
{
    /// <summary>Last unit key seen at a connection (old key + name), for polls where the device skips the unit id request.</summary>
    static readonly Dictionary<string, string> UnitKeys = new();

    public static List<BatteryReading> Poll(List<HidCollection> all, Action<string>? log = null)
    {
        var result = new List<BatteryReading>();
        var shorts = all.Where(c => c.Vid == 0x046D && c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.OutLen == 7).ToList();
        // G535 (0AC4) speaks HID++ long reports through its consumer-control collection, which may be longer than 20 bytes.
        var longs = all.Where(c => c.Vid == 0x046D && (c.OutLen == 20 &&
            ((c.UsagePage == 0xFF00 && c.Usage == 0x0002) || c.UsagePage == 0xFF43)
            || c.Pid == 0x0AC4 && c.UsagePage == 0x000C && c.OutLen >= 20)).ToList();

        foreach (var group in shorts.Concat(longs).GroupBy(c => PhysicalKey(c.Path)))
        {
            var s = group.FirstOrDefault(c => c.OutLen == 7);
            var l = group.FirstOrDefault(c => c.OutLen >= 20);
            using var link = new HidppLink(s, l);
            if (!link.Ok) { log?.Invoke($"HID++ {group.Key}: failed to open"); continue; }

            var pid = (s ?? l)!.Pid;
            // Index 0xFF is the device itself (cable, Bluetooth, headset dongle). A receiver answers it with
            // a HID++ 1.0 error instead; then its paired devices sit in slots 1 to 6. Empty slots answer
            // with an error at once, so checking all six takes about 0.2 s.
            int self = Ping(link, pid, 0xFF, 400, out byte err, log);
            if (self >= 2)
            {
                if (ReadBattery(link, 0xFF, pid, log) is { } r) result.Add(r);
                continue;
            }
            if (err == 0) continue; // no answer at all: not a HID++ device
            for (byte idx = 1; idx <= 6; idx++)
            {
                if (Ping(link, pid, idx, 1000, out _, log) < 2) continue;
                if (ReadBattery(link, idx, pid, log) is { } r) result.Add(r);
            }
        }
        // A mouse on its cable can still answer through the receiver for a moment: keep one reading, the charging one.
        return result.GroupBy(r => r.Key).Select(g => g.OrderByDescending(r => r.Charging).First()).ToList();
    }

    static int Ping(HidppLink link, ushort pid, byte idx, int timeoutMs, out byte err, Action<string>? log)
    {
        long t0 = Environment.TickCount64;
        int proto = link.Ping(idx, timeoutMs, out err);
        log?.Invoke($"HID++ {pid:X4} idx={idx:X2}: protocol={proto} error={err:X2} in {Environment.TickCount64 - t0} ms");
        return proto;
    }

    static BatteryReading? ReadBattery(HidppLink h, byte idx, ushort pid, Action<string>? log)
    {
        int percent = -1;
        bool charging = false;
        bool found = false;

        byte f = h.FeatureIndex(idx, 0x1004); // UNIFIED_BATTERY, get_status = function 1
        if (f != 0 && h.Call(idx, f, 1, [], out var p) && p.Length >= 3)
        {
            int soc = p[0], level = p[1], st = p[2];
            percent = soc is > 0 and <= 100 ? soc
                : (level & 8) != 0 ? 100 : (level & 4) != 0 ? 60 : (level & 2) != 0 ? 20 : level != 0 ? 5 : -1;
            charging = st is 1 or 2 or 3;
            found = true;
            log?.Invoke($"  0x1004 @{f}: soc={soc} level={level} status={st}");
        }
        if (!found && (f = h.FeatureIndex(idx, 0x1000)) != 0 && h.Call(idx, f, 0, [], out p) && p.Length >= 3)
        {
            percent = p[0] <= 100 ? p[0] : -1;
            charging = p[2] is >= 1 and <= 4;
            if (percent == 0 && p[2] == 3) percent = 100;
            found = true;
            log?.Invoke($"  0x1000 @{f}: level={p[0]} status={p[2]}");
        }
        if (!found && (f = h.FeatureIndex(idx, 0x1001)) != 0 && h.Call(idx, f, 0, [], out p) && p.Length >= 3)
        {
            int mv = (p[0] << 8) | p[1];
            charging = (p[2] & 0x80) != 0;
            percent = mv > 0 ? LiIonPercent(mv) : -1;
            found = true;
            log?.Invoke($"  0x1001 @{f}: {mv} mV");
        }
        // ADC_MEASUREMENT, used by G headsets: [millivolts hi][lo][flags]; flags bit 0 = valid, bit 1 = charging.
        if (!found && (f = h.FeatureIndex(idx, 0x1F20)) != 0 && h.Call(idx, f, 0, [], out p) && p.Length >= 3)
        {
            int mv = (p[0] << 8) | p[1];
            if ((p[2] & 1) != 0 && mv > 0)
            {
                percent = LiIonPercent(mv);
                charging = (p[2] & 2) != 0;
                found = true;
            }
            log?.Invoke($"  0x1F20 @{f}: {mv} mV flags={p[2]:X2}");
        }
        if (!found) return null;

        var kind = ReadKind(h, idx);
        string name = ReadName(h, idx) ?? kind switch
        {
            DeviceKind.Headset => "Logitech headset",
            DeviceKind.Keyboard => "Logitech keyboard",
            _ => "Logitech mouse",
        };
        // The product id and slot differ between the receiver and the cable; the unit id is the same on both.
        string oldKey = $"logi:{pid:X4}:{idx:X2}", place = oldKey + "|" + name;
        string? key = ReadUnitKey(h, idx, log);
        if (key != null) UnitKeys[place] = key;
        else UnitKeys.TryGetValue(place, out key);
        return new BatteryReading(key ?? oldKey, name, kind, percent, charging, true, DateTime.Now) { OldKey = key != null ? oldKey : null };
    }

    static string? ReadUnitKey(HidppLink h, byte idx, Action<string>? log)
    {
        byte f = h.FeatureIndex(idx, 0x0003); // DEVICE_INFORMATION
        if (f == 0 || !h.Call(idx, f, 0, [], out var p)) return null;
        var key = UnitKey(p);
        log?.Invoke($"  0x0003 @{f}: {key ?? "no unit id"}");
        return key;
    }

    /// <summary>DEVICE_INFORMATION reply: [entity count][unit id, 4 bytes][transports, 2][model ids, 6]... null = no usable unit id.</summary>
    internal static string? UnitKey(byte[] p)
    {
        if (p.Length < 5) return null;
        var id = Convert.ToHexString(p, 1, 4);
        return id is "00000000" or "FFFFFFFF" ? null : "logi:u:" + id;
    }

    static string? ReadName(HidppLink h, byte idx)
    {
        byte f = h.FeatureIndex(idx, 0x0005); // DEVICE_NAME
        if (f == 0 || !h.Call(idx, f, 0, [], out var p) || p.Length == 0) return null;
        int len = p[0];
        var sb = new System.Text.StringBuilder();
        while (sb.Length < len)
        {
            if (!h.Call(idx, f, 1, [(byte)sb.Length], out p) || p.Length == 0) break;
            int before = sb.Length;
            foreach (byte ch in p)
            {
                if (sb.Length >= len || ch == 0) break;
                sb.Append((char)ch);
            }
            if (sb.Length == before) break;
        }
        return sb.Length > 0 ? sb.ToString().Trim() : null;
    }

    static DeviceKind ReadKind(HidppLink h, byte idx)
    {
        byte f = h.FeatureIndex(idx, 0x0005);
        if (f == 0 || !h.Call(idx, f, 2, [], out var p) || p.Length == 0) return DeviceKind.Mouse;
        return p[0] switch
        {
            0 or 2 => DeviceKind.Keyboard,
            3 or 4 or 5 => DeviceKind.Mouse,
            8 => DeviceKind.Headset,
            11 or 12 => DeviceKind.Gamepad,
            _ => DeviceKind.Other,
        };
    }

    /// <summary>Li-ion cell voltage → percent (typical mouse discharge curve).</summary>
    static int LiIonPercent(int mv)
    {
        int[] v = [4186, 4067, 3989, 3922, 3859, 3811, 3778, 3751, 3717, 3671, 3646, 3579, 3500];
        int[] pc = [100, 90, 80, 70, 60, 50, 40, 30, 20, 10, 5, 2, 0];
        if (mv >= v[0]) return 100;
        for (int i = 1; i < v.Length; i++)
            if (mv >= v[i])
                return pc[i] + (pc[i - 1] - pc[i]) * (mv - v[i]) / (v[i - 1] - v[i]);
        return 0;
    }

    /// <summary>Collections of one physical device differ only in "&amp;colNN" and the last "&amp;NNNN".</summary>
    static string PhysicalKey(string path)
    {
        var p = path.ToLowerInvariant();
        int a = p.IndexOf('#');
        int b = a < 0 ? -1 : p.IndexOf('#', a + 1);
        int e = b < 0 ? -1 : p.IndexOf('#', b + 1);
        if (e < 0) return p;
        string hw = p.Substring(a + 1, b - a - 1), inst = p.Substring(b + 1, e - b - 1);
        int col = hw.IndexOf("&col", StringComparison.Ordinal);
        if (col >= 0) hw = hw.Remove(col, Math.Min(6, hw.Length - col));
        int amp = inst.LastIndexOf('&');
        if (amp >= 0) inst = inst[..amp];
        return hw + "#" + inst;
    }
}

/// <summary>
/// Logitech G735 headset on dongle 046D:0AD8. It has no classic HID++ collections; the headset is reached
/// through vendor collection FF03:0001, report F2 (271 bytes), which wraps a HID++ 2.0 message (Centurion).
///   request:  F2 01 05 1E FA 82 40 CE 00 00 00 20 00 00 00 00 | idx | fn&lt;&lt;4|sw | parameters
///   response: F2 00 ...                                       | idx | fn&lt;&lt;4|sw | data
///   error:    ...                                             | FF  | idx | fn&lt;&lt;4|sw | code
/// Battery feature 0x0104: function 0 → [level %][next level %][charging: 1 or 2 = yes].
/// </summary>
internal static class LogitechCenturion
{
    const byte Report = 0xF2;
    const int Payload = 16;
    static readonly byte[] Header = [0xF2, 0x01, 0x05, 0x1E, 0xFA, 0x82, 0x40, 0xCE, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00, 0x00];

    public static List<BatteryReading> Poll(List<HidCollection> all, Action<string>? log = null)
    {
        var result = new List<BatteryReading>();
        foreach (var c in all.Where(c => c.Vid == 0x046D && c.UsagePage == 0xFF03 && c.Usage == 0x0001 && c.InLen == 271 && c.OutLen == 271))
        {
            string name = c.Pid == 0x0AD8 ? "G735" : $"Logitech headset {c.Pid:X4}";
            string key = $"centurion:{c.Pid:X4}";
            using var d = HidDevice.Open(c);
            if (d == null) { log?.Invoke($"Centurion {c.Pid:X4}: failed to open"); continue; }

            long end = Environment.TickCount64 + 1200;
            int rc = Call(d, end, 0x00, 0, [0x01, 0x04], out var p, log);
            if (rc == WriteBlocked)
            {
                // Sometimes the dongle hangs and accepts no USB writes; replugging it fixes this.
                result.Add(new BatteryReading(key, name, DeviceKind.Headset, -1, false, false, DateTime.Now,
                    "hintReplug")); // a Lang key; the panel shows it translated
                continue;
            }
            byte idx = rc == 1 && p.Length > 0 ? p[0] : (byte)0;
            log?.Invoke($"Centurion {c.Pid:X4}: rc={rc} battery index={idx}");
            if (idx != 0 && Call(d, end, idx, 0, [], out p, log) == 1 && p.Length >= 1 && p[0] <= 100)
            {
                bool charging = p.Length >= 3 && p[2] is 1 or 2;
                log?.Invoke($"Centurion {c.Pid:X4}: level={p[0]} next={(p.Length > 1 ? p[1] : -1)} state={(p.Length > 2 ? p[2] : -1)}");
                result.Add(new BatteryReading(key, name, DeviceKind.Headset, p[0], charging, true, DateTime.Now));
            }
            else
            {
                // The dongle is there, but the headset is off or out of range.
                result.Add(new BatteryReading(key, name, DeviceKind.Headset, -1, false, false, DateTime.Now));
            }
        }
        return result;
    }

    const int WriteBlocked = -2;

    /// <summary>1 = reply, 0 = HID++ error, -1 = no answer before the deadline, -2 = the dongle did not accept the write.</summary>
    static int Call(HidDevice d, long end, byte idx, byte fn, ReadOnlySpan<byte> prms, out byte[] data, Action<string>? log = null)
    {
        data = Array.Empty<byte>();
        byte fnsw = (byte)((fn << 4) | HidppLink.SwId);
        var req = new byte[Payload + 2 + prms.Length];
        Header.CopyTo(req, 0);
        req[Payload] = idx;
        req[Payload + 1] = fnsw;
        prms.CopyTo(req.AsSpan(Payload + 2));

        d.Flush();
        if (!d.Write(req, 250)) { log?.Invoke($"  write failed, code {d.LastError}"); return WriteBlocked; }
        while (true)
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return -1;
            var r = d.Read(left);
            if (r == null) return -1;
            log?.Invoke("  <= " + Convert.ToHexString(r, 0, Math.Min(r.Length, 28)));
            if (r.Length < Payload + 4 || r[0] != Report || r[1] != 0x00) continue;
            if (r[Payload] == idx && r[Payload + 1] == fnsw) { data = r[(Payload + 2)..]; return 1; }
            if (r[Payload] == 0xFF && r[Payload + 1] == idx && r[Payload + 2] == fnsw) return 0;
        }
    }
}
