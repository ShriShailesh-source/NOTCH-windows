using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using Island.App.Views;
using Island.Core.Activity;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public sealed class DownloadMonitoringV8Tests : IDisposable
{
    private readonly string _tempDir;

    public DownloadMonitoringV8Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"island_dl_v8_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ChromeUnconfirmedRename_UpgradesFileNameCleanlyWithoutDuplicates()
    {
        var svc = new DownloadActivityService(
            customBrowserDetector: () => "Chrome",
            customZoneDomainReader: _ => "github.com",
            customFileOwnerDetector: _ => "Chrome",
            customDirectoryDiscoverer: Array.Empty<string>);

        var t0 = DateTimeOffset.UtcNow.AddSeconds(-10);
        string unconfirmed = Path.Combine(_tempDir, "Unconfirmed 48192.crdownload");
        string namedPartial = Path.Combine(_tempDir, "WindowsInstaller.zip.crdownload");
        string finalFile = Path.Combine(_tempDir, "WindowsInstaller.zip");

        var dl1 = svc.HandleFileActivity(unconfirmed, "Unconfirmed 48192.crdownload", 64_000, nowUtc: t0);
        Assert.NotNull(dl1);
        Assert.Equal("Preparing download...", dl1!.FileName);

        var dl2 = svc.HandleFileRenamed(unconfirmed, namedPartial, "WindowsInstaller.zip.crdownload", 256_000, t0.AddSeconds(1));
        Assert.NotNull(dl2);
        Assert.Equal("WindowsInstaller.zip", dl2!.FileName);
        Assert.Equal("Chrome", dl2.SourceApplication);
        Assert.Single(svc.GetActiveDownloads());

        var done = svc.HandleFileRenamed(namedPartial, finalFile, "WindowsInstaller.zip", 1_048_576, t0.AddSeconds(3));
        Assert.NotNull(done);
        Assert.Equal(DownloadStatus.Completed, done!.Status);
        Assert.Equal(100.0, done.ProgressPercent);
        Assert.Empty(svc.GetActiveDownloads());
    }

    [Fact]
    public void FirefoxPartReplaceRace_CompletesCleanlyInsteadOfFalseCancel()
    {
        var svc = new DownloadActivityService(
            customBrowserDetector: () => "Edge",
            customZoneDomainReader: _ => "mozilla.org",
            customFileOwnerDetector: _ => "Firefox",
            customDirectoryDiscoverer: Array.Empty<string>);

        var t0 = DateTimeOffset.UtcNow.AddSeconds(-5);
        string partFile = Path.Combine(_tempDir, "archive.tar.xz.part");
        string finalFile = Path.Combine(_tempDir, "archive.tar.xz");
        File.WriteAllBytes(finalFile, new byte[8192]);

        var dl = svc.HandleFileActivity(partFile, "archive.tar.xz.part", 4096, isPartialOverride: true, nowUtc: t0);
        Assert.NotNull(dl);
        Assert.Equal("Firefox", dl!.SourceApplication);

        // Firefox deletes .part after flushing final bytes to finalFile
        var result = svc.HandleFileDeleted(partFile, t0.AddSeconds(2));
        Assert.NotNull(result);
        Assert.Equal(DownloadStatus.Completed, result!.Status);
        Assert.Equal("archive.tar.xz", result.FileName);
        Assert.Empty(svc.GetActiveDownloads());
    }

    [Fact]
    public void ConcurrentChromeAndEdgeDownloads_DoNotMixProgressOrAttribution()
    {
        string chromePartial = Path.Combine(_tempDir, "build-chrome.zip.crdownload");
        string edgePartial = Path.Combine(_tempDir, "iso-edge.iso.crdownload");

        var svc = new DownloadActivityService(
            customBrowserDetector: () => "Chrome",
            customZoneDomainReader: _ => "",
            customFileOwnerDetector: p => p.Contains("edge", StringComparison.OrdinalIgnoreCase) ? "Edge" : "Chrome",
            customDirectoryDiscoverer: Array.Empty<string>);

        var t0 = DateTimeOffset.UtcNow.AddSeconds(-10);
        svc.HandleFileActivity(chromePartial, "build-chrome.zip.crdownload", 1_000_000, isPartialOverride: true, knownSourceApp: "Chrome", nowUtc: t0);
        svc.HandleFileActivity(edgePartial, "iso-edge.iso.crdownload", 5_000_000, isPartialOverride: true, knownSourceApp: "Edge", nowUtc: t0.AddMilliseconds(200));

        var active = svc.GetActiveDownloads();
        Assert.Equal(2, active.Count);
        Assert.Single(active, d => d.SourceApplication == "Chrome" && d.FileName == "build-chrome.zip" && d.BytesDownloaded == 1_000_000);
        Assert.Single(active, d => d.SourceApplication == "Edge" && d.FileName == "iso-edge.iso" && d.BytesDownloaded == 5_000_000);
    }

    [Fact]
    public void PausedAndResumedDownload_DoesNotTimeoutAsInterrupted_AndEmitsAccurateUnifiedProgress()
    {
        var svc = new DownloadActivityService(
            customBrowserDetector: () => "Chrome",
            customZoneDomainReader: _ => "",
            customFileOwnerDetector: _ => "Chrome",
            customDirectoryDiscoverer: Array.Empty<string>);
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);

        // Active 40% and 99.8% raw bytes both stay strictly < 100% (max 99.4% -> "99%") until Completed
        var d1 = svc.ReportApplicationDownload("ext:chrome:7", "sdk.zip", "Chrome", 400_000, 1_000_000, DownloadStatus.Downloading, "example.com", nowUtc: t0);
        Assert.NotNull(d1);
        Assert.InRange(d1!.ProgressPercent!.Value, 39.9, 40.1);

        var dNear = svc.ReportApplicationDownload("ext:chrome:7", "sdk.zip", "Chrome", 999_000, 1_000_000, DownloadStatus.Downloading, "example.com", nowUtc: t0.AddSeconds(2));
        Assert.True(dNear!.ProgressPercent < 99.5);
        Assert.NotEqual("100%", $"{dNear.ProgressPercent.Value:0}%");

        // Paused even for >60s -> stays Active/Waiting cleanly without dropping as Interrupted
        var dPaused = svc.ReportApplicationDownload("ext:chrome:7", "sdk.zip", "Chrome", 400_000, 1_000_000, DownloadStatus.Paused, "example.com", nowUtc: t0.AddSeconds(5));
        Assert.Equal(DownloadStatus.Paused, dPaused!.Status);
        svc.RefreshActiveDownloads(nowUtc: t0.AddSeconds(90), interruptionTimeout: TimeSpan.FromSeconds(15));
        Assert.Single(svc.GetActiveDownloads());
        Assert.Equal(DownloadStatus.Paused, svc.GetActiveDownloads()[0].Status);

        // Unified engine renders Paused cleanly as Waiting
        var unifiedEngine = new UnifiedActivityEngine();
        var items = unifiedEngine.BuildSnapshot(null, svc.GetActiveDownloads(), LiveActivitySnapshot.Idle, MediaSessionInfo.Empty, null, t0.AddSeconds(90));
        Assert.Single(items);
        Assert.Equal(UnifiedActivityState.Waiting, items[0].State);
        Assert.Equal(40.0, items[0].SafeProgressPercent);

        // Resumed -> Downloading
        var dResumed = svc.ReportApplicationDownload("ext:chrome:7", "sdk.zip", "Chrome", 750_000, 1_000_000, DownloadStatus.Downloading, "example.com", nowUtc: t0.AddSeconds(92));
        Assert.Equal(DownloadStatus.Downloading, dResumed!.Status);
        Assert.InRange(dResumed.ProgressPercent!.Value, 74.9, 75.1);

        // Completed -> 100%
        var dDone = svc.ReportApplicationDownload("ext:chrome:7", "sdk.zip", "Chrome", 1_000_000, 1_000_000, DownloadStatus.Completed, "example.com", nowUtc: t0.AddSeconds(95));
        Assert.Equal(100.0, dDone!.ProgressPercent);
        Assert.Empty(svc.GetActiveDownloads());
    }

    [Fact]
    public void LoopbackDownloadsBridge_EnforcesSecurity_AndMergesWithWatcherPartialFile()
    {
        var settings = new AppSettings { ChatGptBrowserBridgeEnabled = true, ActivityRadarEnabled = true, RadarMonitorDownloads = true };
        var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(_tempDir, "h.json")));
        var dlSvc = new DownloadActivityService(
            customBrowserDetector: () => "Edge",
            customZoneDomainReader: _ => "",
            customFileOwnerDetector: _ => "Edge",
            customDirectoryDiscoverer: Array.Empty<string>);

        string finalTarget = Path.Combine(_tempDir, "Installer.msi");
        string partialTarget = finalTarget + ".crdownload";
        dlSvc.HandleFileActivity(partialTarget, "Installer.msi.crdownload", 1_000_000, isPartialOverride: true, knownSourceApp: "Edge");

        using var bridge = new ChatGptLoopbackBridgeServer(router, () => settings, json => dlSvc.IngestBrowserDownloadPayload(json));

        // Origin & loopback IP enforcement for /api/v1/downloads
        Assert.False(ChatGptLoopbackBridgeServer.IsTrustedDownloadBridgeOrigin("https://malicious.example", IPAddress.Loopback));
        Assert.False(ChatGptLoopbackBridgeServer.IsTrustedDownloadBridgeOrigin("https://chatgpt.com", IPAddress.Loopback));
        Assert.False(ChatGptLoopbackBridgeServer.IsTrustedDownloadBridgeOrigin("chrome-extension://abc", IPAddress.Parse("192.168.1.50")));
        Assert.True(ChatGptLoopbackBridgeServer.IsTrustedDownloadBridgeOrigin("chrome-extension://abcdefghijklmnop", IPAddress.Loopback));
        Assert.True(ChatGptLoopbackBridgeServer.IsTrustedDownloadBridgeOrigin("moz-extension://12345678", IPAddress.Loopback));

        // Extension payload enriches existing watcher entry (1 card total, exact totalBytes & percentage!)
        var escapedPath = finalTarget.Replace(@"\", @"\\");
        bridge.InjectDownloadsJsonPayload(
            $"{{\"events\":[{{\"downloadId\":\"88\",\"filename\":\"{escapedPath}\",\"browser\":\"Edge\",\"bytesReceived\":5000000,\"totalBytes\":10000000,\"state\":\"in_progress\",\"paused\":false,\"safeDomain\":\"downloads.example.org\"}}]}}");

        Assert.Equal(1, bridge.TotalDownloadBridgeEvents);
        var active = dlSvc.GetActiveDownloads();
        Assert.Single(active);
        Assert.Equal("Edge", active[0].SourceApplication);
        Assert.Equal("downloads.example.org", active[0].SafeDomain);
        Assert.Equal(10_000_000, active[0].TotalBytes);
        Assert.Equal(50.0, active[0].ProgressPercent);
    }

    [Fact]
    public void BitsSyncAndVisibilityAutoReveal_WorkWithoutFakeHistoryOrFocusStealing()
    {
        var jobs = new List<BitsDownloadSnapshot>
        {
            new("old-job", "Old.zip", @"C:\Downloads\Old.zip", "Old.zip", "old.example", 500, 500, DownloadStatus.Completed, ""),
            new("live-job", "Runtime.exe", @"C:\Downloads\Runtime.exe", "Runtime.exe", "cdn.example", 2_500_000, 5_000_000, DownloadStatus.Downloading, "")
        };

        var svc = new DownloadActivityService(
            customBrowserDetector: () => "Browser",
            customZoneDomainReader: _ => "",
            customFileOwnerDetector: _ => "",
            customBitsProvider: () => jobs,
            customDirectoryDiscoverer: Array.Empty<string>);

        Assert.True(svc.SyncBitsDownloads());
        var active = svc.GetActiveDownloads();
        Assert.Single(active);
        Assert.Equal("Windows BITS", active[0].SourceApplication);
        Assert.Equal("Runtime.exe", active[0].FileName);
        Assert.Equal(50.0, active[0].ProgressPercent);

        // Auto-reveal brings compact island onto InteractiveOverlay when download is active (unless fullscreen-blocked)
        var settings = new AppSettings { VisibilityMode = IslandVisibilityMode.Automatic };
        Assert.Equal(
            IslandWindowLayer.Background,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.Compact, false, false, false, false, hasAutoRevealActivity: false));
        Assert.Equal(
            IslandWindowLayer.InteractiveOverlay,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.Compact, false, false, false, false, hasAutoRevealActivity: true));
        Assert.Equal(
            IslandWindowLayer.FullscreenHidden,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.Compact, false, false, false, isFullscreenBlocked: true, hasAutoRevealActivity: true));
    }

    [Fact]
    public void BidirectionalGuidTempAndExtension_AlwaysDeduplicatesToSingleCard()
    {
        var dlSvc = new DownloadActivityService(
            customBrowserDetector: () => "Chrome",
            customZoneDomainReader: _ => "",
            customFileOwnerDetector: _ => "Edge",
            customDirectoryDiscoverer: Array.Empty<string>);

        string finalPath = Path.Combine(_tempDir, "SinglePkg.zip");
        string guidTmp = Path.Combine(_tempDir, $"{Guid.NewGuid()}.tmp");

        // Extension arrives first -> then Chromium GUID.tmp arrives -> then GUID.tmp renames to finalPath
        dlSvc.ReportApplicationDownload("ext:edge:101", "SinglePkg.zip", "Edge", 500_000, 2_000_000, DownloadStatus.Downloading, "cdn.example", destinationPath: finalPath);
        dlSvc.HandleFileActivity(guidTmp, Path.GetFileName(guidTmp), 500_000, isPartialOverride: true);

        Assert.Single(dlSvc.GetActiveDownloads());
        Assert.Equal("SinglePkg.zip", dlSvc.GetActiveDownloads()[0].FileName);

        dlSvc.HandleFileRenamed(guidTmp, finalPath, "SinglePkg.zip", 2_000_000);
        Assert.Empty(dlSvc.GetActiveDownloads());
        Assert.Single(dlSvc.GetRecentDownloads());
        Assert.Equal(DownloadStatus.Completed, dlSvc.GetRecentDownloads()[0].Status);
    }

    [Fact]
    public void AutoRevealAndDownloaderScreen_ActivateOnlyForActiveDownloadsUntilCompleted()
    {
        WpfTestHost.Run(() =>
        {
            var settingsSvc = new SettingsService(Path.Combine(_tempDir, "settings.json"));
            var settings = settingsSvc.Current;
            settings.VisibilityMode = IslandVisibilityMode.Automatic;
            settings.ActivityRadarEnabled = true;
            settings.RadarMonitorDownloads = true;
            settings.AgentIntelligenceEnabled = true;
            settings.ChatGptBrowserBridgeEnabled = true;
            settings.KeepAgentPillVisible = true; // with it off, see AgentPillTuckTests
            settings.AnimationsEnabled = false;
            settingsSvc.Update(settings);

            var history = new AgentHistoryService(Path.Combine(_tempDir, "history.json"));
            var router = new AgentEventRouter(history);
            using var engine = new UnifiedIntelligenceEngine(router, settings, Path.Combine(_tempDir, "memory.json"));
            var stateMachine = new IslandStateMachine();

            var win = new IslandWindow(
                settingsSvc,
                new DisplayMonitorService(),
                new SmtcMediaService(),
                new CalendarService(Path.Combine(_tempDir, "cal.json")),
                new SystemMonitorService(),
                new NotificationQueueService(),
                new LiveActivityService(),
                new FullscreenDetectorService(),
                router,
                history,
                stateMachine,
                suppressEnvironmentHooks: true,
                intelligenceEngine: engine);

            try
            {
                // 1. A busy AI keeps the island on screen in Automatic mode
                router.Ingest(new RawAgentBridgeEnvelope
                {
                    Source = "antigravity",
                    HookEvent = "PreToolUse",
                    PayloadJson = """{"session_id":"agy-dl-test","tool_name":"edit_file","file_path":"C:/src/A.cs"}"""
                }, settings);
                engine.ChatGptBridge.InjectJsonPayload("""{"session_id":"gpt-dl-test","state":"generating","browser":"Chrome","tab_active":true}""");
                Assert.True(win.QaHasAutoRevealActivity());

                // 2. Starting a download enables auto-reveal and isolates the expanded panel to Downloader-only mode
                engine.Downloads.ReportApplicationDownload("ext:chrome:42", "ISO-Release.zip", "Chrome", 25_000_000, 100_000_000, DownloadStatus.Downloading, "cdn.example");
                Assert.True(win.QaHasAutoRevealActivity());

                win.QaRenderDownloaderOrAgentForTest();
                Assert.Equal(IslandState.AgentActivity, stateMachine.CurrentState);
                Assert.Equal("Downloads", win.AgentPanelTitleText.Text);
                Assert.Equal(Visibility.Collapsed, win.AgentHeaderTabsGroup.Visibility);
                Assert.Equal(Visibility.Collapsed, win.AgentProviderFilterBar.Visibility);
                Assert.Equal(Visibility.Collapsed, win.AgentActiveWorkHeader.Visibility);
                Assert.Equal(Visibility.Collapsed, win.AgentSystemActivityHeader.Visibility);
                Assert.Equal(Visibility.Collapsed, win.AgentRecentActivityHeaderGrid.Visibility);
                Assert.Equal(Visibility.Collapsed, win.AgentAppsDrawerCard.Visibility);
                Assert.Single(win.AgentDownloadsPanel.Children);

                // 3. Completing download keeps Downloader view stable until user collapses back to Compact
                engine.Downloads.ReportApplicationDownload("ext:chrome:42", "ISO-Release.zip", "Chrome", 100_000_000, 100_000_000, DownloadStatus.Completed, "cdn.example");
                win.QaRenderDownloaderOrAgentForTest();
                Assert.Equal("Downloads", win.AgentPanelTitleText.Text);
                Assert.Equal(Visibility.Collapsed, win.AgentActiveWorkHeader.Visibility);

                // 4. After collapsing back to Compact (no active download), future AgentActivity open restores full Agents view
                win.QaCollapseToCompactForTest();
                Assert.Equal(IslandState.Compact, stateMachine.CurrentState);
                win.QaRenderDownloaderOrAgentForTest();
                Assert.Equal("Agents", win.AgentPanelTitleText.Text);
                Assert.Equal(Visibility.Visible, win.AgentHeaderTabsGroup.Visibility);
                Assert.Equal(Visibility.Visible, win.AgentProviderFilterBar.Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }
}
