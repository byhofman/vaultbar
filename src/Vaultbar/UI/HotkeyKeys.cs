using Avalonia.Input;
using Vaultbar.Platform;

namespace Vaultbar.UI;

/// <summary>Turns a key press in the bar into a hotkey, and a hotkey into the text the settings page shows.</summary>
public static class HotkeyKeys
{
    /// <returns>Null for a key that cannot be a hotkey, a modifier on its own among them.</returns>
    /// <param name="macOS">macOS registers hotkeys by key position, Windows and X11 by the key's meaning.</param>
    public static Hotkey? FromKeyPress(Key key, PhysicalKey physical, KeyModifiers modifiers, bool macOS)
    {
        var name = macOS ? Name(physical) : Name(key) ?? (physical == PhysicalKey.Backslash ? "Backslash" : null);
        return name is null
            ? null
            : new Hotkey(modifiers.HasFlag(KeyModifiers.Control), modifiers.HasFlag(KeyModifiers.Shift), modifiers.HasFlag(KeyModifiers.Alt),
                modifiers.HasFlag(KeyModifiers.Meta), name);
    }

    private static string? Name(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.F1 and <= Key.F24 => $"F{key - Key.F1 + 1}",
        Key.Space => "Space",
        Key.OemPipe or Key.OemBackslash => "Backslash",
        _ => null,
    };

    private static string? Name(PhysicalKey key) => key switch
    {
        >= PhysicalKey.A and <= PhysicalKey.Z => key.ToString(),
        >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9 => ((char)('0' + (key - PhysicalKey.Digit0))).ToString(),
        >= PhysicalKey.F1 and <= PhysicalKey.F24 => $"F{key - PhysicalKey.F1 + 1}",
        PhysicalKey.Space => "Space",
        PhysicalKey.Backslash => "Backslash",
        _ => null,
    };

    /// <summary>As macOS menus write shortcuts (⌃⌥⇧⌘K), elsewhere as Ctrl+Alt+Shift+K.</summary>
    public static string Display(Hotkey hotkey, bool macOS)
    {
        if (!macOS) return hotkey.ToString();
        var key = hotkey.Key switch
        {
            "Backslash" => "\\",
            "Space" => "Space",
            var k => k,
        };
        return (hotkey.Ctrl ? "⌃" : "") + (hotkey.Alt ? "⌥" : "") + (hotkey.Shift ? "⇧" : "") + (hotkey.Super ? "⌘" : "") + key;
    }
}
