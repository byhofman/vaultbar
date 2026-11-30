using System.Security.Cryptography;
using Avalonia.Input;
using Vaultbar.Platform;
using Vaultbar.UI;
using Vaultbar.Vault;
using Xunit;

namespace Vaultbar.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaultbar-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Theory]
    [InlineData("set", true)]
    [InlineData(" Settings ", true)]
    [InlineData("pref", true)]
    [InlineData("options", true)]
    [InlineData("se", false)]
    [InlineData("setup", false)]
    [InlineData("github", false)]
    public void Search_FindsTheSettingsPage(string query, bool expected) =>
        Assert.Equal(expected, Matcher.AsksForSettings(query));

    [Theory]
    [InlineData("0", 0, 600, null)]
    [InlineData(" 45 ", 0, 600, null)]
    [InlineData("601", 0, 600, "Enter a number from 0 to 600")]
    [InlineData("0", 1, 365, "Enter a number from 1 to 365")]
    [InlineData("-5", 0, 600, "Enter a whole number")]
    [InlineData("1.5", 0, 600, "Enter a whole number")]
    [InlineData("", 0, 600, "Enter a whole number")]
    public void Numbers_MustBeWholeAndWithinLimits(string text, int min, int max, string? expected) =>
        Assert.Equal(expected, SettingRules.Number(text, min, max, out _));

    [Fact]
    public void LockAfter_EmptyFollowsBitwarden_AndADayIsTheLimit()
    {
        Assert.Null(SettingRules.LockAfterMinutes("  ", out var none));
        Assert.Null(none);
        Assert.Null(SettingRules.LockAfterMinutes("0", out var never));
        Assert.Equal(0, never);
        Assert.NotNull(SettingRules.LockAfterMinutes("1441", out var tooLong));
        Assert.Null(tooLong);
    }

    [Theory]
    [InlineData("{USERNAME}{TAB}{PASSWORD}{ENTER}", null)]
    [InlineData("{username}{tab}{delay:500}{password}{TOTP}", null)]
    [InlineData("{USERNAME}{TAB}{PASWORD}", "Unknown token {PASWORD}")]
    [InlineData("{DELAY:abc}", "Unknown token {DELAY:abc}")]
    [InlineData(" ", "Enter a sequence, such as {USERNAME}{TAB}{PASSWORD}")]
    public void AutotypeSequence_RefusesTokensThatWouldBeTypedLiterally(string text, string? expected) =>
        Assert.Equal(expected, SettingRules.AutotypeSequence(text));

    [Theory]
    [InlineData("K", false)]
    [InlineData("Shift+K", false)]
    [InlineData("Shift+Space", false)]
    [InlineData("F13", true)]
    [InlineData("Ctrl+K", true)]
    [InlineData("Alt+Space", true)]
    [InlineData("Cmd+Option+Backslash", true)]
    public void AHotkeyNeedsAModifierOtherThanShift_UnlessItIsAFunctionKey(string hotkey, bool allowed) =>
        Assert.Equal(allowed, SettingRules.Hotkey(Hotkey.Parse(hotkey)) is null);

    [Fact]
    public void OnMacOS_AKeyPressIsRecordedByPosition()
    {
        for (var key = PhysicalKey.A; key <= PhysicalKey.Z; key++)
            Assert.Equal(key.ToString(), HotkeyKeys.FromKeyPress(Key.None, key, KeyModifiers.Meta, macOS: true)?.Key);
        for (var digit = 0; digit <= 9; digit++)
            Assert.Equal(digit.ToString(), HotkeyKeys.FromKeyPress(Key.None, PhysicalKey.Digit0 + digit, KeyModifiers.Meta, macOS: true)?.Key);
        Assert.Equal("F20", HotkeyKeys.FromKeyPress(Key.None, PhysicalKey.F20, KeyModifiers.None, macOS: true)?.Key);

        var recorded = HotkeyKeys.FromKeyPress(Key.OemPipe, PhysicalKey.Backslash, KeyModifiers.Meta | KeyModifiers.Alt, macOS: true);
        Assert.Equal(Hotkey.Parse("Cmd+Option+Backslash"), recorded);
        Assert.Equal("⌥⌘\\", HotkeyKeys.Display(recorded!.Value, macOS: true));
    }

    [Fact]
    public void ElsewhereAKeyPressIsRecordedByMeaning()
    {
        var recorded = HotkeyKeys.FromKeyPress(Key.K, PhysicalKey.L, KeyModifiers.Control | KeyModifiers.Shift, macOS: false);
        Assert.Equal(Hotkey.Parse("Ctrl+Shift+K"), recorded);
        Assert.Equal("Space", HotkeyKeys.FromKeyPress(Key.Space, PhysicalKey.Space, KeyModifiers.Control, macOS: false)?.Key);
        Assert.Equal("F24", HotkeyKeys.FromKeyPress(Key.F24, PhysicalKey.F24, KeyModifiers.None, macOS: false)?.Key);
        Assert.Equal("7", HotkeyKeys.FromKeyPress(Key.D7, PhysicalKey.Digit7, KeyModifiers.Alt, macOS: false)?.Key);
    }

    [Theory]
    [InlineData(Key.LeftCtrl, PhysicalKey.ControlLeft)]
    [InlineData(Key.Tab, PhysicalKey.Tab)]
    [InlineData(Key.OemComma, PhysicalKey.Comma)]
    public void ModifiersAndOtherKeys_AreNotHotkeys(Key key, PhysicalKey physical)
    {
        Assert.Null(HotkeyKeys.FromKeyPress(key, physical, KeyModifiers.Control, macOS: false));
        Assert.Null(HotkeyKeys.FromKeyPress(key, physical, KeyModifiers.Control, macOS: true));
    }

    [Fact]
    public void ARecordedHotkey_IsSavedInAFormItIsReadBackFrom()
    {
        var hotkey = new Hotkey(true, true, true, true, "Backslash");
        Assert.Equal(hotkey, Hotkey.Parse(hotkey.ToString()));
    }

    [Fact]
    public void SavedSettings_AreWhatTheNextStartLoads_AndReadable()
    {
        var config = new Config { ClipboardClearSeconds = 12, LockAfterMinutes = null, AutotypeSequence = "{PASSWORD}{ENTER}", Hotkey = "Ctrl+Option+K" };
        var json = System.Text.Json.JsonSerializer.Serialize(config, Config.ReadableJson);
        Assert.Contains("\"hotkey\": \"Ctrl+Option+K\"", json);
        var loaded = System.Text.Json.JsonSerializer.Deserialize(json, JsonCtx.Default.Config)!;
        Assert.Equal(12, loaded.ClipboardClearSeconds);
        Assert.Null(loaded.LockAfterMinutes);
        Assert.Equal("{PASSWORD}{ENTER}", loaded.AutotypeSequence);
        Assert.Equal("Ctrl+Option+K", loaded.Hotkey);
    }

    [Fact]
    public async Task AChangedClearTime_AppliesFromTheNextCopy()
    {
        var board = new SecretClipboardTests.FakeClipboard();
        var clipboard = new SecretClipboard(board, 30) { ClearAfterSeconds = 1 };
        await clipboard.CopyAsync("secret", sensitive: true);
        Assert.Null(board.Text);
    }

    private sealed class Device : IQuickUnlockProvider
    {
        private byte[] _secret = RandomNumberGenerator.GetBytes(32);
        public bool Deleted;
        public string Name => "Fake Touch ID";
        public Task<bool> IsAvailableAsync() => Task.FromResult(true);

        public Task<(QuickUnlockStatus Status, byte[]? Signature)> SignAsync(string account, byte[] challenge, bool createKey)
        {
            if (createKey) _secret = RandomNumberGenerator.GetBytes(32);
            return Task.FromResult<(QuickUnlockStatus, byte[]?)>((QuickUnlockStatus.Success, HMACSHA256.HashData(_secret, challenge)));
        }

        public Task DeleteKeyAsync(string account)
        {
            Deleted = true;
            return Task.CompletedTask;
        }
    }

    /// <summary>The settings page and the tray menu share one switch: a change on either is announced to both.</summary>
    [Fact]
    public async Task TheQuickUnlockSwitch_OffForgetsTheKeyAtOnce_AndTellsTheTrayAndThePage()
    {
        var dataPath = Path.Combine(_dir, "data.json");
        var storePath = Path.Combine(_dir, "quick-unlock.dat");
        VaultFixture.Demo().Write(dataPath, "correct horse");
        var device = new Device();
        using var vault = new VaultService(new Config { DataPath = dataPath, QuickUnlockAcrossRestarts = true }, storePath) { QuickUnlock = device };
        var announced = 0;
        vault.QuickUnlockChanged += () => announced++;
        vault.Probe();
        await vault.UnlockAsync("correct horse");
        Assert.Equal(QuickUnlockStatus.Success, await vault.SetUpQuickUnlockAsync());
        Assert.Equal(1, announced);
        Assert.NotNull(new QuickUnlockStore(storePath).Load(VaultFixture.UserId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue)?.WrappedKey);

        await vault.SetQuickUnlockEnabledAsync(false);

        Assert.Equal(2, announced);
        Assert.Equal(QuickUnlockSetting.Off, vault.QuickUnlockSetting);
        Assert.True(device.Deleted);
        Assert.Null(new QuickUnlockStore(storePath).Load(VaultFixture.UserId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        vault.Lock();
        Assert.False(vault.CanQuickUnlock);

        await vault.UnlockAsync("correct horse");
        await vault.SetQuickUnlockEnabledAsync(true);
        Assert.Equal(QuickUnlockSetting.On, vault.QuickUnlockSetting);
        Assert.True(announced >= 3);
    }

    [Fact]
    public async Task TurningKeepAcrossRestartsOff_RemovesTheStoredKeyNow()
    {
        var dataPath = Path.Combine(_dir, "data.json");
        var storePath = Path.Combine(_dir, "quick-unlock.dat");
        VaultFixture.Demo().Write(dataPath, "correct horse");
        var config = new Config { DataPath = dataPath, QuickUnlockAcrossRestarts = true };
        using var vault = new VaultService(config, storePath) { QuickUnlock = new Device() };
        vault.Probe();
        await vault.UnlockAsync("correct horse");
        await vault.SetUpQuickUnlockAsync();
        var store = new QuickUnlockStore(storePath);
        Assert.NotNull(store.Load(VaultFixture.UserId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue)?.WrappedKey);

        config.QuickUnlockAcrossRestarts = false;
        vault.ApplySettings();

        var entry = store.Load(VaultFixture.UserId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        Assert.NotNull(entry);
        Assert.Null(entry.WrappedKey);
        Assert.Equal(QuickUnlockSetting.On, vault.QuickUnlockSetting);
    }

    [Fact]
    public async Task AChangedLockTime_AppliesWithoutARestart()
    {
        var dataPath = Path.Combine(_dir, "data.json");
        VaultFixture.Demo().Write(dataPath, "correct horse");
        var config = new Config { DataPath = dataPath, LockAfterMinutes = 5 };
        using var vault = new VaultService(config, Path.Combine(_dir, "quick-unlock.dat"));
        vault.Probe();
        await vault.UnlockAsync("correct horse");
        Assert.Equal(TimeSpan.FromMinutes(5), vault.LockPolicy.IdleAfter);

        config.LockAfterMinutes = 0;
        vault.ApplySettings();

        Assert.Null(vault.LockPolicy.IdleAfter);
    }
}
