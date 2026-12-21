using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using Microsoft.Win32;
using BorderMix.Battery;

namespace BorderMix;

/// <summary>Error log: %LOCALAPPDATA%\BorderMix\bordermix.log, up to 512 KB.</summary>
internal static class Log
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BorderMix");
    static readonly object Gate = new();

    public static void Write(string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                var f = Path.Combine(Dir, "bordermix.log");
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024) File.Delete(f);
                File.AppendAllText(f, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

/// <summary>User settings for one device.</summary>
internal sealed class DeviceSettings
{
    /// <summary>Custom name; null = name from the device.</summary>
    public string? Name { get; set; }

    /// <summary>Notify when the charge drops to this level; 0 = do not notify.</summary>
    public int Threshold { get; set; } = 20;

    public static readonly int[] Thresholds = [0, 10, 20, 30, 40];

    /// <summary>Below this level the charge counts as low (colour and notifications).</summary>
    [JsonIgnore] public int LowAt => Threshold > 0 ? Threshold : 20;
}

internal static class DeviceNames
{
    /// <summary>"PRO 2 LIGHTSPEED" → "PRO 2": marketing words do not fit and say nothing.</summary>
    public static string Short(string n)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(n, @"\b(Logitech|LIGHTSPEED|Wireless|Gaming|Headset|Mouse)\b", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ").Trim();
        return s.Length > 0 ? s : n;
    }
}

/// <summary>State between runs: last known charge, device settings, and whether autostart was already turned on.</summary>
internal sealed class AppState
{
    public bool AutostartInitialized { get; set; }
    public bool TaskbarWidget { get; set; } = true;
    /// <summary>UI language code; null = follow Windows.</summary>
    public string? Language { get; set; }
    public string ThemeId { get; set; } = UI.Theme.DefaultId;
    public List<BatteryReading> Readings { get; set; } = new();
    public Dictionary<string, DeviceSettings> Devices { get; set; } = new();

    public DeviceSettings For(string key)
    {
        if (!Devices.TryGetValue(key, out var s)) Devices[key] = s = new DeviceSettings();
        return s;
    }

    /// <summary>The device has a new key: its name and threshold move there, unless the user already changed them under the new key.</summary>
    public void Rekey(string oldKey, string newKey)
    {
        if (oldKey == newKey || !Devices.Remove(oldKey, out var old)) return;
        if (!Devices.TryGetValue(newKey, out var now)) Devices[newKey] = old;
        else if (now.Name == null && now.Threshold == new DeviceSettings().Threshold)
        {
            // Same object: the panel may already be bound to it.
            now.Name = old.Name;
            now.Threshold = old.Threshold;
        }
    }

    /// <summary>Display name: the custom one if set, otherwise the shortened name from the device.</summary>
    public string NameFor(BatteryReading r) =>
        Devices.TryGetValue(r.Key, out var s) && !string.IsNullOrWhiteSpace(s.Name) ? s.Name! : DeviceNames.Short(r.Name);

    public int LowAt(string key) => Devices.TryGetValue(key, out var s) ? s.LowAt : 20;

    static string FilePath => Path.Combine(Log.Dir, "state.json");

    public static AppState Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppState>(File.ReadAllText(FilePath)) ?? new AppState();
        }
        catch (Exception ex) { Log.Write("state load: " + ex.Message); }
        return new AppState();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("state save: " + ex.Message); }
    }
}

/// <summary>Autostart via HKCU\...\Run: no admin rights needed, can be turned off from the menu.</summary>
internal static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "BorderMix";

    static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static readonly string InstallDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "BorderMix");

    public static bool IsInstalledCopy =>
        Environment.ProcessPath?.StartsWith(InstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string s && s.Equals(Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(Name, Command);
        else k.DeleteValue(Name, false);
    }
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand(Action<object?> run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run(parameter);
}
