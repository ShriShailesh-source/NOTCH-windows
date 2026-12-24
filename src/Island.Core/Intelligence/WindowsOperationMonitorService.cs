using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Island.Core.Services;

namespace Island.Core.Intelligence;

/// <summary>
/// Universal Windows desktop operation detector combining:
/// 1) Real Windows File Explorer operation progress dialogs (OperationStatusWindow via Win32 + IUIAutomation COM)
///    reporting authentic Copy/Move/Delete/Extract titles, item counts, exact percentages, and speed/ETA text.
/// 2) Targeted OS process inspection (builds, dotnet, npm/pnpm/vite, python/pytest/pip, git, winget,
///    msiexec, robocopy, 7z, tar, ffmpeg, blender) using filtered WQL queries without polling every OS process.
/// Never invents percentages or scrapes private application memory.
/// </summary>
public static class WindowsOperationMonitorService
{
    public sealed record RawExplorerWindow(
        IntPtr Handle,
        int ProcessId,
        string ClassName,
        string WindowTitle,
        IReadOnlyList<string> ChildTexts,
        double? ProgressBarPercent);

    public sealed record RawCommandProcess(
        int ProcessId,
        string ProcessName,
        string CommandLine,
        DateTimeOffset StartedUtc);

    public static IReadOnlyList<DesktopActivityEvent> CollectLiveExplorerOperations(
        Func<IReadOnlyList<RawExplorerWindow>>? customScanner = null,
        DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var results = new List<DesktopActivityEvent>();
        IReadOnlyList<RawExplorerWindow> windows;
        try
        {
            windows = (customScanner ?? EnumerateLiveExplorerDialogs)();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Explorer operation probe skipped safely: {ex.Message}");
            return results;
        }

        foreach (var w in windows)
        {
            var evt = ParseExplorerOperationSnapshot(
                windowId: w.Handle.ToInt64().ToString(),
                processId: w.ProcessId,
                windowTitle: w.WindowTitle,
                childTexts: w.ChildTexts,
                uiProgressPercent: w.ProgressBarPercent,
                nowUtc: now);
            if (evt is not null)
                results.Add(evt);
        }

        return results;
    }

    /// <summary>
    /// Pure parser turning real Windows 10/11 Explorer progress dialog strings &amp; UIA ProgressBar values
    /// into normalized DesktopActivityEvent objects without fabricating numbers.
    /// </summary>
    public static DesktopActivityEvent? ParseExplorerOperationSnapshot(
        string windowId,
        int processId,
        string windowTitle,
        IReadOnlyList<string> childTexts,
        double? uiProgressPercent,
        DateTimeOffset nowUtc)
    {
        string allText = windowTitle + "\n" + string.Join("\n", childTexts);
        var kind = DetectExplorerKind(allText);

        // Extract authentic percentage either from UIA ProgressBar/PBM_GETPOS or "17% complete" title text
        double? pct = uiProgressPercent is >= 0.0 and <= 100.0 ? Math.Round(uiProgressPercent.Value, 1) : null;
        if (!pct.HasValue)
        {
            var m = Regex.Match(allText, @"(\d{1,3}(?:\.\d+)?)\s*%\s*complete", RegexOptions.IgnoreCase);
            if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double parsed))
                pct = Math.Clamp(Math.Round(parsed, 1), 0.0, 100.0);

