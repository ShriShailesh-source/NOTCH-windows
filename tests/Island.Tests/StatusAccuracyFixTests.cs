using System.Net;
using Island.Core.Intelligence;
using Xunit;

namespace Island.Tests;

public class StatusAccuracyFixTests
{
    private static AgentPresenceService.RawProcessInfo Claude(int pid, string path, string cmd)
        => new(pid, null, "claude", path, cmd, string.Empty, DateTimeOffset.UtcNow);

    [Fact]
    public void ClaudeDesktopHelpersAreNotCountedAsSeparateApps()
    {
        const string desktop = @"C:\Program Files\WindowsApps\Claude_1.0\app\claude.exe";
        var result = AgentPresenceService.ClassifyProcesses(new[]
        {
            Claude(1, desktop, "claude.exe"),
            Claude(2, desktop, "claude.exe --type=renderer"),
            Claude(3, desktop, "claude.exe --type=gpu-process"),
            Claude(4, @"C:\Users\x\.local\bin\claude.exe", "claude")
        }, DateTimeOffset.UtcNow);

        Assert.Equal(2, result.Count);
        Assert.Single(result, p => p.IsDesktopHostOnly);
    }

    [Theory]
    [InlineData("https://chatgpt.com", true)]
    [InlineData("https://chatgpt.com.example.net", false)]
    [InlineData("https://chat.openai.com.evil.test", false)]
    public void BridgeOriginMustMatchExactly(string origin, bool trusted)
        => Assert.Equal(trusted, ChatGptLoopbackBridgeServer.IsTrustedOriginOrLoopbackClient(origin, IPAddress.Loopback));

    [Fact]
    public void SilentExternalFeedExpires()
    {
        var service = new DownloadActivityService();
        var start = DateTimeOffset.UtcNow;
        service.ReportApplicationDownload("ext:1", "file.zip", "Chrome", 10, 100, nowUtc: start);

        service.RefreshActiveDownloads(start.AddSeconds(60));
        Assert.Single(service.GetActiveDownloads());

        service.RefreshActiveDownloads(start.AddMinutes(3));
        Assert.Empty(service.GetActiveDownloads());
    }
}
