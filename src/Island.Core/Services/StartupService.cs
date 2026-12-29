using Microsoft.Win32;

namespace Island.Core.Services;

public sealed class StartupService
{
    private const string RunRegistryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "ISLAND";
    private readonly bool _readOnly;

    /// <param name="readOnly">Self-checks pass true so they never change the real Windows startup entry.</param>
    public StartupService(bool readOnly = false) => _readOnly = readOnly;

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            var val = key?.GetValue(AppValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to inspect Windows startup registry key.", ex);
            return false;
        }
    }

    public bool SetEnabled(bool enable, string? executablePath = null)
    {
        if (_readOnly)
            return true;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);

            if (key is null)
                return false;

            if (enable)
            {
                var exe = executablePath ?? Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                    return false;

                key.SetValue(AppValueName, $"\"{exe}\"");
                AppLogger.Info($"Enabled Windows startup entry: {exe}");
            }
            else
            {
                if (key.GetValue(AppValueName) is not null)
                {
                    key.DeleteValue(AppValueName, throwOnMissingValue: false);
                    AppLogger.Info("Disabled Windows startup entry.");
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to set Windows startup ({enable}).", ex);
            return false;
        }
    }
}
