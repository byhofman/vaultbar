using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vaultbar.Platform;
using Vaultbar.Vault;

namespace Vaultbar.UI;

public partial class QuickWindow
{
    private readonly ObservableCollection<object> _settings = new();
    private Mode _modeBeforeSettings;
    private int _settingSelected = -1;
    private SettingRow? _editingSetting;
    private bool _picking;

    private SettingRow? SelectedSetting =>
        _settingSelected >= 0 && _settingSelected < _settings.Count ? _settings[_settingSelected] as SettingRow : null;

    public void OpenSettings()
    {
        if (_mode is Mode.Busy or Mode.Settings) return;
        if (_mode == Mode.Reprompt)
        {
            _repromptItem = null;
            _afterReprompt = null;
            PasswordBox.Text = "";
            _mode = _modeBeforeReprompt;
        }
        _modeBeforeSettings = _mode;
        BuildSettings();
        SetMode(Mode.Settings);
        MessagePanel.IsVisible = false;
        _settingSelected = -1;
        SelectSetting(NextSetting(-1, 1));
        SettingsScroll.Offset = default;
        Dispatcher.UIThread.Post(FocusInput, DispatcherPriority.Input);
    }

    private void CloseSettings()
    {
        StopEditingSetting();
        _settings.Clear();
        var back = _modeBeforeSettings;
        var unlocked = _app.Vault.State == VaultState.Unlocked;
        if (_notice is null && unlocked && (back is Mode.Search or Mode.Help || back == Mode.Details && _detailItem != null))
        {
            RestoreMode(back);
            if (back == Mode.Search) Refresh();
        }
        else
        {
            UpdateMode();
            FocusInput();
        }
    }

