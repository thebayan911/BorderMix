using System.Globalization;
using System.IO;
using System.Text;

namespace BorderMix.Battery;

public readonly record struct HistoryPoint(DateTime Time, int Percent, bool Charging);

/// <summary>
/// Charge history: %LOCALAPPDATA%\BorderMix\history\&lt;device&gt;.csv, line = "time,percent,charging".
/// Writes a point when the level or state changes, and at least once every 10 minutes while the device is online.
/// Keeps 30 days.
/// </summary>
internal sealed class HistoryStore
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(10);
    const string TimeFormat = "yyyy-MM-ddTHH:mm:ss";

    readonly string _dir;
    readonly Dictionary<string, List<HistoryPoint>> _cache = new();

    public HistoryStore(string? dir = null) => _dir = dir ?? Path.Combine(Log.Dir, "history");

    string FileFor(string key) =>
        Path.Combine(_dir, string.Concat(key.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + ".csv");

    public IReadOnlyList<HistoryPoint> Get(string key) => Load(key);

    List<HistoryPoint> Load(string key)
    {
        if (_cache.TryGetValue(key, out var list)) return list;
        list = new();
        var file = FileFor(key);
        try
        {
            if (File.Exists(file))
            {
                var cutoff = DateTime.Now - Keep;
                int dropped = 0;
                foreach (var line in File.ReadLines(file))
                {
                    var p = line.Split(',');
                    if (p.Length < 3
                        || !DateTime.TryParseExact(p[0], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                        || !int.TryParse(p[1], out int pc)) { dropped++; continue; }
                    if (t < cutoff) { dropped++; continue; }
                    list.Add(new HistoryPoint(t, pc, p[2].Trim() == "1"));
                }
                list.Sort((a, b) => a.Time.CompareTo(b.Time));
                if (dropped > 0) File.WriteAllLines(file, list.Select(Format), Encoding.UTF8); // compact old data
            }
        }
        catch (Exception ex) { Log.Write("history load: " + ex.Message); }
        _cache[key] = list;
        return list;
    }

    /// <summary>Records a fresh reading if it adds something to the history.</summary>
    public void Record(BatteryReading r)
    {
        if (!r.Online || r.Percent < 0) return;
        var list = Load(r.Key);
        if (list.Count > 0)
        {
            var last = list[^1];
            if (r.Time <= last.Time) return;
            if (last.Percent == r.Percent && last.Charging == r.Charging && r.Time - last.Time < Heartbeat) return;
        }
        var point = new HistoryPoint(r.Time, r.Percent, r.Charging);
        list.Add(point);
        try
        {
            Directory.CreateDirectory(_dir);
            File.AppendAllText(FileFor(r.Key), Format(point) + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception ex) { Log.Write("history write: " + ex.Message); }
    }

    /// <summary>The device has a new key: its old history joins the new one.</summary>
    public void Rekey(string oldKey, string newKey)
    {
        string from = FileFor(oldKey), to = FileFor(newKey);
        if (oldKey == newKey || !File.Exists(from)) return;
        try
        {
            var all = Load(oldKey).Concat(Load(newKey)).GroupBy(p => p.Time).Select(g => g.First()).OrderBy(p => p.Time).ToList();
            var tmp = to + ".tmp";
            File.WriteAllLines(tmp, all.Select(Format), Encoding.UTF8);
            File.Move(tmp, to, true);
            _cache[newKey] = all;
            _cache.Remove(oldKey);
            File.Delete(from);
        }
        catch (Exception ex) { Log.Write("history rekey: " + ex.Message); }
    }

    static string Format(HistoryPoint p) =>
        $"{p.Time.ToString(TimeFormat, CultureInfo.InvariantCulture)},{p.Percent},{(p.Charging ? 1 : 0)}";
}

/// <summary>What the history tells: drain rate, forecast, last charge.</summary>
public sealed record BatteryStats(double? RatePerHour, double? RemainingHours, double? FullChargeHours,
    DateTime? LastChargeEnd, int? LastChargeTo, bool ChargingNow);

internal static class BatteryAnalysis
{
    /// <summary>A longer gap between points = the device was off or asleep; this time does not count as use.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(30);

    public static BatteryStats Analyze(IReadOnlyList<HistoryPoint> pts, BatteryReading? current)
    {
        // Drain rate = sum of drops / sum of time between adjacent points with no charging and no gaps.
        double drop = 0, hours = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            var gap = b.Time - a.Time;
            if (gap <= TimeSpan.Zero || gap > MaxGap || a.Charging || b.Charging || b.Percent > a.Percent) continue;
            drop += a.Percent - b.Percent;
            hours += gap.TotalHours;
        }
        double? rate = hours >= 0.5 && drop >= 2 ? drop / hours : null;

        bool chargingNow = current is { Online: true, Charging: true };
        int now = current is { Percent: >= 0 } ? current.Percent : pts.Count > 0 ? pts[^1].Percent : -1;
        double? remaining = rate is > 0 && now >= 0 && !chargingNow ? now / rate : null;
        double? full = rate is > 0 ? 100 / rate : null;

        // Last charge: the last charging point and the highest level in that session.
        DateTime? lastEnd = null;
        int? lastTo = null;
        for (int i = pts.Count - 1; i >= 0; i--)
        {
            if (!pts[i].Charging) continue;
            lastEnd = pts[i].Time;
            int max = pts[i].Percent;
            for (int j = i; j >= 0 && pts[j].Charging; j--) max = Math.Max(max, pts[j].Percent);
            // After the cable is unplugged, the first point often shows the final level more accurately.
            if (i + 1 < pts.Count && pts[i + 1].Time - pts[i].Time <= MaxGap) max = Math.Max(max, pts[i + 1].Percent);
            lastTo = max;
            break;
        }
        return new BatteryStats(rate, remaining, full, lastEnd, lastTo, chargingNow);
    }

    /// <summary>"≈ 40 min", "≈ 14 h", "≈ 2 days 5 h", in the current language.</summary>
    public static string Duration(double hours)
    {
        if (hours < 1) return Loc.F("approxMinutes", Math.Max(1, (int)Math.Round(hours * 60)));
        if (hours < 48) return Loc.F("approxHours", (int)Math.Round(hours));
        int days = (int)(hours / 24);
        int rest = (int)Math.Round(hours - days * 24);
        string word = Loc.Plural("day", days);
        return rest > 0 ? Loc.F("approxDaysHours", days, word, rest) : Loc.F("approxDays", days, word);
    }

    /// <summary>"today at 04:10", "yesterday at 22:30", "Dec 3 at 18:05", in the current language.</summary>
    public static string When(DateTime t)
    {
        var today = DateTime.Today;
        var c = Loc.Instance.Culture;
        string time = t.ToString("t", c);
        if (t.Date == today) return Loc.F("today", time);
        if (t.Date == today.AddDays(-1)) return Loc.F("yesterday", time);
        return Loc.F("onDate", t.ToString(Loc.T("dateShort"), c), time);
    }
}
