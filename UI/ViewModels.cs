using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BorderMix.Audio;
using BorderMix.Battery;

namespace BorderMix.UI;

/// <summary>One option in a small switch (24 h / 7 days, alert level).</summary>
public sealed class ChoiceVm : Observable
{
    public required int Value { get; init; }
    public required ICommand Pick { get; init; }

    string _label = "";
    public required string Label { get => _label; set => Set(ref _label, value); }

    bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

/// <summary>A language or a colour theme on the settings page.</summary>
public sealed class OptionVm : Observable
{
    public required string Id { get; init; }
    public required ICommand Pick { get; init; }

    string _label = "";
    public required string Label { get => _label; set => Set(ref _label, value); }

    Brush? _swatch;
    public Brush? Swatch { get => _swatch; set => Set(ref _swatch, value); }

    bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

/// <summary>Statistics row: label on the left, value on the right.</summary>
public sealed record StatLine(string Label, string Value);

public sealed class BatteryVm : Observable
{
    public required string Key { get; init; }

    internal DeviceSettings Settings { get; private set; } = new();
    Action? _settingsChanged;
    BatteryReading? _last;

    public BatteryVm()
    {
        ThresholdOptions = DeviceSettings.Thresholds
            .Select(t => new ChoiceVm { Label = ThresholdLabel(t), Value = t, Pick = new RelayCommand(_ => SetThreshold(t)) })
            .ToList();
        RangeOptions =
        [
            new ChoiceVm { Label = Loc.T("range24h"), Value = 24, Pick = new RelayCommand(_ => SetRange(24)), IsSelected = true },
            new ChoiceVm { Label = Loc.T("range7d"), Value = 168, Pick = new RelayCommand(_ => SetRange(168)) },
        ];
    }

    static string ThresholdLabel(int t) => t == 0 ? Loc.T("thresholdOff") : $"{t}%";

    /// <summary>The language or theme changed: rebuild every text and colour of the row.</summary>
    internal void Refresh()
    {
        foreach (var o in ThresholdOptions) o.Label = ThresholdLabel(o.Value);
        RangeOptions[0].Label = Loc.T("range24h");
        RangeOptions[1].Label = Loc.T("range7d");
        if (_last != null) Update(_last);
    }

    internal void Attach(DeviceSettings settings, Action changed)
    {
        Settings = settings;
        _settingsChanged = changed;
        foreach (var o in ThresholdOptions) o.IsSelected = o.Value == settings.Threshold;
        Raise(nameof(EditName));
        Raise(nameof(NameEmpty));
    }

    string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }

    string _defaultName = "";
    public string DefaultName { get => _defaultName; set => Set(ref _defaultName, value); }

    string _glyph = "";
    public string Glyph { get => _glyph; set => Set(ref _glyph, value); }

    int _percent = -1;
    public int Percent { get => _percent; set => Set(ref _percent, value); }

    string _percentText = "";
    public string PercentText { get => _percentText; set => Set(ref _percentText, value); }

    string _status = "";
    public string StatusText { get => _status; set => Set(ref _status, value); }

    string? _hint;
    public string? Hint { get => _hint; set => Set(ref _hint, value); }

    string? _sub;
    public string? SubText { get => _sub; set { if (Set(ref _sub, value)) Raise(nameof(HasSubText)); } }
    public bool HasSubText => !string.IsNullOrEmpty(_sub);

    bool _charging;
    public bool Charging { get => _charging; set => Set(ref _charging, value); }

    Color _segColor = Palette.Ink;
    public Color SegmentColor { get => _segColor; set => Set(ref _segColor, value); }

    double _opacity = 1;
    public double CardOpacity { get => _opacity; set => Set(ref _opacity, value); }

    // --- Expanded view: chart, statistics, device settings ---

    bool _expanded;
    public bool IsExpanded { get => _expanded; set { if (Set(ref _expanded, value)) Raise(nameof(Chevron)); } }
    public string Chevron => _expanded ? "\uE70E" : "\uE70D";

    IReadOnlyList<HistoryPoint>? _history;
    public IReadOnlyList<HistoryPoint>? History { get => _history; set => Set(ref _history, value); }

    int _rangeHours = 24;
    public int RangeHours { get => _rangeHours; set => Set(ref _rangeHours, value); }

