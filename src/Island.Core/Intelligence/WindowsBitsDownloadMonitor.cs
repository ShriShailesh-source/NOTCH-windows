using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Island.Core.Intelligence;

public sealed record BitsDownloadSnapshot(
    string JobId,
    string DisplayName,
    string TargetPath,
    string FileName,
    string SafeDomain,
    long BytesTransferred,
    long? TotalBytes,
    DownloadStatus Status,
    string ErrorReason);

/// <summary>
/// Windows-native telemetry helpers for:
/// 1) Restart Manager (rstrtmgr.dll) open-handle PID attribution on active download files
///    (accurately distinguishing Chrome, Edge, Brave, Firefox, curl, winget, PowerShell, FDM, IDM, aria2).
/// 2) Official Windows BITS (IBackgroundCopyManager COM) job enumeration for current user,
///    exposing real byte totals, paused/resumed/cancelled/error states without spawning child processes.
/// </summary>
public static class WindowsNativeDownloadHelper
{
    public static string TryIdentifyOwningApplication(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return string.Empty;

        uint sessionHandle = 0;
        string sessionKey = Guid.NewGuid().ToString("N");
        try
        {
            if (RmStartSession(out sessionHandle, 0, sessionKey) != 0)
                return string.Empty;

            var resources = new[] { filePath };
            if (RmRegisterResources(sessionHandle, 1, resources, 0, IntPtr.Zero, 0, null) != 0)
                return string.Empty;

            uint needed = 0;
            uint count = 0;
            uint reasons = 0;
            int res = RmGetList(sessionHandle, out needed, ref count, null, ref reasons);
            if (res != 234 /* ERROR_MORE_DATA */ || needed == 0)
                return string.Empty;

            count = needed;
            var infos = new RM_PROCESS_INFO[count];
            if (RmGetList(sessionHandle, out needed, ref count, infos, ref reasons) != 0)
                return string.Empty;

            for (int i = 0; i < count; i++)
            {
                int pid = infos[i].Process.dwProcessId;
                string mapped = MapPidOrAppName(pid, infos[i].strAppName);
                if (!string.IsNullOrWhiteSpace(mapped))
                    return mapped;
            }
        }
        catch
        {
        }
        finally
        {
            if (sessionHandle != 0)
            {
                try { RmEndSession(sessionHandle); } catch { }
            }
        }
        return string.Empty;
    }

    internal static string MapProcessNameToFriendlyApp(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return string.Empty;

        return processName.Trim().ToLowerInvariant() switch
        {
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "brave" => "Brave",
            "firefox" => "Firefox",
            "opera" or "opera_gx" => "Opera",
            "vivaldi" => "Vivaldi",
            "curl" => "curl",
            "wget" => "wget",
            "aria2c" => "aria2",
            "winget" => "winget",
            "powershell" or "pwsh" => "PowerShell",
            "bitsadmin" => "BITS",
            "fdm" => "FDM",
            "idman" => "IDM",
            "qbittorrent" => "qBittorrent",
            "yt-dlp" => "yt-dlp",
            _ => string.Empty
        };
    }

