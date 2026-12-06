using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace BorderMix;

/// <summary>
/// UI strings. Each language is one JSON file in Lang/ (embedded into the exe); English is the fallback
/// for any missing key. To add a language: copy Lang/en.json, translate the values, add the code to <see cref="Languages"/>.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    /// <summary>Language code and its own name, as shown in the tray menu.</summary>
    public static readonly (string Code, string Name)[] Languages =
    [
        ("en", "English"),
        ("uk", "Українська"),
        ("de", "Deutsch"),
        ("pl", "Polski"),
        ("es", "Español"),
        ("fr", "Français"),
        ("pt", "Português (BR)"),
        ("it", "Italiano"),
        ("tr", "Türkçe"),
        ("ja", "日本語"),
        ("zh", "简体中文"),
    ];

    Dictionary<string, string> _strings = new();
    readonly Dictionary<string, string> _fallback;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed, for code that builds strings itself.</summary>
    public event Action? Changed;

    public string Code { get; private set; } = "en";
    public CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    Loc()
    {
        _fallback = Load("en");
        _strings = _fallback;
    }

    public string this[string key] =>
        _strings.TryGetValue(key, out var s) || _fallback.TryGetValue(key, out s) ? s : key;

    public static string T(string key) => Instance[key];

    public static string F(string key, params object[] args) => string.Format(Instance.Culture, Instance[key], args);

    /// <summary>Word for a count, e.g. Plural("day", 5) → "днів" in Ukrainian. Keys: day_one, day_few, day_many, day_other.</summary>
    public static string Plural(string key, int n)
    {
        string cat = Category(Instance.Code, n);
        var l = Instance;
        foreach (var c in new[] { cat, "other", "many" })
            if (l._strings.TryGetValue($"{key}_{c}", out var s)) return s;
        return l[$"{key}_other"];
    }

    /// <summary>CLDR plural rules for whole numbers, enough for the supported languages.</summary>
    internal static string Category(string code, int n)
    {
        int m10 = n % 10, m100 = n % 100;
        return code switch
        {
            "uk" => m10 == 1 && m100 != 11 ? "one"
                : m10 is >= 2 and <= 4 && m100 is < 12 or > 14 ? "few" : "many",
            "pl" => n == 1 ? "one"
                : m10 is >= 2 and <= 4 && m100 is < 12 or > 14 ? "few" : "many",
            "fr" or "pt" => n is 0 or 1 ? "one" : "other",
            "ja" or "zh" or "tr" => "other",
            _ => n == 1 ? "one" : "other",
        };
    }

    /// <summary>Switches the language; null = follow Windows.</summary>
    public void Set(string? code)
    {
        code = Normalize(code) ?? Normalize(CultureInfo.CurrentUICulture.Name) ?? "en";
        Code = code;
        Culture = CultureInfo.GetCultureInfo(code switch { "en" => "en-US", "pt" => "pt-BR", "zh" => "zh-CN", _ => code });
        _strings = code == "en" ? _fallback : Load(code);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        Changed?.Invoke();
    }

    /// <summary>"pt-BR" → "pt", "uk-UA" → "uk"; null if the language is not supported.</summary>
    static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string two = code.Split('-')[0].ToLowerInvariant();
        return Languages.Any(l => l.Code == two) ? two : null;
    }

    static Dictionary<string, string> Load(string code)
    {
        try
        {
            using var s = typeof(Loc).Assembly.GetManifestResourceStream($"Lang.{code}.json");
            if (s != null) return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
        }
        catch (Exception ex) { Log.Write($"lang {code}: {ex.Message}"); }
        return new();
    }

    /// <summary>All keys of a language file, for the self-test.</summary>
    internal static IReadOnlyCollection<string> KeysOf(string code) => Load(code).Keys;
}

/// <summary>XAML: Text="{l:Tr sectionBattery}". Follows language changes without a restart.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider sp) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(sp);
}
