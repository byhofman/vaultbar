namespace Vaultbar.Update;

/// <summary>A published Vaultbar release with the archive for this system and GitHub's SHA-256 digest of it.</summary>
internal sealed record Release(Version Version, string Tag, string Notes, string Asset, string Sha256)
{
    public string DownloadUrl => $"https://github.com/{Updater.Repo}/releases/download/{Tag}/{Asset}";
}
