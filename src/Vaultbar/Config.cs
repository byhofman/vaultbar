using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Vaultbar;

public sealed class Config
{
    public string? Hotkey { get; set; }

    /// <summary>Idle minutes before locking. Null follows the Bitwarden desktop vault timeout.</summary>
    public int? LockAfterMinutes { get; set; }

    public bool LockOnSystemLock { get; set; } = true;
    public int ClipboardClearSeconds { get; set; } = 30;
    /// <summary>Seconds after the bar closes during which reopening it restores the last search. 0 turns it off.</summary>
    public int KeepSearchSeconds { get; set; } = 60;

    public string AutotypeSequence { get; set; } = "{USERNAME}{TAB}{PASSWORD}";
    public bool CopyTotpAfterFill { get; set; } = true;
    public bool HideAfterCopy { get; set; } = true;
    public bool ShowFavicons { get; set; } = true;
    public bool HideFromScreenCapture { get; set; } = true;
    public bool WindowsHello { get; set; } = true;
    public bool TouchId { get; set; } = true;

    /// <summary>
    /// Lets Windows Hello or Touch ID confirm items with master password re-prompt. Off, as in Bitwarden, which asks for
    /// the master password: re-prompt exists to ask for more than what unlocked the vault (L3).
    /// </summary>
    public bool RepromptWithQuickUnlock { get; set; }

    /// <summary>Keeps the quick-unlock key on disk so Windows Hello or Touch ID also opens the vault after a restart (#62).</summary>
    public bool QuickUnlockAcrossRestarts { get; set; }

    /// <summary>How long after the last master-password unlock a key kept across restarts still opens the vault.</summary>
    public int QuickUnlockMaxAgeDays { get; set; } = 14;
    public string? DataPath { get; set; }

    /// <summary>Asks GitHub once a day whether a newer Vaultbar is released; installing it is always the person's choice.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// Set once Vaultbar has moved the hotkey off ⌘⇧Space for macOS 27, so a hotkey chosen after that, ⌘⇧Space
    /// included, is never moved again (#76).
    /// </summary>
    public bool HotkeyMovedForMacOS27 { get; set; }

    [JsonIgnore]
    public string EffectiveHotkey => string.IsNullOrWhiteSpace(Hotkey) ? DefaultHotkey : Hotkey;

    /// <summary>True on the start that moved the hotkey, so the bar can say so once.</summary>
    [JsonIgnore]
    public bool HotkeyJustMoved { get; private set; }

    /// <summary>
    /// From macOS 27, ⌘⇧Space opens Visual Intelligence, so Vaultbar takes ⌥⌘\ as 1Password's Quick Access does there.
    /// </summary>
    public static string DefaultHotkey => DefaultHotkeyFor(OperatingSystem.IsMacOS(), Environment.OSVersion.Version.Major);

    internal const string MacHotkeyBefore27 = "Cmd+Shift+Space";

    internal static string DefaultHotkeyFor(bool macOS, int osMajor) =>
        !macOS ? "Ctrl+Shift+Space" : osMajor >= 27 ? "Cmd+Option+Backslash" : MacHotkeyBefore27;

    /// <returns>Whether the hotkey or its marker changed, and the file needs saving.</returns>
    internal bool MoveHotkeyOffVisualIntelligence(bool macOS, int osMajor)
    {
        if (!macOS || osMajor < 27 || HotkeyMovedForMacOS27) return false;
        HotkeyMovedForMacOS27 = true;
        // An empty hotkey meant ⌘⇧Space until now, too.
        if (!string.IsNullOrWhiteSpace(Hotkey) && !IsHotkey(Hotkey, MacHotkeyBefore27)) return true;
        Hotkey = DefaultHotkeyFor(macOS, osMajor);
        HotkeyJustMoved = true;
        return true;
    }

    private static bool IsHotkey(string text, string other)
    {
        try
        {
            return Platform.Hotkey.Parse(text) == Platform.Hotkey.Parse(other);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public void Save()
    {
        Paths.EnsurePrivate(Paths.ConfigDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, ReadableJson));
    }

    // The default encoder writes + as \u002B, which would turn "Ctrl+Option+K" into noise in a file people edit by hand.
    internal static readonly JsonTypeInfo<Config> ReadableJson = (JsonTypeInfo<Config>)new JsonSerializerOptions(JsonCtx.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    }.GetTypeInfo(typeof(Config));

    public static string FilePath => Path.Combine(Paths.ConfigDir, "config.json");

    public static Config Load()
    {
        try
        {
            Paths.EnsurePrivate(Paths.ConfigDir);
            var exists = File.Exists(FilePath);
            var cfg = exists
                ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), JsonCtx.Default.Config) ?? new Config()
                : new Config { Hotkey = DefaultHotkey };
            if (cfg.MoveHotkeyOffVisualIntelligence(OperatingSystem.IsMacOS(), Environment.OSVersion.Version.Major) || !exists)
                cfg.Save();
            return cfg;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // The settings file is the user's own, so its parse error (line and position) is safe and useful to log.
            Log.Write($"config: {ex.Message}; using defaults");
            return new Config();
        }
    }
}