    IReadOnlyList<StatLine> _stats = [];
    public IReadOnlyList<StatLine> Stats { get => _stats; set => Set(ref _stats, value); }

    public IReadOnlyList<ChoiceVm> RangeOptions { get; }
    public IReadOnlyList<ChoiceVm> ThresholdOptions { get; }

    string? _edit;
    /// <summary>Text in the "Name" field. Empty = name from the device. Spaces are left alone while typing.</summary>
    public string EditName
    {
        get => _edit ?? Settings.Name ?? "";
        set
        {
            _edit = value;
            string? v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (Settings.Name != v)
            {
                Settings.Name = v;
                Name = v ?? DefaultName;
                _settingsChanged?.Invoke();
            }
            Raise(nameof(NameEmpty));
        }
    }
    public bool NameEmpty => string.IsNullOrEmpty(EditName);

    void SetRange(int hours)
    {
        RangeHours = hours;
        foreach (var o in RangeOptions) o.IsSelected = o.Value == hours;
    }

    void SetThreshold(int t)
    {
        if (Settings.Threshold == t) return;
        Settings.Threshold = t;
        foreach (var o in ThresholdOptions) o.IsSelected = o.Value == t;
        if (_last != null) Update(_last);
        _settingsChanged?.Invoke();
    }

    public void Update(BatteryReading r)
    {
        _last = r;
        DefaultName = DeviceNames.Short(r.Name);
        Name = Settings.Name ?? DefaultName;
        Glyph = r.Kind switch { DeviceKind.Headset => "\uE7F6", DeviceKind.Keyboard => "\uE765", _ => "\uE962" };
        Percent = r.Percent;
        PercentText = r.Percent >= 0 ? $"{r.Percent}%" : "—";
        Charging = r.Online && r.Charging;
        SegmentColor = Palette.ForLevel(r.Percent, r.Charging, r.Online, Settings.LowAt);
        StatusText = Loc.T(r.Hint != null ? "statusReplug" : !r.Online ? "statusNoResponse" : r.Charging ? "statusCharging" : "statusOnBattery");
        SubText = !r.Online && r.Percent >= 0 ? Loc.F("dataAt", r.Time.ToString("t", Loc.Instance.Culture)) : null;
        Hint = r.Hint == null ? null : Loc.T(r.Hint);
        CardOpacity = r.Online ? 1 : 0.55;
    }

    /// <summary>The chart and the numbers under it. The forecast appears after at least half an hour of discharge.</summary>
    internal void ShowDetails(IReadOnlyList<HistoryPoint> pts, BatteryReading? current)
    {
        History = pts.ToArray();
        var s = BatteryAnalysis.Analyze(pts, current);
        string wait = Loc.T("statCollecting");
        var lines = new List<StatLine>
        {
            new(Loc.T("statLeft"), s.ChargingNow ? Loc.T("statOnCharger") : s.RemainingHours is { } rem ? BatteryAnalysis.Duration(rem) : wait),
            new(Loc.T("statFull"), s.FullChargeHours is { } full ? BatteryAnalysis.Duration(full) : wait),
            new(Loc.T("statLastCharge"), s.ChargingNow ? Loc.T("statNow") : s.LastChargeEnd is { } t ? BatteryAnalysis.When(t) : Loc.T("statNotSeen")),
        };
        if (!s.ChargingNow && s.LastChargeTo is { } to) lines.Add(new(Loc.T("statChargedTo"), $"{to}%"));
        Stats = lines;
    }
}
public sealed class OutputVm : Observable
{
    public required string Id { get; init; }

    string _title = "", _name = "", _glyph = "";
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Glyph { get => _glyph; set => Set(ref _glyph, value); }

    bool _isDefault;
    public bool IsDefault { get => _isDefault; set => Set(ref _isDefault, value); }

    public void Update(OutputInfo o)
    {
        Title = o.Title;
        Name = o.Name;
        Glyph = o.Kind switch { OutputKind.Headphones => "", OutputKind.Monitor => "", _ => "" };
        IsDefault = o.IsDefault;
    }
}

public sealed class AppVm : Observable
{
    public required string Key { get; init; }
    internal Action<AppVm>? UserChangedVolume;
    internal DateTime UserAt;