    private void BuildSettings()
    {
        var config = _app.Config;
        var quick = _app.Platform.QuickUnlock;
        _settings.Clear();

        _settings.Add(new HeaderRow("OPENING AND FILLING"));
        _settings.Add(new SettingRow(SettingKind.Hotkey, "Hotkey", "Opens the bar from any app",
            () => _app.CurrentHotkey is { } hotkey ? HotkeyKeys.Display(hotkey, OperatingSystem.IsMacOS()) : config.EffectiveHotkey)
        {
            ReadNote = () => _app.HotkeyError switch
            {
                null when ClashesWithVisualIntelligence(_app.CurrentHotkey) => SettingRules.VisualIntelligenceWarning,
                null => "Opens the bar from any app",
                var error when _app.Platform.GrabsHotkeys => $"Not active: {error}",
                var error => error,
            },
        });
        _settings.Add(new SettingRow(SettingKind.Text, "Auto-type sequence", "{USERNAME} {PASSWORD} {TOTP} {TAB} {ENTER} {DELAY:ms}",
            () => config.AutotypeSequence)
        {
            EditFrom = () => config.AutotypeSequence,
            Commit = text =>
            {
                if (SettingRules.AutotypeSequence(text) is { } error) return error;
                config.AutotypeSequence = text.Trim();
                return Saved();
            },
        });
        _settings.Add(Switch("Copy the one-time code after filling", "Ready to paste on the next screen",
            () => config.CopyTotpAfterFill, on => config.CopyTotpAfterFill = on));

        _settings.Add(new HeaderRow("THE BAR"));
        _settings.Add(Switch("Close after copying", "", () => config.HideAfterCopy, on => config.HideAfterCopy = on));
        _settings.Add(Number("Keep the last search", "Reopening the bar within this time restores the search. 0 turns it off",
            () => config.KeepSearchSeconds, n => config.KeepSearchSeconds = n, 0, SettingRules.MaxKeepSearchSeconds, "s"));
        _settings.Add(Switch("Website icons", "From Bitwarden's icon service", () => config.ShowFavicons, on => config.ShowFavicons = on));
        if (!OperatingSystem.IsLinux())
        {
            _settings.Add(Switch("Hide from screen capture", "Keeps the bar out of screenshots, recordings and screen sharing",
                () => config.HideFromScreenCapture, on =>
                {
                    config.HideFromScreenCapture = on;
                    _app.Platform.ExcludeFromCapture(this, on);
                }));
        }

        _settings.Add(new HeaderRow("LOCKING"));
        _settings.Add(new SettingRow(SettingKind.Number, "Lock after", "Idle minutes. Empty follows the Bitwarden app's vault timeout; 0 never locks",
            () => config.LockAfterMinutes switch
            {
                null => "Bitwarden's timeout",
                0 => "Never",
                var m => $"{m} min",
            })
        {
            EditFrom = () => config.LockAfterMinutes?.ToString(CultureInfo.InvariantCulture) ?? "",
            Placeholder = "Empty: Bitwarden's timeout",
            Commit = text =>
            {
                if (SettingRules.LockAfterMinutes(text, out var minutes) is { } error) return error;
                config.LockAfterMinutes = minutes;
                return Saved();
            },
        });
        _settings.Add(Switch("Lock when the session locks", "Also when the computer sleeps", () => config.LockOnSystemLock, on => config.LockOnSystemLock = on));
        _settings.Add(Number("Clear copied secrets after", "0 leaves them on the clipboard",
            () => config.ClipboardClearSeconds, n => config.ClipboardClearSeconds = n, 0, SettingRules.MaxClipboardClearSeconds, "s"));

        if (quick != null)
        {
            var name = quick.Name;
            _settings.Add(new HeaderRow(name.ToUpperInvariant()));
            _settings.Add(new SettingRow(SettingKind.Switch, $"Unlock with {name}", "", () => "")
            {
                ReadOn = () => _app.QuickUnlockOn,
                ReadNote = () => _app.QuickUnlockSwitchUnavailable
                                 ?? (_app.QuickUnlockOn ? $"Off forgets {name} for {_app.Vault.Email} on this device" : "On sets it up now, or at the next master-password unlock"),
                ReadEnabled = () => _app.QuickUnlockSwitchUnavailable is null,
                Toggle = () => _ = ToggleQuickUnlockAsync(),
            });
            _settings.Add(Switch($"Offer {name}", $"Off, Vaultbar never asks for {name}",
                () => OperatingSystem.IsMacOS() ? config.TouchId : config.WindowsHello,
                on =>
                {
                    if (OperatingSystem.IsMacOS()) config.TouchId = on;
                    else config.WindowsHello = on;
                }));
            _settings.Add(Switch($"{name} for protected items", "Instead of the master password for items with master password re-prompt",
                () => config.RepromptWithQuickUnlock, on => config.RepromptWithQuickUnlock = on));
            _settings.Add(Switch("Keep it across restarts", $"Takes effect at the next {name} unlock. Off removes the stored key now",
                () => config.QuickUnlockAcrossRestarts, on => config.QuickUnlockAcrossRestarts = on));
            _settings.Add(Number("Master password again after", $"{name} stops unlocking this long after the last master-password unlock",
                () => config.QuickUnlockMaxAgeDays, n => config.QuickUnlockMaxAgeDays = n,
                SettingRules.MinQuickUnlockMaxAgeDays, SettingRules.MaxQuickUnlockMaxAgeDays, "days"));
        }

        _settings.Add(new HeaderRow("BITWARDEN DATA"));
        _settings.Add(new SettingRow(SettingKind.File, "data.json of the Bitwarden desktop app", "", () => "Change…")
        {
            ReadNote = DataPathNote,
            Toggle = () => _ = PickDataFileAsync(),
        });

        _settings.Add(new HeaderRow("UPDATES"));
        _settings.Add(Switch("Check for updates daily", "Asks GitHub for the latest release once a day. Nothing is installed until you choose to",
            () => config.CheckForUpdates, on => config.CheckForUpdates = on));
        _settings.Add(UpdateRow());
        foreach (var row in _settings.OfType<SettingRow>()) row.Refresh();
    }

