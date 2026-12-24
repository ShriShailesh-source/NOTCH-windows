using Island.Core.Modules;
using Island.Core.Services;

namespace Island.Core.SystemControl;

public enum LauncherItemKind
{
    Application = 0,
    FileOrFolder = 1,
    Module = 2,
    Settings = 3,
    QuickAction = 4
}

public sealed record LauncherEntry(
    string EntryId,
    string Title,
    string Subtitle,
    LauncherItemKind Kind,
    string TargetPath,
    string ActionKind,
    bool IsFavorite = false);

/// <summary>
/// Safe local Universal Launcher indexer covering Start Menu apps, ISLAND modules,
/// Settings/Quick Controls, and non-excluded Desktop/Documents/Downloads entries.
/// Respects user folder exclusions and never scans sensitive or excluded paths.
/// </summary>
public sealed class LauncherIndexService
{
    private readonly object _sync = new();
    private readonly List<LauncherEntry> _entries = new();
    private readonly List<string> _recentIds = new();
    private DateTimeOffset _lastIndexedUtc = DateTimeOffset.MinValue;

    public void RefreshIndex(ModuleRegistryService modules, string excludedFoldersCsv = "")
    {
        var excluded = excludedFoldersCsv
            .Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => Path.GetFullPath(p).TrimEnd('\\'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = new List<LauncherEntry>();

        // 1. ISLAND Modules
        foreach (var m in modules.GetAll().Where(m => m.IsEnabled))
        {
            items.Add(new LauncherEntry(
                $"mod:{m.ModuleId}",
                m.DisplayName,
                $"Module · {m.Description}",
                LauncherItemKind.Module,
                m.ModuleId,
                $"open_module:{m.ModuleId}"));
        }

        // 2. Quick Windows Controls & ISLAND Actions
        (string Key, string Label, string Sub)[] builtIns =
        {
            ("open_settings", "ISLAND Preferences & Studio", "Personalisation, themes, modules, integrations & privacy"),
            ("control:display", "Display Settings", "Windows resolution, scale & monitor layout"),
            ("control:sound", "Sound & Audio Devices", "Windows output/input settings"),
            ("control:bluetooth", "Bluetooth Devices", "Manage wireless audio & peripherals"),
            ("control:wifi", "Wi-Fi & Network", "Manage wireless connections"),
            ("control:nightlight", "Night Light", "Warm evening display filter"),
            ("control:focus_assist", "Focus Assist / Do Not Disturb", "Windows notification rules"),
            ("control:screenshot", "Capture Screenshot", "Open Windows Snipping overlay"),
            ("control:downloads", "Open Downloads Folder", "Browse recent downloaded files"),
            ("control:explorer", "Open File Explorer", "Browse local drives & libraries")
        };
        foreach (var (k, lbl, sub) in builtIns)
        {
            items.Add(new LauncherEntry($"act:{k}", lbl, sub, LauncherItemKind.QuickAction, k, k));
        }

        // 3. Installed Start Menu applications (.lnk shortcuts)
        string[] startRoots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        };
        var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in startRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            if (IsPathExcluded(root, excluded)) continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).Take(2000))
                {
                    if (IsPathExcluded(file, excluded)) continue;
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) ||
                        name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
                        !seenApps.Add(name))
                        continue;

                    items.Add(new LauncherEntry(
                        $"app:{name.ToLowerInvariant()}",
                        name,
                        "Installed Application",
                        LauncherItemKind.Application,
                        file,
                        "launch_path"));
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Launcher Start Menu scan skipped cleanly: {ex.Message}");
            }
        }

        // 4. User top-level folders (Desktop, Documents, Downloads — top 20 recent per folder, respecting exclusions)
        string[] userRoots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        foreach (var folder in userRoots)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) || IsPathExcluded(folder, excluded))
                continue;
            try
            {
                var dirInfo = new DirectoryInfo(folder);
                foreach (var subDir in dirInfo.EnumerateDirectories().Take(15))
                {
                    if (IsPathExcluded(subDir.FullName, excluded)) continue;
                    items.Add(new LauncherEntry($"dir:{subDir.FullName}", subDir.Name, $"Folder · {dirInfo.Name}", LauncherItemKind.FileOrFolder, subDir.FullName, "launch_path"));
                }
                foreach (var f in dirInfo.EnumerateFiles().OrderByDescending(x => x.LastWriteTimeUtc).Take(20))
                {
                    if (IsPathExcluded(f.FullName, excluded)) continue;
                    items.Add(new LauncherEntry($"file:{f.FullName}", f.Name, $"File · {dirInfo.Name}", LauncherItemKind.FileOrFolder, f.FullName, "launch_path"));
                }
            }
            catch
            {
            }
        }

        lock (_sync)
        {
            _entries.Clear();
            _entries.AddRange(items);
            _lastIndexedUtc = DateTimeOffset.UtcNow;
        }
    }

    public IReadOnlyList<LauncherEntry> Search(string query, int limit = 10)
    {
        var term = (query ?? string.Empty).Trim();
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(term))
            {
                return _entries
                    .OrderByDescending(e => _recentIds.Contains(e.EntryId))
                    .ThenBy(e => e.Kind == LauncherItemKind.Module ? 0 : (e.Kind == LauncherItemKind.QuickAction ? 1 : 2))
                    .Take(limit)
                    .ToList();
            }

            return _entries
                .Select(e => (Entry: e, Score: ScoreEntry(e, term)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Entry.Title.Length)
                .Take(limit)
                .Select(x => x.Entry)
                .ToList();
        }
    }

    public void RecordUsage(string entryId)
    {
        lock (_sync)
        {
            _recentIds.Remove(entryId);
            _recentIds.Insert(0, entryId);
            if (_recentIds.Count > 20)
                _recentIds.RemoveAt(_recentIds.Count - 1);
        }
    }

    public DateTimeOffset LastIndexedUtc
    {
        get { lock (_sync) return _lastIndexedUtc; }
    }

    public void RefreshIfStale(ModuleRegistryService modules, string excludedFoldersCsv = "", TimeSpan? maxAge = null)
    {
        var age = DateTimeOffset.UtcNow - LastIndexedUtc;
        if (age >= (maxAge ?? TimeSpan.FromSeconds(30)))
            RefreshIndex(modules, excludedFoldersCsv);
    }

    private int ScoreEntry(LauncherEntry e, string term)
    {
        int score = 0;
        if (e.Title.Equals(term, StringComparison.OrdinalIgnoreCase)) score += 120;
        else if (e.Title.StartsWith(term, StringComparison.OrdinalIgnoreCase)) score += 90;
        else if (e.Title.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 60;
        else if (e.Subtitle.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 25;
        else return 0;

        if (_recentIds.Contains(e.EntryId)) score += 25;
        if (e.Kind == LauncherItemKind.Module) score += 12;
        if (e.Kind == LauncherItemKind.Application) score += 10;
        return score;
    }

    private static bool IsPathExcluded(string path, HashSet<string> excluded)
    {
        if (excluded.Count == 0) return false;
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            foreach (var ex in excluded)
            {
                if (full.Equals(ex, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(ex + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
        }
        return false;
    }
}
