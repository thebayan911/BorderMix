using BorderMix.Hid;
using static BorderMix.Battery.HidAsk;

namespace BorderMix.Battery;

/// <summary>
/// SteelSeries (VID 1038) wireless headsets and mice. Every model: write one report, read one answer.
/// Protocol details: HeadsetControl (headsets) and rivalcfg (mice); facts only, independent implementation.
/// </summary>
internal static class SteelSeries
{
    const ushort Vid = 0x1038;

    public static List<BatteryReading> Poll(List<HidCollection> all, Action<string>? log = null)
    {
        var res = new List<BatteryReading>();

        // Arctis 1, 1 Xbox, 7X, 7P: report 06 12 → [2] = 1 when off, [3] = percent.
        HidAsk.Poll(all, res, log, "ss", "SteelSeries Arctis", DeviceKind.Headset, Vid, [0x12B3, 0x12B6, 0x12D7, 0x12D5], 0xFF43, 3,
            (d, _) => Ask(d, [0x06, 0x12], r => r.Length >= 4, 800, log) is { } r && r[2] != 1 && r[3] <= 100 ? new Level(r[3], false) : null);

        // Arctis 7, 7 (2019), Pro (2019), Pro GameDAC: report 06 18 → [2] = percent.
        HidAsk.Poll(all, res, log, "ss", "SteelSeries Arctis 7", DeviceKind.Headset, Vid, [0x1260, 0x12AD, 0x1252, 0x1280], 0xFF43, 5,
            (d, _) => Ask(d, [0x06, 0x18], r => r.Length >= 3, 800, log) is { } r && r[2] <= 100 ? new Level(r[2], false) : null);

        // Arctis 7+: B0 → [1] = 1 when off, [2] = level 0..4, [3] = 1 while charging.
        HidAsk.Poll(all, res, log, "ss", "SteelSeries Arctis 7+", DeviceKind.Headset, Vid, [0x220E, 0x2212, 0x2216, 0x2236], 0xFFC0, 3,
            (d, _) => Ask(d, [0x00, 0xB0], r => r.Length >= 4 && r[0] == 0xB0, 800, log) is { } r && r[1] != 1 && r[2] <= 4
                ? new Level(r[2] * 25, r[3] == 1) : null);

        // Arctis Nova 7 family: B0 → [3] = 0 when off, 1 while charging; [2] = level 0..4 on the first models, percent on later ones.
        ushort[] nova7Steps = [0x2202, 0x2206, 0x220A, 0x223A, 0x227A, 0x22A4];
        HidAsk.Poll(all, res, log, "ss", "SteelSeries Arctis Nova 7", DeviceKind.Headset, Vid,
            [0x2202, 0x22A1, 0x227E, 0x2206, 0x2258, 0x229E, 0x22AD, 0x223A, 0x22A9, 0x227A, 0x22A4, 0x22A5, 0x220A, 0x22A7, 0x2298], 0xFFC0, 3,
            (d, pid) =>
            {
                if (Ask(d, [0x00, 0xB0], r => r.Length >= 4 && r[0] == 0xB0, 800, log) is not { } r || r[3] == 0) return null;
                int pc = nova7Steps.Contains(pid) ? (r[2] <= 4 ? r[2] * 25 : -1) : r[2];
                return pc is >= 0 and <= 100 ? new Level(pc, r[3] == 1) : null;
            });

        // Arctis Nova 5, 5X, Nova 3P/3X Wireless: B0 → [1] = 2 when off, [3] = percent, [4] = 1 while charging.
        HidAsk.Poll(all, res, log, "ss", "SteelSeries Arctis Nova 5", DeviceKind.Headset, Vid, [0x2232, 0x2253, 0x2269, 0x226D], 0xFFC0, 3,
            (d, _) => Ask(d, [0x00, 0xB0], r => r.Length >= 5 && r[0] == 0xB0, 800, log) is { } r && r[1] != 2 && r[3] <= 100
                ? new Level(r[3], r[4] == 1) : null);

        // Arctis Nova Pro Wireless: 06 B0 on interface 4 → [6] = level 0..8, [15] = 1 off, 2 charging.
        HidAsk.Poll(all, res, log, "ss", "SteelSeries Arctis Nova Pro Wireless", DeviceKind.Headset, Vid, [0x12E0, 0x12E5], 0, 4,
            (d, _) => Ask(d, Bytes(31, 0x06, 0xB0), r => r.Length >= 16 && r[0] == 0x06 && r[1] == 0xB0, 800, log) is { } r && r[15] != 1 && r[6] <= 8
                ? new Level(r[6] * 100 / 8, r[15] == 2) : null);

        // Aerox 3/5/9 Wireless, Prime (Mini) Wireless: 92 on cable, D2 on the dongle → [1]: bit 7 = charging,
        // low 7 bits = 1..21 → 0..100 % in steps of 5.
        (string Name, ushort Wired, ushort Dongle)[] aerox =
        [
            ("Aerox 3 Wireless", 0x183A, 0x1838), ("Aerox 3 Wireless", 0x187A, 0x1878),
            ("Aerox 5 Wireless", 0x1854, 0x1852), ("Aerox 5 Wireless", 0x185E, 0x185C), ("Aerox 5 Wireless", 0x1862, 0x1860),
            ("Aerox 9 Wireless", 0x185A, 0x1858), ("Aerox 9 Wireless", 0x1876, 0x1874),
            ("Prime Wireless", 0x1842, 0x1840), ("Prime Mini Wireless", 0x184A, 0x1848),
        ];
        foreach (var m in aerox)
        {
            foreach (var (pid, cmd) in new[] { (m.Dongle, (byte)0xD2), (m.Wired, (byte)0x92) })
            {
                var before = res.Count;
                HidAsk.Poll(all, res, log, "ss", "SteelSeries " + m.Name, DeviceKind.Mouse, Vid, [pid], 0xFFC0, 3,
                    (d, _) =>
                    {
                        if (Ask(d, [0x00, cmd], r => r.Length >= 2, 300, log) is not { } r) return null;
                        int pc = ((r[1] & 0x7F) - 1) * 5;
                        return pc is >= 0 and <= 100 ? new Level(pc, (r[1] & 0x80) != 0) : null;
                    });
                // One key per mouse, whether it is on cable or on its dongle.
                for (int i = before; i < res.Count; i++) res[i] = res[i] with { Key = $"ss:{m.Dongle:X4}" };
            }
        }

        // Rival 3 Wireless (and Gen 2): AA 01 → [0] = percent, [2] ≠ 0 while charging.
        HidAsk.Poll(all, res, log, "ss", "SteelSeries Rival 3 Wireless", DeviceKind.Mouse, Vid, [0x1830, 0x1872], 0xFFC0, 3,
            (d, _) => Ask(d, [0x00, 0xAA, 0x01], r => r.Length >= 3, 300, log) is { } r && r[0] <= 100 ? new Level(r[0], r[2] != 0) : null);

        // A mouse on cable and on its dongle at once: keep the reading that has a level.
        return res.GroupBy(r => r.Key).Select(g => g.OrderByDescending(r => r.Online).First()).ToList();
    }
}

