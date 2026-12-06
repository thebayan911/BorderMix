using BorderMix.Hid;

namespace BorderMix.Battery;

/// <summary>
/// Polls devices on a background thread and keeps the last known charge.
/// A device that stops responding (mouse asleep, headset off) keeps its old percentage with Online = false.
/// </summary>
internal sealed class BatteryService
{
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<string, BatteryReading> _known = new();

    public BatteryService(IEnumerable<BatteryReading> saved)
    {
        foreach (var r in saved) _known[r.Key] = r with { Online = false };
    }

    public DateTime LastPoll { get; private set; } = DateTime.MinValue;

    public event Action? Updated;

    public IReadOnlyList<BatteryReading> Current =>
        _known.Values.OrderBy(r => r.Kind == DeviceKind.Headset ? 0 : 1).ThenBy(r => r.Name).ToList();

    /// <summary>Call from the UI thread: the Updated event arrives there too. false = another poll is already running, this one is skipped.</summary>
    public async Task<bool> PollAsync()
    {
        if (!await _gate.WaitAsync(0)) return false;
        try
        {
            var found = await Task.Run(() =>
            {
                var list = new List<BatteryReading>();
                var all = HidNative.Enumerate(0x046D);
                try { list.AddRange(LogitechHidpp.Poll(all)); }
                catch (Exception ex) { Log.Write("HID++: " + ex.Message); }
                try { list.AddRange(LogitechCenturion.Poll(all)); }
                catch (Exception ex) { Log.Write("Centurion: " + ex.Message); }
                return list;
            });
            Merge(found);
            LastPoll = DateTime.Now;
        }
        finally { _gate.Release(); }
        Updated?.Invoke();
        return true;
    }

    void Merge(List<BatteryReading> found)
    {
        var seen = new HashSet<string>();
        foreach (var r in found)
        {
            seen.Add(r.Key);
            if (r.Online && r.Percent >= 0) _known[r.Key] = r;
            else if (_known.TryGetValue(r.Key, out var old)) _known[r.Key] = old with { Online = false, Hint = r.Hint };
            else _known[r.Key] = r;
        }
        foreach (var key in _known.Keys.Except(seen).ToList())
        {
            var old = _known[key];
            if (DateTime.Now - old.Time > TimeSpan.FromHours(12)) _known.Remove(key);
            else _known[key] = old with { Online = false, Hint = null };
        }
    }
}
