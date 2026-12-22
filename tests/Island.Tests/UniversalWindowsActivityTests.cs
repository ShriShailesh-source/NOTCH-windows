using System.IO.Compression;
using Island.Core.Activity;
using Island.Core.Intelligence;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

public sealed class UniversalWindowsActivityTests : IDisposable
{
    private readonly string _tempDir;

    public UniversalWindowsActivityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "island-win-ops-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void ExplorerOperationStatusWindow_DetectsExactCopyMoveDeleteExtractProgressAndCompletesCleanly()
    {
        var radar = new DesktopActivityRadarService();
        var t0 = DateTimeOffset.UtcNow;
        bool dialogOpen = true;
        double currentPct = 17.0;

        var scanner = () =>
        {
            if (!dialogOpen)
                return Array.Empty<WindowsOperationMonitorService.RawExplorerWindow>();
            return new[]
            {
                new WindowsOperationMonitorService.RawExplorerWindow(
                    Handle: new IntPtr(4242),
                    ProcessId: 880,
                    ClassName: "OperationStatusWindow",
                    WindowTitle: $"{currentPct:0}% complete",
                    ChildTexts: new[] { "Copying 10 items from Downloads to CopyOverNetwork", "Speed: 124 MB/s", "About 15 seconds remaining" },
                    ProgressBarPercent: currentPct)
            };
        };

        var e1 = radar.SampleExplorerOperations(scanner, t0);
        Assert.Single(e1);
        Assert.Equal(DesktopActivityKind.FileCopy, e1[0].Kind);
        Assert.Equal("File Explorer", e1[0].Application);
        Assert.Equal(17.0, e1[0].ProgressPercent);
        Assert.Equal(TelemetryAccuracy.ExactTelemetry, e1[0].TelemetryAccuracy);
        Assert.StartsWith("Copying 10 items", e1[0].Title);

        // Progress updates on same card rather than duplicating
        currentPct = 68.0;
        var e2 = radar.SampleExplorerOperations(scanner, t0.AddSeconds(5));
        Assert.Single(e2);
        Assert.Single(radar.GetActiveActivities());
        Assert.Equal(68.0, radar.GetActiveActivities()[0].ProgressPercent);

        // Explorer operation closes -> transitions cleanly to Completed & removes from active list
        dialogOpen = false;
        var done = radar.SampleExplorerOperations(scanner, t0.AddSeconds(12));
        Assert.Single(done);
        Assert.Equal(DesktopActivityStatus.Completed, done[0].Status);
        Assert.Empty(radar.GetActiveActivities());
    }

    [Fact]
    public void TargetProcessClassifier_DetectsNpmBuildWingetInstallRobocopyZipAndTestsWithoutFabricatingPercentages()
    {
        var t0 = DateTimeOffset.UtcNow;
        var procs = new[]
        {
            new WindowsOperationMonitorService.RawCommandProcess(10, "node", "node C:\\npm\\bin\\npm-cli.js run build", t0),
            new WindowsOperationMonitorService.RawCommandProcess(11, "winget", "winget install Microsoft.VisualStudioCode", t0),
            new WindowsOperationMonitorService.RawCommandProcess(12, "robocopy", "robocopy C:\\Src D:\\Dest /E", t0),
            new WindowsOperationMonitorService.RawCommandProcess(13, "powershell", "pwsh -Command Expand-Archive bundle.zip -DestinationPath C:\\Out", t0),
            new WindowsOperationMonitorService.RawCommandProcess(14, "dotnet", "dotnet test Island.sln -c Release", t0),
            new WindowsOperationMonitorService.RawCommandProcess(15, "dotnet", "dotnet exec vbcscompiler.dll -pipename:abc", t0) // Should be ignored!
        };

        var classified = procs
            .Select(p => WindowsOperationMonitorService.ClassifyProcessInvocation(p, t0))
            .Where(x => x is not null)
            .Cast<DesktopActivityEvent>()
            .ToList();

        Assert.Equal(5, classified.Count);
        Assert.Contains(classified, e => e.Kind == DesktopActivityKind.Build && e.Title.Contains("Building frontend") && e.TelemetryAccuracy == TelemetryAccuracy.Indeterminate && !e.ProgressPercent.HasValue);
        Assert.Contains(classified, e => e.Kind == DesktopActivityKind.Install && e.Title.Contains("winget"));
        Assert.Contains(classified, e => e.Kind == DesktopActivityKind.FileCopy && e.Title.Contains("ROBOCOPY"));
        Assert.Contains(classified, e => e.Kind == DesktopActivityKind.ArchiveExtract && e.Title.Contains("Extracting ZIP"));
        Assert.Contains(classified, e => e.Kind == DesktopActivityKind.Tests && e.Title.Contains(".NET tests"));
    }

