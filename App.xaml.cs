using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using BorderMix.Audio;
using BorderMix.Battery;
using BorderMix.UI;

namespace BorderMix;

public partial class App : Application
{
    Mutex? _mutex;
    EventWaitHandle? _showEvent;
    AppState _state = new();
    BatteryService? _battery;
    FlyoutVm? _vm;
    FlyoutWindow? _flyout;
    TrayIcon? _tray;
    TaskbarWidget? _widget;
    SystemWatcher? _watcher;
    HistoryStore _history = new();
    DispatcherTimer? _pollTimer, _pollSoon;
    readonly Dictionary<string, int> _alerted = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Test runs (--shot, --menu, --icons) can pick a language and a theme: --lang de --theme ocean.
        string? Arg(string name)
        {
            int i = Array.IndexOf(e.Args, name);
            return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        }
        if (Arg("--lang") is { } testLang) Loc.Instance.Set(testLang);
        if (Arg("--theme") is { } testTheme) Theme.Set(testTheme);

        int probe = Array.IndexOf(e.Args, "--probe");
        if (probe >= 0)
        {
            Probe.Run(probe + 1 < e.Args.Length ? e.Args[probe + 1] : "probe.txt");
            Shutdown();
            return;
        }
        int self = Array.IndexOf(e.Args, "--selftest");
        if (self >= 0 && self + 1 < e.Args.Length)
        {
            Probe.SelfTest(e.Args[self + 1]);
            Shutdown();
            return;
        }
        int shot = Array.IndexOf(e.Args, "--shot");
        if (shot >= 0 && shot + 1 < e.Args.Length)
        {
            Probe.Shot(e.Args[shot + 1]);
            Shutdown();
            return;
        }
        int menuArg = Array.IndexOf(e.Args, "--menu");
        if (menuArg >= 0 && menuArg + 1 < e.Args.Length)
        {
            Probe.Menu(e.Args[menuArg + 1]);
            Shutdown();
            return;
        }
        int icons = Array.IndexOf(e.Args, "--icons");
        if (icons >= 0 && icons + 1 < e.Args.Length)
        {
            Probe.Icons(e.Args[icons + 1]);
            Shutdown();
            return;
        }

        // Single instance: a second launch just opens the panel in the running one.
        _mutex = new Mutex(true, @"Local\BorderMix.SingleInstance", out bool first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(@"Local\BorderMix.Show").Set(); } catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BorderMix.Show");
        new Thread(() =>
        {
            while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(() => _flyout?.ShowFlyout());
        }) { IsBackground = true, Name = "show-signal" }.Start();

        DispatcherUnhandledException += (_, ex) => { Log.Write("UI: " + ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Write("fatal: " + ex.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Write("task: " + ex.Exception); ex.SetObserved(); };

        _state = AppState.Load();
        Loc.Instance.Set(_state.Language);
        Theme.Set(_state.ThemeId);
        // Turn on autostart automatically only for the installed copy, not for a test build.
        if (!_state.AutostartInitialized && Autostart.IsInstalledCopy)
        {
            try { Autostart.Set(true); } catch (Exception ex) { Log.Write("autostart: " + ex.Message); }
            _state.AutostartInitialized = true;
            _state.Save();
        }

        try
        {
            var audio = new AudioService();
            _battery = new BatteryService(_state.Readings);
            _vm = new FlyoutVm(audio, _history, _state);
            _flyout = new FlyoutWindow(_vm);
            _tray = new TrayIcon { WidgetOn = _state.TaskbarWidget };
        }
        catch (Exception ex)
        {
            // Without the panel or the tray icon the app is useless: do not hang around as an invisible process.
            Log.Write("startup: " + ex);
            Shutdown(1);
            return;
        }

        _tray.Clicked += () => _flyout.Toggle();
        _tray.OpenRequested += () => _flyout.ShowFlyout();
        _tray.RefreshRequested += () => _ = _battery.PollAsync();
        _tray.SettingsRequested += () =>
        {
            _flyout.ShowFlyout();
            _vm.ShowSettings = true;
        };
        _tray.SoundSettingsRequested += OpenSoundSettings;
        _tray.ExitRequested += Shutdown;
        _tray.WidgetToggled += on =>
        {
            _state.TaskbarWidget = on;
            _state.Save();
            ShowCharge(_battery.Current);
        };
        _vm.SettingsChanged += () =>
        {
            _state.Save();
            _tray.WidgetOn = _state.TaskbarWidget;
            ShowCharge(_battery.Current);
        };
        // "Windows accent" theme follows the accent colour when the user changes it in Windows.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_state.ThemeId != Theme.SystemId) return;
            Theme.Set(Theme.SystemId);
            ShowCharge(_battery.Current);
        });
        _flyout.RefreshRequested += () => _ = _battery.PollAsync();
        _flyout.Opened += () => { if ((DateTime.Now - _battery.LastPoll).TotalSeconds > 20) _ = _battery.PollAsync(); };
        // Taskbar widget. Not critical: if it fails, run without it.
        try
        {
            _widget = new TaskbarWidget();
            _widget.Clicked += () => _flyout.Toggle();
        }
        catch (Exception ex) { Log.Write("widget: " + ex); _widget = null; }

