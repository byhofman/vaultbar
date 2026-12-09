using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Vaultbar.Platform;
using Vaultbar.Vault;

namespace Vaultbar.UI;

public partial class QuickWindow : Window
{
    private enum Mode
    {
        Message,
        Locked,
        Busy,
        Search,
        Details,
        Reprompt,
        Help,
        Settings,
        Update,
    }

    private static readonly KeyModifiers Primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private readonly AppController _app = null!;
    private readonly ObservableCollection<object> _rows = new();
    private readonly ObservableCollection<DetailRow> _details = new();
    private readonly HashSet<string> _repromptPassed = new();
    private readonly DispatcherTimer _totpTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _footerTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    private ForeignWindow? _target;
    // The item and the host the user was shown: a second Enter fills only if the page is still on that host.
    private (string ItemId, string? Page)? _fillConfirmedFor;
    private Mode _mode;
    private Mode _modeBeforeReprompt;
    private Mode _modeBeforeHelp;
    private Func<Task>? _afterReprompt;
    private VaultItem? _repromptItem;
    private VaultItem? _detailItem;
    private int _selected = -1;
    private int _detailSelected;
    private long _shownAt;

    /// <summary>The last search and when the bar closed, kept in memory for <c>keepSearchSeconds</c>; never the results.</summary>
    private string? _keptQuery;
    private long _keptAt;
    private bool _typing;

    public QuickWindow()
    {
        InitializeComponent();
    }

    public QuickWindow(AppController app) : this()
    {
        _app = app;
        Results.ItemsSource = _rows;
        Details.ItemsSource = _details;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        SearchBox.TextChanged += (_, _) =>
        {
            if (_mode == Mode.Search) Refresh();
            else if (_mode == Mode.Settings && SearchBox.IsFocused && !SearchBox.IsReadOnly) SearchFromSettings();
        };
        SearchBox.GotFocus += (_, _) =>
        {
            if (_mode != Mode.Settings) return;
            if (SelectedSetting is { } row) row.IsSelected = false;
            UpdateHints();
        };
        SearchBox.LostFocus += (_, _) =>
        {
            if (_mode == Mode.Settings) UpdateHints();
        };
        Results.AddHandler(PointerPressedEvent, OnResultPointerPressed, RoutingStrategies.Bubble);
        Details.AddHandler(PointerPressedEvent, OnDetailPointerPressed, RoutingStrategies.Bubble);
        SettingsList.ItemsSource = _settings;
        SettingsList.AddHandler(PointerPressedEvent, OnSettingPointerPressed, RoutingStrategies.Bubble);
        _app.Vault.QuickUnlockChanged += () => Dispatcher.UIThread.Post(() =>
        {
            if (_mode == Mode.Settings) RefreshSettings();
        });
        Deactivated += (_, _) =>
        {
            if (_typing || _picking || _notice != null || _mode == Mode.Busy || Environment.TickCount64 - _shownAt < 400) return;
            Dismiss();
        };
        _totpTimer.Tick += (_, _) =>
        {
            foreach (var row in _details.Where(r => r.IsTotp)) row.Refresh();
        };
        _footerTimer.Tick += (_, _) =>
        {
            _footerTimer.Stop();
            UpdateFooter();
        };
        Opened += (_, _) =>
        {
            if (ActualTransparencyLevel == WindowTransparencyLevel.None && Frame.Margin != default)
            {
                Frame.Margin = new Thickness(0);
                Frame.CornerRadius = new CornerRadius(0);
                Width -= 32;
            }
        };
    }

    /// <param name="settings">Opens on the settings page, which Esc leaves for what the bar would have shown.</param>
    public void Present(ForeignWindow? target, bool settings = false)
    {
        _target = target;
        _fillConfirmedFor = null;
        _repromptPassed.Clear();
        _afterReprompt = null;
        var restored = TakeKeptQuery();
        SearchBox.Text = restored ?? "";
        PasswordBox.Text = "";
        CloseDetails();
        UpdateMode();
        if (settings) OpenSettings();
        PlaceOnScreen(target);
        Show();
        if (_app.Config.HideFromScreenCapture) _app.Platform.ExcludeFromCapture(this, true);
        Activate();
        _app.Platform.AfterShow();
        _shownAt = Environment.TickCount64;
        _app.Vault.Touch();
        Dispatcher.UIThread.Post(FocusInput, DispatcherPriority.Input);
        // Selected, so typing replaces it.
        if (restored != null) Dispatcher.UIThread.Post(SearchBox.SelectAll, DispatcherPriority.Input);
        if (_mode == Mode.Locked && _app.Vault.CanQuickUnlock)
            Dispatcher.UIThread.Post(() => _ = QuickUnlockAsync(), DispatcherPriority.Background);
    }

    public void Dismiss()
    {
        _notice = null;
        StopEditingSetting();
        Hide();
        _app.Platform.AfterHide();
        KeepQuery();
        SearchBox.Text = "";
        PasswordBox.Text = "";
        ForgetItems();
        _app.OnBarHidden();
    }

    private void KeepQuery()
    {
        var query = SearchBox.Text;
        var keep = _app.Config.KeepSearchSeconds > 0 && _mode is Mode.Search or Mode.Details && !string.IsNullOrWhiteSpace(query)
                   && _app.Vault.State == VaultState.Unlocked;
        _keptQuery = keep ? query : null;
        _keptAt = Environment.TickCount64;
    }

