using System.Windows.Media;
using Microsoft.Win32;

namespace BorderMix.UI;

/// <summary>
/// A colour theme. Accent: sliders, selection, switches. Charge: anything charging, in every place.
/// Low: a battery at or below its alert level. The three are picked to sit well together on the graphite background.
/// </summary>
public sealed record ThemeDef(string Id, string NameKey, Color Accent, Color Charge, Color Low);

/// <summary>The current theme. Every colour that means something comes from here, so the panel, tray icon and widget agree.</summary>
internal static class Theme
{
    public const string DefaultId = "ember";
    public const string SystemId = "system";

    public static readonly ThemeDef[] All =
    [
        new(SystemId, "themeSystem", Rgb(0x60, 0xCD, 0xFF), Rgb(0x7F, 0xD6, 0x8E), Rgb(0xFF, 0x6A, 0x4D)),
        new("ember", "themeEmber", Rgb(0xFF, 0x7A, 0x2E), Rgb(0x8F, 0xD9, 0x9B), Rgb(0xFF, 0x4F, 0x5E)),
        new("ocean", "themeOcean", Rgb(0x4D, 0xA3, 0xFF), Rgb(0x4F, 0xD1, 0xB5), Rgb(0xFF, 0x8A, 0x50)),
        new("mint", "themeMint", Rgb(0x3E, 0xD5, 0x98), Rgb(0xB4, 0xE6, 0x5A), Rgb(0xFF, 0x73, 0x69)),
        new("violet", "themeViolet", Rgb(0xA4, 0x8B, 0xFF), Rgb(0x6F, 0xE3, 0xB5), Rgb(0xFF, 0x7A, 0x93)),
        new("sakura", "themeSakura", Rgb(0xFF, 0x6F, 0xA0), Rgb(0x8E, 0xDD, 0xA8), Rgb(0xFF, 0xB3, 0x47)),
        new("amber", "themeAmber", Rgb(0xFF, 0xB9, 0x38), Rgb(0x8E, 0xD3, 0x8A), Rgb(0xFF, 0x5D, 0x4D)),
        new("graphite", "themeGraphite", Rgb(0xE4, 0xE4, 0xE8), Rgb(0x8F, 0xD9, 0x9B), Rgb(0xFF, 0x7A, 0x2E)),
    ];

    public static ThemeDef Current { get; private set; } = Resolve(DefaultId);

    /// <summary>Raised after the theme changed, on the thread that changed it.</summary>
    public static event Action? Changed;

    /// <summary>Switches the theme; an unknown id falls back to the default. "system" re-reads the Windows accent.</summary>
    public static void Set(string? id)
    {
        var t = Resolve(id);
        if (t == Current) return;
        Current = t;
        Changed?.Invoke();
    }

    /// <summary>The theme as it will look: for "system" the accent is the one Windows uses right now.</summary>
    public static ThemeDef Resolve(string? id)
    {
        var t = All.FirstOrDefault(x => x.Id == id) ?? All.First(x => x.Id == DefaultId);
        return t.Id == SystemId && WindowsAccent() is { } a ? t with { Accent = a } : t;
    }

    /// <summary>
    /// The Windows accent colour in the lighter shade Windows itself uses on dark backgrounds.
    /// AccentPalette holds 8 shades as RGBA, lightest first; index 1 is "Light 2".
    /// </summary>
    internal static Color? WindowsAccent()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (k?.GetValue("AccentPalette") is byte[] p && p.Length >= 32) return Color.FromRgb(p[4], p[5], p[6]);
        }
        catch { }
        return null;
    }

    static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