        // Extra poll: after a dongle is plugged in and after sleep.
        _pollSoon = new DispatcherTimer();
        _pollSoon.Tick += async (_, _) =>
        {
            _pollSoon.Stop();
            bool done = await _battery.PollAsync();
            if (done) Log.Write($"extra poll done: online {_battery.Current.Count(r => r.Online)}");
            else
            {
                // Another poll is running and may have missed the change: try again a bit later.
                _pollSoon.Interval = TimeSpan.FromSeconds(2);
                _pollSoon.Start();
            }
        };
        try
        {
            _watcher = new SystemWatcher();
            _watcher.DevicesChanged += () => Dispatcher.BeginInvoke(() => PollSoon(TimeSpan.FromSeconds(2.5), "USB change"));
            _watcher.Resumed += () => Dispatcher.BeginInvoke(() => PollSoon(TimeSpan.FromSeconds(7), "resume from sleep"));
        }
        catch (Exception ex) { Log.Write("watcher: " + ex); }

        _battery.Updated += OnBatteryUpdated;
        OnBatteryUpdated();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _pollTimer.Tick += (_, _) => _ = _battery.PollAsync();
        _pollTimer.Start();
        _ = _battery.PollAsync();

        if (Array.IndexOf(e.Args, "--tray") < 0) _flyout.ShowFlyout();
    }

    /// <summary>Several events in a row (USB sends them in a burst) give one poll.</summary>
    void PollSoon(TimeSpan delay, string why)
    {
        if (_pollSoon == null) return;
        // Log a burst of events from one plug-in only once.
        if (!_pollSoon.IsEnabled) Log.Write($"extra poll: {why}");
        _pollSoon.Stop();
        _pollSoon.Interval = delay;
        _pollSoon.Start();
    }

    void OnBatteryUpdated()
    {
        if (_battery == null) return;
        var list = _battery.Current;
        foreach (var r in list)
        {
            if (r.OldKey is { } old)
            {
                _state.Rekey(old, r.Key);
                _history.Rekey(old, r.Key);
                if (_alerted.Remove(old, out int level)) _alerted.TryAdd(r.Key, level);
            }
            _history.Record(r);
        }
        _vm?.UpdateBatteries(list);
        ShowCharge(list);
        _state.Readings = list.ToList();
        _state.Save();
        CheckLow(list);
    }

    /// <summary>The tray icon and the widget show the names the user set.</summary>
    void ShowCharge(IReadOnlyList<BatteryReading> list)
    {
        var named = list.Select(r => r with { Name = _state.NameFor(r) }).ToList();
        _tray?.Update(named, _state.LowAt);
        _widget?.Update(named, _state.LowAt, _state.TaskbarWidget);
    }

    /// <summary>
    /// Notify at the device threshold and again at 10%, once each, until the device is charged.
    /// Threshold "Off" = no notifications.
    /// </summary>
    void CheckLow(IReadOnlyList<BatteryReading> list)
    {
        foreach (var r in list.Where(r => r.Online && r.Percent >= 0))
        {
            int t = _state.Devices.TryGetValue(r.Key, out var s) ? s.Threshold : 20;
            if (t <= 0 || r.Charging || r.Percent > t + 5) { _alerted.Remove(r.Key); continue; }
            int level = r.Percent <= Math.Min(10, t) ? Math.Min(10, t) : r.Percent <= t ? t : 0;
            if (level == 0) continue;
            if (_alerted.TryGetValue(r.Key, out int done) && done <= level) continue;
            _alerted[r.Key] = level;
            bool urgent = r.Percent <= 10;
            _tray?.Notify($"{_state.NameFor(r)}: {r.Percent}%", Loc.T(urgent ? "notifyUrgent" : "notifyLow"));
        }
    }

    static void OpenSoundSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("settings: " + ex.Message); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _watcher?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