    /// <returns>The kept search if the bar was closed no longer than <c>keepSearchSeconds</c> ago and the vault is still unlocked.</returns>
    private string? TakeKeptQuery()
    {
        var query = _keptQuery;
        _keptQuery = null;
        var seconds = _app.Config.KeepSearchSeconds;
        return query != null && seconds > 0 && _app.Vault.State == VaultState.Unlocked
               && Environment.TickCount64 - _keptAt <= seconds * 1000L
            ? query
            : null;
    }

    public void OnVaultChanged()
    {
        if (_app.Vault.State != VaultState.Unlocked)
        {
            ForgetItems();
            _keptQuery = null;
        }
        if (!IsVisible) return;
        if (_mode is Mode.Settings or Mode.Update)
        {
            if (_mode == Mode.Update) return;
            var searching = SearchBox.IsFocused;
            SetMode(Mode.Settings);
            if (searching && !SearchBox.IsVisible) FocusSettings();
            RefreshSettings();
            return;
        }
        if (_mode is Mode.Search or Mode.Details or Mode.Reprompt or Mode.Help && _app.Vault.State == VaultState.Unlocked)
        {
            if (_mode == Mode.Search) Refresh();
            UpdateFooter();
            return;
        }
        if (_mode != Mode.Busy) UpdateMode();
    }

    /// <summary>Drops every reference to items and revealed values, so locking leaves none of them reachable.</summary>
    private void ForgetItems()
    {
        CloseDetails();
        _rows.Clear();
        _selected = -1;
        _repromptPassed.Clear();
        _repromptItem = null;
        _afterReprompt = null;
    }

