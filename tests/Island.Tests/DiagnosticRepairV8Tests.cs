using System.IO.Compression;
using System.Net;
using Island.Core.Activity;
using Island.Core.Companion;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Utilities;
using Xunit;

namespace Island.Tests;

public sealed class DiagnosticRepairV8Tests : IDisposable
{
    private readonly string _tempDir;

    public DiagnosticRepairV8Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"island_diag_v8_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void SimultaneousFourProviders_StayStrictlyIsolated_EvenWithSharedThreadIdsAndProject()
    {
        var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(_tempDir, "hist.json")));
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddSeconds(-30);

        // Deliberately reuse the same project directory AND matching thread_id="shared-42" across Codex & ChatGPT
        var cx = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0,
            PayloadJson = "{\"session_id\":\"shared-42\",\"thread_id\":\"shared-42\",\"cwd\":\"C:\\\\Projects\\\\Workspace\",\"tool_name\":\"bash\",\"command\":\"pytest\"}"
        }, settings);

        var cgBrowser = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "chatgpt-browser",
            HookEvent = "generating",
            ReceivedUtc = t0.AddSeconds(1),
            PayloadJson = "{\"session_id\":\"browser-99\",\"thread_id\":\"shared-42\",\"state\":\"generating\",\"browser\":\"Google Chrome\",\"sourceHost\":\"chatgpt.com\"}"
        }, settings);

        var cl = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(2),
            PayloadJson = "{\"session_id\":\"claude-77\",\"cwd\":\"C:\\\\Projects\\\\Workspace\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"App.cs\"}}"
        }, settings);

        var agy = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(3),
            PayloadJson = "{\"conversationId\":\"agy-88\",\"workspacePaths\":[\"C:\\\\Projects\\\\Workspace\"],\"toolCall\":{\"name\":\"replace_file_content\",\"args\":{\"TargetFile\":\"Router.cs\"}}}"
        }, settings);

        Assert.NotNull(cx);
        Assert.NotNull(cgBrowser);
        Assert.NotNull(cl);
        Assert.NotNull(agy);

        var sessions = router.GetSessionsSnapshot();
        Assert.Equal(4, sessions.Count);
        Assert.Single(sessions, s => s.Agent == AgentKind.OpenAICodex && s.SessionId == "shared-42");
        Assert.Single(sessions, s => s.Agent == AgentKind.ChatGPT && s.SessionId == "browser-99" && s.State == AgentActivityState.Generating);
        Assert.Single(sessions, s => s.Agent == AgentKind.ClaudeCode && s.SessionId == "claude-77");
        Assert.Single(sessions, s => s.Agent == AgentKind.Antigravity && s.SessionId == "agy-88");

        // Ensure disabling ChatGPT does not drop Codex, Claude, or Antigravity
        var noChatGpt = settings.Clone();
        noChatGpt.AgentEnableChatGPT = false;
        Assert.Null(router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "chatgpt-browser",
            HookEvent = "completed",
            ReceivedUtc = t0.AddSeconds(5),
            PayloadJson = "{\"session_id\":\"browser-99\",\"state\":\"completed\"}"
        }, noChatGpt));
        Assert.NotNull(router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PostToolUse",
            ReceivedUtc = t0.AddSeconds(6),
            PayloadJson = "{\"session_id\":\"shared-42\",\"tool_name\":\"apply_patch\",\"file_path\":\"Main.cs\"}"
        }, noChatGpt));
    }

    [Fact]
    public void PresenceClassification_IsolatesCodexDesktopWrapperFromStandaloneAndBrowserChatGpt()
    {
        var now = DateTimeOffset.UtcNow;
        var raw = new List<AgentPresenceService.RawProcessInfo>
        {
            // Microsoft Store Codex Desktop wrapper (has ChatGPT.exe name inside OpenAI.Codex!)
            new(30648, 1000, "ChatGPT", @"C:\Program Files\WindowsApps\OpenAI.Codex_1.0\app\ChatGPT.exe", @"""C:\Program Files\WindowsApps\OpenAI.Codex_1.0\app\ChatGPT.exe""", "ChatGPT", now.AddMinutes(-5)),
            // Browser window on Codex web should NOT be tagged as ChatGPT web conversation
            new(11111, 1000, "chrome", @"C:\Program Files\Google\Chrome\chrome.exe", "", "ChatGPT · Codex - Google Chrome", now.AddMinutes(-2)),
            // Actual browser window on ChatGPT
            new(22222, 1000, "msedge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "", "ChatGPT - Work - Microsoft Edge", now.AddMinutes(-1))
        };

        var classified = AgentPresenceService.ClassifyProcesses(raw, now);

        Assert.Single(classified, p => p.Provider == AgentKind.OpenAICodex && p.ProcessId == 30648 && p.ProjectName == "Codex Desktop");
        Assert.Single(classified, p => p.Provider == AgentKind.ChatGPT && p.ProcessId == 22222);
        Assert.DoesNotContain(classified, p => p.ProcessId == 11111 && p.Provider == AgentKind.ChatGPT);
    }

    [Fact]
    public void LoopbackBridgeOriginPolicy_RejectsUntrustedWebOriginsAndAllowsChatGptOrExtension()
    {
        Assert.True(ChatGptLoopbackBridgeServer.IsTrustedOriginOrLoopbackClient("https://chatgpt.com", IPAddress.Loopback));
        Assert.True(ChatGptLoopbackBridgeServer.IsTrustedOriginOrLoopbackClient("https://chat.openai.com", IPAddress.Loopback));
        Assert.True(ChatGptLoopbackBridgeServer.IsTrustedOriginOrLoopbackClient("chrome-extension://abcdef", IPAddress.Loopback));
        Assert.False(ChatGptLoopbackBridgeServer.IsTrustedOriginOrLoopbackClient("https://evil.example", IPAddress.Loopback));
        Assert.False(ChatGptLoopbackBridgeServer.IsTrustedOriginOrLoopbackClient("https://chatgpt.com", IPAddress.Parse("192.168.1.50")));
    }

    [Fact]
    public void ProgressConfidenceModel_ExtractsCodexAndClaudeSteps_KeepsIndeterminateHonestAndGated()
    {
        var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(_tempDir, "hprog.json")));
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddSeconds(-20);

        // Codex with explicit todos array -> Exact progress strictly < 100% while active
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0,
            PayloadJson = "{\"session_id\":\"cx-steps\",\"todos\":[{\"title\":\"Parse\",\"status\":\"completed\"},{\"title\":\"Build\",\"status\":\"in_progress\"},{\"title\":\"Test\",\"status\":\"pending\"}]}"
        }, settings);

        var cx = router.GetSession("OpenAICodex:cx-steps");
        Assert.NotNull(cx);
        Assert.Equal(ProgressConfidenceMode.Exact, cx!.ProgressSnapshot.ConfidenceMode);
        Assert.InRange(cx.ProgressSnapshot.Percent!.Value, 30.0, 34.0);

        // Claude without steps -> Indeterminate (never null-checked into fake 50%)
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(1),
            PayloadJson = "{\"session_id\":\"cl-indet\",\"tool_name\":\"Edit\",\"file_path\":\"Service.cs\"}"
        }, settings);

        var cl = router.GetSession("ClaudeCode:cl-indet");
        Assert.NotNull(cl);
        Assert.Equal(ProgressConfidenceMode.Indeterminate, cl!.ProgressSnapshot.ConfidenceMode);
        Assert.Null(cl.ProgressSnapshot.Percent);

        // Completion -> Completed (100%), then new Composing/Working turn resets cleanly below 100%
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "Stop",
            ReceivedUtc = t0.AddSeconds(10),
            PayloadJson = "{\"session_id\":\"cl-indet\"}"
        }, settings);
        Assert.Equal(ProgressConfidenceMode.Completed, cl.ProgressSnapshot.ConfidenceMode);
        Assert.Equal(100.0, cl.ProgressSnapshot.Percent);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(12),
            PayloadJson = "{\"session_id\":\"cl-indet\",\"tool_name\":\"Read\",\"file_path\":\"Next.cs\"}"
        }, settings);
        Assert.Equal(ProgressConfidenceMode.Indeterminate, cl.ProgressSnapshot.ConfidenceMode);
        Assert.Null(cl.ProgressSnapshot.Percent);
    }

    [Fact]
    public void MiniToolsAndFileDrop_IsoQrValidation_Persistence_AndFolderCopyZipWork()
    {
        // Calculator: power, comma decimal, division by zero guard
        Assert.Equal(16.0, MiniToolsEngine.EvaluateMath("2 ^ 4").Value);
        Assert.Equal(5.5, MiniToolsEngine.EvaluateMath("2,5 + 3").Value);
        Assert.False(MiniToolsEngine.EvaluateMath("10 / 0").Success);

        // Units: cross-category gives clear incompatibility error; time & length work
        Assert.True(MiniToolsEngine.ConvertUnit(2, "hr", "min").Result == 120.0);
        var cross = MiniToolsEngine.ConvertUnit(100, "c", "km");
        Assert.False(cross.Success);
        Assert.Contains("Cannot convert", cross.Formatted);

        // Real ISO/IEC 18004 QR Code checks: empty rejected, >106B rejected, valid V1/V2 structural bits + SVG
        Assert.False(MiniToolsEngine.TryGenerateQrMatrix("").Success);
        Assert.False(MiniToolsEngine.TryGenerateQrMatrix(new string('A', 120)).Success);

        var qr = MiniToolsEngine.TryGenerateQrMatrix("https://github.com/ShriShailesh-source/NOTCH-windows");
        Assert.True(qr.Success);
        Assert.Equal(4, qr.Version);
        Assert.Equal(33, qr.Matrix.GetLength(0));
        // Dark module invariant at (4*V + 9, 8) = (21, 8)
        Assert.True(qr.Matrix[(4 * qr.Version) + 9, 8]);
        // Top-left finder center (3x3 solid dark inside 1-cell border)
        Assert.True(qr.Matrix[3, 3]);
        Assert.False(qr.Matrix[1, 1]);
        string svg = MiniToolsEngine.QrMatrixToSvg(qr.Matrix);
        Assert.Contains("<svg", svg);

        // Persistence across restart for MiniToolsStateStore
        string statePath = Path.Combine(_tempDir, "mini.json");
        var st1 = new MiniToolsStateStore(statePath);
        st1.Update(s => { s.LastCalcExpression = "3 ^ 3"; s.LastColorHex = "#ABCDEF"; });
        var st2 = new MiniToolsStateStore(statePath);
        Assert.Equal("3 ^ 3", st2.GetSnapshot().LastCalcExpression);
        Assert.Equal("#ABCDEF", st2.GetSnapshot().LastColorHex);

        // FileDrop folder copy, move, cycle guard, ZIP & restart reload
        string fdPath = Path.Combine(_tempDir, "fd.json");
        string srcFolder = Path.Combine(_tempDir, "SampleFolder");
        Directory.CreateDirectory(Path.Combine(srcFolder, "Sub"));
        File.WriteAllText(Path.Combine(srcFolder, "Sub", "hello.txt"), "notch");

        var fd1 = new FileDropService(fdPath);
        fd1.AddDroppedPaths(new[] { srcFolder });

        string destDir = Path.Combine(_tempDir, "Dest");
        Directory.CreateDirectory(destDir);
        Assert.False(fd1.CopyOrMoveFile(srcFolder, Path.Combine(srcFolder, "Sub"), move: false).Success);
        Assert.True(fd1.CopyOrMoveFile(srcFolder, destDir, move: false).Success);
        Assert.True(File.Exists(Path.Combine(destDir, "SampleFolder", "Sub", "hello.txt")));

        string zipOut = Path.Combine(_tempDir, "bundle.zip");
        var (zipOk, _, _) = fd1.CreateZipArchive(new[] { srcFolder }, zipOut);
        Assert.True(zipOk);
        using (var za = ZipFile.OpenRead(zipOut))
            Assert.Contains(za.Entries, e => e.FullName == "SampleFolder/Sub/hello.txt");

        var fd2 = new FileDropService(fdPath);
        Assert.Single(fd2.GetRecent());
    }

    [Fact]
    public void LongRunningRadarProcess_HeartbeatPreventsFalseExpirationOverFifteenMinutes()
    {
        var radar = new DesktopActivityRadarService();
        var start = DateTimeOffset.UtcNow.AddMinutes(-20);
        var proc = new WindowsOperationMonitorService.RawCommandProcess(9991, "dotnet", "dotnet build Island.sln", start);

        var first = radar.SampleActiveBuildAndToolProcesses(() => new[] { proc }, start);
        Assert.Single(first);

        // Still running 17 minutes later -> heartbeat keeps it alive cleanly without duplicate cards
        var later = start.AddMinutes(17);
        radar.SampleActiveBuildAndToolProcesses(() => new[] { proc }, later);

        var recent = radar.GetRecentActivities();
        Assert.Single(recent);
        Assert.Equal(DesktopActivityStatus.Running, recent[0].Status);
        Assert.Equal(later, recent[0].LastUpdatedAtUtc);
    }
}
