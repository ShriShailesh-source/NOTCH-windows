using Island.Core.Intelligence;
using Xunit;

namespace Island.Tests;

/// <summary>Files that programs fetch for themselves must not show up as downloads, least of all as failed ones.</summary>
public sealed class BackgroundDownloadTests
{
    [Theory]
    [InlineData("g.live.com", true)] // OneDrive looking up its settings
    [InlineData("edgedl.me.gvt1.com", true)]
    [InlineData("notg.live.com", false)]
    [InlineData("example.com", false)]
    public void UpdateHosts_AreIgnored(string host, bool ignored) =>
        Assert.Equal(ignored, WindowsNativeDownloadHelper.IsBackgroundUpdateHost(host));

    [Theory]
    [InlineData(@"C:\Users\someone\AppData\Local\Temp\wct6BAA.tmp", true)]
    [InlineData(@"C:\Users\someone\AppData\Local\Temp\setup.exe", false)]
    [InlineData(@"C:\Users\someone\Downloads\BIT1234.tmp", false)]
    [InlineData("", false)]
    public void AProgramsOwnTempFile_IsIgnored(string path, bool ignored) =>
        Assert.Equal(ignored, WindowsNativeDownloadHelper.IsProgramsOwnTempFile(path));
}
