using System.Globalization;
using System.Text.RegularExpressions;
using Vaultbar.Platform;

namespace Vaultbar;

/// <summary>The checks a value from the settings page passes before it is saved. Each returns why not, or null.</summary>
public static partial class SettingRules
{
    public const int MaxLockAfterMinutes = 24 * 60;
    public const int MaxClipboardClearSeconds = 600;
    public const int MaxKeepSearchSeconds = 600;
    public const int MinQuickUnlockMaxAgeDays = 1;
    public const int MaxQuickUnlockMaxAgeDays = 365;

    public const string VisualIntelligenceWarning =
        "macOS 27 also opens Visual Intelligence with this, unless you changed that under Keyboard Shortcuts";

    public static bool ClashesWithVisualIntelligence(Hotkey hotkey, bool macOS, int osMajor) =>
        macOS && osMajor >= 27 && hotkey == Platform.Hotkey.Parse(Config.MacHotkeyBefore27);

    public static string? Number(string text, int min, int max, out int value)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value)) return "Enter a whole number";
        return value < min || value > max ? $"Enter a number from {min} to {max}" : null;
    }

    /// <param name="minutes">Null when the text is empty, which follows the Bitwarden vault timeout.</param>
    public static string? LockAfterMinutes(string text, out int? minutes)
    {
        minutes = null;
        if (string.IsNullOrWhiteSpace(text)) return null;
        var error = Number(text, 0, MaxLockAfterMinutes, out var value);
        if (error is null) minutes = value;
        return error;
    }

    public static string? AutotypeSequence(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "Enter a sequence, such as {USERNAME}{TAB}{PASSWORD}";
        // An unknown token would be typed out literally into the login form.
        foreach (Match m in Braced().Matches(text))
            if (!Token().IsMatch(m.Value)) return $"Unknown token {m.Value}";
        return null;
    }

    /// <summary>
    /// A hotkey needs Ctrl, Alt/Option or Cmd/Win, except on a function key: a letter alone, or with Shift only, would be
    /// taken from every app the user types in.
    /// </summary>
    public static string? Hotkey(Hotkey hotkey) =>
        hotkey.Ctrl || hotkey.Alt || hotkey.Super || hotkey.Key.StartsWith('F') && hotkey.Key.Length > 1
            ? null
            : OperatingSystem.IsMacOS() ? "Add ⌘, ⌥ or ⌃ to the key" : "Add Ctrl, Alt or Win to the key";

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Braced();

    [GeneratedRegex(@"^\{(USERNAME|PASSWORD|TOTP|TAB|ENTER|DELAY(:\d+)?)\}$", RegexOptions.IgnoreCase)]
    private static partial Regex Token();
}