            // On other display languages only the percent sign is recognisable.
            var any = Regex.Match(windowTitle, @"(\d{1,3})\s*%");
            if (!pct.HasValue && any.Success && int.Parse(any.Groups[1].Value) <= 100)
                pct = int.Parse(any.Groups[1].Value);
        }

        bool paused = allText.Contains("Paused", StringComparison.OrdinalIgnoreCase);

        // Find primary action headline from DirectUIHWND children (e.g. "Copying 10 items from Downloads to CopyOverNetwork")
        string? detailLine = childTexts.FirstOrDefault(t =>
            t.Contains("Copying ", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Moving ", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Deleting ", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Recycling ", StringComparison.OrdinalIgnoreCase) ||
            t.Contains("Extracting ", StringComparison.OrdinalIgnoreCase) ||
            t.Contains(" items from ", StringComparison.OrdinalIgnoreCase));

        string? speedLine = childTexts.FirstOrDefault(t => t.Contains("Speed:", StringComparison.OrdinalIgnoreCase));
        string? timeLine = childTexts.FirstOrDefault(t => t.Contains("remaining", StringComparison.OrdinalIgnoreCase));

        string title = kind switch
        {
            DesktopActivityKind.FileMove => "Moving files",
            DesktopActivityKind.FileDelete => "Deleting files",
            DesktopActivityKind.ArchiveExtract => "Extracting ZIP archive",
            _ => "Copying files"
        };

        if (!string.IsNullOrWhiteSpace(detailLine))
        {
            var itemMatch = Regex.Match(detailLine, @"^(Copying|Moving|Deleting|Recycling|Extracting)\s+(\d+\s+items?|[^f]+?)(?=\s+from\b|\s+to\b|$)", RegexOptions.IgnoreCase);
            if (itemMatch.Success)
                title = itemMatch.Value.Trim();
        }

        var subParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(detailLine)) subParts.Add(detailLine.Trim());
        if (!string.IsNullOrWhiteSpace(timeLine)) subParts.Add(timeLine.Trim());
        if (paused) subParts.Add("Paused");

        return new DesktopActivityEvent
        {
            ActivityId = $"explorer-op:{windowId}",
            Kind = kind,
            Status = DesktopActivityStatus.Running,
            Title = title,
            Subtitle = subParts.Count > 0 ? string.Join(" · ", subParts.Take(2)) : "File Explorer operation",
            Application = "File Explorer",
            SourceSignal = "Windows:Explorer",
            ProcessId = processId,
            ProgressPercent = pct,
            TelemetryAccuracy = pct.HasValue ? TelemetryAccuracy.ExactTelemetry : TelemetryAccuracy.Indeterminate,
            SpeedOrRateText = speedLine ?? string.Empty,
            StartedAtUtc = nowUtc,
            LastUpdatedAtUtc = nowUtc
        };
    }

    /// <summary>
    /// Git for Windows starts cmd\git.exe, which starts a second git.exe with the same arguments.
    /// Keeps the first of each such pair so one push is listed once.
    /// </summary>
    public static IReadOnlyList<RawCommandProcess> CollapseGitLauncherPairs(IReadOnlyList<RawCommandProcess> processes)
    {
        var result = new List<RawCommandProcess>();
        var keptGit = new List<(string Args, DateTimeOffset Started)>();
        foreach (var p in processes.OrderBy(p => p.StartedUtc))
        {
            if (p.ProcessName.Equals("git", StringComparison.OrdinalIgnoreCase))
            {
                string args = Regex.Replace((p.CommandLine ?? string.Empty).Trim(), "^(\"[^\"]*\"|\\S+)\\s*", string.Empty);
                if (keptGit.Any(k => k.Args == args && (p.StartedUtc - k.Started).Duration() <= TimeSpan.FromSeconds(3)))
                    continue;
                keptGit.Add((args, p.StartedUtc));
            }
            result.Add(p);
        }
        return result;
    }

    public static DesktopActivityEvent? ClassifyProcessInvocation(RawCommandProcess proc, DateTimeOffset nowUtc)
    {
        var name = proc.ProcessName.Trim().ToLowerInvariant();
        var cmd = (proc.CommandLine ?? string.Empty).Trim();
        var lower = cmd.ToLowerInvariant();

        // 1. Ignore noisy internal daemon / compiler / IDE servers
        if (name == "dotnet" && (lower.Contains("vbcscompiler") || lower.Contains("/nodemode") || lower.Contains("--disable-build-servers") && !lower.Contains("test") && !lower.Contains("build") && !lower.Contains("publish")))
            return null;

        if (name == "dotnet")
        {
            if (lower.Contains(" test"))
                return MakeProcEvent(proc, DesktopActivityKind.Tests, "Running .NET tests", cmd, nowUtc);
            if (lower.Contains(" publish"))
                return MakeProcEvent(proc, DesktopActivityKind.Build, "Publishing .NET package", cmd, nowUtc);
            if (lower.Contains(" build") || lower.Contains(" restore"))
                return MakeProcEvent(proc, DesktopActivityKind.Build, "Building .NET project", cmd, nowUtc);
            return null;
        }

        if (name is "msbuild")
            return MakeProcEvent(proc, DesktopActivityKind.Build, "MSBuild compilation", cmd, nowUtc);

        if (name is "node" or "npm" or "pnpm" or "yarn")
        {
            if (lower.Contains("npm") || lower.Contains("pnpm") || lower.Contains("yarn"))
            {
                if (lower.Contains(" install") || lower.Contains(" add ") || lower.Contains(" ci"))
                    return MakeProcEvent(proc, DesktopActivityKind.Install, "Installing npm packages", cmd, nowUtc);
                if (lower.Contains(" test") || lower.Contains("vitest") || lower.Contains("jest"))
                    return MakeProcEvent(proc, DesktopActivityKind.Tests, "Running JS tests", cmd, nowUtc);
                if (lower.Contains(" build") || HasTool(lower, "vite") || HasTool(lower, "webpack") || HasTool(lower, "tsc"))
                    return MakeProcEvent(proc, DesktopActivityKind.Build, "Building frontend", cmd, nowUtc);
            }
            if (HasTool(lower, "vite") || HasTool(lower, "webpack") || lower.Contains("next build"))
                return MakeProcEvent(proc, DesktopActivityKind.Build, "Building frontend bundle", cmd, nowUtc);
            if (lower.Contains("vitest") || lower.Contains("jest"))
                return MakeProcEvent(proc, DesktopActivityKind.Tests, "Running JS tests", cmd, nowUtc);
            return null;
        }

        if (name is "python" or "py" or "pip" or "pytest" or "uv")
        {
            if (name == "pytest" || lower.Contains("pytest") || lower.Contains("unittest"))
                return MakeProcEvent(proc, DesktopActivityKind.Tests, "Running Python tests", cmd, nowUtc);
            if (name == "pip" || lower.Contains("pip install") || lower.Contains("uv pip") || lower.Contains("uv sync"))
                return MakeProcEvent(proc, DesktopActivityKind.Install, "Installing Python packages", cmd, nowUtc);
            return null;
        }

        if (name == "git")
        {
            if (lower.Contains(" push")) return MakeProcEvent(proc, DesktopActivityKind.GitPush, "Git push", cmd, nowUtc);
            if (lower.Contains(" pull")) return MakeProcEvent(proc, DesktopActivityKind.GitPull, "Git pull", cmd, nowUtc);
            if (lower.Contains(" clone") || lower.Contains(" fetch")) return MakeProcEvent(proc, DesktopActivityKind.GitPull, "Git fetch / clone", cmd, nowUtc);
            if (lower.Contains(" commit")) return MakeProcEvent(proc, DesktopActivityKind.GitCommit, "Git commit", cmd, nowUtc);
            return null;
        }

        if (name is "winget" or "choco")
        {
            if (lower.Contains("download"))
                return MakeProcEvent(proc, DesktopActivityKind.Download, $"{proc.ProcessName} downloading package", cmd, nowUtc);
            if (lower.Contains("install") || lower.Contains("upgrade") || lower.Contains("update"))
                return MakeProcEvent(proc, DesktopActivityKind.Install, $"{proc.ProcessName} installing package", cmd, nowUtc);
            return null;
        }

        if (name is "curl" or "wget" or "aria2c" or "bitsadmin" or "yt-dlp")
            return MakeProcEvent(proc, DesktopActivityKind.Download, $"{proc.ProcessName} download", cmd, nowUtc);

        if (name == "msiexec")
        {
            // "msiexec /V" (and "-Embedding") is the idle service host, not an install.
            if (!Regex.IsMatch(lower, @"\s[/-](i|x|p|f\w*|a|j\w*|package|uninstall|update)\b|\.msi\b|\.msp\b"))
                return null;
            if (lower.Contains("/x"))
                return MakeProcEvent(proc, DesktopActivityKind.Install, "Windows Installer (Uninstall)", cmd, nowUtc);
            return MakeProcEvent(proc, DesktopActivityKind.Install, "Windows Installer", cmd, nowUtc);
        }

        if (name is "robocopy" or "xcopy")
            return MakeProcEvent(proc, DesktopActivityKind.FileCopy, $"{proc.ProcessName.ToUpperInvariant()} file copy", cmd, nowUtc);

        if (name is "7z" or "7zg" or "tar" or "winrar")
        {
            // tar: the mode letter decides (-C only changes folder). Others: "a" adds to an archive.
            bool create = name == "tar"
                ? Regex.IsMatch(cmd, @"\s(--create\b|-?[a-zA-Z]*c[a-zA-Z]*(\s|$))")
                  && !Regex.IsMatch(cmd, @"\s(--extract\b|-?[a-zA-Z]*x[a-zA-Z]*(\s|$))")
                : lower.Contains(" a ");
            return MakeProcEvent(proc,
                create ? DesktopActivityKind.ArchiveCreate : DesktopActivityKind.ArchiveExtract,
                create ? "Creating archive" : "Extracting archive", cmd, nowUtc);
        }

        if (name is "ffmpeg" or "handbrakecli")
            return MakeProcEvent(proc, DesktopActivityKind.VideoExport, "Exporting / encoding media", cmd, nowUtc);

        if (name == "blender")
            return MakeProcEvent(proc, DesktopActivityKind.Render, "Blender rendering", cmd, nowUtc);

        if (name is "cl" or "rustc" or "cargo" or "gradle" or "mvn")
            return MakeProcEvent(proc, DesktopActivityKind.Build, $"{proc.ProcessName} build", cmd, nowUtc);

        if (name is "powershell" or "pwsh")
        {
            if (lower.Contains("expand-archive")) return MakeProcEvent(proc, DesktopActivityKind.ArchiveExtract, "Extracting ZIP archive", cmd, nowUtc);
            if (lower.Contains("compress-archive")) return MakeProcEvent(proc, DesktopActivityKind.ArchiveCreate, "Creating ZIP archive", cmd, nowUtc);
            if (lower.Contains("copy-item")) return MakeProcEvent(proc, DesktopActivityKind.FileCopy, "Copying files (PowerShell)", cmd, nowUtc);
            if (lower.Contains("move-item")) return MakeProcEvent(proc, DesktopActivityKind.FileMove, "Moving files (PowerShell)", cmd, nowUtc);
            if (lower.Contains("invoke-webrequest") || lower.Contains("start-bitstransfer") || lower.Contains("downloadfile"))
                return MakeProcEvent(proc, DesktopActivityKind.Download, "PowerShell web download", cmd, nowUtc);
        }

        return null;
    }

    public static IReadOnlyList<RawCommandProcess> QueryTargetProcessesWithCommandLines()
    {
        var list = new List<RawCommandProcess>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, Name, CommandLine, CreationDate FROM Win32_Process WHERE " +
                "Name='dotnet.exe' OR Name='MSBuild.exe' OR Name='node.exe' OR Name='npm.exe' OR " +
                "Name='python.exe' OR Name='py.exe' OR Name='git.exe' OR Name='winget.exe' OR " +
                "Name='curl.exe' OR Name='wget.exe' OR Name='aria2c.exe' OR Name='bitsadmin.exe' OR Name='yt-dlp.exe' OR " +
                "Name='msiexec.exe' OR Name='robocopy.exe' OR Name='xcopy.exe' OR Name='7z.exe' OR " +
                "Name='7zG.exe' OR Name='tar.exe' OR Name='ffmpeg.exe' OR Name='blender.exe' OR " +
                "Name='HandBrakeCLI.exe' OR Name='cargo.exe' OR Name='rustc.exe' OR Name='pwsh.exe' OR Name='powershell.exe'");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    if (obj["ProcessId"] is not uint pid) continue;
                    string rawName = obj["Name"]?.ToString() ?? string.Empty;
                    string cleanName = Path.GetFileNameWithoutExtension(rawName);
                    string cmd = obj["CommandLine"]?.ToString() ?? string.Empty;
                    DateTimeOffset started = DateTimeOffset.UtcNow;
                    if (obj["CreationDate"] is string dmtf && !string.IsNullOrEmpty(dmtf))
                    {
                        try { started = ManagementDateTimeConverter.ToDateTime(dmtf).ToUniversalTime(); } catch { }
                    }
                    list.Add(new RawCommandProcess((int)pid, cleanName, cmd, started));
                }
            }
        }
        catch
        {
        }
        return list;
    }

    private static bool HasTool(string lowerCommand, string tool)
        => Regex.IsMatch(lowerCommand, $@"(^|[\s\\/""']){tool}(\.cmd|\.js|\.exe)?($|[\s\\/""'])");

    private static DesktopActivityEvent MakeProcEvent(RawCommandProcess proc, DesktopActivityKind kind, string title, string cmd, DateTimeOffset nowUtc)
    {
        string proj = TryExtractProjectFromCommand(cmd);
        cmd = Island.Core.Utilities.SecretRedactor.Redact(cmd);
        return new DesktopActivityEvent
        {
            ActivityId = $"proc:{proc.ProcessName}:{proc.ProcessId}",
            Kind = kind,
            Status = DesktopActivityStatus.Running,
            Title = string.IsNullOrWhiteSpace(proj) ? title : $"{title} ({proj})",
            Subtitle = string.IsNullOrWhiteSpace(cmd) ? $"PID {proc.ProcessId}" : (cmd.Length <= 58 ? cmd : cmd[..55] + "…"),
            Application = proc.ProcessName,
            ProjectName = proj,
            SourceSignal = "OS:Process",
            ProcessId = proc.ProcessId,
            TelemetryAccuracy = TelemetryAccuracy.Indeterminate,
            StartedAtUtc = proc.StartedUtc,
            LastUpdatedAtUtc = nowUtc
        };
    }

    private static string TryExtractProjectFromCommand(string cmd)
    {
        var m = Regex.Match(cmd, @"([A-Za-z0-9._-]+)\.(?:csproj|sln|package\.json)\b", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value;
        return string.Empty;
    }

    private static DesktopActivityKind DetectExplorerKind(string text)
    {
        if (text.Contains("Moving ", StringComparison.OrdinalIgnoreCase)) return DesktopActivityKind.FileMove;
        if (text.Contains("Deleting ", StringComparison.OrdinalIgnoreCase) || text.Contains("Recycling ", StringComparison.OrdinalIgnoreCase)) return DesktopActivityKind.FileDelete;
        if (text.Contains("Extracting ", StringComparison.OrdinalIgnoreCase)) return DesktopActivityKind.ArchiveExtract;
        return DesktopActivityKind.FileCopy;
    }

    private static IReadOnlyList<RawExplorerWindow> EnumerateLiveExplorerDialogs()
    {
        var found = new List<RawExplorerWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            var sbClass = new StringBuilder(128);
            GetClassName(hwnd, sbClass, sbClass.Capacity);
            string cls = sbClass.ToString();

            var sbTitle = new StringBuilder(256);
            GetWindowText(hwnd, sbTitle, sbTitle.Capacity);
            string title = sbTitle.ToString();

            bool isOpWindow = string.Equals(cls, "OperationStatusWindow", StringComparison.Ordinal);
            if (!isOpWindow)
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            double? pbPct = ReadChildProgressBarPercent(hwnd);
            var texts = ReadExplorerTextBlocksViaUiaSafe(hwnd);
            found.Add(new RawExplorerWindow(hwnd, (int)pid, cls, title, texts, pbPct));
            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static double? ReadChildProgressBarPercent(IntPtr parentHwnd)
    {
        double? pct = null;
        EnumChildWindows(parentHwnd, (child, _) =>
        {
            var sb = new StringBuilder(64);
            GetClassName(child, sb, sb.Capacity);
            if (sb.ToString().Equals("msctls_progress32", StringComparison.OrdinalIgnoreCase))
            {
                int min = (int)SendMessage(child, 0x0407 /* PBM_GETRANGE */, new IntPtr(1), IntPtr.Zero);
                int max = (int)SendMessage(child, 0x0407 /* PBM_GETRANGE */, IntPtr.Zero, IntPtr.Zero);
                int pos = (int)SendMessage(child, 0x0408 /* PBM_GETPOS */, IntPtr.Zero, IntPtr.Zero);
                if (max > min && pos >= min)
                {
                    pct = Math.Clamp((pos - min) * 100.0 / (max - min), 0.0, 100.0);
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return pct;
    }

    private static IReadOnlyList<string> ReadExplorerTextBlocksViaUiaSafe(IntPtr hwnd)
    {
        var texts = new List<string>();
        try
        {
            var uiaType = Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"));
            if (uiaType is null) return texts;
            if (Activator.CreateInstance(uiaType) is not IUIAutomation uia) return texts;
            try
            {
                if (uia.ElementFromHandle(hwnd, out var root) != 0 || root is null) return texts;
                try
                {
                    if (uia.CreateTrueCondition(out var cond) != 0 || cond == IntPtr.Zero) return texts;
                    try
                    {
                        if (root.FindAll(2 /* TreeScope_Children */ | 4 /* TreeScope_Descendants */, cond, out var arr) != 0 || arr is null)
                            return texts;
                        try
                        {
                            arr.get_Length(out int count);
                            for (int i = 0; i < Math.Min(count, 24); i++)
                            {
                                if (arr.GetElement(i, out var el) == 0 && el is not null)
                                {
                                    try
                                    {
                                        if (el.get_CurrentName(out var name) == 0 && !string.IsNullOrWhiteSpace(name))
                                            texts.Add(name.Trim());
                                    }
                                    finally { Marshal.ReleaseComObject(el); }
                                }
                            }
                        }
                        finally { Marshal.ReleaseComObject(arr); }
                    }
                    finally { Marshal.Release(cond); }
                }
                finally { Marshal.ReleaseComObject(root); }
            }
            finally { Marshal.ReleaseComObject(uia); }
        }
        catch
        {
        }
        return texts;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        void ElementFromPoint();
        void GetFocusedElement();
        void GetRootElementBuildCache();
        void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache();
        void GetFocusedElementBuildCache();
        int CreateTrueCondition(out IntPtr newCondition);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus();
        void GetRuntimeId();
        void FindFirst();
        int FindAll(int scope, IntPtr condition, out IUIAutomationElementArray found);
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();
        void GetCurrentPropertyValue();
        void GetCurrentPropertyValueEx();
        void GetCachedPropertyValue();
        void GetCachedPropertyValueEx();
        void GetCurrentPatternAs();
        void GetCachedPatternAs();
        void GetCurrentPattern();
        void GetCachedPattern();
        void GetCachedParent();
        void GetCachedChildren();
        void get_CurrentProcessId();
        void get_CurrentControlType();
        void get_CurrentLocalizedControlType();
        int get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string retVal);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int get_Length(out int length);
        int GetElement(int index, out IUIAutomationElement element);
    }
}
