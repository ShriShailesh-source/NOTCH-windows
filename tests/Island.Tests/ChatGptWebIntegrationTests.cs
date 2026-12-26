using System.Net;
using System.Net.Http;
using System.Text;
using Island.Core.Activity;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public sealed class ChatGptWebIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public ChatGptWebIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "island-chatgpt-web-" + Guid.NewGuid().ToString("N"));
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
    public void AppSettings_LeavesChatGptBrowserBridgeOffByDefault()
    {
        var defaults = AppSettings.Default;
        Assert.False(defaults.ChatGptBrowserBridgeEnabled);
        Assert.Equal(47629, defaults.ChatGptBrowserBridgePort);
    }

    [Fact]
    public void ChatGptWebLifecycle_NeverFabricatesPercentagesOrEtas_AndDrivesCompactBanner()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h_life.json"));
        var router = new AgentEventRouter(history);
        var unified = new UnifiedActivityEngine();
        var settings = new AppSettings { ChatGptBrowserBridgeEnabled = true };
        using var bridge = new ChatGptLoopbackBridgeServer(router, () => settings);

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_111","conversation_key":"c_111","state":"idle","browser":"Brave","tab_active":true}""");
        var session = router.GetSession("ChatGPT:chatgpt-web-tab1-c_111");
        Assert.NotNull(session);
        Assert.Equal(AgentActivityState.Idle, session!.State);
        Assert.False(session.HasCompactBannerActivity());
        Assert.Null(session.ProgressSnapshot.Percent);

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_111","conversation_key":"c_111","state":"composing","browser":"Brave","tab_active":true}""");
        Assert.Equal(AgentActivityState.Composing, session.State);
        Assert.True(session.HasCompactBannerActivity());
        Assert.Null(session.ProgressSnapshot.Percent);
        Assert.Equal(0, router.GetOverviewCounts(AgentKind.ChatGPT).WorkingCount);

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_111","conversation_key":"c_111","state":"sending","browser":"Brave","tab_active":true}""");
        Assert.Equal(AgentActivityState.Sending, session.State);
        Assert.True(session.HasConfirmedTaskActivity);
        Assert.True(session.HasCompactBannerActivity());
        Assert.Null(session.ProgressSnapshot.Percent);
        Assert.Null(session.ProgressSnapshot.EstimatedRemaining);
        Assert.Equal(1, router.GetOverviewCounts(AgentKind.ChatGPT).WorkingCount);

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_111","conversation_key":"c_111","state":"generating","browser":"Brave","tab_active":true,"progress_percent":88}""");
        Assert.Equal(AgentActivityState.Generating, session.State);
        Assert.Null(session.ProgressPercent);
        Assert.Null(session.ProgressSnapshot.Percent);
        Assert.Null(session.ProgressSnapshot.EstimatedRemaining);
        Assert.Equal(ProgressConfidenceMode.Indeterminate, session.ProgressSnapshot.ConfidenceMode);

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_111","conversation_key":"c_111","state":"completed","browser":"Brave","tab_active":true}""");
        Assert.Equal(AgentActivityState.Completed, session.State);
        // Critical: Completed browser turns must NEVER emit 100% or fake ETA
        Assert.Null(session.ProgressPercent);
        Assert.Null(session.ProgressSnapshot.Percent);
        Assert.Null(session.ProgressSnapshot.EstimatedRemaining);
        Assert.Equal(ProgressConfidenceMode.Completed, session.ProgressSnapshot.ConfidenceMode);
        Assert.True(session.HasCompactBannerActivity(session.UpdatedUtc.AddSeconds(5)));
        Assert.False(session.HasCompactBannerActivity(session.UpdatedUtc.AddSeconds(14)));

        var items = unified.BuildSnapshot(router.GetSessionsSnapshot(), Array.Empty<DownloadItem>(), LiveActivitySnapshot.Idle, MediaSessionInfo.Empty);
        var chatItem = Assert.Single(items, i => i.DetailKey == session.SessionKey);
        Assert.Equal(UnifiedProgressMode.Unavailable, chatItem.ProgressMode);
        Assert.Null(chatItem.ProgressValue);
        Assert.Null(chatItem.EstimatedRemaining);

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_111","conversation_key":"c_111","state":"error","error":"Rate limit reached","browser":"Brave","tab_active":true}""");
        Assert.Equal(AgentActivityState.Failed, session.State);
        Assert.Null(session.ProgressSnapshot.Percent);
        Assert.True(session.HasCompactBannerActivity(session.UpdatedUtc.AddSeconds(5)));

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_111","conversation_key":"c_111","state":"disconnected","browser":"Brave","tab_active":false}""");
        Assert.Equal(AgentActivityState.Disconnected, session.State);
        Assert.False(session.HasCompactBannerActivity());
    }

    [Fact]
    public void BrowserTabSwitch_DoesNotDestroyGeneratingSession_OrHijackDetectionMethod()
    {
        var t0 = DateTimeOffset.UtcNow;
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h_tab.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings { ChatGptBrowserBridgeEnabled = true };
        using var bridge = new ChatGptLoopbackBridgeServer(router, () => settings);

        var chromeWithChatGpt = AgentPresenceService.ClassifyProcesses(new[]
        {
            new AgentPresenceService.RawProcessInfo(401, null, "chrome", @"C:\Chrome\chrome.exe", "", "ChatGPT - Google Chrome", t0)
        }, t0);
        router.SyncProcessPresence(chromeWithChatGpt, t0);

        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-tab1-c_aaa","state":"generating","browser":"Google Chrome","tab_active":true}""");
        var session = router.GetSession("ChatGPT:chatgpt-web-tab1-c_aaa");
        Assert.NotNull(session);
        Assert.Equal(AgentDetectionMethod.BrowserUiObserver, session!.DetectionMethod);

        // Process sync runs while Chrome is active on ChatGPT: must preserve BrowserUiObserver & avoid duplicate browser-pid placeholder
        router.SyncProcessPresence(chromeWithChatGpt, t0.AddSeconds(2));
        Assert.Equal(AgentDetectionMethod.BrowserUiObserver, session.DetectionMethod);
        Assert.Null(router.GetSession("ChatGPT:browser-pid-401"));

        // User switches Chrome tab to YouTube -> browser-pid-401 disappears from MainWindowTitle.
        // Live generating ChatGPT session must stay Generating, NOT get marked Disconnected!
        router.SyncProcessPresence(Array.Empty<AgentProcessPresence>(), t0.AddSeconds(5));
        Assert.Equal(AgentActivityState.Generating, session.State);
        Assert.True(session.HasConfirmedTaskActivity);
    }

    [Fact]
    public void MultipleConversationsAndProviders_StayStrictlyIsolated_AndSwitchPrimaryProperly()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h_iso.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings { ChatGptBrowserBridgeEnabled = true };
        using var bridge = new ChatGptLoopbackBridgeServer(router, () => settings);

        // 1. Antigravity actively working
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(-10),
            PayloadJson = """{"session_id":"ag-1","tool_name":"edit_file","file_path":"C:/src/App.cs","cwd":"C:/repo/DYNAMIC-ISLAND"}"""
        }, settings);

        // 2. OpenAI Codex simultaneously running tests
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(-5),
            PayloadJson = """{"session_id":"codex-1","tool_name":"bash","command":"dotnet test","cwd":"C:/repo/DYNAMIC-ISLAND"}"""
        }, settings);

        // 3. ChatGPT Web generating response in Edge (newest active event -> becomes primary without touching Codex/Antigravity)
        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-edge-c_1","conversation_key":"c_1","state":"generating","browser":"Microsoft Edge","tab_active":true}""");
        // Second independent ChatGPT conversation in Chrome
        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-chrome-c_2","conversation_key":"c_2","state":"composing","browser":"Google Chrome","tab_active":false}""");

        var primary = router.GetPrimarySession();
        Assert.NotNull(primary);
        Assert.Equal(AgentKind.ChatGPT, primary!.Agent);
        Assert.Equal("ChatGPT:chatgpt-web-edge-c_1", primary.SessionKey);

        Assert.Equal(AgentActivityState.EditingFiles, router.GetSession("Antigravity:ag-1")!.State);
        Assert.Equal(AgentActivityState.RunningTests, router.GetSession("OpenAICodex:codex-1")!.State);
        Assert.Equal(AgentActivityState.Composing, router.GetSession("ChatGPT:chatgpt-web-chrome-c_2")!.State);
        Assert.Equal(1, router.GetOverviewCounts(AgentKind.Antigravity).WorkingCount);
        Assert.Equal(1, router.GetOverviewCounts(AgentKind.OpenAICodex).WorkingCount);
        Assert.Equal(1, router.GetOverviewCounts(AgentKind.ChatGPT).WorkingCount);

        // ChatGPT Edge finishes -> primary returns to active Codex/Antigravity working session once finished/idle
        bridge.InjectJsonPayload("""{"session_id":"chatgpt-web-edge-c_1","conversation_key":"c_1","state":"completed","browser":"Microsoft Edge","tab_active":false}""");
        var nextPrimary = router.GetPrimarySession();
        Assert.NotNull(nextPrimary);
        Assert.True(nextPrimary!.Agent is AgentKind.OpenAICodex or AgentKind.Antigravity);
    }

    [Fact]
    public async Task LoopbackBridge_EnforcesDisabledSetting_AndAcceptsExtensionOriginsWhenEnabled()
    {
        int port = 48779;
        var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(_tempDir, "h_srv.json")));
        var settings = new AppSettings { ChatGptBrowserBridgeEnabled = false, ChatGptBrowserBridgePort = port };
        using var bridge = new ChatGptLoopbackBridgeServer(router, () => settings);

        bridge.StartOrRestart(port, enabled: true);
        if (!bridge.IsListening)
            return; // Sandbox/port-ACL environments may block HttpListener bind cleanly

        var disabledProbe = await bridge.TestSelfLoopbackAsync();
        Assert.False(disabledProbe.Success);

        using var http = new HttpClient();
        using var disabledReq = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/api/v1/chatgpt");
        disabledReq.Headers.TryAddWithoutValidation("Origin", "chrome-extension://testextensionid");
        disabledReq.Content = new StringContent("""{"session_id":"blocked-1","state":"generating"}""", Encoding.UTF8, "application/json");
        var disabledResp = await http.SendAsync(disabledReq);
        Assert.Equal(HttpStatusCode.Forbidden, disabledResp.StatusCode);

        // Enable bridge -> probe passes and both Chromium & Firefox extension origins succeed
        settings.ChatGptBrowserBridgeEnabled = true;
        var enabledProbe = await bridge.TestSelfLoopbackAsync();
        Assert.True(enabledProbe.Success);

        foreach (var extOrigin in new[] { "chrome-extension://testextensionid", "moz-extension://firefox-uuid-1" })
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/api/v1/chatgpt");
            req.Headers.TryAddWithoutValidation("Origin", extOrigin);
            req.Content = new StringContent("""{"session_id":"live-ext-1","state":"generating","browser":"Mozilla Firefox","tab_active":true}""", Encoding.UTF8, "application/json");
            var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        Assert.Equal(AgentActivityState.Generating, router.GetSession("ChatGPT:live-ext-1")!.State);
    }
}