    string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { if (Set(ref _icon, value)) Raise(nameof(HasIcon)); } }
    public bool HasIcon => _icon != null;

    bool _isSystem;
    public bool IsSystem { get => _isSystem; set => Set(ref _isSystem, value); }

    double _volume;
    public double Volume
    {
        get => _volume;
        set
        {
            if (!Set(ref _volume, value)) return;
            UserAt = DateTime.Now;
            Raise(nameof(PercentText));
            UserChangedVolume?.Invoke(this);
        }
    }

    bool _muted;
    public bool Muted { get => _muted; set => Set(ref _muted, value); }

    double _peak;
    public double Peak { get => _peak; set => Set(ref _peak, value); }

    public string PercentText => $"{Math.Round(_volume * 100)}";

    /// <summary>Value from the system: no write-back to Windows.</summary>
    internal void FromSystem(float volume, bool muted)
    {
        if ((DateTime.Now - UserAt).TotalMilliseconds > 600 && Math.Abs(_volume - volume) > 0.001)
        {
            _volume = volume;
            Raise(nameof(Volume));
            Raise(nameof(PercentText));
        }
        Muted = muted;
    }
}

/// <summary>Everything the panel shows. Lives on the UI thread.</summary>
internal sealed class FlyoutVm : Observable
{
    readonly AudioService _audio;
    readonly HistoryStore? _history;
    readonly AppState? _state;
    readonly Dictionary<string, BatteryReading> _readings = new();
    DateTime _masterUserAt;

    public ObservableCollection<BatteryVm> Batteries { get; } = new();
    public ObservableCollection<OutputVm> Outputs { get; } = new();
    public ObservableCollection<AppVm> Apps { get; } = new();

    public ICommand SelectOutput { get; }
    public ICommand ToggleAppMute { get; }
    public ICommand ToggleMasterMute { get; }
    public ICommand ToggleExpand { get; }
    public ICommand ToggleSettings { get; }
    public ICommand OpenSoundSettings { get; }

    /// <summary>A setting changed (device name or alert level, language, theme, widget): save and redraw the tray and widget.</summary>
    public event Action? SettingsChanged;
    public event Action? SoundSettingsRequested;

    public IReadOnlyList<OptionVm> Themes { get; }
    public IReadOnlyList<OptionVm> Languages { get; }

    public FlyoutVm(AudioService audio, HistoryStore? history = null, AppState? state = null)
    {
        _audio = audio;
        _history = history;
        _state = state;

        Themes = Theme.All
            .Select(t => new OptionVm { Id = t.Id, Label = Loc.T(t.NameKey), Pick = new RelayCommand(_ => PickTheme(t.Id)) })
            .ToList();
        var langs = new List<OptionVm> { new() { Id = "", Label = Loc.T("menuLanguageAuto"), Pick = new RelayCommand(_ => PickLanguage(null)) } };
        langs.AddRange(Loc.Languages.Select(l => new OptionVm { Id = l.Code, Label = l.Name, Pick = new RelayCommand(_ => PickLanguage(l.Code)) }));
        Languages = langs;
        SyncThemes();
        SyncLanguages();
        Theme.Changed += OnThemeChanged;
        Loc.Instance.Changed += OnLanguageChanged;

        ToggleSettings = new RelayCommand(_ => ShowSettings = !ShowSettings);
        OpenSoundSettings = new RelayCommand(_ => SoundSettingsRequested?.Invoke());
        ToggleExpand = new RelayCommand(p =>
        {
            if (p is not BatteryVm b) return;
            bool open = !b.IsExpanded;
            foreach (var x in Batteries) x.IsExpanded = false;
            b.IsExpanded = open;
            if (open) RefreshDetails(b);
        });
        SelectOutput = new RelayCommand(p =>
        {
            if (p is OutputVm o && !o.IsDefault && _audio.SetDefault(o.Id)) RefreshAudio();
        });
        ToggleAppMute = new RelayCommand(p =>
        {
            if (p is not AppVm a) return;
            _audio.SetGroupMute(a.Key, !a.Muted);
            a.Muted = !a.Muted;
        });
        ToggleMasterMute = new RelayCommand(_ =>
        {
            _audio.MasterMuted = !MasterMuted;
            MasterMuted = !MasterMuted;
        });
    }