    private string DataPathNote()
    {
        var vault = _app.Vault;
        var path = _app.Config.DataPath is { } chosen ? chosen : vault.StorePath is { } found ? $"Found by itself: {found}" : "Not found";
        var state = vault.State switch
        {
            VaultState.Error => " · cannot be read",
            VaultState.NotFound when _app.Config.DataPath != null => " · not found",
            _ => "",
        };
        return path + state + " · changing it locks the vault";
    }

    private string? Saved()
    {
        _app.SaveSettings();
        return null;
    }

    private SettingRow Switch(string label, string note, Func<bool> get, Action<bool> set) =>
        new(SettingKind.Switch, label, note, () => get() ? "On" : "Off")
        {
            ReadOn = get,
            Toggle = () =>
            {
                set(!get());
                _app.SaveSettings();
            },
        };

    private SettingRow Number(string label, string note, Func<int> get, Action<int> set, int min, int max, string unit) =>
        new(SettingKind.Number, label, note, () => $"{get()} {unit}")
        {
            EditFrom = () => get().ToString(CultureInfo.InvariantCulture),
            Placeholder = $"{min}–{max} {unit}",
            Commit = text =>
            {
                if (SettingRules.Number(text, min, max, out var value) is { } error) return error;
                set(value);
                return Saved();
            },
        };

    private async Task ToggleQuickUnlockAsync()
    {
        var on = !_app.QuickUnlockOn;
        // Setting up asks for a touch; the bar must not close while the system dialog has focus.
        if (on && _app.Vault.State == VaultState.Unlocked) _picking = true;
        try
        {
            await _app.Vault.SetQuickUnlockEnabledAsync(on);
        }
        finally
        {
            _picking = false;
        }
        BringBack();
        RefreshSettings();
    }

    private async Task PickDataFileAsync()
    {
        var current = _app.Config.DataPath ?? _app.Vault.StorePath ?? DesktopStore.CandidatePaths().FirstOrDefault();
        var folder = Path.GetDirectoryName(current) is { } dir && Directory.Exists(dir) ? await StorageProvider.TryGetFolderFromPathAsync(dir) : null;
        IReadOnlyList<IStorageFile> files;
        _picking = true;
        try
        {
            files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the Bitwarden desktop app's data.json",
                AllowMultiple = false,
                SuggestedStartLocation = folder,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
        }
        finally
        {
            _picking = false;
        }
        BringBack();
        FocusInput();
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        _app.ChangeDataPath(path);
        RefreshSettings();
        Toast(_app.Vault.State is VaultState.Locked ? $"Using the vault of {_app.Vault.Email}" : "Saved, but Vaultbar cannot read this file");
    }

    private void RefreshSettings()
    {
        foreach (var row in _settings.OfType<SettingRow>())
            if (row != _editingSetting) row.Refresh();
        UpdateHints();
    }

    private int NextSetting(int from, int direction)
    {
        for (var i = from + direction; i >= 0 && i < _settings.Count; i += direction)
            if (_settings[i] is SettingRow) return i;
        return -1;
    }

    private void SelectSetting(int index)
    {
        if (index < 0) return;
        if (SelectedSetting is { } old) old.IsSelected = false;
        _settingSelected = index;
        if (_settings[index] is SettingRow row) row.IsSelected = true;
        // The first row brings its section header into view too.
        var target = index == NextSetting(-1, 1) ? 0 : index;
        Dispatcher.UIThread.Post(() => SettingsList.ContainerFromIndex(target)?.BringIntoView(), DispatcherPriority.Loaded);
        UpdateHints();
    }

    private void MoveSetting(int steps)
    {
        var index = _settingSelected;
        for (var i = 0; i < Math.Abs(steps); i++)
        {
            var next = NextSetting(index, Math.Sign(steps));
            if (next < 0) break;
            index = next;
        }
        SelectSetting(index);
    }

