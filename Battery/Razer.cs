using BorderMix.Hid;
using Microsoft.Win32.SafeHandles;

namespace BorderMix.Battery;

/// <summary>
/// Razer wireless mice and keyboards (VID 1532). One 90-byte feature report, report id 0:
///   [0] status (0 from us; 2 = done, 1 = busy, 3 = failed, 4 = no answer, 5 = not supported)
///   [1] transaction id (per model)   [2..3] remaining packets   [4] protocol   [5] data size
///   [6] command class   [7] command id   [8..87] arguments   [88] XOR of bytes 2..87   [89] 0
/// Battery: class 07, id 80, size 2 → arguments[1] = 0..255. Charging: class 07, id 84 → arguments[1] = 0 or 1.
/// On Windows the buffer starts with the report id, so every offset above is one higher.
/// Protocol details: OpenRazer (facts only; this is an independent implementation).
/// </summary>
internal static class Razer
{
    const ushort Vid = 0x1532;

    sealed record Model(string Name, DeviceKind Kind, ushort KeyPid, byte Tx, int WaitMs, int Interface);

    static readonly Dictionary<ushort, Model> Models = Build();

    static Dictionary<ushort, Model> Build()
    {
        var d = new Dictionary<ushort, Model>();
        // A mouse has the same transaction id, wait and interface on cable and on its dongle.
        void M(string name, ushort wired, ushort wireless, byte tx, int wait, int iface = 0)
        {
            var m = new Model("Razer " + name, DeviceKind.Mouse, wireless, tx, wait, iface);
            d[wireless] = m;
            if (wired != 0) d[wired] = m;
        }
        // Keyboards differ between cable and dongle.
        void K(string name, ushort wired, int wiredIface, byte wiredTx, ushort wireless, int wirelessIface)
        {
            d[wired] = new Model("Razer " + name, DeviceKind.Keyboard, wireless, wiredTx, 1, wiredIface);
            d[wireless] = new Model("Razer " + name, DeviceKind.Keyboard, wireless, 0x9F, 5, wirelessIface);
        }

        M("Naga Epic", 0, 0x001F, 0xFF, 1);
        M("Mamba", 0x0024, 0x0025, 0xFF, 1);
        M("Ouroboros", 0, 0x0032, 0xFF, 1);
        M("Naga Epic Chroma", 0x003F, 0x003E, 0xFF, 1);
        M("Mamba Chroma", 0x0044, 0x0045, 0xFF, 1);
        M("Viper Ultimate", 0x007A, 0x007B, 0xFF, 60);
        M("Basilisk X HyperSpeed", 0, 0x0083, 0xFF, 31);
        M("Lancehead", 0x0059, 0x005A, 0x3F, 1);
        M("Mamba Wireless", 0x0073, 0x0072, 0x3F, 31);
        M("DeathAdder V2 Pro", 0x007C, 0x007D, 0x3F, 60);
        M("Atheris", 0, 0x0062, 0x1F, 400);
        M("Lancehead Wireless", 0x0070, 0x006F, 0x1F, 31);
        M("Pro Click", 0x0080, 0x0077, 0x1F, 31);
        M("Basilisk Ultimate", 0x0086, 0x0088, 0x1F, 31);
        M("Naga Pro", 0x008F, 0x0090, 0x1F, 31);
        M("Orochi V2", 0, 0x0094, 0x1F, 400);
        d[0x0095] = d[0x0094]; // Orochi V2 over Bluetooth
        M("Orochi V2", 0, 0x00E0, 0x1F, 400);
        M("Pro Click Mini", 0, 0x009A, 0x1F, 31);
        M("DeathAdder V2 X HyperSpeed", 0, 0x009C, 0x1F, 31);
        M("Viper Mini SE", 0x009E, 0x009F, 0x1F, 60);
        M("Viper V2 Pro", 0x00A5, 0x00A6, 0x1F, 31);
        M("Naga V2 Pro", 0x00A7, 0x00A8, 0x1F, 31);
        M("Basilisk V3 Pro", 0x00AA, 0x00AB, 0x1F, 31);
        M("Cobra Pro", 0x00AF, 0x00B0, 0x1F, 31);
        M("HyperPolling Wireless Dongle", 0, 0x00B3, 0x1F, 60);
        M("Naga V2 HyperSpeed", 0, 0x00B4, 0x1F, 31);
        M("DeathAdder V3 Pro", 0x00B6, 0x00B7, 0x1F, 31);
        M("DeathAdder V3 Pro", 0x00C2, 0x00C3, 0x1F, 31);
        M("Viper V3 HyperSpeed", 0, 0x00B8, 0x1F, 60);
        M("Basilisk V3 X HyperSpeed", 0, 0x00B9, 0x1F, 31);
        M("DeathAdder V4 Pro", 0x00BE, 0x00BF, 0x1F, 31);
        M("Viper V3 Pro", 0x00C0, 0x00C1, 0x1F, 60);
        M("DeathAdder V3 HyperSpeed", 0x00C4, 0x00C5, 0x1F, 31);
        M("Pro Click V2 Vertical", 0x00C7, 0x00C8, 0x1F, 31);
        M("Basilisk V3 Pro 35K", 0x00CC, 0x00CD, 0x1F, 31);
        M("Pro Click V2", 0x00D0, 0x00D1, 0x1F, 31);
        M("Basilisk Mobile", 0x00D3, 0x00D4, 0x1F, 31);
        M("Basilisk V3 Pro 35K", 0x00D6, 0x00D7, 0x1F, 31);
        M("Cobra HyperSpeed", 0x00DA, 0x00DB, 0x1F, 31);
        M("Viper V3 Pro SE", 0x00DE, 0x00DF, 0x1F, 60);
        M("Viper V4 Pro", 0x00E5, 0x00E6, 0x1F, 60, iface: 3);

        K("BlackWidow V3 Pro", 0x025A, 2, 0x3F, 0x025C, 2);
        K("BlackWidow V3 Mini HyperSpeed", 0x0258, 3, 0x1F, 0x0271, 3);
        K("DeathStalker V2 Pro", 0x0292, 3, 0x1F, 0x0290, 2);
        K("DeathStalker V2 Pro TKL", 0x0298, 3, 0x1F, 0x0296, 2);
        K("BlackWidow V4 Mini HyperSpeed", 0x02B9, 3, 0x1F, 0x02BA, 3);
        K("BlackWidow V4 TKL HyperSpeed", 0x02D7, 3, 0x1F, 0x02D5, 2);
        K("BlackWidow V4 Low Profile TKL HyperSpeed", 0x02D4, 3, 0x1F, 0x02D2, 2);
        return d;
    }

