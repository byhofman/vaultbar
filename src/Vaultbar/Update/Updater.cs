using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vaultbar.Update;

/// <summary>
/// Finds the latest Vaultbar release on GitHub, downloads the archive for this system, verifies it as the installers do,
/// and puts it in place of the running copy. The running process keeps running; the new version starts at the next start.
/// </summary>
internal sealed partial class Updater : IDisposable
{
    public const string Repo = "byhofman/vaultbar";
    private const long MaxArchiveBytes = 400L * 1024 * 1024;
    private const int MaxApiBytes = 1024 * 1024;

    private readonly HttpClient _http;

    public Updater(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("vaultbar");
    }

    /// <summary>The Apple Team ID a macOS update must be signed with, as in <c>install-macos.sh</c>.</summary>
    internal string AppleTeamId { get; init; } = "4M3M8VD427";

    /// <summary>GitHub CLI, which checks the build attestation of an unsigned build when it is signed in.</summary>
    internal string? Gh { get; init; } = FindOnPath(OperatingSystem.IsWindows() ? "gh.exe" : "gh");

    public static Version CurrentVersion =>
        typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    /// <summary>A local build is 0.0.0 and is never replaced by a check it did not ask for.</summary>
    public static bool IsLocalBuild => CurrentVersion == new Version(0, 0, 0);

    public static string? AssetName() => AssetName(
        OperatingSystem.IsWindows() ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux,
        RuntimeInformation.ProcessArchitecture);

