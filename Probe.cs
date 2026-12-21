using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BorderMix.Audio;
using BorderMix.Battery;
using BorderMix.Hid;

namespace BorderMix;

/// <summary>Diagnostics and self-checks, run from the command line. None of them change user data.</summary>
internal static class Probe
{
    /// <summary>`BorderMix.exe --probe file.txt`: writes what the app sees (HID devices, batteries, audio) and exits.</summary>
    public static void Run(string outPath)
    {
        var sb = new StringBuilder();
        void Line(string s) => sb.AppendLine(s);
        try
        {
            Line($"BorderMix probe {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            var all = HidNative.Enumerate();
            Line($"--- HID collections: {all.Count}");
            foreach (var c in all.OrderBy(c => c.Vid).ThenBy(c => c.Pid)) Line($"{c} \"{HidNative.ProductName(c.Path)}\"");

            var found = new List<BatteryReading>();
            foreach (var (name, poll) in BatteryService.Sources)
            {
                Line($"--- {name}");
                long t = Environment.TickCount64;
                try
                {
                    var list = poll(all, Line);
                    foreach (var r in list) Line($"=> {r}");
                    found.AddRange(list);
                }
                catch (Exception ex) { Line("ERROR: " + ex.Message); }
                Line($"in {Environment.TickCount64 - t} ms");
            }
            Line("--- After removing duplicates");
            foreach (var r in BatteryService.Dedupe(found)) Line($"=> {r.Key} {r.Name} {r.Kind} {r.Percent}% charging={r.Charging} online={r.Online}");

            Line("--- Audio");
            var audio = new AudioService();
            audio.EnsureBound();
            foreach (var o in audio.GetOutputs()) Line($"output: {(o.IsDefault ? "[*]" : "[ ]")} {o.Title} | {o.Name} | {o.Kind}");
            Line($"master: {audio.MasterVolume:0.00} mute={audio.MasterMuted} peak={audio.MasterPeak:0.000}");
            foreach (var g in audio.RefreshSessions())
                Line($"app: {g.Name} | {g.ExePath} | volume {g.Volume:0.00} mute={g.Muted} sessions={g.Sessions.Count} peak={audio.GroupPeak(g.Key):0.000} icon={(audio.IconFor(g) != null)}");
        }
        catch (Exception ex)
        {
            Line("ERROR: " + ex);
        }
        File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
    }

    /// <summary>
    /// `BorderMix.exe --selftest file.txt`: checks the chain "panel model → Windows" on the system sounds session
    /// (it is silent, so nothing is heard) and puts everything back. The output is switched to the device that is
    /// already the default, so nothing changes. Then checks history, forecasts and every language file.
    /// </summary>
    public static void SelfTest(string outPath)
    {
        var sb = new StringBuilder();
        void Line(string s) => sb.AppendLine(s);
        try
        {
            var audio = new AudioService();
            var vm = new UI.FlyoutVm(audio);
            vm.RefreshAudio();
            Line($"outputs: {vm.Outputs.Count}, apps: {vm.Apps.Count}, master: {vm.MasterVolume:0.00}");

            var sys = vm.Apps.FirstOrDefault(a => a.IsSystem);
            if (sys == null) Line("no system sounds session");
            else
            {
                double before = sys.Volume;
                sys.Volume = 0.42;
                float seen = ReadSystemVolume();
                Line($"system sounds: was {before:0.00}, set 0.42, Windows says {seen:0.00} → {(Math.Abs(seen - 0.42f) < 0.01 ? "OK" : "FAIL")}");
                vm.ToggleAppMute.Execute(sys);
                bool muted = ReadSystemMute();
                vm.ToggleAppMute.Execute(sys);
                bool unmuted = !ReadSystemMute();
                Line($"system sounds: mute → {(muted ? "OK" : "FAIL")}, unmute → {(unmuted ? "OK" : "FAIL")}");
                sys.Volume = before;
                Line($"restored {before:0.00}, Windows says {ReadSystemVolume():0.00}");
            }

            string? def = audio.DefaultId;
            bool ok = def != null && audio.SetDefault(def);
            Line($"SetDefault to the current device: {(ok ? "OK" : "FAIL")}, same device: {audio.DefaultId == def}");
        }
        catch (Exception ex) { Line("ERROR: " + ex); }
        try { OutputNameTest(Line); }
        catch (Exception ex) { Line("ERROR in output names: " + ex); }
        try { DecodeTest(Line); }
        catch (Exception ex) { Line("ERROR in decoders: " + ex); }
        try { HistoryTest(Line); }
        catch (Exception ex) { Line("ERROR in history: " + ex); }
        try { LanguageTest(Line); }
        catch (Exception ex) { Line("ERROR in languages: " + ex); }
        File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);

        static void OutputNameTest(Action<string> line)
        {
            void Check(string desc, string iface, uint formFactor, OutputKind kind, string name)
            {
                var o = AudioService.Describe("test", desc, iface, formFactor, false);
                bool ok = o.Kind == kind && o.Name == name;
                line($"output name: \"{desc}\" + \"{iface}\" → {o.Kind} \"{o.Name}\" → {(ok ? "OK" : "FAIL")}");
            }
            Check("1 - DELL U2419H", "AMD High Definition Audio Device", 9, OutputKind.Monitor, "DELL U2419H");
            Check("LS24AG30x", "AMD High Definition Audio Device", 9, OutputKind.Monitor, "LS24AG30x");
            Check("Speakers", "Realtek(R) Audio", 1, OutputKind.Speakers, "Realtek(R) Audio");
            Check("Headphones", "2 - JBL TUNE520BT", 3, OutputKind.Headphones, "JBL TUNE520BT");
        }

        static float ReadSystemVolume() => new AudioService().RefreshSessions().First(g => g.IsSystem).Volume;
        static bool ReadSystemMute() => new AudioService().RefreshSessions().First(g => g.IsSystem).Muted;
    }