    private void PlaceOnScreen(ForeignWindow? target)
    {
        var anchor = _app.Platform.AnchorPoint(target);
        var screen = (anchor is { } p ? Screens.ScreenFromPoint(p) : null) ?? Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null) return;
        var area = screen.WorkingArea;
        var width = (int)(Width * screen.Scaling);
        Position = new PixelPoint(area.X + (area.Width - width) / 2, area.Y + (int)(area.Height * 0.18));
    }

    private (string Title, string Body, Action? OnEnter)? _notice;

    /// <summary>
    /// A message the bar shows before anything else until it closes, which losing focus does not do: one that asks for a
    /// system setting has the user switch to System Settings and back. With onEnter, Enter runs it.
    /// </summary>
    public void ShowNotice(string title, string body, Action? onEnter = null)
    {
        _notice = (title, body, onEnter);
        if (IsVisible) UpdateMode();
    }

    private void UpdateMode()
    {
        var vault = _app.Vault;
        if (_notice is { } notice)
        {
            SetMode(Mode.Message);
            ShowMessage(notice.Title, notice.Body);
            return;
        }
        switch (vault.State)
        {
            case VaultState.Unlocked:
                SetMode(Mode.Search);
                Refresh();
                break;
            case VaultState.Locked:
                SetMode(Mode.Locked);
                ShowMessage($"Unlock {vault.Email}", vault.CanQuickUnlock
                    ? $"Use {vault.QuickUnlock!.Name}, or enter your Bitwarden master password."
                    : vault.QuickUnlockSetting == QuickUnlockSetting.On
                        ? $"Enter your Bitwarden master password once; after that {vault.QuickUnlock!.Name} unlocks until Vaultbar quits."
                        : "Enter your Bitwarden master password. Vaultbar reads the vault that the Bitwarden desktop app keeps on this device.");
                break;
            case VaultState.Error:
                SetMode(Mode.Message);
                ShowMessage("Cannot read your vault", VaultErrorText.For(vault.Error ?? VaultError.Unreadable, storePath: vault.StorePath));
                break;
            default:
                SetMode(Mode.Message);
                ShowMessage("Bitwarden desktop not found",
                    "Vaultbar works on top of the Bitwarden desktop app. Install it, log in once, and keep it syncing. Looked in:\n"
                    + string.Join("\n", DesktopStore.CandidatePaths()));
                break;
        }
    }

    private void SetMode(Mode mode)
    {
        _mode = mode;
        var passwordInput = mode is Mode.Locked or Mode.Reprompt || mode == Mode.Busy && PasswordBox.IsVisible;
        var searchFromSettings = mode == Mode.Settings && CanSearchFromSettings;
        SearchBox.IsVisible = !passwordInput && mode != Mode.Update && (mode != Mode.Settings || searchFromSettings);
        HeaderTitle.IsVisible = mode == Mode.Update || mode == Mode.Settings && !searchFromSettings;
        HeaderTitle.Text = mode == Mode.Update ? "Updates" : "Settings";
        UpdatePanel.IsVisible = mode == Mode.Update;
        SettingsScroll.IsVisible = mode == Mode.Settings;
        PasswordBox.IsVisible = passwordInput;
        SearchBox.IsReadOnly = mode != Mode.Search && !searchFromSettings;
        PasswordBox.IsReadOnly = mode == Mode.Busy;
        ResultsScroll.IsVisible = mode == Mode.Search && _rows.Count > 0;
        DetailsPanel.IsVisible = mode == Mode.Details;
        HelpPanel.IsVisible = mode == Mode.Help;
        MessagePanel.IsVisible = mode is Mode.Message or Mode.Locked or Mode.Reprompt or Mode.Busy
                                 || mode == Mode.Search && _rows.Count == 0;
        var locked = passwordInput || mode == Mode.Message;
        HeaderIcon.Data = ResultRow.Resource(locked ? "IconLock" : mode == Mode.Settings ? "IconSettings" : mode == Mode.Update ? "IconUpdate" : "IconSearch");
        HeaderIcon.Classes.Set("locked", locked);
        if (mode != Mode.Busy) MessageError.IsVisible = false;
        PasswordBox.Watermark = "Master password";
        if (mode == Mode.Details) _totpTimer.Start();
        else _totpTimer.Stop();
        UpdateHints();
        UpdateFooter();
    }

    private void FocusInput()
    {
        if (_mode == Mode.Settings) FocusSettings();
        else if (_mode == Mode.Update) UpdateNotesScroll.Focus();
        else if (PasswordBox.IsVisible) PasswordBox.Focus();
        else SearchBox.Focus();
    }

    private void ShowMessage(string title, string body)
    {
        MessageTitle.Text = title;
        MessageBody.Text = body;
        MessageBody.IsVisible = body.Length > 0;
    }

    private bool BlockedByTheSystem =>
        _notice is null && OperatingSystem.IsMacOS() && _app.Vault is { State: VaultState.Error, Error: VaultError.AccessDenied };

    private void ShowError(string error)
    {
        MessageError.Text = error;
        MessageError.IsVisible = true;
    }

    private void Refresh()
    {
        var vault = _app.Vault;
        var query = SearchBox.Text ?? "";
        _rows.Clear();
        var items = vault.Items;

        if (string.IsNullOrWhiteSpace(query))
        {
            var seen = new HashSet<string>();
            void Section(string title, IEnumerable<VaultItem> source, int max)
            {
                var list = new List<VaultItem>();
                foreach (var item in source)
                {
                    if (list.Count >= max) break;
                    if (seen.Add(item.Id)) list.Add(item);
                }
                if (list.Count == 0) return;
                _rows.Add(new HeaderRow(title));
                foreach (var item in list) _rows.Add(MakeRow(item));
            }

            var context = string.IsNullOrEmpty(_target?.App) ? "" : $" for {_target!.App}";
            Section($"SUGGESTED{context.ToUpperInvariant()}", Matcher.Suggest(items, _target, vault.UriMatch, _app.Usage), 4);
            Section("FAVORITES", items.Where(i => i.Favorite).OrderByDescending(i => _app.Usage.Boost(i.Id)), 6);
            Section("RECENTLY USED", _app.Usage.Recent(items), 6);
            if (_rows.Count == 0)
                ShowMessage($"Search {items.Count} items", "Type a name, username or website.");
        }
        else
        {
            foreach (var item in Matcher.Search(items, query, _app.Usage)) _rows.Add(MakeRow(item));
            if (Matcher.AsksForSettings(query))
            {
                _rows.Add(new HeaderRow("VAULTBAR"));
                _rows.Add(new ActionRow("Settings", $"Hotkey, lock, clipboard and more · {KeyCaps.Primary} ,", "IconSettings", OpenSettings));
            }
            if (Matcher.AsksForUpdate(query))
            {
                if (!Matcher.AsksForSettings(query)) _rows.Add(new HeaderRow("VAULTBAR"));
                _rows.Add(new ActionRow(UpdateActionTitle, UpdateActionSubtitle, "IconUpdate", _app.ShowUpdate));
            }
            if (_rows.Count == 0) ShowMessage($"No items match “{query.Trim()}”", "Search matches names, usernames, websites and folders.");
        }

        ResultsScroll.IsVisible = _rows.Count > 0;
        MessagePanel.IsVisible = _rows.Count == 0;
        MessageError.IsVisible = false;
        _selected = -1;
        Select(NextResult(-1, 1));
        UpdateHints();
        ResultsScroll.Offset = default;
    }

    private ResultRow MakeRow(VaultItem item)
    {
        var row = new ResultRow(item);
        if (_app.Config.ShowFavicons && _app.Vault.ShowFavicons && item.Type == ItemType.Login && item.IconHost is { } host)
            _ = LoadIconAsync(row, host);
        return row;
    }

    private async Task LoadIconAsync(ResultRow row, string host)
    {
        var icon = await _app.Icons.GetAsync(host);
        if (icon != null) row.Icon = icon;
    }

    private VaultItem? SelectedItem => _selected >= 0 && _selected < _rows.Count && _rows[_selected] is ResultRow r ? r.Item : null;
    private ActionRow? SelectedAction => _selected >= 0 && _selected < _rows.Count ? _rows[_selected] as ActionRow : null;

    private int NextResult(int from, int direction)
    {
        for (var i = from + direction; i >= 0 && i < _rows.Count; i += direction)
            if (_rows[i] is ResultRow or ActionRow) return i;
        return -1;
    }

    private void Select(int index)
    {
        if (_fillConfirmedFor != null)
        {
            _fillConfirmedFor = null;
            UpdateFooter();
        }
        if (index < 0) return;
        if (_selected >= 0 && _selected < _rows.Count) SetSelected(_rows[_selected], false);
        _selected = index;
        SetSelected(_rows[index], true);
        var target = index == NextResult(-1, 1) ? 0 : index;
        Dispatcher.UIThread.Post(() => Results.ContainerFromIndex(target)?.BringIntoView(), DispatcherPriority.Loaded);
        UpdateHints();
    }

    private static void SetSelected(object row, bool selected)
    {
        if (row is ResultRow result) result.IsSelected = selected;
        else if (row is ActionRow action) action.IsSelected = selected;
    }

    private void Move(int steps)
    {
        var direction = Math.Sign(steps);
        var index = _selected;
        for (var i = 0; i < Math.Abs(steps); i++)
        {
            var next = NextResult(index, direction);
            if (next < 0) break;
            index = next;
        }
        Select(index);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        _app.Vault.Touch();
        var mods = e.KeyModifiers;
        var primary = mods.HasFlag(Primary);
        var shift = mods.HasFlag(KeyModifiers.Shift);
        var alt = mods.HasFlag(KeyModifiers.Alt);

        if (e.Key == Key.OemComma && primary && _mode != Mode.Busy && _editingSetting is null)
        {
            if (_mode is Mode.Settings or Mode.Update) CloseSettings();
            else OpenSettings();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _mode is not (Mode.Details or Mode.Reprompt or Mode.Search or Mode.Help or Mode.Settings or Mode.Update))
        {
            Dismiss();
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.F1 || e.Key == Key.OemQuestion && primary) && _mode is Mode.Search or Mode.Details or Mode.Help)
        {
            if (_mode == Mode.Help) RestoreMode(_modeBeforeHelp);
            else ShowHelp();
            e.Handled = true;
            return;
        }

        switch (_mode)
        {
            case Mode.Help:
                if (e.Key is Key.Escape or Key.Left or Key.Back or Key.Enter) RestoreMode(_modeBeforeHelp);
                e.Handled = true;
                break;
            case Mode.Busy:
                e.Handled = true;
                break;
            case Mode.Settings:
                e.Handled = HandleSettingsKey(e, primary);
                break;
            case Mode.Update:
                e.Handled = HandleUpdateKey(e, primary);
                break;
            case Mode.Message:
                if (e.Key == Key.Enter)
                {
                    if (_notice?.OnEnter is { } onEnter) onEnter();
                    else if (BlockedByTheSystem) _app.Platform.OpenVaultAccessSettings(_app.Vault.StorePath);
                    Dismiss();
                }
                break;
            case Mode.Locked:
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    _ = UnlockAsync();
                }
                else if (e.Key == QuickUnlockRetryKey && primary && _app.Vault.CanQuickUnlock)
                {
                    e.Handled = true;
                    _ = QuickUnlockAsync();
                }
                break;
            case Mode.Reprompt:
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    _repromptItem = null;
                    _afterReprompt = null;
                    PasswordBox.Text = "";
                    RestoreMode(_modeBeforeReprompt);
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    _ = RepromptAsync();
                }
                break;
            case Mode.Search:
                e.Handled = HandleSearchKey(e.Key, primary, shift, alt);
                break;
            case Mode.Details:
                e.Handled = HandleDetailsKey(e.Key, primary, shift, alt);
                break;
        }
    }

    private bool HandleSearchKey(Key key, bool primary, bool shift, bool alt)
    {
        var item = SelectedItem;
        switch (key)
        {
            case Key.Escape:
                if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
                else Dismiss();
                return true;
            case Key.Down:
                Move(1);
                return true;
            case Key.Up:
                Move(-1);
                return true;
            case Key.PageDown:
                Move(6);
                return true;
            case Key.PageUp:
                Move(-6);
                return true;
            case Key.Tab:
            case Key.Right when SearchBox.CaretIndex >= (SearchBox.Text?.Length ?? 0) && SearchBox.SelectionStart == SearchBox.SelectionEnd:
                if (item != null) _ = OpenDetailsAsync(item);
                else SelectedAction?.Run();
                return true;
            case Key.Enter when SelectedAction is { } action:
                action.Run();
                return true;
            case Key.Enter when item != null:
                // Alt+Enter is 1Password's "open the website"; Ctrl+Enter is the Bitwarden-style one.
                if (primary || alt) OpenUrl(item);
                else if (shift) _ = FillAsync(item, passwordOnly: true);
                else _ = DefaultActionAsync(item);
                return true;
            case Key.C when primary && item != null && SearchBox.SelectionStart == SearchBox.SelectionEnd:
                _ = CopyAsync(item, alt ? item.TotpCopy : shift ? item.SecondaryCopy : item.PrimaryCopy);
                return true;
            case Key.U when primary && shift && item != null:
                _ = CopyAsync(item, item.WebsiteCopy);
                return true;
            case Key.U when primary && item != null:
                _ = CopyAsync(item, item.UsernameCopy);
                return true;
            case Key.P when primary && item != null:
                _ = CopyAsync(item, item.PasswordCopy);
                return true;
            case Key.T when primary && item != null:
                _ = CopyAsync(item, item.TotpCopy);
                return true;
            case Key.O when primary && shift && item != null:
                OpenInWebVault(item);
                return true;
            case Key.O when primary && item != null:
                OpenUrl(item);
                return true;
            case Key.L when primary:
                _app.Lock();
                return true;
            case Key.W when primary:
                Dismiss();
                return true;
            default:
                return false;
        }
    }

    private bool HandleDetailsKey(Key key, bool primary, bool shift, bool alt)
    {
        var row = _detailSelected >= 0 && _detailSelected < _details.Count ? _details[_detailSelected] : null;
        switch (key)
        {
            case Key.Escape or Key.Left or Key.Back:
                CloseDetails();
                RestoreMode(Mode.Search);
                return true;
            case Key.Down:
                SelectDetail(Math.Min(_detailSelected + 1, _details.Count - 1));
                return true;
            case Key.Up:
                SelectDetail(Math.Max(_detailSelected - 1, 0));
                return true;
            case Key.Space when row is { IsSecret: true }:
                row.Revealed = !row.Revealed;
                return true;
            case Key.Enter when row != null && primary && row.Field.Kind == FieldKind.Url:
                if (WebAddress.From(row.Field.Value()) is { } url)
                {
                    _app.Platform.OpenUrl(url);
                    Dismiss();
                }
                else
                {
                    Toast("Only web addresses can be opened");
                }
                return true;
            case Key.Enter when row != null:
            case Key.C when primary && !shift && !alt && row != null:
                _ = CopyFieldAsync(row);
                return true;
            case Key.C when primary && _detailItem != null:
                _ = CopyAsync(_detailItem, alt ? _detailItem.TotpCopy : _detailItem.SecondaryCopy);
                return true;
            case Key.U when primary && shift && _detailItem != null:
                _ = CopyAsync(_detailItem, _detailItem.WebsiteCopy);
                return true;
            case Key.O when primary && shift && _detailItem != null:
                OpenInWebVault(_detailItem);
                return true;
            case Key.O when primary && _detailItem != null:
                OpenUrl(_detailItem);
                return true;
            case Key.L when primary:
                _app.Lock();
                return true;
            default:
                return true;
        }
    }

    private async Task DefaultActionAsync(VaultItem item)
    {
        switch (item.Type)
        {
            case ItemType.Login:
                await FillAsync(item, passwordOnly: false);
                break;
            case ItemType.SecureNote:
                await CopyAsync(item, item.PrimaryCopy);
                break;
            default:
                await OpenDetailsAsync(item);
                break;
        }
    }

    private async Task RunGuardedAsync(VaultItem item, bool sensitive, Func<Task> action)
    {
        if (!sensitive || !item.Reprompt || _repromptPassed.Contains(item.Id))
        {
            await action();
            return;
        }

        // Enrolled is enough: the check signs the challenge and verifies it against the open key, needing nothing stored.
        if (_app.Config.RepromptWithQuickUnlock && _app.Vault.QuickUnlockSetting == QuickUnlockSetting.On)
        {
            var before = _mode;
            SetMode(Mode.Busy);
            ShowMessage($"“{item.Name}” is protected", $"Confirm with {_app.Vault.QuickUnlock!.Name}.");
            var status = await _app.Vault.VerifyWithQuickUnlockAsync();
            BringBack();
            RestoreMode(before);
            if (status == QuickUnlockStatus.Success)
            {
                _repromptPassed.Add(item.Id);
                await action();
                return;
            }
        }

        _repromptItem = item;
        _afterReprompt = action;
        _modeBeforeReprompt = _mode;
        PasswordBox.Text = "";
        SetMode(Mode.Reprompt);
        ShowMessage($"“{item.Name}” is protected", "Re-enter your master password to use this item.");
        FocusInput();
    }

    private Task CopyAsync(VaultItem item, CopyAction? action)
    {
        if (action is null)
        {
            Toast("Nothing to copy for this item");
            return Task.CompletedTask;
        }
        return RunGuardedAsync(item, action.Sensitive, async () =>
        {
            string? value;
            try
            {
                value = action.Value();
            }
            catch (Exception ex)
            {
                Log.Write($"copy: {Log.Shape(ex)}");
                Toast($"Could not read {action.Label.ToLowerInvariant()}");
                return;
            }
            if (string.IsNullOrEmpty(value))
            {
                Toast($"{action.Label} is empty");
                return;
            }

            _app.Usage.Record(item.Id);
            var clearing = _app.CopyAsync(value, action.Sensitive);
            var seconds = _app.Config.ClipboardClearSeconds;
            Toast(action.Sensitive && seconds > 0 ? $"{action.Label} copied · clears in {seconds}s" : $"{action.Label} copied");
            if (_app.Config.HideAfterCopy) DismissSoon();
            await clearing;
        });
    }

    private Task CopyFieldAsync(DetailRow row)
    {
        var item = _detailItem;
        if (item is null) return Task.CompletedTask;
        var sensitive = row.Field.Kind is FieldKind.Secret or FieldKind.Totp or FieldKind.Multiline;
        return CopyAsync(item, new CopyAction(row.Label, row.Field.Value, sensitive));
    }

    private static string CopyPasswordKeys => $"{KeyCaps.Primary}+{KeyCaps.Shift}+C";

    private Task FillAsync(VaultItem item, bool passwordOnly)
    {
        var unavailable = _app.Platform.AutoTypeUnavailableReason(_target);
        // A fill that cannot run never copies the password by itself: the user decides whether it goes on the clipboard (L2).
        if (unavailable != null && _app.Platform.AutoTypeNeedsPermission)
        {
            ShowNotice("Vaultbar needs Accessibility to type",
                "Press Enter to open System Settings › Privacy & Security › Accessibility, switch on Vaultbar, then try again."
                + (item.HasPassword ? $" Until then {CopyPasswordKeys} copies the password." : ""),
                _app.Platform.OpenAutoTypePermissionSettings);
            return Task.CompletedTask;
        }
        if (unavailable != null)
        {
            Toast(item.HasPassword ? $"Can't auto-type ({unavailable}) · {CopyPasswordKeys} copies the password" : $"Can't auto-type ({unavailable})");
            return Task.CompletedTask;
        }

        if (_target is { IsBrowser: true })
        {
            _target = _target with { Address = _app.Platform.BrowserAddress(_target) };
            var page = _target.Address is { } address ? UriRules.HostOf(address) ?? address : null;
            if (Matcher.FillNeedsConfirmation(item, _target, _app.Vault.UriMatch) && _fillConfirmedFor != (item.Id, page))
            {
                _fillConfirmedFor = (item.Id, page);
                Toast(page is null
                    ? $"Can't read the address in {_target.App} · Enter again to fill anyway"
                    : $"{page} is not a website of this item · Enter again to fill there", sticky: true);
                return Task.CompletedTask;
            }
        }

        _fillConfirmedFor = null;
        return RunGuardedAsync(item, true, async () =>
        {
            var template = passwordOnly ? "{PASSWORD}" : _app.Config.AutotypeSequence;
            var steps = AutoTypeSequence.Build(template, item.Username, item.Password, item.CurrentTotp);
            _app.Usage.Record(item.Id);
            _typing = true;
            AutoTypeResult result;
            try
            {
                result = await _app.Platform.AutoTypeAsync(_target, steps, Hide);
            }
            catch (Exception ex) when (ex is ExternalException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                Log.Write($"autotype: {Log.Shape(ex)}");
                result = AutoTypeResult.TargetNotFocused;
            }
            finally
            {
                _typing = false;
            }

            switch (result)
            {
                case AutoTypeResult.TargetNotFocused:
                    Present(_target);
                    Toast($"Couldn't switch back to the previous window · {CopyPasswordKeys} copies the password");
                    return;
                case AutoTypeResult.Interrupted:
                    Present(_target);
                    Toast("Stopped typing: another window took focus");
                    return;
            }

            // The code is read before the bar closes: closing it locks the vault when the timeout is "Immediately".
            var code = _app.Config.CopyTotpAfterFill && item.HasTotp && !template.Contains("{TOTP}", StringComparison.OrdinalIgnoreCase)
                ? item.CurrentTotp()
                : null;
            var copying = code is null ? Task.CompletedTask : _app.CopyAsync(code, true);
            Dismiss();
            await copying;
        });
    }

    private void OpenUrl(VaultItem item)
    {
        if (item.LaunchUrl is not { } url)
        {
            Toast("This item has no website");
            return;
        }
        _app.Usage.Record(item.Id);
        _app.Platform.OpenUrl(url);
        Dismiss();
    }

    private void OpenInWebVault(VaultItem item)
    {
        if (WebAddress.ForWebVaultItem(_app.Vault.WebVaultUrl, item.Id) is not { } address)
        {
            Toast("No web vault address configured");
            return;
        }
        _app.Platform.OpenUrl(address);
        Dismiss();
    }

    private void RestoreMode(Mode mode)
    {
        SetMode(mode);
        ResultsScroll.IsVisible = mode == Mode.Search && _rows.Count > 0;
        MessagePanel.IsVisible = mode == Mode.Search && _rows.Count == 0;
        FocusInput();
    }

    private void BringBack()
    {
        if (!IsVisible) return;
        Activate();
        _app.Platform.AfterShow();
    }

    private void ShowHelp()
    {
        _modeBeforeHelp = _mode;
        var (mod, opt, shift) = (KeyCaps.Primary, KeyCaps.Option, KeyCaps.Shift);
        (string[] Keys, string Label)[] rows =
        [
            (["Enter"], "Fill login · copy note · open details"),
            ([shift, "Enter"], "Fill password only"),
            ([mod, "C"], "Copy username, card number or note"),
            ([mod, shift, "C"], "Copy password or security code"),
            ([mod, opt, "C"], "Copy one-time code"),
            ([mod, "P"], "Copy password, as in Bitwarden"),
            ([mod, "U"], "Copy username, as in Bitwarden"),
            ([mod, "T"], "Copy one-time code, as in Bitwarden"),
            ([mod, shift, "U"], "Copy website"),
            ([mod, "O"], $"Open website (also {mod} Enter, {opt} Enter)"),
            ([mod, shift, "O"], "Open in Bitwarden web vault"),
            (["Tab"], "Item details"),
            (["Space"], "Reveal hidden field (details)"),
            ([mod, "L"], "Lock"),
            ([mod, "W"], "Close"),
            ([mod, ","], "Settings"),
            (["Esc"], "Back, clear search, close"),
            (["F1"], $"Keyboard shortcuts (also {mod} /)"),
        ];

        HelpList.Children.Clear();
        foreach (var (keys, label) in rows)
        {
            var line = new DockPanel { Margin = new Thickness(0, 2) };
            var group = KeyCaps.Draw(keys);
            group.Width = 128;
            line.Children.Add(group);
            line.Children.Add(new TextBlock { Text = label, Classes = { "hint" }, VerticalAlignment = VerticalAlignment.Center });
            HelpList.Children.Add(line);
        }
        SetMode(Mode.Help);
        MessagePanel.IsVisible = false;
    }

    // The macOS application menu takes Cmd+H for Hide before the window sees it.
    private static Key QuickUnlockRetryKey => OperatingSystem.IsMacOS() ? Key.R : Key.H;

    private async Task QuickUnlockAsync()
    {
        if (_mode != Mode.Locked || _app.Vault.QuickUnlock is not { } provider) return;
        SetMode(Mode.Busy);
        PasswordBox.IsVisible = false;
        SearchBox.IsVisible = true;
        ShowMessage($"Unlock {_app.Vault.Email}", $"Waiting for {provider.Name}…");
        var (_, error) = await _app.Vault.QuickUnlockAsync();
        BringBack();
        UpdateMode();
        if (error is { } code) ShowError(VaultErrorText.For(code, _app.Vault.QuickUnlock?.Name));
        FocusInput();
    }

    private async Task OfferQuickUnlockAsync()
    {
        if (_app.Vault.QuickUnlock is not { } provider || !await _app.Vault.ShouldOfferQuickUnlockAsync()) return;
        SetMode(Mode.Busy);
        ShowMessage($"Set up {provider.Name}", $"Confirm with {provider.Name} to unlock Vaultbar without your master password from now on.");
        var status = await _app.Vault.SetUpQuickUnlockAsync();
        BringBack();
        UpdateMode();
        FocusInput();
        Toast(status switch
        {
            QuickUnlockStatus.Success => $"{provider.Name} is set up",
            QuickUnlockStatus.Canceled => $"{provider.Name} skipped · turn it on from the tray menu",
            _ => $"Could not set up {provider.Name}",
        });
    }

    private Task OpenDetailsAsync(VaultItem item) => RunGuardedAsync(item, item.Reprompt, () =>
    {
        _detailItem = item;
        _details.Clear();
        foreach (var field in item.GetFields()) _details.Add(new DetailRow(field));
        DetailTitle.Text = item.Name;
        DetailSubtitle.Text = string.Join(" · ", new[] { item.Subtitle, item.Folder }.Where(s => !string.IsNullOrEmpty(s)));
        _detailSelected = -1;
        SetMode(Mode.Details);
        SelectDetail(0);
        DetailsScroll.Offset = default;
        return Task.CompletedTask;
    });

    private void CloseDetails()
    {
        _detailItem = null;
        _details.Clear();
        _totpTimer.Stop();
    }

    private void SelectDetail(int index)
    {
        if (index < 0 || index >= _details.Count) return;
        if (_detailSelected >= 0 && _detailSelected < _details.Count) _details[_detailSelected].IsSelected = false;
        _detailSelected = index;
        _details[index].IsSelected = true;
        Dispatcher.UIThread.Post(() => Details.ContainerFromIndex(index)?.BringIntoView(), DispatcherPriority.Loaded);
        UpdateHints();
    }

    private async Task UnlockAsync()
    {
        var password = PasswordBox.Text ?? "";
        if (password.Length == 0) return;
        SetMode(Mode.Busy);
        ShowMessage("Unlocking…", "");
        var error = await _app.Vault.UnlockAsync(password);
        PasswordBox.Text = "";
        if (error != null)
        {
            UpdateMode();
            ShowError(VaultErrorText.For(error.Value));
            FocusInput();
            return;
        }
        UpdateMode();
        FocusInput();
        await OfferQuickUnlockAsync();
    }

    private async Task RepromptAsync()
    {
        var password = PasswordBox.Text ?? "";
        if (password.Length == 0 || _repromptItem is null) return;
        var item = _repromptItem;
        SetMode(Mode.Busy);
        var ok = await _app.Vault.VerifyMasterPasswordAsync(password);
        PasswordBox.Text = "";
        if (!ok)
        {
            SetMode(Mode.Reprompt);
            ShowError(VaultErrorText.For(VaultError.WrongPassword));
            FocusInput();
            return;
        }

        _repromptPassed.Add(item.Id);
        _repromptItem = null;
        var action = _afterReprompt;
        _afterReprompt = null;
        RestoreMode(_modeBeforeReprompt);
        if (action != null) await action();
    }

    private void DismissSoon()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (IsVisible) Dismiss();
        };
        timer.Start();
    }

    private void Toast(string text, bool sticky = false)
    {
        FooterText.Text = text;
        FooterText.IsVisible = true;
        Hints.IsVisible = false;
        _footerTimer.Stop();
        if (!sticky) _footerTimer.Start();
    }

    private void UpdateFooter()
    {
        if (!_footerTimer.IsEnabled)
        {
            FooterText.IsVisible = false;
            Hints.IsVisible = true;
        }
        var vault = _app.Vault;
        HeaderStatus.Text = _mode is Mode.Search or Mode.Details && vault.State == VaultState.Unlocked
            ? $"{vault.Items.Count} items{(vault.LastSync is { } s ? " · synced " + Ago(s) : "")}"
            : _app.HotkeyError != null && _mode == Mode.Locked ? "Global hotkey unavailable" : "";
        if (_mode == Mode.Search && UpdateWaiting is { } waiting) HeaderStatus.Text += (HeaderStatus.Text.Length > 0 ? " · " : "") + waiting;
        ToolTip.SetTip(HeaderStatus, _app.HotkeyError);
    }

    private static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.UtcNow - t;
        return d.TotalMinutes < 1 ? "just now"
            : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago"
            : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago"
            : $"{(int)d.TotalDays} d ago";
    }

    private void UpdateHints()
    {
        var (mod, opt, shift) = (KeyCaps.Primary, KeyCaps.Option, KeyCaps.Shift);
        var hints = new List<(string[] Keys, string Label)>();
        var item = SelectedItem;

        switch (_mode)
        {
            case Mode.Locked:
                hints.Add((["Enter"], "Unlock"));
                if (_app.Vault.CanQuickUnlock) hints.Add(([mod, QuickUnlockRetryKey.ToString()], _app.Vault.QuickUnlock!.Name));
                hints.Add((["Esc"], "Close"));
                break;
            case Mode.Help:
                hints.Add((["Esc"], "Back"));
                break;
            case Mode.Reprompt:
                hints.Add((["Enter"], "Confirm"));
                hints.Add((["Esc"], "Cancel"));
                break;
            case Mode.Search when item != null:
                switch (item.Type)
                {
                    case ItemType.Login:
                        hints.Add((["Enter"], "Fill"));
                        if (item.Username.Length > 0) hints.Add(([mod, "C"], "Username"));
                        if (item.HasPassword) hints.Add(([mod, shift, "C"], "Password"));
                        if (item.HasTotp) hints.Add(([mod, opt, "C"], "Code"));
                        break;
                    case ItemType.SecureNote:
                        hints.Add((["Enter"], "Copy note"));
                        break;
                    default:
                        hints.Add((["Enter"], "Details"));
                        if (item.PrimaryCopy is { } p) hints.Add(([mod, "C"], p.Label));
                        break;
                }
                hints.Add((["Tab"], "Details"));
                break;
            case Mode.Search when SelectedAction != null:
                hints.Add((["Enter"], "Open"));
                hints.Add((["→"], "Open"));
                break;
            case Mode.Search:
                hints.Add((["F1"], "Shortcuts"));
                hints.Add((["Esc"], "Close"));
                break;
            case Mode.Details:
                hints.Add((["Enter"], "Copy"));
                if (_detailSelected >= 0 && _detailSelected < _details.Count && _details[_detailSelected].IsSecret)
                    hints.Add((["Space"], "Reveal"));
                if (_detailSelected >= 0 && _detailSelected < _details.Count && _details[_detailSelected].Field.Kind == FieldKind.Url)
                    hints.Add(([mod, "Enter"], "Open"));
                hints.Add((["Esc"], "Back"));
                break;
            case Mode.Message:
                if (_notice?.OnEnter != null || BlockedByTheSystem) hints.Add((["Enter"], "Open System Settings"));
                hints.Add(([mod, ","], "Settings"));
                hints.Add((["Esc"], "Close"));
                break;
            case Mode.Settings:
                AddSettingsHints(hints);
                break;
            case Mode.Update:
                AddUpdateHints(hints);
                break;
        }

        Hints.Children.Clear();
        foreach (var (keys, label) in hints)
        {
            var group = KeyCaps.Draw(keys);
            group.Children.Add(new TextBlock { Text = label, Classes = { "hint" }, Margin = new Thickness(4, 0, 0, 0) });
            Hints.Children.Add(group);
        }
        if (_mode == Mode.Search) AddHintIfItFits([KeyCaps.Primary, ","], "Settings");
    }

    private void AddHintIfItFits(string[] keys, string label)
    {
        var group = KeyCaps.Draw(keys);
        group.Children.Add(new TextBlock { Text = label, Classes = { "hint" }, Margin = new Thickness(4, 0, 0, 0) });
        Hints.Children.Add(group);
        var available = Width - Frame.Margin.Left - Frame.Margin.Right - 2 - 40;
        Hints.Measure(Size.Infinity);
        if (Hints.DesiredSize.Width > available) Hints.Children.Remove(group);
    }

    private void OnResultPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _app.Vault.Touch();
        if (_mode != Mode.Search) return;
        if (e.Source is StyledElement { DataContext: ActionRow action })
        {
            Select(_rows.IndexOf(action));
            action.Run();
            e.Handled = true;
            return;
        }
        if (e.Source is not StyledElement { DataContext: ResultRow row }) return;
        var index = _rows.IndexOf(row);
        if (index < 0) return;
        Select(index);
        if (e.ClickCount >= 2) _ = DefaultActionAsync(row.Item);
        e.Handled = true;
    }

    private void OnDetailPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _app.Vault.Touch();
        if (_mode != Mode.Details || e.Source is not StyledElement { DataContext: DetailRow row }) return;
        SelectDetail(_details.IndexOf(row));
        if (e.ClickCount >= 2) _ = CopyFieldAsync(row);
        e.Handled = true;
    }
}