    internal static string? AssetName(OSPlatform os, Architecture arch)
    {
        var cpu = arch switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null,
        };
        if (cpu is null) return null;
        return os == OSPlatform.Windows ? $"vaultbar-win-{cpu}.zip"
            : os == OSPlatform.OSX ? $"vaultbar-osx-{cpu}.tar.gz"
            : $"vaultbar-linux-{cpu}.tar.gz";
    }

    /// <summary>The latest stable release, whether or not it is newer than this one.</summary>
    public async Task<Release> LatestAsync(CancellationToken cancel)
    {
        var asset = AssetName() ?? throw new UpdateException($"There are no Vaultbar releases for {RuntimeInformation.ProcessArchitecture} processors.");
        string json;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if ((int)response.StatusCode is 403 or 429) throw new UpdateException("GitHub is limiting requests from this network. Try again in an hour.");
            response.EnsureSuccessStatusCode();
            json = await ReadCappedAsync(response, MaxApiBytes, cancel);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            throw new UpdateException("Could not reach GitHub to look for an update.", ex);
        }

        GitHubRelease? release;
        try
        {
            release = JsonSerializer.Deserialize(json, JsonCtx.Default.GitHubRelease);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("GitHub's answer about the latest release could not be read.", ex);
        }
        return Parse(release, asset);
    }

    internal static Release Parse(GitHubRelease? release, string asset)
    {
        if (release?.TagName is not { } tag || release.Draft || release.Prerelease || TagPattern().Match(tag) is not { Success: true } match)
            throw new UpdateException("GitHub did not name a released version of Vaultbar.");
        var digest = release.Assets.FirstOrDefault(a => a.Name == asset)?.Digest;
        if (digest is null || DigestPattern().Match(digest) is not { Success: true } sha)
            throw new UpdateException($"Vaultbar {tag} has no {asset} with a SHA-256 digest.");
        return new Release(Version.Parse(match.Groups[1].Value), tag, PlainNotes(release.Body ?? ""), asset, sha.Groups[1].Value);
    }

    /// <summary>
    /// Downloads the release's archive into <paramref name="folder"/> and checks it against GitHub's digest; a file
    /// that does not match is deleted.
    /// </summary>
    public async Task<string> DownloadAsync(Release release, string folder, IProgress<double>? progress, CancellationToken cancel)
    {
        Paths.EnsurePrivate(folder);
        var path = Path.Combine(folder, release.Asset);
        try
        {
            using var response = await _http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            if (total > MaxArchiveBytes) throw new UpdateException($"{release.Asset} is larger than any Vaultbar release could be.");
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var file = File.Create(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, cancel)) > 0)
            {
                read += n;
                if (read > MaxArchiveBytes) throw new UpdateException($"{release.Asset} is larger than any Vaultbar release could be.");
                hash.AppendData(buffer, 0, n);
                await file.WriteAsync(buffer.AsMemory(0, n), cancel);
                if (total > 0) progress?.Report((double)read / total.Value);
            }
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (actual != release.Sha256)
                throw new UpdateException($"{release.Asset} does not match the SHA-256 digest GitHub keeps for it. Nothing was installed.");
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            TryDelete(path);
            throw new UpdateException($"Could not download {release.Asset}.", ex);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>
    /// Unpacks a downloaded archive, checks who made it, and puts it in place of <paramref name="target"/>.
    /// </summary>
    /// <returns>What was checked, in words for the person updating.</returns>
    public async Task<IReadOnlyList<string>> InstallAsync(Release release, string archive, Installation target, CancellationToken cancel)
    {
        EnsureWritable(target.Folder);
        var checks = new List<string> { $"Its SHA-256 matches the digest GitHub keeps for {release.Asset}." };
        // A bundle is moved into place, so it is unpacked beside the old one: a move between volumes would fail.
        var stage = target.Bundle != null
            ? Path.Combine(target.Folder, ".vaultbar-update")
            : Path.Combine(Path.GetDirectoryName(archive)!, "unpacked");
        DeleteFolder(stage);
        Directory.CreateDirectory(stage);
        try
        {
            await ExtractAsync(archive, stage, cancel);
            if (target.Bundle != null)
            {
                var app = Path.Combine(stage, "Vaultbar.app");
                if (!Directory.Exists(app)) throw new UpdateException($"{release.Asset} holds no Vaultbar.app. Nothing was installed.");
                checks.Add(await VerifyAppleSignatureAsync(app, cancel));
                ReplaceBundle(target.Bundle, app);
            }
            else
            {
                var exe = Path.Combine(stage, Path.GetFileName(target.Exe));
                if (!File.Exists(exe)) throw new UpdateException($"{release.Asset} holds no {Path.GetFileName(target.Exe)}. Nothing was installed.");
                checks.Add("Unsigned build: Vaultbar cannot check who made it from a signature.");
                checks.Add(await VerifyAttestationAsync(release, archive, cancel));
                if (OperatingSystem.IsWindows()) ReplaceRunningExe(target.Exe, exe);
                else ReplaceExe(target.Exe, exe);
            }
        }
        finally
        {
            DeleteFolder(stage);
        }
        return checks;
    }

    /// <summary>Starts the installed copy, which waits for this one to quit before it takes over.</summary>
    public static void StartUpdated(Installation target)
    {
        if (target.Bundle != null) Process.Start("open", ["-n", target.Bundle, "--args", "after-update"])?.Dispose();
        else Process.Start(new ProcessStartInfo(target.Exe, "after-update") { UseShellExecute = false })?.Dispose();
    }

    /// <summary>Removes what an update left behind: the replaced copy, which could not be deleted while it ran.</summary>
    public static void RemoveLeftovers(Installation? target)
    {
        DeleteFolder(Path.Combine(Paths.CacheDir, "update"));
        if (target is null) return;
        if (target.Bundle is { } bundle)
        {
            DeleteFolder(Path.Combine(target.Folder, ".vaultbar-update"));
            DeleteFolder(bundle + ".old");
        }
        else TryDelete(target.Exe + ".old");
    }

    private static void EnsureWritable(string folder)
    {
        var probe = Path.Combine(folder, $".vaultbar-write-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"Vaultbar cannot write to {folder}, so it cannot update itself there. Run the installer again to update.", ex);
        }
    }

    private static async Task ExtractAsync(string archive, string stage, CancellationToken cancel)
    {
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await ZipFile.ExtractToDirectoryAsync(archive, stage, cancel);
            return;
        }
        // The system tar, as the installers use, keeps a bundle's symlinks, modes and extended attributes as packed.
        var (exit, output) = await RunAsync("tar", ["-xzf", archive, "-C", stage], cancel);
        if (exit != 0) throw new UpdateException($"Could not unpack {Path.GetFileName(archive)}: {output.Trim()}");
    }

    private async Task<string> VerifyAppleSignatureAsync(string app, CancellationToken cancel)
    {
        if (AppleTeamId.Length == 0) return "Unsigned build: macOS cannot check who made it.";
        if ((await RunAsync("codesign", ["--verify", "--deep", "--strict", app], cancel)).Exit != 0)
            throw new UpdateException("The app's signature does not verify. Nothing was installed.");
        var (_, details) = await RunAsync("codesign", ["-dv", "--verbose=2", app], cancel);
        var signer = details.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("TeamIdentifier=", StringComparison.Ordinal))?["TeamIdentifier=".Length..];
        if (signer != AppleTeamId)
            throw new UpdateException($"The app is not signed by Vaultbar's Developer ID ({AppleTeamId}; found {(string.IsNullOrEmpty(signer) ? "none" : signer)}). Nothing was installed.");
        if ((await RunAsync("spctl", ["--assess", "--type", "execute", app], cancel)).Exit != 0)
            throw new UpdateException("Gatekeeper does not accept the app. Nothing was installed.");
        return $"Signed by Developer ID {AppleTeamId} and accepted by Gatekeeper.";
    }

    private async Task<string> VerifyAttestationAsync(Release release, string archive, CancellationToken cancel)
    {
        const string install = "Install GitHub CLI and sign in (gh auth login) to have its build attestation checked too.";
        if (Gh is null) return install;
        if (Environment.GetEnvironmentVariable("GH_TOKEN") is not { Length: > 0 } && (await RunAsync(Gh, ["auth", "status"], cancel)).Exit != 0)
            return install;
        var (exit, output) = await RunAsync(Gh,
            ["attestation", "verify", archive, "--repo", Repo, "--signer-workflow", $"{Repo}/.github/workflows/release.yml",
             "--source-ref", $"refs/tags/{release.Tag}", "--deny-self-hosted-runners"], cancel);
        if (exit != 0)
        {
            Log.Write($"update: attestation of {release.Asset} {release.Tag} failed: {output.Trim()}");
            throw new UpdateException($"The build attestation of {release.Asset} does not verify. Nothing was installed.");
        }
        return $"Its build attestation verifies: built by {Repo}'s release workflow from {release.Tag}.";
    }

    /// <summary>Windows lets a running exe be renamed but not overwritten, so it steps aside to .old.</summary>
    internal static void ReplaceRunningExe(string exe, string replacement)
    {
        var old = exe + ".old";
        TryDelete(old);
        File.Move(exe, old);
        try
        {
            File.Move(replacement, exe);
        }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    /// <summary>A rename over the old file, so the running process keeps its copy and nobody sees half a file.</summary>
    internal static void ReplaceExe(string exe, string replacement)
    {
        var next = exe + ".new";
        File.Copy(replacement, next, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(next, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                       | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        File.Move(next, exe, overwrite: true);
    }

    internal static void ReplaceBundle(string bundle, string replacement)
    {
        var old = bundle + ".old";
        DeleteFolder(old);
        Directory.Move(bundle, old);
        try
        {
            Directory.Move(replacement, bundle);
        }
        catch
        {
            Directory.Move(old, bundle);
            throw;
        }
        DeleteFolder(old);
    }

    /// <summary>Release notes as plain text: the bar shows them in a text block, not as Markdown.</summary>
    internal static string PlainNotes(string markdown)
    {
        var lines = new List<string>();
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            line = HeadingPattern().Replace(line, "");
            line = BulletPattern().Replace(line, "$1• ");
            line = LinkPattern().Replace(line, "$1");
            line = line.Replace("**", "").Replace("__", "").Replace("`", "");
            if (line.Length == 0 && (lines.Count == 0 || lines[^1].Length == 0)) continue;
            lines.Add(line);
        }
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join('\n', lines);
    }

    private static async Task<string> ReadCappedAsync(HttpResponseMessage response, int max, CancellationToken cancel)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var memory = new MemoryStream();
        var buffer = new byte[16384];
        int n;
        while ((n = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            if (memory.Length + n > max) throw new UpdateException("GitHub's answer about the latest release is too large.");
            memory.Write(buffer, 0, n);
        }
        return Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length);
    }

    internal static async Task<(int Exit, string Output)> RunAsync(string file, string[] args, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(cancel);
            var stderr = process.StandardError.ReadToEndAsync(cancel);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
            return (process.ExitCode, await stdout + await stderr);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (-1, $"{file}: {ex.Message}");
        }
    }

    private static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(dir => Path.Combine(dir, name))
        .FirstOrDefault(File.Exists);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"update: could not delete {Path.GetFileName(path)}: {Log.Shape(ex)}");
        }
    }

    private static void DeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"update: could not delete {Path.GetFileName(path)}: {Log.Shape(ex)}");
        }
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"^v(\d+\.\d+\.\d+)$")]
    private static partial Regex TagPattern();

    [GeneratedRegex("^sha256:([0-9a-f]{64})$")]
    private static partial Regex DigestPattern();

    [GeneratedRegex(@"^#{1,6}\s+")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^(\s*)[-*]\s+")]
    private static partial Regex BulletPattern();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex LinkPattern();
}
