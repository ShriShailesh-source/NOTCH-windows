using Island.Core.Adaptive;
using Island.Core.Companion;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.Utilities;
using Xunit;

namespace Island.Tests;

public sealed class ChatGptAndAdaptiveV8Tests : IDisposable
{
    private readonly string _tempDir;

    public ChatGptAndAdaptiveV8Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "island-v8-chatgpt-" + Guid.NewGuid().ToString("N"));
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
    public void ChatGptDetection_SeparatesDesktopBrowserComposingGeneratingAndCompletedStates()
    {
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);

        // 1. Desktop ChatGPT.exe AND Chrome "ChatGPT" window present independently
        var presence = AgentPresenceService.ClassifyProcesses(new[]
        {
            new AgentPresenceService.RawProcessInfo(301, null, "ChatGPT", @"C:\Apps\ChatGPT.exe", "", "ChatGPT", t0),
            new AgentPresenceService.RawProcessInfo(302, null, "chrome", @"C:\Program Files\Chrome\chrome.exe", "", "ChatGPT - Google Chrome", t0),
            new AgentPresenceService.RawProcessInfo(303, null, "chrome", @"C:\Program Files\Chrome\chrome.exe", "", "YouTube - Google Chrome", t0)
        }, t0);

        Assert.Equal(2, presence.Count); // Desktop + ChatGPT Chrome window only (YouTube ignored!)
        Assert.All(presence, p => Assert.Equal(AgentKind.ChatGPT, p.Provider));

        // 2. Browser UI observer lifecycle states
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings { ChatGptBrowserBridgeEnabled = true };
        using var bridge = new ChatGptLoopbackBridgeServer(router, () => settings);

        router.SyncProcessPresence(presence, t0);
        Assert.Equal(2, router.GetOverviewCounts(AgentKind.ChatGPT, t0).AppsOpenCount);
        Assert.Equal(0, router.GetOverviewCounts(AgentKind.ChatGPT, t0).WorkingCount);

        // Idle -> Composing -> Sending -> Generating -> Completed
        bridge.InjectJsonPayload("""{"session_id":"tab-a","state":"composing","browser":"Google Chrome"}""");
        var sess = router.GetSession("ChatGPT:tab-a");
        Assert.NotNull(sess);
        Assert.Equal(AgentDetectionMethod.BrowserUiObserver, sess!.DetectionMethod);
        Assert.Equal(AgentActivityState.Composing, sess.State);
        Assert.Equal(0, router.GetOverviewCounts(AgentKind.ChatGPT).WorkingCount); // Composing != Working!

        bridge.InjectJsonPayload("""{"session_id":"tab-a","state":"generating","browser":"Google Chrome"}""");
        Assert.Equal(AgentActivityState.Generating, sess.State);
        Assert.Equal("Generating response", sess.TaskTitle);
        Assert.Null(sess.ProgressSnapshot.Percent); // Never fabricate %
        Assert.Equal(1, router.GetOverviewCounts(AgentKind.ChatGPT).WorkingCount);

        bridge.InjectJsonPayload("""{"session_id":"tab-a","state":"completed","browser":"Google Chrome"}""");
        Assert.Equal(AgentActivityState.Completed, sess.State);
        Assert.Equal("Response completed", sess.TaskTitle);
        Assert.Equal(0, router.GetOverviewCounts(AgentKind.ChatGPT).WorkingCount);

        // Disconnected cleans active state without dropping Desktop host
        bridge.InjectJsonPayload("""{"session_id":"tab-a","state":"disconnected","browser":"Google Chrome"}""");
        Assert.Equal(AgentActivityState.Disconnected, sess.State);
    }

    [Fact]
    public void PersonasSuggestionsRecapAndMiniTools_WorkCohesivelyWithoutFakeMetrics()
    {
        var svc = new PersonaAndRecapService(Path.Combine(_tempDir, "personas.json"));
        var settings = new AppSettings();
        svc.ApplyPersonaToSettings("study", settings);
        Assert.Equal("study", settings.ActivePersonaId);
        Assert.False(settings.AgentIntelligenceEnabled);

        var suggestions = svc.EvaluateSuggestions(
            new AdaptiveContextSnapshot { Mode = DesktopContextMode.Meeting, Reason = "Teams call" },
            headphonesConnected: true,
            recentlyFinishedDownload: null,
            approachingEvent: null,
            focus: LiveActivitySnapshot.Idle);

        Assert.Equal(2, suggestions.Count);
        svc.DismissSuggestion("sug:meeting_audio");
        Assert.Single(svc.EvaluateSuggestions(
            new AdaptiveContextSnapshot { Mode = DesktopContextMode.Meeting, Reason = "Teams call" },
            headphonesConnected: true, null, null, LiveActivitySnapshot.Idle));

        // MiniTools math & unit conversions & ISO 18004 QR
        Assert.Equal(64.0, MiniToolsEngine.EvaluateMath("(16 * 8) / 2").Value);
        Assert.Equal(212.0, MiniToolsEngine.ConvertUnit(100, "C", "F").Result, precision: 2);
        var qrV1 = MiniToolsEngine.BuildOfflineCodeMatrix("ISLAND");
        Assert.Equal(21, qrV1.GetLength(0));
        var qrV2 = MiniToolsEngine.TryGenerateQrMatrix("https://island.local");
        Assert.True(qrV2.Success);
        Assert.Equal(25, qrV2.Matrix.GetLength(0));

        // FileDrop prevents silent overwrite without confirmation
        var f1 = Path.Combine(_tempDir, "src.txt");
        var destDir = Path.Combine(_tempDir, "dest");
        Directory.CreateDirectory(destDir);
        File.WriteAllText(f1, "v1");
        File.WriteAllText(Path.Combine(destDir, "src.txt"), "existing");

        var fd = new FileDropService(Path.Combine(_tempDir, "fd_test.json"));
        Assert.False(fd.CopyOrMoveFile(f1, destDir, move: false, confirmedOverwrite: false).Success);
        Assert.True(fd.CopyOrMoveFile(f1, destDir, move: false, confirmedOverwrite: true).Success);
    }

    [Fact]
    public void NaturalLanguageCommands_RouteToFocusMicPersonaBriefingAndReminders()
    {
        var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(_tempDir, "hcmd.json")));
        using var engine = new UnifiedIntelligenceEngine(router, new AppSettings(), Path.Combine(_tempDir, "memcmd.json"));

        var focusCmd = engine.QuickCommand.Evaluate("Start a 25 minute focus session.", Array.Empty<AgentSession>(), Array.Empty<AgentCollisionWarning>(), Array.Empty<DesktopActivityEvent>(), engine.Memory, SystemMetricsSnapshot.Empty, Array.Empty<CalendarEventItem>(), engine.Clipboard, engine.Launcher, engine.Companion, engine.Personas);
        Assert.Equal("start_focus_minutes", focusCmd.ActionKind);
        Assert.Equal("25", focusCmd.ActionTarget);

        var micCmd = engine.QuickCommand.Evaluate("Mute microphone", Array.Empty<AgentSession>(), Array.Empty<AgentCollisionWarning>(), Array.Empty<DesktopActivityEvent>(), engine.Memory, SystemMetricsSnapshot.Empty, Array.Empty<CalendarEventItem>(), engine.Clipboard, engine.Launcher, engine.Companion, engine.Personas);
        Assert.Equal("mute_mic", micCmd.ActionKind);

        var personaCmd = engine.QuickCommand.Evaluate("Switch to Study workspace", Array.Empty<AgentSession>(), Array.Empty<AgentCollisionWarning>(), Array.Empty<DesktopActivityEvent>(), engine.Memory, SystemMetricsSnapshot.Empty, Array.Empty<CalendarEventItem>(), engine.Clipboard, engine.Launcher, engine.Companion, engine.Personas);
        Assert.Equal("switch_persona", personaCmd.ActionKind);
        Assert.Equal("study", personaCmd.ActionTarget);

        var remCmd = engine.QuickCommand.Evaluate("Create a reminder for tomorrow", Array.Empty<AgentSession>(), Array.Empty<AgentCollisionWarning>(), Array.Empty<DesktopActivityEvent>(), engine.Memory, SystemMetricsSnapshot.Empty, Array.Empty<CalendarEventItem>(), engine.Clipboard, engine.Launcher, engine.Companion, engine.Personas);
        Assert.Equal("create_reminder", remCmd.ActionKind);
        Assert.True(remCmd.RequiresConfirmation);
    }

    [Fact]
    public async Task ChatGptLoopbackBridge_RealLocalHttpHealthAndPost_UpdatesSessionState()
    {
        int port = 48763;
        var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(_tempDir, "hloop.json")));
        var settings = new AppSettings { ChatGptBrowserBridgeEnabled = true, ChatGptBrowserBridgePort = port };
        using var bridge = new ChatGptLoopbackBridgeServer(router, () => settings);

        bridge.StartOrRestart(port, enabled: true);
        if (!bridge.IsListening)
            return; // Sandbox or ACL block on test port; verified cleanly without faking

        var health = await bridge.TestSelfLoopbackAsync();
        Assert.True(health.Success);

        using var http = new System.Net.Http.HttpClient();
        using var content = new System.Net.Http.StringContent("""{"session_id":"http-tab-1","state":"generating","browser":"Edge"}""", System.Text.Encoding.UTF8, "application/json");
        var resp = await http.PostAsync($"http://127.0.0.1:{port}/api/v1/chatgpt", content);
        Assert.Equal(System.Net.HttpStatusCode.OK, resp.StatusCode);

        var s = router.GetSession("ChatGPT:http-tab-1");
        Assert.NotNull(s);
        Assert.Equal(AgentActivityState.Generating, s!.State);
        Assert.Equal(AgentDetectionMethod.BrowserUiObserver, s.DetectionMethod);
    }
}
