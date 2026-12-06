using BorderMix.Hid;

namespace BorderMix.Battery;

/// <summary>
/// Sony DualShock 4 and DualSense (VID 054C). The level is in every input report the pad sends, no request needed:
///   DualShock 4, USB report 01: byte 30; Bluetooth report 11: byte 32. Low 4 bits = level, bit 4 = cable in.
///   DualSense, USB report 01: byte 53; Bluetooth report 31: byte 54. Low 4 bits = level, high 4 bits: 0 battery, 1 charging, 2 full.
/// Over Bluetooth Windows gets only the short report 01 without the level until something (Steam, DS4Windows) switches
/// the pad to the full report. Switching it ourselves would cut input to some games, so we only read what comes.
/// Protocol details: Linux hid-playstation (facts only).
/// </summary>
internal static class SonyPads
{
    const ushort Vid = 0x054C;
    static readonly Dictionary<ushort, (string Name, bool DualSense)> Models = new()
    {
        [0x05C4] = ("DualShock 4", false), [0x09CC] = ("DualShock 4", false), [0x0BA0] = ("DualShock 4", false),
        [0x0CE6] = ("DualSense", true), [0x0DF2] = ("DualSense Edge", true),
    };

    public static List<BatteryReading> Poll(List<HidCollection> all, Action<string>? log = null)
    {
        var result = new List<BatteryReading>();
        int n = 0;
        foreach (var c in all.Where(c => c.Vid == Vid && Models.ContainsKey(c.Pid) && c.UsagePage == 0x01 && c.InLen >= 10))
        {
            var (name, ds) = Models[c.Pid];
            using var d = HidDevice.Open(c);
            if (d == null) { log?.Invoke($"Sony {c.Pid:X4}: failed to open"); continue; }
            d.Flush();
            int? level = null;
            bool charging = false, noPad = false;
            for (int i = 0; i < 5 && level == null && !noPad; i++)
            {
                var r = d.Read(100);
                if (r == null) break;
                log?.Invoke($"Sony {c.Pid:X4}: report {r[0]:X2}, {r.Length} bytes");
                if (!ds && r[0] == 0x01 && r.Length >= 32)
                {
                    if (c.Pid == 0x0BA0 && (r[31] & 0x04) != 0) { noPad = true; break; } // the USB adapter without a pad
                    (level, charging) = DualShock(r[30]);
                }
                else if (!ds && r[0] == 0x11 && r.Length >= 33) (level, charging) = DualShock(r[32]);
                else if (ds && r[0] == 0x01 && r.Length >= 54) (level, charging) = DualSense(r[53]);
                else if (ds && r[0] == 0x31 && r.Length >= 55) (level, charging) = DualSense(r[54]);
            }
            if (noPad) continue;
            string key = $"sony:{c.Pid:X4}:{n++}";
            result.Add(level is { } l
                ? new BatteryReading(key, name, DeviceKind.Gamepad, l, charging, true, DateTime.Now)
                : new BatteryReading(key, name, DeviceKind.Gamepad, -1, false, false, DateTime.Now));
        }
        return result;
    }

    internal static (int?, bool) DualShock(byte s)
    {
        int v = s & 0x0F;
        bool cable = (s & 0x10) != 0;
        if (cable) return v <= 10 ? (Math.Min(v * 10 + 5, 100), true) : v == 11 ? (100, false) : (null, false);
        return (Math.Min(v * 10 + 5, 100), false);
    }

    internal static (int?, bool) DualSense(byte s)
    {
        int v = Math.Min((s & 0x0F) * 10 + 5, 100);
        return (s >> 4) switch { 0 => (v, false), 1 => (v, true), 2 => (100, false), _ => (null, false) };
    }
}

/// <summary>
/// Pulsar X2 V2 family, Kysona M600 and VXE R1 / Dragonfly mice (VID 3554, and 373B for one VXE dongle).
/// 17-byte report 08: [0] = 08, [1] = command, [16] = (0x55 − sum of bytes 0..15) &amp; 0xFF. Sent as a SET_REPORT
/// output report (the mouse ignores interrupt OUT); the answer is input report 08 with the same command.
///   03 → [6] = 1 when the mouse is awake.   04 → [6] = percent, [7] = 1 on cable.
/// Protocol details: Linux hid-pulsar (facts only).
/// </summary>
internal static class PulsarMice
{
    static readonly HashSet<(ushort, ushort)> Ids =
    [
        (0x3554, 0xF507), (0x3554, 0xF508), (0x3554, 0xF509),
        (0x3554, 0xF57D), (0x3554, 0xF57C), (0x3554, 0xF5D5),
        (0x3554, 0xF58F), (0x373B, 0x1085),
        (0x3554, 0xF58C), (0x3554, 0xF58A),
    ];

    public static List<BatteryReading> Poll(List<HidCollection> all, Action<string>? log = null)
    {
        var result = new List<BatteryReading>();
        foreach (var c in all.Where(c => Ids.Contains((c.Vid, c.Pid)) && c.OutLen == 17 && c.InLen == 17))
        {
            string key = $"pulsar:{c.Vid:X4}:{c.Pid:X4}";
            if (result.Any(r => r.Key == key)) continue;
            string name = HidNative.ProductName(c.Path) is { Length: > 0 } p ? p : "Pulsar mouse";
            using var d = HidDevice.Open(c);
            if (d == null) { log?.Invoke($"Pulsar {c.Pid:X4}: failed to open"); continue; }
            var awake = Ask(d, 0x03, log);
            var power = awake is { } a && a[6] == 1 ? Ask(d, 0x04, log) : null;
            log?.Invoke($"Pulsar {c.Pid:X4} \"{name}\": awake={awake?[6]} level={power?[6]} cable={power?[7]}");
            result.Add(power is { } pw && pw[6] <= 100
                ? new BatteryReading(key, name, DeviceKind.Mouse, pw[6], pw[7] == 1 && pw[6] < 100, true, DateTime.Now)
                : new BatteryReading(key, name, DeviceKind.Mouse, -1, false, false, DateTime.Now));
        }
        return result;
    }

    internal static byte[] Request(byte command)
    {
        var req = new byte[17];
        req[0] = 0x08;
        req[1] = command;
        int sum = 0;
        for (int i = 0; i < 16; i++) sum += req[i];
        req[16] = (byte)((0x55 - sum) & 0xFF);
        return req;
    }

    static byte[]? Ask(HidDevice d, byte command, Action<string>? log)
    {
        var req = Request(command);
        d.Flush();
        if (!d.SetOutputReport(req)) { log?.Invoke($"  set report failed, code {d.LastError}"); return null; }
        long end = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < end)
        {
            var r = d.Read((int)Math.Max(1, end - Environment.TickCount64));
            if (r == null) return null;
            if (r.Length >= 17 && r[0] == 0x08 && r[1] == command) return r;
        }
        return null;
    }
}