    private void ActivateSetting(SettingRow row)
    {
        if (!row.IsEnabled)
        {
            Toast(row.Note);
            return;
        }
        row.Error = null;
        switch (row.Kind)
        {
            case SettingKind.Switch or SettingKind.File or SettingKind.Action:
                row.Toggle?.Invoke();
                row.Refresh();
                RefreshSettings();
                break;
            case SettingKind.Number or SettingKind.Text:
                _editingSetting = row;
                row.EditText = row.EditFrom?.Invoke() ?? row.Value;
                row.IsEditing = true;
                Dispatcher.UIThread.Post(FocusSettings, DispatcherPriority.Loaded);
                break;
            case SettingKind.Hotkey:
                _editingSetting = row;
                _app.PauseHotkey();
                row.IsEditing = true;
                row.Value = "Press the new hotkey…";
                break;
        }
        UpdateHints();
    }

    /// <summary>Ends an edit or a recording without saving; a paused hotkey is registered again.</summary>
    private void StopEditingSetting()
    {
        if (_editingSetting is not { } row) return;
        _editingSetting = null;
        if (row.Kind == SettingKind.Hotkey) _app.ResumeHotkey();
        row.IsEditing = false;
        row.Error = null;
        row.Refresh();
        UpdateHints();
    }

    private void FocusSettings()
    {
        if (_mode != Mode.Settings) return;
        if (_editingSetting is { ShowsEditor: true } row
            && SettingsList.ContainerFromItem(row)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } box)
        {
            box.Focus();
            box.SelectAll();
            return;
        }
        SettingsList.Focus();
    }

    private bool HandleSettingsKey(KeyEventArgs e, bool primary)
    {
        if (_editingSetting is { Kind: SettingKind.Hotkey } recording)
        {
            RecordHotkey(recording, e);
            return true;
        }
        if (_editingSetting is { } editing)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    StopEditingSetting();
                    FocusSettings();
                    return true;
                case Key.Enter:
                    if (editing.Commit?.Invoke(editing.EditText) is { } error)
                    {
                        editing.Error = error;
                        return true;
                    }
                    _editingSetting = null;
                    editing.IsEditing = false;
                    editing.Error = null;
                    RefreshSettings();
                    editing.Refresh();
                    FocusSettings();
                    return true;
                default:
                    return false;
            }
        }

        if (SearchBox.IsFocused)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    CloseSettings();
                    return true;
                case Key.Down or Key.Enter:
                    FocusSettings();
                    SelectSetting(_settingSelected);
                    return true;
                case Key.Up or Key.PageUp or Key.PageDown:
                    return true;
                default:
                    return false;
            }
        }

        var row = SelectedSetting;
        switch (e.Key)
        {
            case Key.Escape or Key.Left:
                CloseSettings();
                return true;
            case Key.Down:
                MoveSetting(1);
                return true;
            case Key.Up when _settingSelected == NextSetting(-1, 1) && CanSearchFromSettings:
                FocusSearchFromSettings();
                return true;
            case Key.Up:
                MoveSetting(-1);
                return true;
            case Key.PageDown or Key.End:
                MoveSetting(e.Key == Key.End ? _settings.Count : 6);
                return true;
            case Key.PageUp or Key.Home:
                MoveSetting(e.Key == Key.Home ? -_settings.Count : -6);
                return true;
            case Key.Enter or Key.Space or Key.Right when row != null:
                ActivateSetting(row);
                return true;
            case Key.Back or Key.Delete when row is { Kind: SettingKind.File } && _app.Config.DataPath != null:
                _app.ChangeDataPath(null);
                RefreshSettings();
                Toast("Vaultbar finds the Bitwarden data by itself again");
                return true;
            case Key.Back when CanSearchFromSettings:
                FocusSearchFromSettings();
                if (SearchBox.Text is { Length: > 0 } text) SearchBox.Text = text[..^1];
                return true;
            case Key.W when primary:
                Dismiss();
                return true;
            case Key.L when primary:
                _app.Lock();
                return true;
            default:
                return true;
        }
    }

    /// <summary>The search box stays above the settings while there is a vault to search.</summary>
    private bool CanSearchFromSettings => _app.Vault.State == VaultState.Unlocked && _notice is null;

    private void FocusSearchFromSettings()
    {
        StopEditingSetting();
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text?.Length ?? 0;
        SearchBox.SelectionStart = SearchBox.SelectionEnd = SearchBox.CaretIndex;
    }

    /// <summary>The search was edited: the bar shows its results, as it would for any search.</summary>
    private void SearchFromSettings()
    {
        StopEditingSetting();
        _settings.Clear();
        RestoreMode(Mode.Search);
        Refresh();
    }

    private void RecordHotkey(SettingRow row, KeyEventArgs e)
    {
        var mac = OperatingSystem.IsMacOS();
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            StopEditingSetting();
            return;
        }
        if (HotkeyKeys.FromKeyPress(e.Key, e.PhysicalKey, e.KeyModifiers, mac) is not { } hotkey)
        {
            if (!IsModifier(e.Key)) row.Error = mac ? "Use a letter, a digit, F1–F20, Space or \\" : "Use a letter, a digit, F1–F24, Space or \\";
            return;
        }
        var shown = HotkeyKeys.Display(hotkey, mac);
        if (_app.ChangeHotkey(hotkey) is { } error)
        {
            row.Error = $"{shown} cannot be used: {error}";
            return;
        }
        _editingSetting = null;
        row.IsEditing = false;
        row.Error = null;
        row.Refresh();
        UpdateHints();
        Toast(ClashesWithVisualIntelligence(hotkey)
            ? $"The hotkey is now {shown}. {SettingRules.VisualIntelligenceWarning}"
            : $"The hotkey is now {shown}");
    }

    private static bool ClashesWithVisualIntelligence(Hotkey? hotkey) =>
        hotkey is { } key && SettingRules.ClashesWithVisualIntelligence(key, OperatingSystem.IsMacOS(), Environment.OSVersion.Version.Major);

    private static bool IsModifier(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    private void AddSettingsHints(List<(string[] Keys, string Label)> hints)
    {
        var row = SelectedSetting;
        if (_editingSetting is { Kind: SettingKind.Hotkey })
        {
            hints.Add((["Esc"], "Keep the current hotkey"));
            return;
        }
        if (_editingSetting != null)
        {
            hints.Add((["Enter"], "Save"));
            hints.Add((["Esc"], "Cancel"));
            return;
        }
        if (SearchBox.IsFocused)
        {
            hints.Add((["↓"], "Settings"));
            hints.Add((["Esc"], "Back"));
            return;
        }
        hints.Add((["↑", "↓"], "Select"));
        if (row is { IsEnabled: true })
        {
            hints.Add((["Enter"], row.Kind switch
            {
                SettingKind.Switch => row.IsOn ? "Turn off" : "Turn on",
                SettingKind.Hotkey => "Record",
                SettingKind.File => "Choose file",
                SettingKind.Action => "Open",
                _ => "Edit",
            }));
        }
        if (row is { Kind: SettingKind.File } && _app.Config.DataPath != null) hints.Add((["⌫"], "Find by itself"));
        hints.Add((["Esc"], "Back"));
    }

    private void OnSettingPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _app.Vault.Touch();
        if (_mode != Mode.Settings || e.Source is not StyledElement { DataContext: SettingRow row } || row == _editingSetting) return;
        StopEditingSetting();
        SelectSetting(_settings.IndexOf(row));
        ActivateSetting(row);
        e.Handled = true;
    }
}
