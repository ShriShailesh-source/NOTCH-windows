using System.Text.Json;
using System.Text.Json.Serialization;
using Island.Core.Models;

namespace Island.Core.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private AppSettings _current;

    public string SettingsFilePath { get; }
    public bool WasFirstRunCreated { get; private set; }
    public int LoadedSchemaVersion { get; private set; } = 8;

    public event EventHandler<AppSettings>? SettingsChanged;

    public SettingsService(string? customSettingsPath = null)
    {
        SettingsFilePath = string.IsNullOrWhiteSpace(customSettingsPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ISLAND",
                "settings.json")
            : customSettingsPath;

        _current = LoadInternal();
    }

    public AppSettings Current
    {
        get
        {
            lock (_sync)
                return _current.Clone();
        }
    }

    public void Update(AppSettings updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        var copy = updated.Clone();
        copy.Normalize();

        lock (_sync)
        {
            _current = copy;
            SaveInternal(copy);
        }

        SettingsChanged?.Invoke(this, copy.Clone());
    }

    public AppSettings ResetToDefaults()
    {
        var defaults = AppSettings.Default;
        defaults.Normalize();
        Update(defaults);
        return defaults.Clone();
    }

    private AppSettings LoadInternal()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    bool isLegacyUpgrade = !json.Contains(nameof(AppSettings.SettingsSchemaVersion), StringComparison.Ordinal);
                    LoadedSchemaVersion = isLegacyUpgrade ? 7 : loaded.SettingsSchemaVersion;
                    loaded.OnboardingCompleted = isLegacyUpgrade ? true : loaded.OnboardingCompleted;
                    // Files from before this setting existed had history on, so they keep it
                    if (!json.Contains(nameof(AppSettings.DesktopMemoryEnabled), StringComparison.Ordinal))
                        loaded.DesktopMemoryEnabled = true;
                    loaded.Normalize();
                    if (isLegacyUpgrade)
                        SaveInternal(loaded);
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to load settings from {SettingsFilePath}; using defaults.", ex);
            Island.Core.Utilities.DamagedFile.Preserve(SettingsFilePath);
        }

        WasFirstRunCreated = true;
        var defaults = AppSettings.Default;
        defaults.OnboardingCompleted = false;
        defaults.Normalize();
        SaveInternal(defaults);
        return defaults;
    }

    private void SaveInternal(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmpPath = SettingsFilePath + ".tmp";
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, SettingsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to save settings to {SettingsFilePath}.", ex);
        }
    }
}
