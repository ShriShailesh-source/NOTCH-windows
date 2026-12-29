using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Island.Core.Services;

namespace Island.App.Services;

/// <summary>Looks for a new ISLAND about once a day and installs it when asked. Everything here runs on the UI thread.</summary>
public sealed class Updater : IDisposable
{
    private readonly UpdateService _service;
    private readonly Func<bool> _mayCheck;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly string _installDir;

    public Updater(UpdateService service, Func<bool> mayCheck, Version current, string? installDir = null)
    {
        _service = service;
        _mayCheck = mayCheck;
        Current = UpdateService.ThreeParts(current);
        _installDir = (installDir ?? AppContext.BaseDirectory).TrimEnd('\\');
        Status = $"You have {Current}";
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(24);
            if (!Busy && _mayCheck())
                await CheckAsync();
        };
    }

    public Version Current { get; }
    public UpdateInfo? Available { get; private set; }
    public string Status { get; private set; }
    public bool Busy { get; private set; }

    /// <summary>Only a copy put there by the installer can be replaced by it.</summary>
    public bool CanInstall => File.Exists(Path.Combine(_installDir, "Uninstall-ISLAND.ps1"));

    public event Action? Changed;
    public event Action<UpdateInfo>? Found;

    public void Start()
    {
        _service.CleanUp();
        _timer.Start();
    }

    public async Task CheckAsync()
    {
        if (Busy)
            return;
        Set("Checking…", busy: true);
        try
        {
            Available = await _service.CheckAsync(Current);
            Set(Available is null ? $"You have {Current}, the newest version" : $"ISLAND {Available.Version} is out. You have {Current}", busy: false);
            if (Available is not null)
                Found?.Invoke(Available);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Update check failed: {ex.Message}");
            Set("Couldn't check. Are you online?", busy: false);
        }
    }

    public async Task InstallAsync()
    {
        if (Busy || Available is not { } update || !CanInstall)
            return;
        Set("Downloading…", busy: true);
        bool downloading = true;
        try
        {
            var percent = new Progress<int>(p => { if (downloading) Set($"Downloading… {p}%", busy: true); });
            string folder = await _service.DownloadAsync(update, percent);
            downloading = false;
            Set("Installing. ISLAND restarts by itself", busy: true);

            // The installer closes this copy when the new one is ready to take its place, so still being here means it failed
            using var installer = Process.Start(InstallCommand(folder, _installDir))!;
            await installer.WaitForExitAsync();
            throw new InvalidOperationException($"The installer stopped (code {installer.ExitCode}).");
        }
        catch (Exception ex)
        {
            downloading = false;
            AppLogger.Error("Update failed.", ex);
            Set("The update didn't work. Your ISLAND is unchanged", busy: false);
        }
    }

    internal static ProcessStartInfo InstallCommand(string updateFolder, string installDir)
    {
        static string Quoted(string s) => $"'{s.Replace("'", "''")}'";
        string script = Quoted(Path.Combine(updateFolder, "Install-ISLAND.ps1"));
        string exe = Quoted(Path.Combine(installDir, "ISLAND.exe"));
        string command =
            $"try {{ & {script} -InstallDir {Quoted(installDir)} -LaunchAfterInstall }} catch {{ " +
            $"if (-not (Get-Process ISLAND -ErrorAction SilentlyContinue) -and (Test-Path -LiteralPath {exe})) {{ Start-Process -FilePath {exe} }}; exit 1 }}";
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = updateFolder // a program working in the old folder would keep it from being replaced
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command })
            start.ArgumentList.Add(arg);
        return start;
    }

    private void Set(string status, bool busy)
    {
        Status = status;
        Busy = busy;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        _service.Dispose();
    }
}
