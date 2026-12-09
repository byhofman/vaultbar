using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Vaultbar.Update;
using Xunit;

namespace Vaultbar.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaultbar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _asset = Updater.AssetName()!;

    public UpdateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Theory]
    [InlineData("windows", Architecture.X64, "vaultbar-win-x64.zip")]
    [InlineData("windows", Architecture.Arm64, "vaultbar-win-arm64.zip")]
    [InlineData("osx", Architecture.Arm64, "vaultbar-osx-arm64.tar.gz")]
    [InlineData("osx", Architecture.X64, "vaultbar-osx-x64.tar.gz")]
    [InlineData("linux", Architecture.X64, "vaultbar-linux-x64.tar.gz")]
    [InlineData("linux", Architecture.Arm64, "vaultbar-linux-arm64.tar.gz")]
    [InlineData("linux", Architecture.X86, null)]
    public void EachSystemGetsTheArchiveTheReleaseWorkflowBuildsForIt(string os, Architecture arch, string? expected) =>
        Assert.Equal(expected, Updater.AssetName(OSPlatform.Create(os.ToUpperInvariant()), arch));

    [Fact]
    public void AReleaseCarriesGitHubsDigestOfThisSystemsArchive()
    {
        var release = Updater.Parse(GitHub("v1.2.3", ("other.zip", Hex('b')), (_asset, Hex('a'))), _asset);

        Assert.Equal(new Version(1, 2, 3), release.Version);
        Assert.Equal(Hex('a'), release.Sha256);
        Assert.Equal($"https://github.com/byhofman/vaultbar/releases/download/v1.2.3/{_asset}", release.DownloadUrl);
    }

    [Fact]
    public void AReleaseWithoutADigestForThisSystemIsRefused()
    {
        Assert.Throws<UpdateException>(() => Updater.Parse(GitHub("v1.2.3", ("other.zip", Hex('a'))), _asset));
        Assert.Throws<UpdateException>(() => Updater.Parse(GitHub("v1.2.3", (_asset, "md5:abc")), _asset));
    }

    [Theory]
    [InlineData("v1.2.3-beta.1")]
    [InlineData("v1.2.3/../../x")]
    [InlineData("1.2.3")]
    public void OnlyAPlainReleaseTagIsAccepted(string tag) =>
        Assert.Throws<UpdateException>(() => Updater.Parse(GitHub(tag, (_asset, Hex('a'))), _asset));

    [Fact]
    public void DraftsAndPrereleasesAreNeverOffered()
    {
        var draft = GitHub("v1.2.3", (_asset, Hex('a')));
        draft.Draft = true;
        var pre = GitHub("v1.2.3", (_asset, Hex('a')));
        pre.Prerelease = true;

        Assert.Throws<UpdateException>(() => Updater.Parse(draft, _asset));
        Assert.Throws<UpdateException>(() => Updater.Parse(pre, _asset));
    }

    [Fact]
    public void ReleaseNotesAreShownAsPlainText()
    {
        const string notes = "## What's new\r\n\r\n- **Faster** search, see [#12](https://github.com/x/y/issues/12)\r\n* `vaultbar update`\r\n\r\n\r\n### Fixes\r\n- The bar keeps its height\r\n\r\n";

        Assert.Equal("What's new\n\n• Faster search, see #12\n• vaultbar update\n\nFixes\n• The bar keeps its height", Updater.PlainNotes(notes));
    }

    [Theory]
    [InlineData("upd", true)]
    [InlineData(" Upgrade ", true)]
    [InlineData("vers", true)]
    [InlineData("up", false)]
    [InlineData("uploads", false)]
    public void Search_FindsTheUpdatePage(string query, bool expected) =>
        Assert.Equal(expected, Matcher.AsksForUpdate(query));

    [MacTheory]
    [InlineData("/Applications/Vaultbar.app/Contents/MacOS/vaultbar", true, true, "/Applications/Vaultbar.app")]
    [InlineData("/Users/me/Applications/Vaultbar.app/Contents/MacOS/vaultbar", true, true, "/Users/me/Applications/Vaultbar.app")]
    [InlineData("/Users/me/src/vaultbar/bin/vaultbar", true, false, null)]
    public void OnlyVaultbarsOwnExecutable_AndOnMacOSItsAppBundle_CanBeReplaced(string exe, bool macOS, bool replaceable, string? bundle)
    {
        var install = Installation.For(exe, macOS);
        Assert.Equal(replaceable, install != null);
        Assert.Equal(bundle, install?.Bundle);
    }

    [Theory]
    [InlineData("vaultbar", true)]
    [InlineData("vaultbar.exe", true)]
    [InlineData("dotnet", false)]
    public void ElsewhereVaultbarsOwnExecutableIsReplaced(string name, bool replaceable) =>
        Assert.Equal(replaceable, Installation.For(Path.Combine(_dir, name), macOS: false) != null);

    [Fact]
    public async Task ACheckOffersOnlyANewerRelease()
    {
        var newer = Bump(UpdateService.Current);
        using var service = Service(new FakeGitHub().WithRelease(GitHub($"v{newer}", (_asset, Hex('a')))));
        await service.CheckAsync(quiet: false);
        Assert.Equal(UpdateStage.Available, service.Stage);
        Assert.Equal(newer, service.Release!.Version);

        using var same = Service(new FakeGitHub().WithRelease(GitHub($"v{UpdateService.Current.ToString(3)}", (_asset, Hex('a')))));
        await same.CheckAsync(quiet: false);
        Assert.Equal(UpdateStage.UpToDate, same.Stage);
        Assert.Null(same.Release);
        Assert.NotNull(same.LastChecked);
    }

    [Fact]
    public async Task AFailedDailyCheckIsOnlyLogged_AndAskingShowsWhy()
    {
        var github = new FakeGitHub { ApiStatus = HttpStatusCode.Forbidden };
        using var service = Service(github);

        await service.CheckAsync(quiet: true);
        Assert.Equal(UpdateStage.Idle, service.Stage);
        Assert.Null(service.LastChecked);

        await service.CheckAsync(quiet: false);
        Assert.Equal(UpdateStage.Failed, service.Stage);
        Assert.Contains("limiting", service.Error);
    }

    [Fact]
    public async Task AnUpdateReplacesTheInstalledCopy_WhichRestartsIntoIt()
    {
        var install = InstallOld();
        var github = new FakeGitHub();
        Package(github, "new build");
        using var service = Service(github, install);

        await service.CheckAsync(quiet: false);
        await service.InstallAsync();

        Assert.Equal(UpdateStage.Ready, service.Stage);
        Assert.Equal("new build", File.ReadAllText(install.Exe));
        Assert.Contains(service.Checks, c => c.Contains("SHA-256"));
        Assert.Contains(service.Checks, c => c.Contains(OperatingSystem.IsMacOS() ? "macOS cannot check" : "GitHub CLI"));
        Assert.False(Directory.Exists(Path.Combine(_dir, "downloads")));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(install.Exe).HasFlag(UnixFileMode.UserExecute));

        Updater.RemoveLeftovers(install);
        Assert.Equal([install.Bundle ?? install.Exe], Directory.GetFileSystemEntries(install.Folder));
    }

    [Fact]
    public async Task AnArchiveThatDoesNotMatchGitHubsDigestIsNotInstalled()
    {
        var install = InstallOld();
        var github = new FakeGitHub();
        Package(github, "new build", tamper: true);
        using var service = Service(github, install);

        await service.CheckAsync(quiet: false);
        await service.InstallAsync();

        Assert.Equal(UpdateStage.Failed, service.Stage);
        Assert.Contains("does not match the SHA-256 digest", service.Error);
        Assert.Equal("old build", File.ReadAllText(install.Exe));
        Assert.True(service.HasUpdate);
    }

    [Fact]
    public async Task ABuildAttestationThatDoesNotVerifyStopsTheUpdate()
    {
        if (OperatingSystem.IsMacOS()) return;
        var install = InstallOld();
        var github = new FakeGitHub();
        Package(github, "new build");
        // Signed in, but the attestation fails: as gh does for an archive the release workflow did not build.
        var gh = Path.Combine(_dir, OperatingSystem.IsWindows() ? "gh.cmd" : "gh");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(gh, "@if \"%1\"==\"auth\" exit /b 0\r\n@exit /b 1\r\n");
        }
        else
        {
            File.WriteAllText(gh, "#!/bin/sh\n[ \"$1\" = auth ] && exit 0\nexit 1\n");
            File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        using var service = new UpdateService(new Updater(github) { Gh = gh }, () => install, Path.Combine(_dir, "downloads"));

        await service.CheckAsync(quiet: false);
        await service.InstallAsync();

        Assert.Equal(UpdateStage.Failed, service.Stage);
        Assert.Contains("build attestation", service.Error);
        Assert.Equal("old build", File.ReadAllText(install.Exe));
    }

    [MacFact]
    public async Task OnMacOSAnAppWithoutVaultbarsDeveloperIDIsNotInstalled()
    {
        var install = InstallOld();
        var github = new FakeGitHub();
        Package(github, "new build");
        using var service = new UpdateService(new Updater(github) { Gh = null }, () => install, Path.Combine(_dir, "downloads"));

        await service.CheckAsync(quiet: false);
        await service.InstallAsync();

        Assert.Equal(UpdateStage.Failed, service.Stage);
        Assert.Contains("Nothing was installed", service.Error);
        Assert.Equal("old build", File.ReadAllText(install.Exe));
        Assert.Equal([install.Bundle!], Directory.GetFileSystemEntries(install.Folder));
    }

    private UpdateService Service(FakeGitHub github, Installation? install = null) =>
        new(new Updater(github) { Gh = null, AppleTeamId = "" }, () => install, Path.Combine(_dir, "downloads"));

    /// <summary>An installed copy as the installer for this system lays it out.</summary>
    private Installation InstallOld()
    {
        var folder = Path.Combine(_dir, "installed");
        Installation install;
        if (OperatingSystem.IsMacOS())
        {
            var bundle = Path.Combine(folder, "Vaultbar.app");
            install = new Installation(Path.Combine(bundle, "Contents", "MacOS", "vaultbar"), bundle);
        }
        else
        {
            install = new Installation(Path.Combine(folder, OperatingSystem.IsWindows() ? "vaultbar.exe" : "vaultbar"), null);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(install.Exe)!);
        File.WriteAllText(install.Exe, "old build");
        return install;
    }

    /// <summary>Publishes a newer release on the fake GitHub with an archive like the release workflow's.</summary>
    private void Package(FakeGitHub github, string content, bool tamper = false)
    {
        var tag = $"v{Bump(UpdateService.Current)}";
        using var stream = new MemoryStream();
        if (OperatingSystem.IsWindows())
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            using var entry = zip.CreateEntry("vaultbar.exe").Open();
            entry.Write(Encoding.UTF8.GetBytes(content));
        }
        else
        {
            using var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true);
            using var tar = new TarWriter(gzip);
            var name = OperatingSystem.IsMacOS() ? "Vaultbar.app/Contents/MacOS/vaultbar" : "vaultbar";
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
            });
        }
        var bytes = stream.ToArray();
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (tamper) bytes[^1] ^= 0xFF;
        github.WithRelease(GitHub(tag, (_asset, digest)));
        github.Files[$"https://github.com/byhofman/vaultbar/releases/download/{tag}/{_asset}"] = bytes;
    }

    private static Version Bump(Version v) => new(v.Major, v.Minor, v.Build + 1);

    private static string Hex(char c) => new(c, 64);

    private static GitHubRelease GitHub(string tag, params (string Name, string Digest)[] assets) => new()
    {
        TagName = tag,
        Body = "- A change",
        Assets = assets.Select(a => new GitHubAsset { Name = a.Name, Digest = a.Digest.Contains(':') ? a.Digest : "sha256:" + a.Digest }).ToList(),
    };

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public HttpStatusCode ApiStatus { get; set; } = HttpStatusCode.OK;
        public string ReleaseJson { get; private set; } = "{}";
        public Dictionary<string, byte[]> Files { get; } = new();

        public FakeGitHub WithRelease(GitHubRelease release)
        {
            ReleaseJson = System.Text.Json.JsonSerializer.Serialize(release, JsonCtx.Default.GitHubRelease);
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url == "https://api.github.com/repos/byhofman/vaultbar/releases/latest")
                return Task.FromResult(new HttpResponseMessage(ApiStatus) { Content = new StringContent(ReleaseJson) });
            return Task.FromResult(Files.TryGetValue(url, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
