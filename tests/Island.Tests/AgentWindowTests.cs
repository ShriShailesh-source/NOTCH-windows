using System.Diagnostics;
using System.Windows;
using Island.App.Services;
using Island.Core.Intelligence;
using Island.Core.Models;
using Xunit;
using Candidate = Island.App.Services.AgentWindow.Candidate;

namespace Island.Tests;

/// <summary>Clicking "CLAUDE NEEDS YOU" goes to the window that Claude is in, and to no other.</summary>
public sealed class AgentWindowTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-window").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private const int Desktop = 10, Self = 20, Terminal = 30;
    private static Candidate Tab(int handle, int shell, int window) => new(handle, shell, "PseudoConsoleWindow", "", window, "CASCADIA_HOSTING_WINDOW_CLASS", true);
    private static Candidate Window(int handle, int pid, string title, string kind = "Chrome_WidgetWin_1", bool visible = true) => new(handle, pid, kind, title, handle, kind, visible);
    private static readonly Candidate Files = Window(900, Desktop, "Documents", "CabinetWClass");

    private static (int, int?)? Pick(Candidate[] windows, int[] ancestors, string project = "")
        => AgentWindow.Pick(windows, ancestors, project, Desktop, Self) is { } w ? ((int)w.Window, w.TabProcess) : null;

    [Fact]
    public void EachAgentLeadsToItsOwnTerminal()
    {
        Candidate[] windows = [Files, Window(301, Terminal, "one"), Window(302, Terminal, "two"), Tab(1, 101, 301), Tab(2, 102, 302)];
        Assert.Equal((301, 101), Pick(windows, [201, 101, Desktop]));
        Assert.Equal((302, 102), Pick(windows, [202, 102, Desktop]));
    }

    [Fact]
    public void OldConsoleWindowsWorkToo()
        => Assert.Equal((5, (int?)null), Pick([Files, Window(5, 101, "cmd", "ConsoleWindowClass")], [201, 101, Desktop]));

    [Fact]
    public void AnEditorsTerminal_LeadsToTheWindowWithThatProject()
    {
        // Its terminal has no window of its own
        var hidden = new Candidate(1, 101, "PseudoConsoleWindow", "", 1, "PseudoConsoleWindow", true);
        Candidate[] windows = [Window(401, 400, "notes - Editor"), Window(402, 400, "website - Editor"), hidden, Files];
        Assert.Equal((402, (int?)null), Pick(windows, [201, 101, 400, Desktop], "website"));
        Assert.Equal((401, (int?)null), Pick(windows, [201, 101, 400, Desktop], "other"));
    }

    [Fact]
    public void NothingFound_NeverMeansTheDesktopOrIsland()
    {
        Candidate[] windows = [Files, Window(21, Self, "ISLAND"), Window(7, 101, "hidden", visible: false)];
        Assert.Null(Pick(windows, [201, 101, Desktop]));
        Assert.Null(Pick(windows, [201, Self, Desktop]));
        Assert.Null(Pick(windows, []));
    }

    private static void Ask(IslandRig r, string source, string session, int process, string hook = "PermissionRequest")
    {
        r.Router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = source, HookEvent = hook, HostProcesses = [process],
            PayloadJson = $$"""{"session_id":"{{session}}","cwd":"C:\\work\\website"}"""
        }, r.Settings);
        r.Pump();
    }

    [Fact]
    public void ClickingGoesToThatAgent_AndTheNextOneWaitsItsTurn() => IslandRig.Run(_dir, r =>
    {
        var shown = new List<(int, string)>();
        r.Win.BringForward = (processes, project) => { shown.Add((processes[0], project)); return true; };
        Ask(r, "claude", "a", 101);
        Ask(r, "codex", "b", 102);
        string first = r.Board;
        r.Click();
        Assert.NotEqual(first, r.Board);
        Assert.EndsWith("NEEDS YOU", r.Board);
        r.Click();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
        Assert.Equal(new[] { (101, "website"), (102, "website") }, shown.Order());

        // Its reminder about the same question does not bring the message back
        r.Send("claude", "a", "Notification", ",\"notification_type\":\"permission_prompt\"");
        Assert.Null(r.Queue.ActiveNotification);
    });

    [Fact]
    public void ClickingDone_GoesThereToo() => IslandRig.Run(_dir, r =>
    {
        int shown = 0;
        r.Win.BringForward = (processes, _) => { shown = processes[0]; return true; };
        Ask(r, "claude", "a", 101, "UserPromptSubmit");
        Ask(r, "claude", "a", 101, "Stop");
        Assert.Equal("CLAUDE DONE", r.Board);
        r.Click();
        Assert.Equal(101, shown);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    });

    [Fact]
    public void WindowGone_OpensTheDetailsInstead() => IslandRig.Run(_dir, r =>
    {
        r.Win.BringForward = (_, _) => false;
        Ask(r, "claude", "a", 101);
        r.Click();
        Assert.Equal(IslandState.AgentActivity, r.States.CurrentState);
    });

    [Fact]
    public void TheCross_PutsItAwayWithoutGoingAnywhere() => IslandRig.Run(_dir, r =>
    {
        r.Win.BringForward = (_, _) => throw new InvalidOperationException("went somewhere");
        Ask(r, "claude", "a", 101);
        r.Win.ShowBoardButton(true);
        Assert.Equal(Visibility.Visible, r.Win.BoardDismissBtn.Visibility);
        r.Win.BoardDismissBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        r.Pump();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
    });

    [Fact]
    public void TheHook_KnowsWhatItRunsUnder()
    {
        var ancestors = (int[])typeof(AgentWindow).Assembly.GetReferencedAssemblies().Where(a => a.Name == "ISLAND-Bridge")
            .Select(System.Reflection.Assembly.Load).DefaultIfEmpty(System.Reflection.Assembly.Load("ISLAND-Bridge")).First()
            .GetType("Island.Bridge.ConsoleProcesses")!.GetMethod("Ancestors")!.Invoke(null, null)!;
        Assert.NotEmpty(ancestors); // the test runner started this process
        Assert.DoesNotContain(Environment.ProcessId, ancestors);
        using var parent = Process.GetProcessById(ancestors[0]);
        Assert.False(parent.HasExited);
    }
}