    private static string MapPidOrAppName(int pid, string appName)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            var mapped = MapProcessNameToFriendlyApp(proc.ProcessName);
            if (!string.IsNullOrWhiteSpace(mapped))
                return mapped;
        }
        catch
        {
        }

        var lower = (appName ?? string.Empty).ToLowerInvariant();
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("edge")) return "Edge";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("curl")) return "curl";
        if (lower.Contains("powershell")) return "PowerShell";
        if (lower.Contains("winget")) return "winget";
        return string.Empty;
    }

    // Windows, OneDrive, Edge and Chrome fetch their own updates through BITS; nobody asked to watch those
    private static readonly string[] UpdateHosts =
    {
        "delivery.mp.microsoft.com", "windowsupdate.com", "update.microsoft.com",
        "gvt1.com", "update.googleapis.com", "g.live.com"
    };

    public static bool IsBackgroundUpdateHost(string host) =>
        UpdateHosts.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                             host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    /// <summary>A .tmp file in the Temp folder is a program's own business, never a file somebody chose to download.</summary>
    public static bool IsProgramsOwnTempFile(string targetPath) =>
        targetPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
        targetPath.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<BitsDownloadSnapshot> QueryCurrentUserBitsDownloads()
    {
        var results = new List<BitsDownloadSnapshot>();
        IBackgroundCopyManager? manager = null;
        IEnumBackgroundCopyJobs? jobEnum = null;

        try
        {
            var mgrType = Type.GetTypeFromCLSID(new Guid("4991D34B-80A1-4291-83B6-3328366B9097"));
            if (mgrType is null)
                return results;

            manager = Activator.CreateInstance(mgrType) as IBackgroundCopyManager;
            if (manager is null)
                return results;

            if (manager.EnumJobs(0 /* current user, no elevation required */, out jobEnum) != 0 || jobEnum is null)
                return results;

            jobEnum.GetCount(out uint jobCount);
            for (uint i = 0; i < Math.Min(jobCount, 32); i++)
            {
                if (jobEnum.Next(1, out var job, out uint fetched) != 0 || fetched == 0 || job is null)
                    break;

                try
                {
                    if (job.GetType(out var jobType) != 0 || jobType != BG_JOB_TYPE_DOWNLOAD)
                        continue;

                    job.GetId(out Guid id);
                    job.GetDisplayName(out string displayName);
                    job.GetState(out BG_JOB_STATE bgState);
                    job.GetProgress(out BG_JOB_PROGRESS prog);

                    var status = bgState switch
                    {
                        BG_JOB_STATE.BG_JOB_STATE_QUEUED or
                        BG_JOB_STATE.BG_JOB_STATE_CONNECTING or
                        BG_JOB_STATE.BG_JOB_STATE_TRANSFERRING => DownloadStatus.Downloading,
                        BG_JOB_STATE.BG_JOB_STATE_SUSPENDED => DownloadStatus.Paused,
                        BG_JOB_STATE.BG_JOB_STATE_TRANSFERRED or
                        BG_JOB_STATE.BG_JOB_STATE_ACKNOWLEDGED => DownloadStatus.Completed,
                        BG_JOB_STATE.BG_JOB_STATE_CANCELLED => DownloadStatus.Cancelled,
                        BG_JOB_STATE.BG_JOB_STATE_ERROR or
                        BG_JOB_STATE.BG_JOB_STATE_TRANSIENT_ERROR => DownloadStatus.Failed,
                        _ => DownloadStatus.Downloading
                    };

                    string targetPath = string.Empty;
                    string safeDomain = string.Empty;
                    if (job.EnumFiles(out var fileEnum) == 0 && fileEnum is not null)
                    {
                        try
                        {
                            if (fileEnum.Next(1, out var file, out uint fFetched) == 0 && fFetched > 0 && file is not null)
                            {
                                try
                                {
                                    file.GetLocalName(out targetPath);
                                    file.GetRemoteName(out string remote);
                                    if (Uri.TryCreate(remote, UriKind.Absolute, out var uri))
                                        safeDomain = uri.Host;
                                }
                                finally
                                {
                                    Marshal.ReleaseComObject(file);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(fileEnum);
                        }
                    }

                    if (IsBackgroundUpdateHost(safeDomain) || IsProgramsOwnTempFile(targetPath ?? string.Empty))
                        continue;

                    string fileName = !string.IsNullOrWhiteSpace(targetPath)
                        ? Path.GetFileName(targetPath)
                        : (!string.IsNullOrWhiteSpace(displayName) ? displayName : $"BITS Job {id:N}");
                    long? totalBytes = prog.BytesTotal != ulong.MaxValue && prog.BytesTotal > 0
                        ? (long)Math.Min(prog.BytesTotal, (ulong)long.MaxValue)
                        : null;
                    long transferred = (long)Math.Min(prog.BytesTransferred, (ulong)long.MaxValue);

                    string errorReason = string.Empty;
                    if (status == DownloadStatus.Failed)
                    {
                        errorReason = bgState == BG_JOB_STATE.BG_JOB_STATE_TRANSIENT_ERROR
                            ? "BITS transient error"
                            : "BITS transfer error";
                    }

                    results.Add(new BitsDownloadSnapshot(
                        JobId: id.ToString("N"),
                        DisplayName: displayName ?? fileName,
                        TargetPath: targetPath ?? string.Empty,
                        FileName: fileName,
                        SafeDomain: safeDomain,
                        BytesTransferred: transferred,
                        TotalBytes: totalBytes,
                        Status: status,
                        ErrorReason: errorReason));
                }
                finally
                {
                    Marshal.ReleaseComObject(job);
                }
            }
        }
        catch (Exception ex)
        {
            Services.AppLogger.Warn($"BITS COM enumeration failed: {ex.Message}");
        }
        finally
        {
            if (jobEnum is not null) try { Marshal.ReleaseComObject(jobEnum); } catch { }
            if (manager is not null) try { Marshal.ReleaseComObject(manager); } catch { }
        }

        return results;
    }

    private const int RM_MAX_APP_NAME = 255;
    private const int RM_MAX_SVC_NAME = 63;

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RM_MAX_APP_NAME + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = RM_MAX_SVC_NAME + 1)]
        public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFileNames, uint nApplications, IntPtr rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo, [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    private const int BG_JOB_TYPE_DOWNLOAD = 0;

    private enum BG_JOB_STATE
    {
        BG_JOB_STATE_QUEUED = 0,
        BG_JOB_STATE_CONNECTING = 1,
        BG_JOB_STATE_TRANSFERRING = 2,
        BG_JOB_STATE_SUSPENDED = 3,
        BG_JOB_STATE_ERROR = 4,
        BG_JOB_STATE_TRANSIENT_ERROR = 5,
        BG_JOB_STATE_TRANSFERRED = 6,
        BG_JOB_STATE_ACKNOWLEDGED = 7,
        BG_JOB_STATE_CANCELLED = 8
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BG_JOB_PROGRESS
    {
        public ulong BytesTotal;
        public ulong BytesTransferred;
        public uint FilesTotal;
        public uint FilesTransferred;
    }

    [ComImport, Guid("5CE34C0D-0DC9-4C1F-897C-DAA1B78CEE7C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBackgroundCopyManager
    {
        int CreateJob([MarshalAs(UnmanagedType.LPWStr)] string DisplayName, int Type, out Guid pJobId, out IBackgroundCopyJob ppJob);
        int GetJob(ref Guid jobID, out IBackgroundCopyJob ppJob);
        int EnumJobs(uint dwFlags, out IEnumBackgroundCopyJobs ppEnum);
        int GetErrorDescription(int hResult, uint LanguageId, [MarshalAs(UnmanagedType.LPWStr)] out string pErrorDescription);
    }

    [ComImport, Guid("1AF4F612-3B71-466F-8F58-7B6F73AC57AD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumBackgroundCopyJobs
    {
        int Next(uint celt, out IBackgroundCopyJob rgelt, out uint pceltFetched);
        int Skip(uint celt);
        int Reset();
        int Clone(out IEnumBackgroundCopyJobs ppenum);
        int GetCount(out uint puCount);
    }

    [ComImport, Guid("37668D37-507E-4160-9316-26306D150B12"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBackgroundCopyJob
    {
        int AddFileSet(uint cFileCount, IntPtr pFileSet);
        int AddFile([MarshalAs(UnmanagedType.LPWStr)] string RemoteUrl, [MarshalAs(UnmanagedType.LPWStr)] string LocalName);
        int EnumFiles(out IEnumBackgroundCopyFiles pEnum);
        int Suspend();
        int Resume();
        int Cancel();
        int Complete();
        int GetId(out Guid pVal);
        int GetType(out int pVal);
        int GetProgress(out BG_JOB_PROGRESS pVal);
        int GetTimes(IntPtr pVal);
        int GetState(out BG_JOB_STATE pVal);
        int GetError(out IntPtr ppError);
        int GetOwner([MarshalAs(UnmanagedType.LPWStr)] out string pVal);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Val);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pVal);
    }

    [ComImport, Guid("CA51E165-C365-424C-8D41-24AAA4FF3C40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumBackgroundCopyFiles
    {
        int Next(uint celt, out IBackgroundCopyFile rgelt, out uint pceltFetched);
        int Skip(uint celt);
        int Reset();
        int Clone(out IEnumBackgroundCopyFiles ppenum);
        int GetCount(out uint puCount);
    }

    [ComImport, Guid("01B7BD23-FB88-4A77-8490-5891D3E4653A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBackgroundCopyFile
    {
        int GetRemoteName([MarshalAs(UnmanagedType.LPWStr)] out string pVal);
        int GetLocalName([MarshalAs(UnmanagedType.LPWStr)] out string pVal);
        int GetProgress(IntPtr pVal);
    }
}