    /// <summary>Battery protocol pieces that need no device: request bytes, checksums, status decoding.</summary>
    static void DecodeTest(Action<string> line)
    {
        void Check(string what, bool ok, string got) => line($"decode: {what} → {(ok ? "OK" : "FAIL")} ({got})");

        var rz = Battery.Razer.Request(0x1F, 0x80);
        Check("Razer battery request", rz.Length == 91 && rz[2] == 0x1F && rz[6] == 0x02 && rz[7] == 0x07 && rz[8] == 0x80 && rz[89] == 0x85,
            $"tx {rz[2]:X2} crc {rz[89]:X2}");

        var pl = Battery.PulsarMice.Request(0x04);
        Check("Pulsar power request", pl.Length == 17 && pl[0] == 0x08 && pl[1] == 0x04 && pl[16] == 0x49, $"sum byte {pl[16]:X2}");

        Check("DualShock 4 on battery 5/10", Battery.SonyPads.DualShock(0x05) == (55, false), $"{Battery.SonyPads.DualShock(0x05)}");
        Check("DualShock 4 charging 3/10", Battery.SonyPads.DualShock(0x13) == (35, true), $"{Battery.SonyPads.DualShock(0x13)}");
        Check("DualShock 4 full on cable", Battery.SonyPads.DualShock(0x1B) == (100, false), $"{Battery.SonyPads.DualShock(0x1B)}");
        Check("DualSense on battery 8/10", Battery.SonyPads.DualSense(0x08) == (85, false), $"{Battery.SonyPads.DualSense(0x08)}");
        Check("DualSense charging 5/10", Battery.SonyPads.DualSense(0x15) == (55, true), $"{Battery.SonyPads.DualSense(0x15)}");
        Check("DualSense full", Battery.SonyPads.DualSense(0x2A) == (100, false), $"{Battery.SonyPads.DualSense(0x2A)}");
        Check("DualSense unknown state", Battery.SonyPads.DualSense(0xF0).Item1 == null, $"{Battery.SonyPads.DualSense(0xF0)}");

        string? a1 = Battery.BluetoothBattery.Address(@"BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&0001005d_PID&a00a\7&2d9f1d4&0&a0b1c2d3e4f5_C00000000");
        Check("Bluetooth address, classic", a1 == "A0B1C2D3E4F5", a1 ?? "none");
        string? a2 = Battery.BluetoothBattery.Address(@"BTHLEDEVICE\{00002a19-0000-1000-8000-00805f9b34fb}_DEV_VID&02045e_PID&0b13_REV&0509_C1D2E3F4A5B6\8&1a2b3c4d&0&0019");
        Check("Bluetooth address, LE", a2 == "C1D2E3F4A5B6", a2 ?? "none");

        Check("class 240404 = headset", Battery.BluetoothBattery.KindFromClass(0x240404) == Battery.DeviceKind.Headset, $"{Battery.BluetoothBattery.KindFromClass(0x240404)}");
        Check("class 002580 = mouse", Battery.BluetoothBattery.KindFromClass(0x002580) == Battery.DeviceKind.Mouse, $"{Battery.BluetoothBattery.KindFromClass(0x002580)}");
        Check("class 002540 = keyboard", Battery.BluetoothBattery.KindFromClass(0x002540) == Battery.DeviceKind.Keyboard, $"{Battery.BluetoothBattery.KindFromClass(0x002540)}");
        Check("class 002508 = gamepad", Battery.BluetoothBattery.KindFromClass(0x002508) == Battery.DeviceKind.Gamepad, $"{Battery.BluetoothBattery.KindFromClass(0x002508)}");
        Check("name \"MX Keys\" = keyboard", Battery.BluetoothBattery.KindFromName("MX Keys") == Battery.DeviceKind.Keyboard, $"{Battery.BluetoothBattery.KindFromName("MX Keys")}");
        Check("name \"Xbox Wireless Controller\" = gamepad", Battery.BluetoothBattery.KindFromName("Xbox Wireless Controller") == Battery.DeviceKind.Gamepad,
            $"{Battery.BluetoothBattery.KindFromName("Xbox Wireless Controller")}");

        var dd = Battery.BatteryService.Dedupe(
        [
            new("lgs:1", "PRO X Wireless", Battery.DeviceKind.Headset, 80, false, true, DateTime.Now),
            new("bt:A0B1C2D3E4F5", "PRO X Wireless", Battery.DeviceKind.Headset, 80, false, true, DateTime.Now),
            new("bt:C1D2E3F4A5B6", "Xbox Wireless Controller", Battery.DeviceKind.Gamepad, 70, false, true, DateTime.Now),
            new("xinput:0", "Xbox controller 1", Battery.DeviceKind.Gamepad, 60, false, true, DateTime.Now),
        ]);
        // Logitech: one mouse on the receiver and on its cable = one entry; old entries, settings and history move over.
        string? unit = Battery.LogitechHidpp.UnitKey([1, 0xA1, 0xB2, 0xC3, 0xD4, 0, 6, 0xC0, 0x9A, 0x40, 0xA9, 0, 0]);
        Check("Logitech unit id", unit == "logi:u:A1B2C3D4", unit ?? "none");
        Check("Logitech empty unit id", Battery.LogitechHidpp.UnitKey([1, 0, 0, 0, 0, 0, 6]) == null
            && Battery.LogitechHidpp.UnitKey([1, 2]) == null, "none");
        var at = DateTime.Now;
        Battery.BatteryReading Mouse(string key, string? old, int pc, bool ch) =>
            new(key, "PRO 2 LIGHTSPEED", Battery.DeviceKind.Mouse, pc, ch, true, at) { OldKey = old };
        var bs = new Battery.BatteryService([Mouse("logi:C543:01", null, 84, false), Mouse("logi:C09A:FF", null, 91, true),
            new("logi:C548:02", "MX Keys", Battery.DeviceKind.Keyboard, 50, false, true, at)]);
        bs.Merge([Mouse("logi:u:A1B2C3D4", "logi:C543:01", 90, false)]);
        Check("Logitech old copies removed", bs.Current.Count == 2 && bs.Current.Any(r => r.Key == "logi:u:A1B2C3D4" && r.Online)
            && bs.Current.Any(r => r.Key == "logi:C548:02"), string.Join(", ", bs.Current.Select(r => r.Key)));
        bs.Merge([Mouse("logi:u:A1B2C3D4", "logi:C09A:FF", 92, true)]);
        Check("Logitech cable = same mouse", bs.Current.Count(r => r.Kind == Battery.DeviceKind.Mouse) == 1
            && bs.Current.First(r => r.Kind == Battery.DeviceKind.Mouse) is { Percent: 92, Charging: true }, $"{bs.Current.Count} entries");

        var st = new AppState { Devices = { ["logi:C543:01"] = new() { Name = "My mouse", Threshold = 10 }, ["logi:C09A:FF"] = new() } };
        st.Rekey("logi:C09A:FF", "logi:u:1");
        st.Rekey("logi:C543:01", "logi:u:1");
        Check("settings follow the device", st.Devices.Count == 1 && st.Devices["logi:u:1"] is { Name: "My mouse", Threshold: 10 },
            $"{st.Devices.Count} {st.Devices["logi:u:1"].Name} {st.Devices["logi:u:1"].Threshold}");
        st.Devices["logi:C09A:FF"] = new() { Threshold = 40 };
        st.Rekey("logi:C09A:FF", "logi:u:1");
        Check("changed settings are kept", st.Devices["logi:u:1"].Threshold == 10, $"{st.Devices["logi:u:1"].Threshold}");
        var json = System.Text.Json.JsonSerializer.Serialize(Mouse("logi:u:1", "logi:C543:01", 90, false));
        Check("saved reading", !json.Contains("OldKey") && System.Text.Json.JsonSerializer.Deserialize<Battery.BatteryReading>(json) is { Key: "logi:u:1", Percent: 90 }, "round trip");

        Check("duplicates removed", dd.Count == 2 && dd.Any(r => r.Key == "lgs:1") && dd.Any(r => r.Key == "bt:C1D2E3F4A5B6"),
            string.Join(", ", dd.Select(r => r.Key)));
    }

