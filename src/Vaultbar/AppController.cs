using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Vaultbar.Platform;
using Vaultbar.UI;
using Vaultbar.Update;
using Vaultbar.Vault;

namespace Vaultbar;

public sealed class AppController
{
    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly CancellationTokenSource _shutdown = new();
    private QuickWindow? _window;
    private bool _lockingOnHide;
    private Hotkey? _hotkey;
    private TrayIcon? _tray;
    private NativeMenu? _trayMenu;
    private NativeMenuItem? _searchItem;
    private NativeMenuItem? _quickUnlockItem;
    private NativeMenuItem? _updateItem;
    private bool _quickUnlockAvailable;

    internal AppController(IClassicDesktopStyleApplicationLifetime lifetime, IPlatform platform)
    {
        _lifetime = lifetime;
        Config = Config.Load();
        Vault = new VaultService(Config);
        Platform = platform;
        if (QuickUnlockEnabled) Vault.QuickUnlock = Platform.QuickUnlock;
        Usage = new UsageStore();
        Icons = new FaviconService();
        Clipboard = new SecretClipboard(platform, Config.ClipboardClearSeconds);
        Updates = new UpdateService(new Updater(), Installation.OfThisProcess);
    }

    public Config Config { get; }
    public VaultService Vault { get; }
    public static AppController? Current { get; private set; }
    public IPlatform Platform { get; }
    public UsageStore Usage { get; }
    public FaviconService Icons { get; }
    public SecretClipboard Clipboard { get; }
    internal UpdateService Updates { get; }
    internal QuickWindow? Window => _window;
    public string HotkeyText { get; private set; } = "";
    internal Hotkey? CurrentHotkey => _hotkey;
    public string? HotkeyError { get; private set; }

