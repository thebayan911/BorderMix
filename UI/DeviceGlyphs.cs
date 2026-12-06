using BorderMix.Battery;

namespace BorderMix.UI;

/// <summary>Segoe Fluent Icons glyph for each kind of device: the panel, the widget and the tooltip use the same ones.</summary>
internal static class DeviceGlyphs
{
    public static string For(DeviceKind kind) => kind switch
    {
        DeviceKind.Headset => "",
        DeviceKind.Keyboard => "",
        DeviceKind.Gamepad => "",
        DeviceKind.Other => "", // a full battery
        _ => "",                // mouse
    };
}
