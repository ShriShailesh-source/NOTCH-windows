using Island.Core.Intelligence;
using Xunit;

namespace Island.Tests;

/// <summary>Downloads written straight to their final name, with no .crdownload rename to mark the end.</summary>
public sealed class DownloadCompletionTests : IDisposable
{
    private const int PdfBytes = 808_838;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"island_dl_done_{Guid.NewGuid():N}");

    public DownloadCompletionTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static DownloadActivityService CreateService() => new(
        customBrowserDetector: () => "Chrome",
        customZoneDomainReader: _ => "",
        customFileOwnerDetector: _ => "Chrome",
        customDirectoryDiscoverer: Array.Empty<string>);

    [Fact]
    public void FileWrittenDirectlyToFinalName_SeenByRealWatcher_Completes()
    {
        string pdf = Path.Combine(_tempDir, "CN_Project_Report.pdf");
        using var svc = CreateService();
        svc.StartMonitoring(_tempDir);

        File.WriteAllBytes(pdf, new byte[PdfBytes]);
        Assert.True(SpinWait.SpinUntil(
            () => svc.GetActiveDownloads().Any(d => d.BytesDownloaded == PdfBytes), TimeSpan.FromSeconds(10)));
        svc.StopMonitoring();

        svc.RefreshActiveDownloads(DateTimeOffset.UtcNow.AddSeconds(30));

        Assert.Empty(svc.GetActiveDownloads());
        var done = Assert.Single(svc.GetRecentDownloads());
        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.Equal(PdfBytes, done.BytesDownloaded);
        Assert.Equal(100.0, done.ProgressPercent);
    }

    [Fact]
    public void FileWrittenDirectlyToFinalName_StaysActiveUntilWriterClosesIt()
    {
        string pdf = Path.Combine(_tempDir, "report.pdf");
        using var svc = CreateService();
        var t0 = DateTimeOffset.UtcNow;

        using (var writer = new FileStream(pdf, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            writer.Write(new byte[4096]);
            writer.Flush();
            svc.HandleFileActivity(pdf, "report.pdf", nowUtc: t0);
            svc.RefreshActiveDownloads(t0.AddSeconds(5));
            Assert.Equal(DownloadStatus.Downloading, Assert.Single(svc.GetActiveDownloads()).Status);
        }

        svc.RefreshActiveDownloads(t0.AddSeconds(6));
        Assert.Empty(svc.GetActiveDownloads());
        Assert.Equal(DownloadStatus.Completed, Assert.Single(svc.GetRecentDownloads()).Status);
    }

    [Fact]
    public void LateChangeAfterRename_DoesNotAddTheDownloadAgain_ButANewDownloadIsTracked()
    {
        string partial = Path.Combine(_tempDir, "report.pdf.crdownload");
        string pdf = Path.Combine(_tempDir, "report.pdf");
        using var svc = CreateService();
        var t0 = DateTimeOffset.UtcNow;

        svc.HandleFileActivity(partial, "report.pdf.crdownload", 1000, nowUtc: t0);
        File.WriteAllBytes(pdf, new byte[PdfBytes]);
        svc.HandleFileRenamed(partial, pdf, "report.pdf", nowUtc: t0.AddSeconds(1));

        Assert.Null(svc.HandleFileActivity(pdf, "report.pdf", nowUtc: t0.AddSeconds(2)));
        Assert.Empty(svc.GetActiveDownloads());
        Assert.Equal(DownloadStatus.Completed, Assert.Single(svc.GetRecentDownloads()).Status);

        // Deleting it and downloading the same file again is a new download
        svc.HandleFileDeleted(pdf, t0.AddSeconds(3));
        Assert.NotNull(svc.HandleFileActivity(pdf, "report.pdf", nowUtc: t0.AddSeconds(4)));
        Assert.Single(svc.GetActiveDownloads());
    }

    [Fact]
    public void FinalNamePlaceholderBesidePartial_LeavesNothingBehindAfterRename()
    {
        string partial = Path.Combine(_tempDir, "setup.zip.part");
        string final = Path.Combine(_tempDir, "setup.zip");
        using var svc = CreateService();
        var t0 = DateTimeOffset.UtcNow;

        svc.HandleFileActivity(final, "setup.zip", 0, knownSourceApp: "Firefox", nowUtc: t0);
        svc.HandleFileActivity(partial, "setup.zip.part", 4096, nowUtc: t0);
        Assert.Equal(2, svc.GetActiveDownloads().Count);
        svc.HandleFileRenamed(partial, final, "setup.zip", 8192, t0.AddSeconds(1));

        Assert.Empty(svc.GetActiveDownloads());
        Assert.Equal(DownloadStatus.Completed, Assert.Single(svc.GetRecentDownloads()).Status);
    }
}