    public void Start(bool show)
    {
        Current = this;
        _lifetime.ShutdownRequested += (_, _) => OnSystemQuit();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => ClearClipboardOnCrash();
        Vault.Probe();
        _window = new QuickWindow(this) { Icon = AppIcon.Create() };
        Platform.AttachWindow(_window);

        try
        {
            _hotkey = Hotkey.Parse(Config.EffectiveHotkey);
            HotkeyText = _hotkey.Value.ToString();
            HotkeyError = Platform.StartHotkey(_hotkey.Value, OnHotkey);
        }
        catch (FormatException ex)
        {
            HotkeyError = ex.Message;
        }
        if (HotkeyError != null) Log.Write($"hotkey: {HotkeyError}");

        Ipc.StartServer(OnCommand, _shutdown.Token);
        Platform.WatchSystemLock(() => Dispatcher.UIThread.Post(() =>
        {
            if (Config.LockOnSystemLock || Vault.LockPolicy.OnSystemLock) Lock();
        }));
        Vault.Changed += () =>
        {
            // Read here, not in the posted callback: Changed runs inside the Lock call that OnBarHidden makes.
            var clear = Vault.State != VaultState.Unlocked && !_lockingOnHide;
            Dispatcher.UIThread.Post(() =>
            {
                // The vault also locks itself, when the desktop app switches accounts.
                if (clear) _ = ClearCopiedSecretAsync();
                _window?.OnVaultChanged();
            });
        };

        var idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        idle.Tick += (_, _) =>
        {
            if (Vault.State == VaultState.Unlocked && Vault.LockPolicy.IdleExpired(Vault.IdleFor, Platform.SystemIdleTime())) Lock();
        };
        idle.Start();

        CreateTrayIcon();
        Updates.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            UpdateTray();
            _window?.OnUpdatesChanged();
        });
        _ = Task.Run(() => Updater.RemoveLeftovers(Installation.OfThisProcess()));
        ScheduleUpdateChecks();
        if (Application.Current?.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen) Show(Platform.CaptureForeground());
            };
        }
        if (Config.HotkeyJustMoved)
        {
            // The old key now opens Visual Intelligence, so the bar has to say where it moved without being asked.
            _window.ShowNotice($"Vaultbar now opens with {HotkeyText}",
                "From macOS 27, ⌘⇧Space opens Visual Intelligence, so Vaultbar moved to ⌥⌘\\, as 1Password's Quick Access did. "
                + "To keep ⌘⇧Space, press Enter, choose Keyboard Shortcuts › Screenshots, turn off Ask Siri about active window, "
                + $"then change the hotkey in Settings ({KeyCaps.Primary},).",
                Platform.OpenKeyboardShortcutSettings);
            show = true;
        }
        if (show) Show(Platform.CaptureForeground());
        Dispatcher.UIThread.Post(() => Platform.AfterStart(show), DispatcherPriority.Background);
    }

    private void OnHotkey()
    {
        var target = Platform.CaptureForeground();
        Dispatcher.UIThread.Post(() => Toggle(target));
    }

    private void OnCommand(string command)
    {
        switch (command)
        {
            case "show":
                Dispatcher.UIThread.Post(() => Show(Platform.CaptureForeground()));
                break;
            case "toggle":
                Dispatcher.UIThread.Post(() => Toggle(Platform.CaptureForeground()));
                break;
            case "settings":
                Dispatcher.UIThread.Post(ShowSettings);
                break;
            case "update":
                Dispatcher.UIThread.Post(ShowUpdate);
                break;
            case "lock":
                Dispatcher.UIThread.Post(Lock);
                break;
            case "quit":
                Dispatcher.UIThread.Post(Quit);
                break;
        }
    }

    public void Toggle(ForeignWindow? target)
    {
        if (_window?.IsVisible == true) _window.Dismiss();
        else Show(target);
    }

    public void Show(ForeignWindow? target)
    {
        if (Vault.State != VaultState.Unlocked) Vault.Probe();
        Icons.BaseUrl = Vault.IconsBaseUrl;
        _window?.Present(target);
    }

    public void ShowSettings()
    {
        if (_window is null) return;
        if (_window.IsVisible)
        {
            _window.OpenSettings();
            return;
        }
        if (Vault.State != VaultState.Unlocked) Vault.Probe();
        _window.Present(null, settings: true);
    }

    /// <summary>Opens the update page, which looks for a newer release unless one is already found.</summary>
    public void ShowUpdate()
    {
        if (_window is null) return;
        if (!_window.IsVisible)
        {
            if (Vault.State != VaultState.Unlocked) Vault.Probe();
            _window.Present(null, settings: true);
        }
        _window.OpenUpdate();
        if (!Updates.HasUpdate && Updates.Stage != UpdateStage.Ready) _ = Updates.CheckAsync(quiet: false);
    }

    /// <summary>A check two minutes after start, then whenever the last one is a day old.</summary>
    private void ScheduleUpdateChecks()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        timer.Tick += (_, _) =>
        {
            timer.Interval = TimeSpan.FromHours(1);
            if (!Config.CheckForUpdates || Updater.IsLocalBuild) return;
            if (Updates.LastChecked is { } last && DateTimeOffset.UtcNow - last < TimeSpan.FromDays(1)) return;
            _ = Updates.CheckAsync(quiet: true);
        };
        timer.Start();
    }

    /// <summary>Frees the hotkey while the settings page records a new one, so pressing the current one reaches the bar.</summary>
    internal void PauseHotkey() => Platform.StopHotkey();

    internal void ResumeHotkey()
    {
        if (_hotkey is not { } hotkey) return;
        Platform.StopHotkey();
        HotkeyError = Platform.StartHotkey(hotkey, OnHotkey);
    }

    /// <summary>Registers the hotkey in place of the paused one and saves it.</summary>
    /// <returns>Why it was refused; the old one is then still paused.</returns>
    internal string? ChangeHotkey(Hotkey hotkey)
    {
        if (SettingRules.Hotkey(hotkey) is { } rule) return rule;
        Platform.StopHotkey();
        var error = Platform.StartHotkey(hotkey, OnHotkey);
        if (error != null && Platform.GrabsHotkeys) return error;
        _hotkey = hotkey;
        HotkeyText = hotkey.ToString();
        HotkeyError = error;
        Config.Hotkey = HotkeyText;
        SaveSettings();
        return null;
    }

    /// <summary>Saves the settings and applies those that are not read where they are used.</summary>
    internal void SaveSettings()
    {
        Config.Save();
        Clipboard.ClearAfterSeconds = Config.ClipboardClearSeconds;
        Vault.QuickUnlock = QuickUnlockEnabled ? Platform.QuickUnlock : null;
        Vault.ApplySettings();
        UpdateTray();
    }

    /// <summary>The state of the tray menu's and the settings page's quick-unlock switch.</summary>
    internal bool QuickUnlockOn => Vault.QuickUnlockSetting != QuickUnlockSetting.Off;

    /// <summary>Null when the switch can be used, otherwise why not.</summary>
    internal string? QuickUnlockSwitchUnavailable =>
        Platform.QuickUnlock is not { } quick ? "Not on this system"
        : !_quickUnlockAvailable ? $"{quick.Name} is not available on this device"
        : Vault.QuickUnlock is null ? $"Turn on Offer {quick.Name} first"
        : Vault.Email.Length == 0 ? "Sign in to the Bitwarden desktop app first"
        : null;

    private bool QuickUnlockEnabled => OperatingSystem.IsMacOS() ? Config.TouchId : Config.WindowsHello;

    /// <param name="path">Null finds the desktop app's data by itself again.</param>
    internal void ChangeDataPath(string? path)
    {
        Config.DataPath = path;
        SaveSettings();
        // The open vault and its file watcher belong to the old file.
        Vault.Lock();
        Vault.Probe();
        Icons.BaseUrl = Vault.IconsBaseUrl;
    }

    public void Lock()
    {
        Vault.Lock();
        _ = ClearCopiedSecretAsync();
        _window?.OnVaultChanged();
    }

    /// <summary>
    /// The bar closed. Bitwarden's "Immediately" locks now; a secret copied in this opening stays on the clipboard for
    /// its clear timer, since it was copied to be pasted, but one with no timer is cleared as on every lock.
    /// </summary>
    public void OnBarHidden()
    {
        _lockingOnHide = true;
        bool locked;
        try
        {
            locked = Vault.LockBecauseTheBarClosed();
        }
        finally
        {
            _lockingOnHide = false;
        }
        if (!locked) return;
        _ = Clipboard.ClearUnlessTimedAsync();
        _window?.OnVaultChanged();
    }

    public Task CopyAsync(string text, bool sensitive) => Clipboard.CopyAsync(text, sensitive);

    private async Task ClearCopiedSecretAsync()
    {
        try
        {
            await Clipboard.ClearNowAsync().WaitAsync(TimeSpan.FromMilliseconds(500));
        }
        // Runs on lock, quit and crash: nothing may escape from here.
        catch (Exception ex)
        {
            Log.Write($"clipboard clear: {Log.Shape(ex)}");
        }
    }

    // Cmd+Q and logging out arrive here, not through Quit. Cancelling to run Quit instead would abort a logout.
    private void OnSystemQuit()
    {
        ClearClipboardOnCrash();
        Usage.Flush();
    }

    public void ClearClipboardOnCrash()
    {
        try
        {
            ClearCopiedSecretAsync().Wait(700);
        }
        catch
        {
        }
    }

    public async void Quit()
    {
        await ClearCopiedSecretAsync();
        Usage.Flush();
        Vault.Dispose();
        Platform.Dispose();
        _shutdown.Cancel();
        _lifetime.Shutdown();
    }

    private void CreateTrayIcon()
    {
        _searchItem = new NativeMenuItem();
        _searchItem.Click += (_, _) => Show(null);
        var lockItem = new NativeMenuItem("Lock vault");
        lockItem.Click += (_, _) => Lock();
        var settings = new NativeMenuItem("Settings…");
        settings.Click += (_, _) => ShowSettings();
        _updateItem = new NativeMenuItem();
        _updateItem.Click += (_, _) => ShowUpdate();
        var report = new NativeMenuItem("Report an issue…");
        report.Click += (_, _) => Platform.OpenUrl(IssueReport.ForThisMachine());
        var quit = new NativeMenuItem("Quit Vaultbar");
        quit.Click += (_, _) => Quit();

        _trayMenu = new NativeMenu { _searchItem, lockItem };
        if (Platform.QuickUnlock is { } quick)
        {
            var hello = new NativeMenuItem($"Unlock with {quick.Name}") { ToggleType = NativeMenuItemToggleType.CheckBox };
            void Sync() => hello.IsChecked = QuickUnlockOn;
            Sync();
            _trayMenu.NeedsUpdate += (_, _) => Sync();
            Vault.Changed += () => Dispatcher.UIThread.Post(Sync);
            Vault.QuickUnlockChanged += () => Dispatcher.UIThread.Post(Sync);
            hello.Click += (_, _) => _ = Vault.SetQuickUnlockEnabledAsync(!QuickUnlockOn);
            _quickUnlockItem = hello;
            _ = CheckAvailableAsync();

            async Task CheckAvailableAsync()
            {
                _quickUnlockAvailable = await quick.IsAvailableAsync();
                UpdateTray();
            }
        }
        _trayMenu.Add(new NativeMenuItemSeparator());
        _trayMenu.Add(settings);
        _trayMenu.Add(_updateItem);
        _trayMenu.Add(report);
        _trayMenu.Add(quit);

        _tray = new TrayIcon { Icon = AppIcon.Create(), Menu = _trayMenu };
        _tray.Clicked += (_, _) => Show(null);
        UpdateTray();
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _tray });
    }

    /// <summary>The hotkey in the menu and tooltip, and the quick-unlock item only while that is turned on and available.</summary>
    private void UpdateTray()
    {
        if (_tray is null || _trayMenu is null || _searchItem is null) return;
        _searchItem.Header = $"Search vault  ({HotkeyText})";
        _tray.ToolTipText = $"Vaultbar ({HotkeyText})";
        if (_updateItem != null)
        {
            _updateItem.Header = Updates.Stage == UpdateStage.Ready ? $"Restart to finish updating to {Updates.Release!.Version}…"
                : Updates.HasUpdate ? $"Update to Vaultbar {Updates.Release!.Version}…"
                : "Check for updates…";
        }
        if (_quickUnlockItem is null) return;
        var show = _quickUnlockAvailable && Vault.QuickUnlock != null;
        var shown = _trayMenu.Items.Contains(_quickUnlockItem);
        if (show && !shown) _trayMenu.Items.Insert(_trayMenu.Items.IndexOf(_searchItem) + 2, _quickUnlockItem);
        else if (!show && shown) _trayMenu.Items.Remove(_quickUnlockItem);
    }
}