    /// <summary>History and forecast on synthetic data: write, read back from disk, discharge rate, charging, texts.</summary>
    static void HistoryTest(Action<string> line)
    {
        void Check(string what, bool ok, string got) => line($"history: {what} → {(ok ? "OK" : "FAIL")} ({got})");
        var t0 = DateTime.Now.AddHours(-10);
        t0 = t0.AddTicks(-(t0.Ticks % TimeSpan.TicksPerSecond));

        // 1. Discharge 80 → 68 in 2 hours = 6% per hour.
        var pts = new List<HistoryPoint>();
        for (int i = 0; i <= 12; i++) pts.Add(new(t0.AddMinutes(10 * i), 80 - i, false));
        var s = BatteryAnalysis.Analyze(pts, null);
        Check("rate 6%/h", s.RatePerHour is { } r1 && Math.Abs(r1 - 6) < 0.01, $"{s.RatePerHour:0.00}");
        Check("remaining 68/6 h", s.RemainingHours is { } rem && Math.Abs(rem - 68 / 6.0) < 0.01, $"{s.RemainingHours:0.00}");
        Check("full charge 100/6 h", s.FullChargeHours is { } full && Math.Abs(full - 100 / 6.0) < 0.01, $"{s.FullChargeHours:0.00}");

        // 2. A 2-hour gap with a 10% drop is not counted as use.
        pts.Add(new(t0.AddHours(4), 58, false));
        s = BatteryAnalysis.Analyze(pts, null);
        Check("a gap does not change the rate", s.RatePerHour is { } r2 && Math.Abs(r2 - 6) < 0.01, $"{s.RatePerHour:0.00}");

        // 3. Charging 58 → 90, then the cable is pulled at 91%.
        for (int i = 1; i <= 8; i++) pts.Add(new(t0.AddHours(4).AddMinutes(10 * i), 58 + 4 * i, true));
        var lastCharge = pts[^1].Time;
        pts.Add(new(lastCharge.AddMinutes(5), 91, false));
        s = BatteryAnalysis.Analyze(pts, null);
        Check("last charge", s.LastChargeEnd == lastCharge, $"{s.LastChargeEnd:HH:mm:ss}");
        Check("charged to 91%", s.LastChargeTo == 91, $"{s.LastChargeTo}");
        var charging = new BatteryReading("k", "n", DeviceKind.Mouse, 50, true, true, DateTime.Now);
        s = BatteryAnalysis.Analyze(pts, charging);
        Check("no forecast while charging", s.ChargingNow && s.RemainingHours == null, $"{s.ChargingNow} {s.RemainingHours}");
        s = BatteryAnalysis.Analyze(pts.Take(3).ToList(), null);
        Check("too little data = no forecast", s.RatePerHour == null, $"{s.RatePerHour}");

        // 4. Disk: equal readings within 10 min are not repeated, anything older than 30 days is dropped.
        var dir = Path.Combine(Path.GetTempPath(), "bordermix-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "t_1.csv"),
                $"{DateTime.Now.AddDays(-40):yyyy-MM-ddTHH:mm:ss},55,0\ngarbage\n", Encoding.UTF8);
            var store = new HistoryStore(dir);
            var b = new BatteryReading("t:1", "Test", DeviceKind.Mouse, 70, false, true, t0);
            store.Record(b);
            store.Record(b with { Time = t0.AddMinutes(3) });
            store.Record(b with { Time = t0.AddMinutes(6) });
            store.Record(b with { Time = t0.AddMinutes(7), Percent = 69 });
            store.Record(b with { Time = t0.AddMinutes(20), Percent = 69 });
            store.Record(b with { Time = t0.AddMinutes(21), Online = false });
            Check("3 points recorded", store.Get("t:1").Count == 3, $"{store.Get("t:1").Count}");
            var again = new HistoryStore(dir).Get("t:1");
            Check("3 points read from disk", again.Count == 3 && again[0].Percent == 70 && again[2].Time == t0.AddMinutes(20),
                $"{again.Count}");
            int lines = File.ReadAllLines(Path.Combine(dir, "t_1.csv")).Length;
            Check("old and broken lines removed from the file", lines == 3, $"{lines} lines");

            store.Record(b with { Key = "t:2", Time = t0.AddMinutes(10), Percent = 60 });
            store.Rekey("t:1", "t:2");
            store.Rekey("t:1", "t:2");
            var joined = new HistoryStore(dir).Get("t:2");
            Check("history follows the device", joined.Count == 4 && joined[2].Percent == 60 && store.Get("t:2").Count == 4
                && !File.Exists(Path.Combine(dir, "t_1.csv")), $"{joined.Count} points");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }

