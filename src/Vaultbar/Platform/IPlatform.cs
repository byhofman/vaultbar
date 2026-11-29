using Avalonia;
using Avalonia.Controls;

namespace Vaultbar.Platform;

public interface IPlatform : IClipboardAccess, IDisposable
{
    /// <returns>Null when the hotkey is active, otherwise a human-readable reason.</returns>
    string? StartHotkey(Hotkey hotkey, Action onPressed);

    /// <summary>Releases the hotkey StartHotkey registered, if any, so another can take its place.</summary>
    void StopHotkey();

    /// <summary>False where the system lets no app grab a global hotkey (Wayland), so a refusal says nothing about the key.</summary>
    bool GrabsHotkeys => true;

    ForeignWindow? CaptureForeground();

    /// <returns>The address of the page the browser window shows now, or null when it cannot be read.</returns>
    string? BrowserAddress(ForeignWindow browser) => null;

    PixelPoint? AnchorPoint(ForeignWindow? target);

    void AttachWindow(Window window);

    void AfterShow();

    void AfterStart(bool shown)
    {
    }

    void AfterHide()
    {
    }

    /// <returns>Null when auto-type can run, otherwise why not.</returns>
    string? AutoTypeUnavailableReason(ForeignWindow? target);

    Task<AutoTypeResult> AutoTypeAsync(ForeignWindow? target, IReadOnlyList<TypeStep> steps, Action hideWindow);

    void OpenUrl(Vault.WebAddress address);

    /// <returns>False where the system has no settings page that lets Vaultbar read the Bitwarden data.</returns>
    bool OpenVaultAccessSettings(string? storePath) => false;

    /// <summary>True when auto-type only fails for want of a permission the user grants in the system settings.</summary>
    bool AutoTypeNeedsPermission => false;

    void OpenAutoTypePermissionSettings()
    {
    }

    void OpenKeyboardShortcutSettings()
    {
    }

    void WatchSystemLock(Action onLock);

    /// <returns>Time since the last keyboard or mouse input in the session, or null where the system does not say.</returns>
    TimeSpan? SystemIdleTime() => null;

    void ExcludeFromCapture(Window window, bool exclude)
    {
    }

    Vault.IQuickUnlockProvider? QuickUnlock => null;

    static IPlatform Create()
    {
        if (OperatingSystem.IsWindows()) return new WindowsPlatform();
        if (OperatingSystem.IsMacOS()) return new MacPlatform();
        if (OperatingSystem.IsLinux()) return new LinuxPlatform();
        throw new PlatformNotSupportedException();
    }
}
