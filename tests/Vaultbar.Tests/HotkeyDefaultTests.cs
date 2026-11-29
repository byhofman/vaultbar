using Vaultbar.Platform;
using Xunit;

namespace Vaultbar.Tests;

public sealed class HotkeyDefaultTests
{
    [Theory]
    [InlineData(false, 10, "Ctrl+Shift+Space")]
    [InlineData(true, 26, "Cmd+Shift+Space")]
    [InlineData(true, 27, "Cmd+Option+Backslash")]
    [InlineData(true, 28, "Cmd+Option+Backslash")]
    public void TheDefaultFollowsTheSystem_AsOnePasswordDoes(bool macOS, int osMajor, string expected) =>
        Assert.Equal(expected, Config.DefaultHotkeyFor(macOS, osMajor));

    [Theory]
    [InlineData("Cmd+Shift+Space")]
    [InlineData("shift+cmd+space")]
    [InlineData(null)]
    public void OnMacOS27_TheOldDefaultMovesOnce_AndSaysSo(string? hotkey)
    {
        var config = new Config { Hotkey = hotkey };

        Assert.True(config.MoveHotkeyOffVisualIntelligence(macOS: true, osMajor: 27));
        Assert.Equal("Cmd+Option+Backslash", config.EffectiveHotkey);
        Assert.True(config.HotkeyJustMoved);
        Assert.True(config.HotkeyMovedForMacOS27);
    }

    [Fact]
    public void AHotkeyChosenAfterTheMove_StaysEvenIfItIsTheOldOne()
    {
        var config = new Config { Hotkey = "Cmd+Shift+Space", HotkeyMovedForMacOS27 = true };

        Assert.False(config.MoveHotkeyOffVisualIntelligence(macOS: true, osMajor: 27));
        Assert.Equal("Cmd+Shift+Space", config.EffectiveHotkey);
        Assert.False(config.HotkeyJustMoved);
    }

    [Fact]
    public void AnOwnHotkey_IsKept_AndOnlyMarked()
    {
        var config = new Config { Hotkey = "Ctrl+Option+K" };

        Assert.True(config.MoveHotkeyOffVisualIntelligence(macOS: true, osMajor: 27));
        Assert.Equal("Ctrl+Option+K", config.EffectiveHotkey);
        Assert.False(config.HotkeyJustMoved);
        Assert.True(config.HotkeyMovedForMacOS27);
    }

    [Theory]
    [InlineData(true, 26)]
    [InlineData(false, 27)]
    public void BeforeMacOS27_OrElsewhere_NothingMoves(bool macOS, int osMajor)
    {
        var config = new Config { Hotkey = "Cmd+Shift+Space" };

        Assert.False(config.MoveHotkeyOffVisualIntelligence(macOS, osMajor));
        Assert.Equal("Cmd+Shift+Space", config.EffectiveHotkey);
        Assert.False(config.HotkeyMovedForMacOS27);
    }

    [Theory]
    [InlineData("Cmd+Option+Backslash")]
    [InlineData("cmd+opt+\\")]
    public void Backslash_IsAKey(string text) =>
        Assert.Equal(new Hotkey(false, false, true, true, "Backslash"), Hotkey.Parse(text));

    [Theory]
    [InlineData("Cmd+Shift+Space", true, 27, true)]
    [InlineData("Shift+Cmd+Space", true, 28, true)]
    [InlineData("Cmd+Shift+Space", true, 26, false)]
    [InlineData("Cmd+Shift+Space", false, 27, false)]
    [InlineData("Cmd+Option+Backslash", true, 27, false)]
    public void TheSettingsWarnAboutVisualIntelligence_OnlyForItsShortcut(string hotkey, bool macOS, int osMajor, bool warns) =>
        Assert.Equal(warns, SettingRules.ClashesWithVisualIntelligence(Hotkey.Parse(hotkey), macOS, osMajor));

    [MacFact]
    public void OnMacOS_BackslashHasAKeyCode() => Assert.Equal(42u, MacPlatform.KeyCodes["Backslash"]);
}