    public static List<BatteryReading> Poll(List<HidCollection> all, Action<string>? log = null)
    {
        var result = new List<BatteryReading>();
        var done = new HashSet<ushort>();
        foreach (var c in all.Where(c => c.Vid == Vid && c.FeatureLen == 91 && Models.ContainsKey(c.Pid)))
        {
            var m = Models[c.Pid];
            if (done.Contains(m.KeyPid) || HidNative.Interface(c.Path) is { } i && i != m.Interface) continue;
            using var h = HidNative.OpenForFeatures(c.Path);
            if (h.IsInvalid) { log?.Invoke($"Razer {c.Pid:X4}: failed to open"); continue; }

            int? level = Query(h, m, 0x80, log);
            log?.Invoke($"Razer {c.Pid:X4} {m.Name}: level={level?.ToString() ?? "none"}");
            if (level == null)
            {
                // The dongle is there, the mouse is off or asleep.
                result.Add(new BatteryReading($"razer:{m.KeyPid:X4}", m.Name, m.Kind, -1, false, false, DateTime.Now));
                continue;
            }
            bool charging = Query(h, m, 0x84, log) == 1;
            done.Add(m.KeyPid);
            result.RemoveAll(r => r.Key == $"razer:{m.KeyPid:X4}");
            result.Add(new BatteryReading($"razer:{m.KeyPid:X4}", m.Name, m.Kind, (level.Value * 100 + 127) / 255, charging, true, DateTime.Now));
        }
        return result;
    }

    /// <summary>Power class (07) request with 2 argument bytes: report id 0, then the 90-byte report with its CRC.</summary>
    internal static byte[] Request(byte tx, byte commandId)
    {
        var req = new byte[91];
        req[1 + 1] = tx;
        req[1 + 5] = 0x02;
        req[1 + 6] = 0x07;
        req[1 + 7] = commandId;
        byte crc = 0;
        for (int i = 2; i <= 87; i++) crc ^= req[1 + i];
        req[1 + 88] = crc;
        return req;
    }

    /// <summary>arguments[1] of the reply, or null if the device gave no successful answer.</summary>
    static int? Query(SafeFileHandle h, Model m, byte commandId, Action<string>? log)
    {
        var req = Request(m.Tx, commandId);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var r = HidNative.FeatureExchange(h, req, m.WaitMs);
            if (r == null) return null;
            byte status = r[1];
            if (status == 0x02 && r[1 + 6] == 0x07 && r[1 + 7] == commandId) return r[1 + 9];
            log?.Invoke($"  Razer {commandId:X2}: status {status:X2}");
            if (status != 0x01) return null; // only "busy" is worth another try
            Thread.Sleep(10);
        }
        return null;
    }
}
