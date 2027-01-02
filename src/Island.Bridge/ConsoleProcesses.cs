using System.Runtime.InteropServices;
using System.Text;

namespace Island.Bridge;

/// <summary>Tells ISLAND which programs this hook runs under, so that it can find the agent's window later.</summary>
internal static class ConsoleProcesses
{
    /// <summary>The programs this one was started by, nearest first.</summary>
    public static int[] Ancestors()
    {
        var found = new List<int>();
        try
        {
            if (!TryRead(Environment.ProcessId, out int parent, out long started))
                return [];
            while (found.Count < 12 && parent > 4 && !found.Contains(parent))
            {
                int pid = parent;
                // A parent that started later is another program that was given the old one's number
                if (!TryRead(pid, out parent, out long parentStarted) || parentStarted > started)
                    break;
                found.Add(pid);
                started = parentStarted;
            }
        }
        catch { } // never worth failing a hook for
        return found.ToArray();
    }

    /// <summary>The title of the terminal a program runs in. Terminal tabs carry the same one.</summary>
    public static string TitleOf(uint pid)
    {
        FreeConsole();
        if (!AttachConsole(pid))
            return string.Empty;
        var title = new StringBuilder(1024);
        GetConsoleTitleW(title, title.Capacity);
        FreeConsole();
        return title.ToString();
    }

    private static bool TryRead(int pid, out int parent, out long started)
    {
        parent = 0;
        started = 0;
        IntPtr process = OpenProcess(0x1000, false, pid); // may only ask for basic facts
        if (process == IntPtr.Zero)
            return false;
        try
        {
            if (NtQueryInformationProcess(process, 0, out var info, Marshal.SizeOf<BasicInformation>(), out _) != 0
                || !GetProcessTimes(process, out started, out _, out _, out _))
                return false;
            parent = (int)info.ParentId;
            return true;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public IntPtr ExitStatus, Peb, Affinity, Priority, Id, ParentId;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int kind, out BasicInformation info, int size, out int needed);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetConsoleTitleW(StringBuilder title, int size);
}