    // --- Settings page ---

    bool _showSettings;
    public bool ShowSettings
    {
        get => _showSettings;
        set
        {
            if (!Set(ref _showSettings, value)) return;
            Raise(nameof(ShowMain));
            Raise(nameof(HeaderTitle));
            if (!value) return;
            // Could have changed outside: from the tray menu, or the Windows accent colour.
            Raise(nameof(AutostartOn));
            Raise(nameof(WidgetOn));
            SyncThemes();
        }
    }

    public bool ShowMain => !_showSettings;
    public string HeaderTitle => _showSettings ? Loc.T("settings") : "BorderMix";
    public string ThemeName => Loc.T(Theme.Current.NameKey);
    public string VersionText => Loc.F("version", AppVersion);
    internal static string AppVersion => typeof(FlyoutVm).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public bool AutostartOn
    {
        get { try { return Autostart.IsEnabled; } catch { return false; } }
        set
        {
            try { Autostart.Set(value); } catch (Exception ex) { Log.Write("autostart: " + ex.Message); }
            Raise();
        }
    }

    public bool WidgetOn
    {
        get => _state?.TaskbarWidget ?? false;
        set
        {
            if (_state == null || _state.TaskbarWidget == value) return;
            _state.TaskbarWidget = value;
            Raise();
            SettingsChanged?.Invoke();
        }
    }

    void PickTheme(string id)
    {
        if (_state != null) _state.ThemeId = id;
        Theme.Set(id);
        SyncThemes();
        SettingsChanged?.Invoke();
    }

    void PickLanguage(string? code)
    {
        if (_state != null) _state.Language = code;
        Loc.Instance.Set(code);
        SyncLanguages();
        SettingsChanged?.Invoke();
    }

    void SyncThemes()
    {
        foreach (var o in Themes)
        {
            var t = Theme.Resolve(o.Id);
            o.IsSelected = o.Id == Theme.Current.Id;
            o.Label = Loc.T(t.NameKey);
            if (o.Swatch is not SolidColorBrush b || b.Color != t.Accent) o.Swatch = Palette.Frozen(t.Accent);
        }
        Raise(nameof(ThemeName));
    }

    void SyncLanguages()
    {
        string cur = _state?.Language ?? "";
        foreach (var o in Languages) o.IsSelected = o.Id == cur;
        Languages[0].Label = Loc.T("menuLanguageAuto");
    }

    void OnThemeChanged()
    {
        SyncThemes();
        foreach (var b in Batteries) b.Refresh();
    }

    void OnLanguageChanged()
    {
        SyncThemes();
        SyncLanguages();
        Raise(nameof(HeaderTitle));
        Raise(nameof(VersionText));
        foreach (var b in Batteries)
        {
            b.Refresh();
            if (b.IsExpanded) RefreshDetails(b);
        }
        // Names like "System sounds" and output titles come from the audio service in the current language.
        Apps.Clear();
        RefreshAudio();
    }

    bool _hasBatteries;
    public bool HasBatteries { get => _hasBatteries; set => Set(ref _hasBatteries, value); }

    bool _noApps;
    public bool NoApps { get => _noApps; set => Set(ref _noApps, value); }

    double _masterVolume;
    public double MasterVolume
    {
        get => _masterVolume;
        set
        {
            if (!Set(ref _masterVolume, value)) return;
            _masterUserAt = DateTime.Now;
            _audio.MasterVolume = (float)value;
            RaiseMaster();
        }
    }

    bool _masterMuted;
    public bool MasterMuted { get => _masterMuted; set { if (Set(ref _masterMuted, value)) RaiseMaster(); } }

    double _masterPeak;
    public double MasterPeak { get => _masterPeak; set => Set(ref _masterPeak, value); }

    public string MasterPercent => $"{Math.Round(_masterVolume * 100)}";

    public string MasterGlyph => _masterMuted || _masterVolume <= 0.001 ? ""
        : _masterVolume < 0.34 ? "" : _masterVolume < 0.67 ? "" : "";

    void RaiseMaster()
    {
        Raise(nameof(MasterPercent));
        Raise(nameof(MasterGlyph));
    }

