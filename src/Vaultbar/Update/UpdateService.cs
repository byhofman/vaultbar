namespace Vaultbar.Update;

internal enum UpdateStage
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Ready,
    Failed,
}

/// <summary>
/// What the app knows about updates, for the settings page, the update page and the tray. Checking only reads the
/// latest release; nothing is downloaded until the person chooses Update, and the new version runs once they restart.
/// </summary>
internal sealed class UpdateService(Updater updater, Func<Installation?> installation, string? downloads = null) : IDisposable
{
    public UpdateStage Stage { get; private set; }
    public Release? Release { get; private set; }
    public double Progress { get; private set; }
    public IReadOnlyList<string> Checks { get; private set; } = [];
    public string? Error { get; private set; }
    public DateTimeOffset? LastChecked { get; private set; }

    /// <summary>Raised on the thread that started the work, which for the app is the UI thread.</summary>
    public event Action? Changed;

    public static Version Current => Updater.CurrentVersion;

    public bool Busy => Stage is UpdateStage.Checking or UpdateStage.Downloading;

    /// <summary>A newer release is known and not installed yet.</summary>
    public bool HasUpdate => Stage is UpdateStage.Available || Stage == UpdateStage.Failed && Release != null;

    /// <param name="quiet">A scheduled check: a failure is only logged, and a release already found stays offered.</param>
    public async Task CheckAsync(bool quiet, CancellationToken cancel = default)
    {
        if (Busy || Stage == UpdateStage.Ready) return;
        if (quiet && HasUpdate) return;
        var before = (Stage, Release, Error);
        Set(UpdateStage.Checking);
        try
        {
            var latest = await updater.LatestAsync(cancel);
            LastChecked = DateTimeOffset.UtcNow;
            Release = latest.Version > Current ? latest : null;
            Error = null;
            Set(Release != null ? UpdateStage.Available : UpdateStage.UpToDate);
        }
        catch (Exception ex) when (ex is UpdateException or OperationCanceledException)
        {
            Log.Write($"update: check failed: {ex.Message}");
            if (quiet)
            {
                (Stage, Release, Error) = before;
                Changed?.Invoke();
                return;
            }
            Release = null;
            Error = ex.Message;
            Set(UpdateStage.Failed);
        }
    }

    /// <summary>Downloads, verifies and installs the release found by the last check.</summary>
    public async Task InstallAsync(CancellationToken cancel = default)
    {
        if (Release is not { } release || Busy || Stage == UpdateStage.Ready) return;
        Progress = 0;
        Error = null;
        Set(UpdateStage.Downloading);
        try
        {
            var target = installation() ?? throw new UpdateException("This copy of Vaultbar was not started from an installed vaultbar, so it cannot replace itself.");
            var folder = downloads ?? Path.Combine(Paths.CacheDir, "update");
            var archive = await updater.DownloadAsync(release, folder, new Progress<double>(p =>
            {
                Progress = p;
                Changed?.Invoke();
            }), cancel);
            try
            {
                Checks = await updater.InstallAsync(release, archive, target, cancel);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Write($"update: {Log.Shape(ex)}");
                }
            }
            Log.Write($"update: installed {release.Tag}; {string.Join(" ", Checks)}");
            Set(UpdateStage.Ready);
        }
        catch (Exception ex) when (ex is UpdateException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"update: install of {release.Tag} failed: {Log.Shape(ex)} {ex.Message}");
            Error = ex is UpdateException ? ex.Message : $"The update could not be put in place ({ex.Message}). Nothing was changed.";
            Set(UpdateStage.Failed);
        }
    }

    /// <summary>Starts the new version and quits this one.</summary>
    public void Restart(Action quit)
    {
        if (Stage != UpdateStage.Ready || installation() is not { } target) return;
        Updater.StartUpdated(target);
        quit();
    }

    private void Set(UpdateStage stage)
    {
        Stage = stage;
        Changed?.Invoke();
    }

    public void Dispose() => updater.Dispose();
}