        // 5. Texts in two languages with different plural rules and time formats.
        var keep = Loc.Instance.Code;
        var morning = DateTime.Today.AddHours(4).AddMinutes(10);
        var lastNight = DateTime.Today.AddDays(-1).AddHours(22).AddMinutes(30);
        (string Lang, string[] Want)[] cases =
        [
            ("uk", ["≈ 30 хв", "≈ 14 год", "≈ 2 дні 5 год", "≈ 5 днів", "≈ 21 день", "сьогодні о 04:10", "вчора о 22:30"]),
            ("en", ["≈ 30 min", "≈ 14 h", "≈ 2 days 5 h", "≈ 5 days", "≈ 21 days", "today at 4:10 AM", "yesterday at 10:30 PM"]),
        ];
        foreach (var (lang, want) in cases)
        {
            Loc.Instance.Set(lang);
            string[] got = [BatteryAnalysis.Duration(0.5), BatteryAnalysis.Duration(14.4), BatteryAnalysis.Duration(53),
                BatteryAnalysis.Duration(120), BatteryAnalysis.Duration(504), BatteryAnalysis.When(morning), BatteryAnalysis.When(lastNight)];
            for (int i = 0; i < want.Length; i++)
            {
                string g = got[i].Replace('\u202F', ' '); // newer ICU puts a narrow no-break space before AM/PM
                Check($"{lang} text «{want[i]}»", g == want[i], got[i]);
            }
        }
        Loc.Instance.Set(keep);
    }

    /// <summary>Every language file has exactly the English keys, the same {n} placeholders and the plural forms its rules need.</summary>
    static void LanguageTest(Action<string> line)
    {
        static HashSet<string> Holes(string s) => Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).ToHashSet();
        var keep = Loc.Instance.Code;
        Loc.Instance.Set("en");
        var en = Loc.KeysOf("en").Where(k => !k.StartsWith("day_")).ToHashSet();
        var enText = en.ToDictionary(k => k, k => Loc.T(k));
        foreach (var (code, _) in Loc.Languages)
        {
            Loc.Instance.Set(code);
            var keys = Loc.KeysOf(code).ToHashSet();
            var missing = en.Where(k => !keys.Contains(k)).ToList();
            var extra = keys.Where(k => !en.Contains(k) && !k.StartsWith("day_")).ToList();
            var badHoles = en.Where(k => keys.Contains(k) && !Holes(Loc.T(k)).SetEquals(Holes(enText[k]))).ToList();
            var forms = (code is "uk" or "pl" ? ["one", "few", "many"] : code is "ja" or "zh" or "tr" ? new[] { "other" } : ["one", "other"])
                .Where(f => !keys.Contains("day_" + f)).ToList();
            bool ok = missing.Count == 0 && extra.Count == 0 && badHoles.Count == 0 && forms.Count == 0;
            line($"lang {code}: {keys.Count} keys → {(ok ? "OK" : "FAIL")}"
                + (missing.Count > 0 ? $" missing: {string.Join(", ", missing)}" : "")
                + (extra.Count > 0 ? $" extra: {string.Join(", ", extra)}" : "")
                + (badHoles.Count > 0 ? $" placeholders differ: {string.Join(", ", badHoles)}" : "")
                + (forms.Count > 0 ? $" plural forms missing: {string.Join(", ", forms)}" : ""));
        }

        (string Lang, int N, string Want)[] plurals =
        [
            ("uk", 1, "день"), ("uk", 2, "дні"), ("uk", 5, "днів"), ("uk", 11, "днів"), ("uk", 21, "день"), ("uk", 24, "дні"),
            ("pl", 1, "dzień"), ("pl", 3, "dni"), ("pl", 5, "dni"),
            ("en", 1, "day"), ("en", 2, "days"), ("fr", 1, "jour"), ("fr", 2, "jours"), ("ja", 3, "日"),
        ];
        foreach (var (lang, n, want) in plurals)
        {
            Loc.Instance.Set(lang);
            string got = Loc.Plural("day", n);
            line($"plural {lang} {n} → {(got == want ? "OK" : "FAIL")} ({got})");
        }
        Loc.Instance.Set(keep);
    }

    /// <summary>
    /// `BorderMix.exe --shot file.png [--lang xx] [--theme id]`: draws the panel with an expanded device on synthetic history,
    /// the settings page and the taskbar widget, and saves them as pictures. Real history and settings are not touched.
    /// </summary>
    public static void Shot(string outPath)
    {
        var dir = Path.Combine(Path.GetTempPath(), "bordermix-shot-" + Guid.NewGuid().ToString("N"));
        string Named(string suffix) => Path.ChangeExtension(outPath, null) + suffix + ".png";
        try
        {
            var store = new HistoryStore(dir);
            var now = DateTime.Now;
            var head = new BatteryReading("demo:head", "G735 Wireless Gaming Headset", DeviceKind.Headset, 69, false, true, now);
            var mouse = new BatteryReading("demo:mouse", "PRO 2 LIGHTSPEED", DeviceKind.Mouse, 93, true, true, now);
            void Seg(BatteryReading r, double fromH, double toH, int p0, int p1, bool charging)
            {
                for (double h = fromH; h <= toH + 1e-9; h += 5 / 60.0)
                {
                    int p = (int)Math.Round(p0 + (p1 - p0) * (h - fromH) / (toH - fromH));
                    store.Record(r with { Time = now.AddHours(h), Percent = p, Charging = charging });
                }
            }
            Seg(head, -30, -22, 70, 50, false);
            Seg(head, -21.9, -20, 52, 100, true);
            Seg(head, -19.9, -16, 100, 90, false);
            Seg(head, -8, -0.05, 89, 69, false);   // the headset was off between -16 and -8
            Seg(mouse, -24, -6, 40, 26, false);
            Seg(mouse, -5.9, -4, 30, 80, true);
            Seg(mouse, -3.9, -1.5, 80, 78, false);
            Seg(mouse, -1.4, -0.05, 80, 93, true);

            var state = new AppState { ThemeId = UI.Theme.Current.Id, Language = Loc.Instance.Code };
            state.For("demo:mouse").Threshold = 30;
            var vm = new UI.FlyoutVm(new AudioService(), store, state);
            vm.RefreshAudio();
            vm.UpdateBatteries([head, mouse]);
            vm.ToggleExpand.Execute(vm.Batteries[0]);

            var w = new UI.FlyoutWindow(vm) { ShowActivated = false, Pinned = true, Left = -6000, Top = 0 };
            w.Show();
            Save(w, outPath);
            // Second frame: the mouse expanded, 7 days.
            vm.ToggleExpand.Execute(vm.Batteries[1]);
            vm.Batteries[1].RangeOptions[1].Pick.Execute(null);
            Save(w, Named("-2"));
            // Third frame: the settings page.
            vm.CollapseAll();
            vm.ShowSettings = true;
            Save(w, Named("-settings"));
            // Fourth and fifth frames: many outputs (a PC with five of them), built from raw Windows names.
            vm.ShowSettings = false;
            static OutputInfo Fake(int i, string desc, string iface, uint formFactor, bool isDefault = false) =>
                AudioService.Describe($"demo:{i}", desc, iface, formFactor, isDefault);
            var many = new List<OutputInfo>
            {
                Fake(1, Loc.T("outHeadphones"), "JBL TUNE520BT", 3, true),
                Fake(2, Loc.T("outSpeakers"), "Realtek(R) Audio", 1),
                Fake(3, Loc.T("outSpeakers"), "Steam Streaming Speakers", 1),
                Fake(4, Loc.T("outSpeakers"), "Synaptics HD Audio", 1),
                Fake(5, "1 - DELL U2419H", "AMD High Definition Audio Device", 9),
            };
            vm.SetOutputs(many);
            Save(w, Named("-outputs5"));
            vm.SetOutputs(many.Take(3).ToList());
            Save(w, Named("-outputs3"));
            // Sixth frame: every kind of device the new sources can bring.
            var pad = new BatteryReading("demo:pad", "DualSense", DeviceKind.Gamepad, 55, false, true, now);
            var kb = new BatteryReading("demo:kb", "Razer BlackWidow V3 Pro", DeviceKind.Keyboard, 81, false, true, now);
            var pen = new BatteryReading("demo:other", "Surface Pen", DeviceKind.Other, 40, false, true, now);
            vm.UpdateBatteries([head, mouse, pad, kb, pen]);
            vm.CollapseAll();
            Save(w, Named("-devices"));
            w.Close();

            // The taskbar widget in three states.
            BatteryReading[][] cases =
            [
                [head, mouse],
                [head with { Percent = 18 }, mouse with { Charging = false, Percent = 45 }],
                [head with { Online = false }, mouse with { Charging = false }],
                [head, mouse with { Charging = false }, new BatteryReading("demo:pad", "DualSense", DeviceKind.Gamepad, 55, false, true, now),
                    new BatteryReading("demo:kb", "BlackWidow", DeviceKind.Keyboard, 81, false, true, now)],
            ];
            for (int i = 0; i < cases.Length; i++)
            {
                var named = cases[i].Select(r => r with { Name = state.NameFor(r) }).ToList();
                var widget = new UI.TaskbarWidget();
                Render(widget.Preview(named, state.LowAt), Named($"-widget{i + 1}"));
                widget.Close();
            }

            static void Save(System.Windows.Window w, string path)
            {
                w.UpdateLayout();
                Render((System.Windows.FrameworkElement)w.Content, path);
            }

            static void Render(System.Windows.FrameworkElement root, string path)
            {
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(root.ActualWidth * 2), (int)Math.Ceiling(root.ActualHeight * 2), 192, 192,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(root);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var fs = File.Create(path);
                enc.Save(fs);
            }
        }
        catch (Exception ex) { File.WriteAllText(outPath + ".err.txt", ex.ToString()); }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>`BorderMix.exe --menu file.png [--lang xx] [--theme id]`: the tray menu with one item highlighted, drawn to a file without showing it.</summary>
    public static void Menu(string outPath)
    {
        var font = new System.Drawing.Font("Segoe UI", 9.5f);
        using var menu = new System.Windows.Forms.ContextMenuStrip
        {
            Renderer = new UI.TrayIcon.DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = font,
        };
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(Loc.T("menuOpen")) { Font = new System.Drawing.Font(font, System.Drawing.FontStyle.Bold) });
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(Loc.T("menuRefresh")));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(Loc.T("menuAutostart")) { Checked = true });
        menu.Items.Add(new SelectedItem(Loc.T("menuWidget")) { Checked = true });
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(Loc.T("settings")));
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(Loc.T("menuSound")));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(Loc.T("menuExit")));
        menu.PerformLayout();
        var size = menu.GetPreferredSize(System.Drawing.Size.Empty);
        menu.Size = size;
        menu.PerformLayout();
        using var bmp = new System.Drawing.Bitmap(size.Width, size.Height);
        menu.DrawToBitmap(bmp, new System.Drawing.Rectangle(System.Drawing.Point.Empty, size));
        using var big = new System.Drawing.Bitmap(size.Width * 2, size.Height * 2);
        using (var g = System.Drawing.Graphics.FromImage(big))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.DrawImage(bmp, 0, 0, big.Width, big.Height);
        }
        big.Save(outPath);
    }

    sealed class SelectedItem(string text) : System.Windows.Forms.ToolStripMenuItem(text)
    {
        public override bool Selected => true;
    }

    /// <summary>`BorderMix.exe --icons file.png [--theme id]`: tray icons for several states side by side, on a dark and a light background.</summary>
    public static void Icons(string outPath)
    {
        BatteryReading?[] cases =
        [
            null,
            new("a", "G735", DeviceKind.Headset, 76, false, true, DateTime.Now),
            new("b", "PRO 2", DeviceKind.Mouse, 24, false, true, DateTime.Now),
            new("c", "PRO 2", DeviceKind.Mouse, 8, false, true, DateTime.Now),
            new("d", "G735", DeviceKind.Headset, 100, true, true, DateTime.Now),
            new("e", "G735", DeviceKind.Headset, 45, true, true, DateTime.Now),
        ];
        int[] sizes = [16, 20, 24];
        const int zoom = 6;
        int cell = 24 * zoom + 12;
        using var sheet = new System.Drawing.Bitmap(cell * cases.Length, cell * sizes.Length * 2);
        using var g = System.Drawing.Graphics.FromImage(sheet);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        for (int row = 0; row < sizes.Length * 2; row++)
        {
            int size = sizes[row % sizes.Length];
            var bg = row < sizes.Length ? System.Drawing.Color.FromArgb(0x20, 0x2B, 0x3A) : System.Drawing.Color.FromArgb(0xEE, 0xEE, 0xEE);
            using var bgBrush = new System.Drawing.SolidBrush(bg);
            g.FillRectangle(bgBrush, 0, row * cell, sheet.Width, cell);
            for (int i = 0; i < cases.Length; i++)
            {
                using var ico = UI.TrayIcon.Draw(cases[i], size);
                g.DrawImage(ico, i * cell + 6, row * cell + 6, size * zoom, size * zoom);
            }
        }
        sheet.Save(outPath);
    }
}