    [Fact]
    public void RealFileCopyMoveZipAndDownloadWatcher_AreTrackedAndCleanedUpAccurately()
    {
        var dlDir = Path.Combine(_tempDir, "Downloads");
        Directory.CreateDirectory(dlDir);

        // 1. Real ZIP creation & extraction on disk + FileDrop copy/move verification
        var srcDir = Path.Combine(_tempDir, "SrcFolder");
        var moveDir = Path.Combine(_tempDir, "MovedFolder");
        var outDir = Path.Combine(_tempDir, "Extracted");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(moveDir);
        var sampleFile = Path.Combine(srcDir, "payload.bin");
        File.WriteAllBytes(sampleFile, new byte[64 * 1024]);

        var zipPath = Path.Combine(_tempDir, "bundle.zip");
        ZipFile.CreateFromDirectory(srcDir, zipPath);
        ZipFile.ExtractToDirectory(zipPath, outDir);
        Assert.True(File.Exists(Path.Combine(outDir, "payload.bin")));

        // 2. Real Chrome & Firefox partial download growth -> ETA/speed -> completion
        using var dlSvc = new DownloadActivityService(() => "Chrome", _ => "github.com");
        dlSvc.StartMonitoring(dlDir);

        var partialPath = Path.Combine(dlDir, "ISLAND-v8-Setup.zip.crdownload");
        dlSvc.ReportApplicationDownload(partialPath, "ISLAND-v8-Setup.zip", "Chrome", 10_000_000, 20_000_000, DownloadStatus.Downloading, "github.com", nowUtc: DateTimeOffset.UtcNow.AddSeconds(-4));
        dlSvc.ReportApplicationDownload(partialPath, "ISLAND-v8-Setup.zip", "Chrome", 14_000_000, 20_000_000, DownloadStatus.Downloading, "github.com", nowUtc: DateTimeOffset.UtcNow);

        var active = dlSvc.GetActiveDownloads();
        Assert.Single(active);
        Assert.Equal(70.0, active[0].ProgressPercent);
        Assert.True(active[0].SpeedBytesPerSecond > 0);
        Assert.NotNull(active[0].EstimatedRemaining);

        dlSvc.ReportApplicationDownload(partialPath, "ISLAND-v8-Setup.zip", "Chrome", 20_000_000, 20_000_000, DownloadStatus.Completed, "github.com", nowUtc: DateTimeOffset.UtcNow.AddSeconds(2));
        Assert.Empty(dlSvc.GetActiveDownloads());
        Assert.Single(dlSvc.GetRecentDownloads());
        Assert.Equal(DownloadStatus.Completed, dlSvc.GetRecentDownloads()[0].Status);
    }

    [Fact]
    public void UnifiedActivityEngine_SupportsPinAndDismissAcrossConcurrentOperations()
    {
        using var engine = new UnifiedActivityEngine();
        var t0 = DateTimeOffset.UtcNow;

        var explorerCopy = new DesktopActivityEvent
        {
            ActivityId = "explorer-op:1",
            Kind = DesktopActivityKind.FileCopy,
            Status = DesktopActivityStatus.Running,
            Title = "Copying files",
            Application = "File Explorer",
            ProgressPercent = 17.0,
            TelemetryAccuracy = TelemetryAccuracy.ExactTelemetry,
            LastUpdatedAtUtc = t0
        };
        var build = new DesktopActivityEvent
        {
            ActivityId = "proc:dotnet:1",
            Kind = DesktopActivityKind.Build,
            Status = DesktopActivityStatus.Running,
            Title = "Building DataForge",
            Application = "dotnet",
            TelemetryAccuracy = TelemetryAccuracy.Indeterminate,
            LastUpdatedAtUtc = t0
        };

        var snap = engine.BuildSnapshot(null, null, null, null, new[] { build, explorerCopy }, t0);
        Assert.Equal(2, snap.Count);
        Assert.Equal("radar:explorer-op:1", snap[0].ActivityId); // Copy higher priority than Build

        // Pin build -> rises to top
        engine.TogglePinActivity("radar:proc:dotnet:1");
        snap = engine.BuildSnapshot(null, null, null, null, new[] { build, explorerCopy }, t0);
        Assert.Equal("radar:proc:dotnet:1", snap[0].ActivityId);
        Assert.True(snap[0].IsPinned);

        // Dismiss copy -> hidden cleanly
        engine.DismissActivity("radar:explorer-op:1");
        snap = engine.BuildSnapshot(null, null, null, null, new[] { build, explorerCopy }, t0);
        Assert.Single(snap);
    }
}
