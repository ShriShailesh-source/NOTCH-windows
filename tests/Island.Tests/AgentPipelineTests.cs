using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Island.Core.Intelligence;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

[Collection("event pipe")] // the pipe has one name, so its tests take turns
public class AgentPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public AgentPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"island-pipeline-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Theory]
    [InlineData(@"C:\ISLAND\ISLAND-Bridge.exe", @"C:\ISLAND\ISLAND-Bridge.exe --source codex")]
    [InlineData(@"C:\ISLAND\My Apps\ISLAND-Bridge.exe", @"& 'C:\ISLAND\My Apps\ISLAND-Bridge.exe' --source codex")]
    public void CodexHookCommand_CanBeRunByPowerShell(string bridge, string expectedStart)
    {
        var path = Path.Combine(_tempDir, "codex-hooks.json");
        var installer = new AgentHookInstallerService(Path.Combine(_tempDir, "diag.json"));

        Assert.True(installer.InstallCodexHooks(bridge, path));

        var command = JsonNode.Parse(File.ReadAllText(path))!["hooks"]!["Stop"]![0]!["hooks"]![0]!["command"]!.ToString();
        Assert.StartsWith(expectedStart, command);
        Assert.Contains("PermissionRequest", File.ReadAllText(path));
        Assert.True(installer.ValidateHookConfig(AgentKind.OpenAICodex, path).Valid);
    }

    [Fact]
    public void PresenceClassify_FiltersElectronHelpersAndPreservesMultipleInstances()
    {
        var now = DateTimeOffset.UtcNow;
        var raw = new List<AgentPresenceService.RawProcessInfo>
        {
            new(1001, 500, "Antigravity", @"C:\Apps\Antigravity\Antigravity.exe", @"""C:\Apps\Antigravity\Antigravity.exe""", "DYNAMIC-ISLAND - Antigravity", now.AddMinutes(-10)),
            new(1002, 1001, "Antigravity", @"C:\Apps\Antigravity\Antigravity.exe", @"""C:\Apps\Antigravity\Antigravity.exe"" --type=renderer", "", now.AddMinutes(-10)),
            new(1003, 1001, "Antigravity", @"C:\Apps\Antigravity\Antigravity.exe", @"""C:\Apps\Antigravity\Antigravity.exe"" --type=gpu-process", "", now.AddMinutes(-10)),
            new(1004, 500, "Antigravity", @"C:\Apps\Antigravity\Antigravity.exe", @"""C:\Apps\Antigravity\Antigravity.exe""", "BackendApi - Antigravity", now.AddMinutes(-3)),
            new(2001, 500, "codex", @"C:\WindowsApps\OpenAI.Codex\app\resources\codex.exe", @"codex.exe app-server", "", now.AddMinutes(-5)),
            new(2002, 500, "codex", @"C:\Tools\codex.exe", @"codex.exe --cd C:\Repos\AlphaProj", "", now.AddMinutes(-2)),
            new(3001, 500, "claude", @"C:\Tools\claude.exe", @"claude.exe --cwd C:\Repos\BetaProj", "", now.AddMinutes(-1)),
            new(4001, 500, "ChatGPT", @"C:\WindowsApps\OpenAI.Codex\app\ChatGPT.exe", @"""C:\WindowsApps\OpenAI.Codex\app\ChatGPT.exe""", "Codex", now.AddMinutes(-5)),
            new(4002, 4001, "ChatGPT", @"C:\WindowsApps\OpenAI.Codex\app\ChatGPT.exe", @"""C:\WindowsApps\OpenAI.Codex\app\ChatGPT.exe"" --type=utility", "", now.AddMinutes(-5)),
            new(4003, 500, "ChatGPT", @"C:\WindowsApps\OpenAI.ChatGPT\ChatGPT.exe", @"""C:\WindowsApps\OpenAI.ChatGPT\ChatGPT.exe""", "ChatGPT", now.AddMinutes(-1)),
        };

        var classified = AgentPresenceService.ClassifyProcesses(raw, now);

        var agy = classified.Where(p => p.Provider == AgentKind.Antigravity).ToList();
        Assert.Equal(2, agy.Count);
        Assert.Contains(agy, a => a.ProcessId == 1001 && a.ProjectName == "DYNAMIC-ISLAND");
        Assert.Contains(agy, a => a.ProcessId == 1004 && a.ProjectName == "BackendApi");

        var codex = classified.Where(p => p.Provider == AgentKind.OpenAICodex).ToList();
        Assert.Equal(2, codex.Count);
        Assert.Contains(codex, c => c.ProcessId == 2001 && c.ProjectName == "Codex Desktop");
        Assert.Contains(codex, c => c.ProcessId == 2002 && c.ProjectName == "AlphaProj");

        var claude = classified.Where(p => p.Provider == AgentKind.ClaudeCode).ToList();
        Assert.Single(claude);
        Assert.Equal("BetaProj", claude[0].ProjectName);

        var chatGpt = classified.Where(p => p.Provider == AgentKind.ChatGPT).ToList();
        Assert.Single(chatGpt);
        Assert.Equal(4003, chatGpt[0].ProcessId);
        Assert.Equal("ChatGPT", chatGpt[0].ProjectName);
        Assert.True(chatGpt[0].IsDesktopHostOnly);
    }

    [Fact]
    public void HookInstaller_WritesValidAntigravityGoRegexAndRejectsBrokenWildcard()
    {
        var fakeBridge = Path.Combine(_tempDir, "ISLAND-Bridge.exe");
        File.WriteAllText(fakeBridge, "placeholder");
        var hooksPath = Path.Combine(_tempDir, "agy_hooks.json");
        var diagPath = Path.Combine(_tempDir, "diag.json");

        var installer = new AgentHookInstallerService(diagPath);
        Assert.True(installer.InstallAntigravityHooks(fakeBridge, hooksPath));

        var (found, valid, err) = installer.ValidateHookConfig(AgentKind.Antigravity, hooksPath);
        Assert.True(found);
        Assert.True(valid, err);

        var doc = JsonNode.Parse(File.ReadAllText(hooksPath))!.AsObject();
        var hooks = doc["island-activity-observer"]!.AsObject();
        Assert.NotNull(hooks["PreToolUse"]);
        Assert.NotNull(hooks["PostToolUse"]);
        Assert.NotNull(hooks["PreInvocation"]);
        Assert.NotNull(hooks["PostInvocation"]);
        Assert.NotNull(hooks["Stop"]);
        Assert.Null(hooks["SessionStart"]); // Unsupported flat key omitted cleanly
        Assert.Equal(".*", hooks["PreToolUse"]![0]!["matcher"]!.GetValue<string>());

        // Simulate broken "*" Go regex from old schema
        File.WriteAllText(hooksPath, File.ReadAllText(hooksPath).Replace("\".*\"", "\"*\""));
        var (brokenFound, brokenValid, brokenErr) = installer.ValidateHookConfig(AgentKind.Antigravity, hooksPath);
        Assert.True(brokenFound);
        Assert.False(brokenValid);
        Assert.Contains("Invalid Go regex matcher", brokenErr, StringComparison.OrdinalIgnoreCase);

        // Missing bridge executable must also be flagged invalid
        File.Delete(fakeBridge);
        installer.InstallAntigravityHooks(fakeBridge, hooksPath);
        var (_, missingBinValid, missingBinErr) = installer.ValidateHookConfig(AgentKind.Antigravity, hooksPath);
        Assert.False(missingBinValid);
        Assert.Contains("does not exist", missingBinErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diagnostics_SeparatesPingFromRealEventsAndPinpointsFailureStage()
    {
        var diagPath = Path.Combine(_tempDir, "diag_sep.json");
        var installer = new AgentHookInstallerService(diagPath);

        installer.RecordPingVerification(AgentKind.OpenAICodex, DateTimeOffset.UtcNow);
        Assert.NotNull(installer.GetLastPingTimestamp(AgentKind.OpenAICodex));
        Assert.Null(installer.GetLastVerifiedTimestamp(AgentKind.OpenAICodex));

        var history = new AgentHistoryService(Path.Combine(_tempDir, "hist.json"));
        var router = new AgentEventRouter(history);
        var now = DateTimeOffset.UtcNow;

        var processes = new[]
        {
            new AgentProcessPresence("OpenAICodex:pid-12", AgentKind.OpenAICodex, "OpenAI Codex", 12, 1, "codex", @"C:\codex.exe", "", "Codex Desktop", "", now, now),
            new AgentProcessPresence("ChatGPT:pid-99", AgentKind.ChatGPT, "ChatGPT", 99, 1, "ChatGPT", @"C:\ChatGPT.exe", "", "ChatGPT Desktop", "ChatGPT", now, now)
        };
        router.SyncProcessPresence(processes, now);
        router.MarkSessionsUiNotified(router.GetSessionsSnapshot().Select(s => s.SessionKey));

        var diagnostics = installer.InspectPipelineDiagnostics(processes, router);
        var chatGptDiag = diagnostics.Single(d => d.Provider == AgentKind.ChatGPT);
        Assert.True(chatGptDiag.ApplicationProcessDetected);
        Assert.False(chatGptDiag.HookConfigFound);
        Assert.True(chatGptDiag.SessionReachedUi);
        Assert.Contains("No Provider Hook API", chatGptDiag.FailureStage);

        var codexDiag = diagnostics.Single(d => d.Provider == AgentKind.OpenAICodex);
        Assert.True(codexDiag.ApplicationProcessDetected);
        Assert.False(codexDiag.HookActuallyFired);
        Assert.Null(codexDiag.LastRealEventUtc);
        Assert.NotNull(codexDiag.LastPingUtc);
    }

    [Fact]
    public void Router_MaintainsIndependentProcessInstancesAndUpgradesMatchingSessionOnRealHook()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "router_hist.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);

        // 1. Two Antigravity instances running, 0 hook events yet
        var p1 = new AgentProcessPresence("Antigravity:pid-101", AgentKind.Antigravity, "Antigravity", 101, 1, "Antigravity", @"C:\Antigravity.exe", "", "ProjectA", "ProjectA - Antigravity", t0, t0);
        var p2 = new AgentProcessPresence("Antigravity:pid-202", AgentKind.Antigravity, "Antigravity", 202, 1, "Antigravity", @"C:\Antigravity.exe", "", "ProjectB", "ProjectB - Antigravity", t0.AddSeconds(5), t0);

        bool changed = router.SyncProcessPresence(new[] { p1, p2 }, t0);
        Assert.True(changed);

        var initialSessions = router.GetSessionsSnapshot().Where(s => s.Agent == AgentKind.Antigravity).ToList();
        Assert.Equal(2, initialSessions.Count);
        Assert.All(initialSessions, s =>
        {
            Assert.Equal(AgentActivityState.Discovered, s.State);
            Assert.False(s.HasConfirmedTaskActivity);
            Assert.Equal("Activity unavailable", s.CurrentActivity);
            Assert.Equal(AgentDetectionMethod.ProcessOnly, s.DetectionMethod);
        });

        // 2. Real hook event arrives for ProjectA -> upgrades PID 101 session into HybridConfirmed without clobbering ProjectB
        var ev = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(20),
            PayloadJson = """{"conversationId":"conv-proj-a","workspacePaths":["C:\\Code\\ProjectA"],"toolCall":{"name":"edit_file","args":{"TargetFile":"Program.cs"}}}"""
        }, settings);

        Assert.NotNull(ev);
        var afterHook = router.GetSessionsSnapshot().Where(s => s.Agent == AgentKind.Antigravity).ToList();
        Assert.Equal(2, afterHook.Count);

        var projASess = afterHook.Single(s => s.ProjectName == "ProjectA");
        Assert.True(projASess.HasConfirmedTaskActivity);
        Assert.Equal(AgentDetectionMethod.HybridConfirmed, projASess.DetectionMethod);
        Assert.Equal(101, projASess.ProcessId);

        var projBSess = afterHook.Single(s => s.ProjectName == "ProjectB");
        Assert.False(projBSess.HasConfirmedTaskActivity);
        Assert.Equal(AgentActivityState.Discovered, projBSess.State);

        // 3. PID 202 closes unexpectedly while PID 101 remains running
        router.SyncProcessPresence(new[] { p1 }, t0.AddSeconds(40));
        var afterExit = router.GetSessionsSnapshot().Where(s => s.Agent == AgentKind.Antigravity).ToList();
        Assert.False(afterExit.Single(s => s.ProjectName == "ProjectB").IsProcessAlive);
        Assert.Equal(AgentActivityState.Disconnected, afterExit.Single(s => s.ProjectName == "ProjectB").State);
        Assert.True(afterExit.Single(s => s.ProjectName == "ProjectA").IsProcessAlive);

        // 4. Synthetic diagnostic ping must NOT count as real provider event or create real session
        var synEv = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "__synthetic_diag",
            IsSimulated = true,
            PayloadJson = """{"session_id":"__diag_test"}"""
        }, settings);
        Assert.NotNull(synEv);
        Assert.Equal(0, router.GetProviderRoutingDiagnostics(AgentKind.ClaudeCode).RealEventsRouted);
        Assert.Equal(1, router.GetProviderRoutingDiagnostics(AgentKind.Antigravity).RealEventsRouted);
    }

    [Fact]
    public async Task NamedPipeServer_HandlesConcurrentBurstWithoutDroppingPayloads()
    {
        using var server = new NamedPipeAgentBridgeServer();
        var received = new System.Collections.Concurrent.ConcurrentBag<RawAgentBridgeEnvelope>();
        server.EnvelopeReceived += (_, env) => received.Add(env);
        server.Start();

        await Task.Delay(100);

        var tasks = Enumerable.Range(0, 5).Select(async i =>
        {
            var env = new RawAgentBridgeEnvelope
            {
                Source = "claude",
                HookEvent = "PreToolUse",
                ReceivedUtc = DateTimeOffset.UtcNow,
                PayloadJson = $"{{\"session_id\":\"burst-{i}\",\"cwd\":\"C:\\\\Proj\",\"tool_name\":\"Read\"}}"
            };
            var json = JsonSerializer.Serialize(env);
            using var client = new NamedPipeClientStream(".", NamedPipeAgentBridgeServer.PipeName, PipeDirection.Out);
            await client.ConnectAsync(1500);
            var bytes = Encoding.UTF8.GetBytes(json);
            await client.WriteAsync(bytes);
            await client.FlushAsync();
        });

        await Task.WhenAll(tasks);

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (received.Count < 5 && DateTime.UtcNow < deadline)
            await Task.Delay(40);

        Assert.Equal(5, received.Count);
        Assert.Equal(0, server.TotalDeserializeErrors);
        Assert.True(server.TryGetSourceStats("claude", out var stats));
        Assert.True(stats.Received >= 5);
        Assert.True(stats.Deserialized >= 5);
    }

    [Theory]
    [InlineData("$p = Join-Path $env:USERPROFILE 'Desktop\\idk'; New-Item -ItemType File -Path $p", "Running New-Item")]
    [InlineData("$x = 1", "Running a command")]
    [InlineData("if (-not (Test-Path a)) { Set-Content a '' }", "Running Set-Content")]
    [InlineData("cargo run", "Running cargo")]
    public void CommandLabel_NeverShowsAScriptVariable(string command, string expected)
    {
        Assert.Equal(expected, Island.Core.Intelligence.AntigravityAdapter.DescribeCommandAction(command));
    }
}
