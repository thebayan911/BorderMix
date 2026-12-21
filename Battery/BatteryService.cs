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

    /// <summary>Every battery source, in order. A device's own protocol comes before Windows' Bluetooth level.</summary>
    internal static readonly (string Name, Func<List<HidCollection>, Action<string>?, List<BatteryReading>> Poll)[] Sources =
    [
        ("Logitech HID++", LogitechHidpp.Poll),
        ("Logitech G735 (Centurion)", LogitechCenturion.Poll),
        ("Razer", Razer.Poll),
        ("SteelSeries", SteelSeries.Poll),
        ("HyperX, Corsair, FIFINE headsets", OtherHeadsets.Poll),
        ("Pulsar, Kysona, VXE", PulsarMice.Poll),
        ("Sony DualShock 4, DualSense", SonyPads.Poll),
        ("Bluetooth (Windows)", (_, log) => BluetoothBattery.Poll(log)),
        ("Xbox controllers (XInput)", (_, log) => XInputBattery.Poll(log)),
    ];

    /// <summary>
    /// One device can come twice: through its own protocol and through the level Windows keeps for Bluetooth devices.
    /// The Bluetooth copy is dropped when another source has a device with the same name; XInput's rough steps
    /// are dropped when a Bluetooth Xbox controller already gives a percentage.
    /// </summary>
    internal static List<BatteryReading> Dedupe(List<BatteryReading> list)
    {
        static string Norm(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        static bool IsBt(BatteryReading r) => r.Key.StartsWith("bt:", StringComparison.Ordinal);
        var own = list.Where(r => !IsBt(r)).Select(r => Norm(r.Name)).ToHashSet();
        var result = list.Where(r => !IsBt(r) || !own.Contains(Norm(r.Name))).ToList();
        if (result.Any(r => IsBt(r) && r.Online && r.Kind == DeviceKind.Gamepad && r.Name.Contains("Xbox", StringComparison.OrdinalIgnoreCase)))
            result.RemoveAll(r => r.Key.StartsWith("xinput:", StringComparison.Ordinal));
        return result;
    }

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
                var all = HidNative.Enumerate();
                foreach (var (name, poll) in Sources)
                {
                    try { list.AddRange(poll(all, null)); }
                    catch (Exception ex) { Log.Write($"{name}: {ex.Message}"); }
                }
                return Dedupe(list);
            });
            Merge(found);
            LastPoll = DateTime.Now;
        }
        finally { _gate.Release(); }
        Updated?.Invoke();
        return true;
    }

    internal void Merge(List<BatteryReading> found)
    {
        var seen = new HashSet<string>();
        foreach (var r in found)
        {
            seen.Add(r.Key);
            if (r.OldKey != null) DropOldCopies(r, found);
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

    /// <summary>
    /// Before 1.1.1 one Logitech mouse had two entries: "logi:pid:slot" for the receiver and another for the cable.
    /// Once the mouse is known by its unit id, both saved entries go away.
    /// </summary>
    void DropOldCopies(BatteryReading r, List<BatteryReading> found)
    {
        foreach (var old in _known.Values.Where(k => k.Key == r.OldKey
                     || k.Name == r.Name && k.Key.StartsWith("logi:", StringComparison.Ordinal)
                        && !k.Key.StartsWith("logi:u:", StringComparison.Ordinal)).ToList())
            if (found.All(x => x.Key != old.Key)) _known.Remove(old.Key);
    }
}
