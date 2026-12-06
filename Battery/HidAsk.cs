using BorderMix.Hid;

namespace BorderMix.Battery;

/// <summary>
/// Helpers for vendor protocols that are "write one report, read the answer".
/// Requests are written as hidapi writes them: report id first (0 for devices without report ids),
/// padded with zeros to the output report length. Answers are given as hidapi gives them:
/// the leading 0 of a device without report ids is removed, so offsets match the public protocol notes.
/// </summary>
internal static class HidAsk
{
    /// <summary>A reading of one device: percent 0..100, or null when the device is there but off.</summary>
    public readonly record struct Level(int Percent, bool Charging);

    /// <summary>The first collection of a known device that has both input and output reports.</summary>
    public static IEnumerable<HidCollection> Find(List<HidCollection> all, ushort vid, ICollection<ushort> pids,
        ushort usagePage = 0, int? iface = null) =>
        all.Where(c => c.Vid == vid && pids.Contains(c.Pid) && c.InLen > 0 && c.OutLen > 0
                    && (usagePage == 0 || c.UsagePage == usagePage)
                    && (iface == null || HidNative.Interface(c.Path) is not { } i || i == iface));

    public static byte[] Strip(byte[] raw) => raw.Length > 1 && raw[0] == 0 ? raw[1..] : raw;

    /// <summary>Writes the request, then reads answers until one matches or the time is up.</summary>
    public static byte[]? Ask(HidDevice d, byte[] request, Func<byte[], bool> match, int timeoutMs = 800, Action<string>? log = null)
    {
        if (request.Length > d.Info.OutLen)
        {
            // Padding longer than the device's report is fine to cut; real bytes are not.
            if (request.AsSpan(d.Info.OutLen).IndexOfAnyExcept((byte)0) >= 0) return null;
            request = request[..d.Info.OutLen];
        }
        d.Flush();
        if (!d.Write(request, 300)) { log?.Invoke($"  write failed, code {d.LastError}"); return null; }
        long end = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            int left = (int)(end - Environment.TickCount64);
            if (left <= 0) return null;
            var raw = d.Read(left);
            if (raw == null) return null;
            var r = Strip(raw);
            log?.Invoke("  <= " + Convert.ToHexString(r, 0, Math.Min(r.Length, 20)));
            if (match(r)) return r;
        }
    }

    /// <summary>
    /// Runs read on every matching collection of every listed device and turns the result into readings.
    /// read returns null when the device is present but gives no level (off, out of range).
    /// </summary>
    public static void Poll(List<HidCollection> all, List<BatteryReading> result, Action<string>? log,
        string keyPrefix, string name, DeviceKind kind, ushort vid, ICollection<ushort> pids, ushort usagePage, int? iface,
        Func<HidDevice, ushort, Level?> read)
    {
        foreach (var c in Find(all, vid, pids, usagePage, iface).GroupBy(c => c.Pid).Select(g => g.First()))
        {
            string key = $"{keyPrefix}:{c.Pid:X4}";
            if (result.Any(r => r.Key == key)) continue;
            using var d = HidDevice.Open(c);
            if (d == null) { log?.Invoke($"{name} {c.Pid:X4}: failed to open"); continue; }
            Level? level = null;
            try { level = read(d, c.Pid); }
            catch (Exception ex) { log?.Invoke($"{name} {c.Pid:X4}: {ex.Message}"); }
            log?.Invoke($"{name} {c.Pid:X4}: {(level is { } l ? $"{l.Percent}% charging={l.Charging}" : "no level")}");
            result.Add(level is { } v
                ? new BatteryReading(key, name, kind, Math.Clamp(v.Percent, 0, 100), v.Charging, true, DateTime.Now)
                : new BatteryReading(key, name, kind, -1, false, false, DateTime.Now));
        }
    }

    public static byte[] Bytes(int length, params byte[] start)
    {
        var b = new byte[length];
        start.CopyTo(b, 0);
        return b;
    }

    /// <summary>Piecewise-linear millivolts → percent over (mV, %) points, highest first.</summary>
    public static int FromMillivolts(int mv, (int Mv, int Pc)[] curve)
    {
        if (mv >= curve[0].Mv) return 100;
        for (int i = 1; i < curve.Length; i++)
            if (mv >= curve[i].Mv)
                return curve[i].Pc + (curve[i - 1].Pc - curve[i].Pc) * (mv - curve[i].Mv) / (curve[i - 1].Mv - curve[i].Mv);
        return 0;
    }
}
