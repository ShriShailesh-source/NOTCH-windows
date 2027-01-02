using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Island.Core.Interop;
using Island.Core.Services;

namespace Island.App.Services;

/// <summary>Brings the terminal or app an agent runs in to the front.</summary>
internal static class AgentWindow
{
    internal sealed record Candidate(IntPtr Handle, int ProcessId, string ClassName, string Title, IntPtr Owner, string OwnerClass, bool OwnerVisible);

    private const string TerminalTab = "PseudoConsoleWindow"; // each tab of a modern terminal has an empty one, owned by the real window
    private const string OldConsole = "ConsoleWindowClass";

    /// <summary>False when the window is gone or cannot be found. Call it from a click: Windows lets no one else change the window in front.</summary>
    public static bool Show(IReadOnlyList<int> ancestors, string projectName)
    {
        if (ancestors.Count == 0)
            return false;
        try
        {
            NativeMethods.GetWindowThreadProcessId(GetShellWindow(), out uint desktop);
            if (Pick(Windows(), ancestors, projectName, (int)desktop, Environment.ProcessId) is not { } found)
                return false;

            if (NativeMethods.IsIconic(found.Window))
                ShowWindow(found.Window, 9); // restore
            if (!BringToFront(found.Window))
            {
                AppLogger.Info("Windows kept the agent's window in the background.");
                return false;
            }
            if (found.TabProcess is { } tab)
                _ = Task.Run(() => SelectTab(found.Window, tab));
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not bring the agent's window forward: {ex.Message}");
            return false;
        }
    }

    /// <summary>True when the terminal tab an agent runs in is what the user has in front. In an editor or app something else may be showing, so those never count.</summary>
    public static bool IsInFront(IReadOnlyList<int> ancestors)
    {
        try
        {
            var front = NativeMethods.GetForegroundWindow();
            NativeMethods.GetWindowThreadProcessId(GetShellWindow(), out uint desktop);
            if (TabsIn(Windows(), front, ancestors, (int)desktop, Environment.ProcessId) is not { } tabs)
                return false;
            if (tabs.Others.Count == 0)
                return true;
            // The window carries the title of the tab that shows
            string own = Plain(ConsoleTitle(tabs.Own));
            return own.Length > 0 && own == FrontTitle(front) && tabs.Others.All(pid => Plain(ConsoleTitle(pid)) != own);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Could not tell if the agent's terminal is in front: {ex.Message}");
            return false;
        }
    }

    internal static (int Own, IReadOnlyList<int> Others)? TabsIn(IReadOnlyList<Candidate> windows, IntPtr front, IReadOnlyList<int> ancestors, int desktop, int self)
    {
        foreach (int pid in ancestors)
        {
            if (pid == desktop || pid == self)
                return null;
            if (windows.FirstOrDefault(w => w.ProcessId == pid && w.ClassName is TerminalTab or OldConsole) is not { } console)
                continue;
            return console.Owner != front || !console.OwnerVisible || console.OwnerClass == TerminalTab ? null
                : (pid, windows.Where(w => w.ClassName == TerminalTab && w.Owner == front && w.ProcessId != pid).Select(w => w.ProcessId).Distinct().ToList());
        }
        return null;
    }

    public static (IntPtr Window, string Title) InFront()
    {
        var front = NativeMethods.GetForegroundWindow();
        return (front, FrontTitle(front));
    }

    private static string FrontTitle(IntPtr window)
    {
        var title = new StringBuilder(1024);
        NativeMethods.GetWindowText(window, title, title.Capacity);
        return Plain(title.ToString());
    }

    // Agents spin a sign in front of the title while they work
    internal static string Plain(string title)
    {
        int start = 0;
        while (start < title.Length && !char.IsLetterOrDigit(title[start]))
            start++;
        return title[start..].TrimEnd();
    }

    private static bool BringToFront(IntPtr window)
    {
        bool InFront() => NativeMethods.GetForegroundWindow() == window;
        if (InFront() || NativeMethods.SetForegroundWindow(window) && InFront())
            return true;

        // Windows may refuse, as ISLAND never takes the focus itself. Sharing input with the app in front for a moment settles it
        uint front = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _), own = GetCurrentThreadId();
        if (front == 0 || front == own || !AttachThreadInput(own, front, true))
            return InFront();
        try { NativeMethods.SetForegroundWindow(window); }
        finally { AttachThreadInput(own, front, false); }
        return InFront();
    }

    /// <summary>The window of the nearest ancestor that has one. The desktop started most programs, so the search ends there.</summary>
    internal static (IntPtr Window, int? TabProcess)? Pick(IReadOnlyList<Candidate> windows, IReadOnlyList<int> ancestors, string projectName, int desktop, int self)
    {
        foreach (int pid in ancestors)
        {
            if (pid == desktop || pid == self)
                return null;
            var own = windows.Where(w => w.ProcessId == pid).ToList();

            if (own.Find(w => w.ClassName is TerminalTab or OldConsole && w.OwnerVisible && w.OwnerClass != TerminalTab) is { } console)
                return (console.Owner, console.ClassName == TerminalTab ? pid : null);

            var normal = own.Where(w => w.ClassName is not (TerminalTab or OldConsole) && w.Owner == w.Handle && w.OwnerVisible && w.Title.Length > 0).ToList();
            // An editor with several projects open has one window for each
            if ((normal.Find(w => projectName.Length > 0 && w.Title.Contains(projectName, StringComparison.OrdinalIgnoreCase)) ?? normal.FirstOrDefault()) is { } window)
                return (window.Handle, null);
        }
        return null;
    }

    // Tabs can only be told apart by their titles, so with two alike the one in front stays
    private static void SelectTab(IntPtr window, int process)
    {
        try
        {
            var tabs = AutomationElement.FromHandle(window)
                .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem))
                .Cast<AutomationElement>().ToList();
            if (tabs.Count < 2)
                return;
            string title = Plain(ConsoleTitle(process));
            var same = tabs.Where(t => title.Length > 0 && Plain(t.Current.Name) == title).ToList();
            if (same.Count == 1 && same[0].GetCurrentPattern(SelectionItemPattern.Pattern) is SelectionItemPattern tab && !tab.Current.IsSelected)
                tab.Select();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Could not pick the agent's tab: {ex.Message}");
        }
    }

    // A program can only ask about one terminal at a time by joining it, which ISLAND itself should not do
    private static string ConsoleTitle(int process)
    {
        using var ask = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ISLAND-Bridge.exe"))
        {
            ArgumentList = { "--console-title", process.ToString() },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        });
        return ask?.StandardOutput.ReadToEnd() ?? string.Empty;
    }

    private static List<Candidate> Windows()
    {
        var all = new List<Candidate>();
        EnumWindows((handle, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(handle, out uint pid);
            var owner = NativeMethods.GetAncestor(handle, 3);
            var title = new StringBuilder(256);
            NativeMethods.GetWindowText(handle, title, title.Capacity);
            all.Add(new(handle, (int)pid, ClassOf(handle), title.ToString(), owner, ClassOf(owner), NativeMethods.IsWindowVisible(owner)));
            return true;
        }, IntPtr.Zero);
        return all;
    }

    private static string ClassOf(IntPtr window)
    {
        var name = new StringBuilder(128);
        NativeMethods.GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private delegate bool WindowSeen(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowSeen seen, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);
}