/// <summary>
/// HyperX (Kingston VID 0951, HP VID 03F0), Corsair Void (1B1C) and FIFINE (3142) wireless headsets.
/// Protocol details: HeadsetControl; facts only, independent implementation.
/// </summary>
internal static class OtherHeadsets
{
    public static List<BatteryReading> Poll(List<HidCollection> all, Action<string>? log = null)
    {
        var res = new List<BatteryReading>();

        // HyperX Cloud II Wireless (HP): 06 FF BB 02 → reply 06 FF BB 02 .., [7] = percent; 06 FF BB 03 → [4] = 1 while charging.
        HidAsk.Poll(all, res, log, "hyperx", "HyperX Cloud II Wireless", DeviceKind.Headset, 0x03F0, [0x0696, 0x018B], 0xFF90, 0,
            (d, _) =>
            {
                bool Is(byte[] r, byte cmd) => r.Length >= 8 && r[0] == 0x06 && r[1] == 0xFF && r[2] == 0xBB && r[3] == cmd;
                if (Ask(d, Bytes(52, 0x06, 0xFF, 0xBB, 0x02), r => Is(r, 0x02), 1000, log) is not { } r || r[7] > 100) return null;
                bool charging = Ask(d, Bytes(52, 0x06, 0xFF, 0xBB, 0x03), r2 => Is(r2, 0x03), 1000, log) is { } c && c[4] == 1;
                return new Level(r[7], charging);
            });

        // HyperX Cloud Alpha Wireless: 21 BB 03 → [3] = 1 when connected; 21 BB 0C → [3] = 1 while charging; 21 BB 0B → [3] = percent.
        HidAsk.Poll(all, res, log, "hyperx", "HyperX Cloud Alpha Wireless", DeviceKind.Headset, 0x03F0, [0x098D], 0, null,
            (d, _) =>
            {
                bool Is(byte[] r, byte cmd) => r.Length >= 4 && r[0] == 0x21 && r[1] == 0xBB && r[2] == cmd;
                if (Ask(d, Bytes(31, 0x21, 0xBB, 0x03), r => Is(r, 0x03), 1000, log) is not { } link || link[3] != 1) return null;
                bool charging = Ask(d, Bytes(31, 0x21, 0xBB, 0x0C), r => Is(r, 0x0C), 1000, log) is { } c && c[3] == 1;
                if (Ask(d, Bytes(31, 0x21, 0xBB, 0x0B), r => Is(r, 0x0B), 1000, log) is not { } lv || lv[3] > 100) return null;
                return new Level(lv[3], charging);
            });

        // HyperX Cloud Alpha 2 Wireless (control MCU 08BE): 52 01 → 53 01, [2] = 0 when off; 50 02 → 51 02, [2] = percent, [3] = 1 charging.
        HidAsk.Poll(all, res, log, "hyperx", "HyperX Cloud Alpha 2 Wireless", DeviceKind.Headset, 0x03F0, [0x08BE], 0xFF13, 2,
            (d, _) =>
            {
                if (Ask(d, Bytes(64, 0x52, 0x01), r => r.Length >= 3 && r[0] == 0x53 && r[1] == 0x01, 1000, log) is not { } link || link[2] == 0) return null;
                if (Ask(d, Bytes(64, 0x50, 0x02), r => r.Length >= 4 && r[0] == 0x51 && r[1] == 0x02, 1000, log) is not { } lv || lv[2] > 100) return null;
                return new Level(lv[2], lv[3] == 1);
            });

        // Corsair Void family: C9 64 → [2] low 7 bits = percent (bit 7 = mic up), [4] = 0 off, 4 or 5 charging.
        HidAsk.Poll(all, res, log, "corsair", "Corsair Void", DeviceKind.Headset, 0x1B1C,
            [0x1B27, 0x0A14, 0x0A16, 0x0A17, 0x0A1D, 0x0A1A, 0x1B2A, 0x1B23, 0x1B29, 0x0A55, 0x0A51, 0x0A52, 0x0A38, 0x0A4F, 0x0A2B, 0x0A75, 0x0A56],
            0xFFC5, 3,
            (d, _) => Ask(d, [0xC9, 0x64], r => r.Length >= 5, 800, log) is { } r && r[4] != 0 && (r[2] & 0x7F) <= 100
                ? new Level(r[2] & 0x7F, r[4] is 4 or 5) : null);

        // FIFINE HT6: 55 65 01 00 → [1] = 0A or [3] = 1A when off, [2] = percent, [3] = 3 while charging.
        HidAsk.Poll(all, res, log, "fifine", "FIFINE HT6", DeviceKind.Headset, 0x3142, [0x00C3], 0xFF90, null,
            (d, _) => Ask(d, Bytes(64, 0x55, 0x65, 0x01, 0x00), r => r.Length >= 4 && r[0] == 0x55, 800, log) is { } r
                && r[1] != 0x0A && r[3] != 0x1A && r[2] <= 100 ? new Level(r[2], r[3] == 3) : null);

        return res;
    }
}
