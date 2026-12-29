using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Island.App.Services;
using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public sealed class UpdateTests : IDisposable
{
    private const string Base = "https://github.com/ShriShailesh-source/NOTCH-windows/releases/download/";
    private readonly string _dir = Directory.CreateTempSubdirectory("island-update").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeGitHub(string release, byte[] zip) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Asked { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(release) : new ByteArrayContent(zip)
            });
        }
    }

    private static string Release(string tag, byte[] zip, string? url = null, string? digest = null, long? size = null, string name = "ISLAND-beta.zip")
        => $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{name}}","size":{{size ?? zip.Length}},"digest":"{{digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant()}}","browser_download_url":"{{url ?? Base + tag + "/ISLAND-beta.zip"}}"}]}""";

    private static byte[] Zip(params string[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create))
            foreach (string file in files)
                using (var w = new StreamWriter(zip.CreateEntry(file).Open()))
                    w.Write("x");
        return ms.ToArray();
    }

    private static readonly byte[] Good = Zip("Install-ISLAND.ps1", "app/ISLAND.exe");

    [Theory]
    [InlineData("v9.0.3-beta", true)]
    [InlineData("v9.1", true)]
    [InlineData("v10.0.0", true)]
    [InlineData("v9.0.2-beta", false)]
    [InlineData("v9.0.1-beta", false)]
    [InlineData("nightly", false)]
    public async Task OnlyANewerVersionIsOffered(string tag, bool offered)
    {
        using var service = new UpdateService(_dir, new FakeGitHub(Release(tag, Good), Good));
        Assert.Equal(offered, await service.CheckAsync(new Version(9, 0, 2, 0)) is not null);
    }

    [Fact]
    public async Task ReleaseThatCannotBeCheckedOrComesFromElsewhere_IsIgnored()
    {
        string[] releases =
        [
            Release("v99.0", Good, url: "https://github.com/someone-else/NOTCH-windows/releases/download/v99.0/ISLAND-beta.zip"),
            Release("v99.0", Good, url: "http://github.com/ShriShailesh-source/NOTCH-windows/releases/download/v99.0/ISLAND-beta.zip"),
            Release("v99.0", Good, digest: ""),
            Release("v99.0", Good, digest: "md5:abc"),
            Release("v99.0", Good, size: 0),
            Release("v99.0", Good, name: "other.zip"),
        ];
        foreach (string release in releases)
        {
            using var service = new UpdateService(_dir, new FakeGitHub(release, Good));
            Assert.Null(await service.CheckAsync(new Version(9, 0, 2)));
        }
    }

    [Fact]
    public async Task Download_IsUnpacked_AndSaysNothingAboutTheUser()
    {
        var github = new FakeGitHub(Release("v9.1.0", Good), Good);
        using var service = new UpdateService(Path.Combine(_dir, "u"), github);
        var update = await service.CheckAsync(new Version(9, 0, 2));
        string folder = await service.DownloadAsync(update!);

        Assert.True(File.Exists(Path.Combine(folder, "app", "ISLAND.exe")));
        Assert.All(github.Asked, r =>
        {
            Assert.Equal("ISLAND", r.Headers.UserAgent.ToString());
            Assert.Single(r.Headers);
            Assert.Equal("", r.RequestUri!.Query);
        });
        service.CleanUp();
        Assert.False(Directory.Exists(Path.Combine(_dir, "u")));
    }

    [Fact]
    public async Task ChangedOrIncompleteDownload_IsRefused()
    {
        byte[] changed = (byte[])Good.Clone();
        changed[40] ^= 1;
        byte[] empty = Zip("readme.txt");
        foreach (var (release, sent) in new[]
        {
            (Release("v9.1.0", Good), changed), (Release("v9.1.0", Good), Good[..^1]),
            (Release("v9.1.0", Good), [.. Good, 0]), (Release("v9.1.0", empty), empty)
        })
        {
            using var service = new UpdateService(Path.Combine(_dir, "u"), new FakeGitHub(release, sent));
            var update = await service.CheckAsync(new Version(9, 0, 2));
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(update!));
        }
    }

    [Fact]
    public void Installer_RunsWithTheRightFolder_EvenWithAwkwardNames()
    {
        string update = Directory.CreateDirectory(Path.Combine(_dir, "it's $new & co")).FullName;
        string install = Path.Combine(_dir, "O'Neil $(1) apps");
        File.WriteAllText(Path.Combine(update, "Install-ISLAND.ps1"),
            "param([string]$InstallDir, [switch]$LaunchAfterInstall)\nSet-Content -LiteralPath (Join-Path $PSScriptRoot 'ran.txt') -Value \"$InstallDir|$LaunchAfterInstall\"");
        using var run = Process.Start(Updater.InstallCommand(update, install))!;
        Assert.True(run.WaitForExit(30000));
        Assert.Equal(0, run.ExitCode);
        Assert.Equal($"{install}|True", File.ReadAllText(Path.Combine(update, "ran.txt")).Trim());
    }

    [Fact]
    public void Updater_OnlyInstallsOverARealInstall_AndReportsWhatItFinds() => WpfTestHost.Run(() =>
    {
        var updater = new Updater(new UpdateService(_dir, new FakeGitHub(Release("v9.1.0", Good), Good)), () => true, new Version(9, 0, 2, 0), _dir);
        int found = 0;
        updater.Found += _ => found++;
        updater.CheckAsync().GetAwaiter().GetResult();
        Assert.Equal(1, found);
        Assert.Contains("9.1.0", updater.Status);
        Assert.False(updater.CanInstall);
        updater.InstallAsync().GetAwaiter().GetResult();
        Assert.False(updater.Busy); // a copy that was never installed is left alone
        updater.Dispose();
    });

    [Fact]
    public void ClickingTheAlert_AsksForTheUpdatePage() => IslandRig.Run(_dir, rig =>
    {
        int asked = 0;
        rig.Win.UpdateAlertClicked += (_, _) => asked++;
        rig.Queue.Enqueue(new IslandNotification { Title = "ISLAND 9.1.0 is out", Subtitle = "Click to update", Kind = NotificationKind.Update });
        rig.Pump();
        rig.Click();
        Assert.Equal(1, asked);
    });
}