    public void UpdateBatteries(IReadOnlyList<BatteryReading> readings)
    {
        foreach (var r in readings) _readings[r.Key] = r;
        Sync(Batteries, readings, r => r.Key, b => b.Key,
            r =>
            {
                var vm = new BatteryVm { Key = r.Key };
                vm.Attach(_state?.For(r.Key) ?? new DeviceSettings(), () => SettingsChanged?.Invoke());
                return vm;
            },
            (vm, r) => vm.Update(r));
        HasBatteries = Batteries.Count > 0;
        foreach (var b in Batteries) if (b.IsExpanded) RefreshDetails(b);
    }

    /// <summary>Collapses everything and leaves the settings page: the panel always opens compact.</summary>
    public void CollapseAll()
    {
        foreach (var b in Batteries) b.IsExpanded = false;
        ShowSettings = false;
    }

    void RefreshDetails(BatteryVm b)
    {
        if (_history == null) return;
        _readings.TryGetValue(b.Key, out var r);
        b.ShowDetails(_history.Get(b.Key), r);
    }

    /// <summary>
    /// Output tiles: one or two side by side; three or more in two columns, so each tile keeps room for its name.
    /// </summary>
    public int OutputColumns => Math.Clamp(Outputs.Count, 1, 2);

    internal void SetOutputs(IReadOnlyList<OutputInfo> outs)
    {
        int before = Outputs.Count;
        Sync(Outputs, outs, o => o.Id, v => v.Id, o => new OutputVm { Id = o.Id }, (vm, o) => vm.Update(o));
        if (Outputs.Count != before) Raise(nameof(OutputColumns));
    }

    /// <summary>Full refresh: devices, master volume, app list.</summary>
    public void RefreshAudio()
    {
        try
        {
            _audio.EnsureBound();
            SetOutputs(_audio.GetOutputs());

            if ((DateTime.Now - _masterUserAt).TotalMilliseconds > 600)
            {
                float v = _audio.MasterVolume;
                if (Math.Abs(v - _masterVolume) > 0.001) { _masterVolume = v; Raise(nameof(MasterVolume)); RaiseMaster(); }
            }
            MasterMuted = _audio.MasterMuted;

            var groups = _audio.RefreshSessions();
            Sync(Apps, groups, g => g.Key, a => a.Key,
                g =>
                {
                    var vm = new AppVm { Key = g.Key, Name = g.Name, IsSystem = g.IsSystem, Icon = _audio.IconFor(g) };
                    vm.FromSystem(g.Volume, g.Muted);
                    vm.UserChangedVolume = a => _audio.SetGroupVolume(a.Key, (float)a.Volume);
                    return vm;
                },
                (vm, g) => vm.FromSystem(g.Volume, g.Muted));
            NoApps = Apps.Count == 0;
        }
        catch (Exception ex) { Log.Write("RefreshAudio: " + ex); }
    }

    /// <summary>Signal levels, ~30 times per second, while the panel is open.</summary>
    public void RefreshPeaks()
    {
        MasterPeak = Smooth(MasterPeak, _audio.MasterPeak);
        foreach (var a in Apps) a.Peak = Smooth(a.Peak, _audio.GroupPeak(a.Key));
    }

    static double Smooth(double shown, double now) => now >= shown ? now : Math.Max(now, shown * 0.82);

    /// <summary>Updates the collection in place, so the rows do not flicker.</summary>
    static void Sync<TVm, TSrc>(ObservableCollection<TVm> target, IReadOnlyList<TSrc> src,
        Func<TSrc, string> srcKey, Func<TVm, string> vmKey, Func<TSrc, TVm> create, Action<TVm, TSrc> update)
    {
        var keys = src.Select(srcKey).ToHashSet();
        for (int i = target.Count - 1; i >= 0; i--)
            if (!keys.Contains(vmKey(target[i]))) target.RemoveAt(i);
        for (int i = 0; i < src.Count; i++)
        {
            string k = srcKey(src[i]);
            int at = -1;
            for (int j = 0; j < target.Count; j++) if (vmKey(target[j]) == k) { at = j; break; }
            TVm vm;
            if (at < 0) { vm = create(src[i]); target.Insert(Math.Min(i, target.Count), vm); }
            else
            {
                vm = target[at];
                if (at != i && i < target.Count) target.Move(at, i);
            }
            update(vm, src[i]);
        }
    }
}
