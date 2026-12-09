using Avalonia.Input;
using Avalonia.Threading;
using Vaultbar.Update;

namespace Vaultbar.UI;

public partial class QuickWindow
{
    private static string Current => UpdateService.Current.ToString(3);

    /// <summary>The update page, a page below settings: Esc goes back to them.</summary>
    public void OpenUpdate()
    {
        if (_mode == Mode.Busy) return;
        if (_mode is not (Mode.Settings or Mode.Update)) OpenSettings();
        if (_mode is not (Mode.Settings or Mode.Update)) return;
        StopEditingSetting();
        SetMode(Mode.Update);
        ShowUpdateState();
        UpdateNotesScroll.Offset = default;
        Dispatcher.UIThread.Post(FocusInput, DispatcherPriority.Input);
    }

    internal void OnUpdatesChanged()
    {
        if (!IsVisible) return;
        switch (_mode)
        {
            case Mode.Update:
                ShowUpdateState();
                break;
            case Mode.Settings:
                RefreshSettings();
                break;
            case Mode.Search:
                UpdateFooter();
                break;
        }
    }

    private void ShowUpdateState()
    {
        var updates = _app.Updates;
        var next = updates.Release?.Version.ToString(3);
        (UpdateTitle.Text, UpdateStatus.Text) = updates.Stage switch
        {
            UpdateStage.UpToDate => ($"Vaultbar {Current} is the latest version", "Checked on GitHub just now."),
            UpdateStage.Available => ($"Vaultbar {next} is available",
                $"You have {Current}. Enter downloads it, checks it and puts it in place; this copy keeps running until you restart."),
            UpdateStage.Downloading => ($"Updating to Vaultbar {next}…", $"Downloading and checking · {updates.Progress:P0}"),
            UpdateStage.Ready => ($"Vaultbar {next} is installed",
                "Restart now, or keep working: it starts the next time Vaultbar does.\n" + string.Join("\n", updates.Checks)),
            UpdateStage.Failed when updates.Release != null => ($"Vaultbar {next} could not be installed", $"You still have {Current}."),
            UpdateStage.Failed => ("Could not look for updates", $"You have Vaultbar {Current}."),
            _ => ("Looking for a newer Vaultbar…", $"You have Vaultbar {Current}."),
        };
        UpdateError.Text = updates.Error;
        UpdateError.IsVisible = updates.Stage == UpdateStage.Failed && updates.Error != null;
        UpdateNotes.Text = updates.Release?.Notes is { Length: > 0 } notes ? $"What's new\n\n{notes}" : "";
        UpdateNotesScroll.IsVisible = UpdateNotes.Text.Length > 0;
        UpdateHints();
    }

    private void BackToSettings()
    {
        SetMode(Mode.Settings);
        RefreshSettings();
        FocusInput();
    }

    private bool HandleUpdateKey(KeyEventArgs e, bool primary)
    {
        var updates = _app.Updates;
        switch (e.Key)
        {
            case Key.Escape or Key.Left or Key.Back:
                BackToSettings();
                return true;
            case Key.Enter when updates.Busy:
                return true;
            case Key.Enter when updates.Stage == UpdateStage.Ready:
                updates.Restart(_app.Quit);
                return true;
            case Key.Enter when updates.HasUpdate:
                _ = updates.InstallAsync();
                return true;
            case Key.Enter:
                _ = updates.CheckAsync(quiet: false);
                return true;
            case Key.W when primary:
                Dismiss();
                return true;
            case Key.Up or Key.Down or Key.PageUp or Key.PageDown:
                return false;
            default:
                return true;
        }
    }

    private void AddUpdateHints(List<(string[] Keys, string Label)> hints)
    {
        var updates = _app.Updates;
        if (!updates.Busy)
        {
            hints.Add((["Enter"], updates.Stage == UpdateStage.Ready ? "Restart now"
                : updates.HasUpdate ? $"Update to {updates.Release!.Version.ToString(3)}"
                : "Check again"));
        }
        hints.Add((["Esc"], updates.Stage == UpdateStage.Ready || updates.HasUpdate ? "Later" : "Back"));
    }

    /// <summary>The settings row that leads to the update page.</summary>
    private SettingRow UpdateRow() =>
        new(SettingKind.Action, $"Vaultbar {Current}", "", () => _app.Updates switch
        {
            { Busy: true } => _app.Updates.Stage == UpdateStage.Downloading ? "Updating…" : "Checking…",
            { Stage: UpdateStage.Ready } => "Restart…",
            { HasUpdate: true } u => $"Update to {u.Release!.Version.ToString(3)}…",
            _ => "Check now",
        })
        {
            ReadNote = () => _app.Updates switch
            {
                { Stage: UpdateStage.Ready } u => $"Vaultbar {u.Release!.Version.ToString(3)} starts when Vaultbar restarts",
                { HasUpdate: true } u => $"Vaultbar {u.Release!.Version.ToString(3)} is available",
                { Stage: UpdateStage.UpToDate, LastChecked: { } at } => $"The latest version · checked {Ago(at)}",
                { Stage: UpdateStage.Failed, Error: { } error } => error,
                _ when Updater.IsLocalBuild => "A local build: an update replaces it with the latest release",
                _ => "From the releases on github.com/byhofman/vaultbar",
            },
            Toggle = _app.ShowUpdate,
        };

    private string? UpdateWaiting =>
        _app.Updates.Stage == UpdateStage.Ready ? "restart to finish the update"
        : _app.Updates.HasUpdate ? $"Vaultbar {_app.Updates.Release!.Version.ToString(3)} available"
        : null;

    private string UpdateActionTitle => UpdateWaiting is null ? "Check for updates" : $"Update to Vaultbar {_app.Updates.Release!.Version.ToString(3)}";

    private static string UpdateActionSubtitle => $"You have Vaultbar {Current}";
}
