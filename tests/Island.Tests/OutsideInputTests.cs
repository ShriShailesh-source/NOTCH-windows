using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Island.App.Services;
using Island.Core.Intelligence;
using Xunit;

namespace Island.Tests;

/// <summary>What other programs can and cannot make ISLAND do.</summary>
[Collection("event pipe")]
public sealed class OutsideInputTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-outside").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string NewFile(string name)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void FolderNameCarryingACommand_OpensNothing()
    {
        string trap = _dir + "\\x\" & calc & \"\\..";
        Assert.True(Directory.Exists(trap)); // Windows says yes, which is why checking that alone was not enough
        Assert.Null(SafeOpen.TerminalCommand(trap));
        Assert.Null(SafeOpen.Command(trap, mayRun: false));
    }

    [Fact]
    public void Terminal_GetsTheFolderAsAPlace_NotAsACommand()
    {
        var start = SafeOpen.TerminalCommand(_dir)!;
        Assert.Equal(_dir, start.WorkingDirectory);
        Assert.Equal("", start.Arguments);
        Assert.Null(SafeOpen.TerminalCommand("relative"));
        Assert.Null(SafeOpen.TerminalCommand(Path.Combine(_dir, "missing")));
    }

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("run.bat")]
    [InlineData("page.html")]
    [InlineData("script.ps1")]
    [InlineData("link.lnk")]
    [InlineData("noextension")]
    public void ProgramsReportedFromOutside_AreShownInTheirFolder_NotRun(string name)
    {
        string file = NewFile(name);
        var start = SafeOpen.Command(file, mayRun: false)!;
        Assert.Equal("explorer.exe", start.FileName);
        Assert.Equal($"/select,\"{file}\"", start.Arguments);
        Assert.Equal(file, SafeOpen.Command(file, mayRun: true)!.FileName); // picked from the person's own app list
    }

    [Fact]
    public void Documents_StillOpen()
    {
        string file = NewFile("notes.md");
        Assert.Equal(file, SafeOpen.Command(file, mayRun: false)!.FileName);
    }

    [Fact]
    public async Task Pipe_TakesEventsOnlyFromThisWindowsUser_AndASilentClientBlocksNobody()
    {
        using var server = new NamedPipeAgentBridgeServer();
        var got = new TaskCompletionSource<RawAgentBridgeEnvelope>();
        server.EnvelopeReceived += (_, e) => { if (e.Source == "outside-test") got.TrySetResult(e); };
        server.Start();

        using var silent = new NamedPipeClientStream(".", NamedPipeAgentBridgeServer.PipeName, PipeDirection.Out);
        await silent.ConnectAsync(5000);
        var allowed = silent.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>().Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference);
        Assert.Equal([WindowsIdentity.GetCurrent().User!], allowed);

        using (var bridge = new NamedPipeClientStream(".", NamedPipeAgentBridgeServer.PipeName, PipeDirection.Out))
        {
            await bridge.ConnectAsync(5000);
            await bridge.WriteAsync(Encoding.UTF8.GetBytes("""{"Source":"outside-test","HookEvent":"Stop","PayloadJson":"{}"}"""));
        }
        Assert.Equal("Stop", (await got.Task.WaitAsync(TimeSpan.FromSeconds(10))).HookEvent);

        // After five seconds the silent one is let go, so writing to it fails
        await Task.Delay(5500);
        Assert.ThrowsAny<IOException>(() => silent.Write("{}"u8));
    }

    [Fact]
    public void RunningTools_AreFoundWithTheirCommandLine()
    {
        using var tool = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep 30 # island-marker\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var seen = WindowsOperationMonitorService.QueryTargetProcessesWithCommandLines().Single(p => p.ProcessId == tool.Id);
            Assert.Equal("powershell", seen.ProcessName, ignoreCase: true);
            Assert.Contains("island-marker", seen.CommandLine);
            Assert.InRange((DateTimeOffset.UtcNow - seen.StartedUtc).TotalSeconds, -1, 30);
        }
        finally { tool.Kill(); }
    }
}
