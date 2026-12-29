using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Island.Core.Services;

/// <summary>Reads how a program was started straight from Windows. Asking WMI instead makes both
/// ISLAND and the WMI service look through every program on the PC each time.</summary>
internal static class ProcessDetails
{
    private const uint QueryLimitedInformation = 0x1000;
    private const int BasicInformation = 0;
    private const int CommandLineInformation = 60;

    /// <summary>Whatever could be read; empty where Windows does not allow it.</summary>
    public static (int? ParentId, string ExePath, string CommandLine) Read(int processId)
    {
        IntPtr process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
            return (null, string.Empty, string.Empty);
        try
        {
            return (ParentId(process), ExePath(process), CommandLine(process));
        }
        finally
        {
            CloseHandle(process);
        }
    }

    public static DateTimeOffset StartedUtc(Process process, DateTimeOffset otherwise)
    {
        try { return process.StartTime.ToUniversalTime(); }
        catch { return otherwise; } // it ended, or belongs to someone else
    }

    /// <summary>The programs that have a window on screen, found in one pass.</summary>
    public static HashSet<int> WithVisibleWindow()
    {
        var ids = new HashSet<int>();
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window))
            {
                GetWindowThreadProcessId(window, out int id);
                ids.Add(id);
            }
            return true;
        }, IntPtr.Zero);
        return ids;
    }

    private static int? ParentId(IntPtr process)
    {
        var info = new IntPtr[6]; // PROCESS_BASIC_INFORMATION: the last field is the parent's id
        var pin = GCHandle.Alloc(info, GCHandleType.Pinned);
        try
        {
            return NtQueryInformationProcess(process, BasicInformation, pin.AddrOfPinnedObject(), info.Length * IntPtr.Size, out _) == 0
                ? (int)info[5] : null;
        }
        finally
        {
            pin.Free();
        }
    }

    private static string ExePath(IntPtr process)
    {
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : string.Empty;
    }

    private static string CommandLine(IntPtr process)
    {
        NtQueryInformationProcess(process, CommandLineInformation, IntPtr.Zero, 0, out int size);
        if (size <= 0 || size > 128 * 1024)
            return string.Empty;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(process, CommandLineInformation, buffer, size, out _) != 0)
                return string.Empty;
            // UNICODE_STRING: length in bytes, then a pointer to the text further on in the same buffer
            int bytes = (ushort)Marshal.ReadInt16(buffer);
            IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return bytes == 0 || text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text, bytes / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
    private delegate bool WindowSeen(IntPtr window, IntPtr extra);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowSeen seen, IntPtr extra);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int kind, IntPtr buffer, int size, out int needed);
}
