using System.IO;
using System.Text.Json;
using Island.Core.Intelligence;

namespace Island.Core.Services;

public sealed record DesktopMemoryPolicy
{
    public bool Enabled { get; init; } = true;
    public int RetentionDays { get; init; } = 14;
    public bool RecordActivities { get; init; } = true;
    public bool RecordAgentSessions { get; init; } = true;
    public bool RecordDownloads { get; init; } = true;
    public bool RecordPerformanceAlerts { get; init; } = true;
    public IReadOnlyList<string> ExcludedFolders { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ExcludedApps { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Searchable, local-only activity journal ("Desktop Memory") with retention pruning,
/// category toggles, and explicit folder/application privacy exclusions.
/// </summary>
public sealed class DesktopMemoryService
{
    private readonly string _storagePath;
    private readonly object _sync = new();
    private readonly List<DesktopMemoryEntry> _entries = new();
    private DesktopMemoryPolicy _policy = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public DesktopMemoryService(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ISLAND",
                "desktop-memory.json")
            : storagePath;
        LoadFromDisk();
    }

    public DesktopMemoryPolicy Policy
    {
        get { lock (_sync) return _policy; }
        set { lock (_sync) _policy = value ?? new DesktopMemoryPolicy(); }
    }

    public bool Record(DesktopMemoryEntry candidate)
    {
        if (candidate == null || string.IsNullOrWhiteSpace(candidate.Title))
            return false;

        lock (_sync)
        {
            if (!_policy.Enabled)
                return false;

            if (!IsCategoryAllowed(candidate.Category, _policy))
                return false;

            if (!string.IsNullOrWhiteSpace(candidate.Application) &&
                _policy.ExcludedApps.Any(app =>
                    !string.IsNullOrWhiteSpace(app) &&
                    candidate.Application.Contains(app.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (IsPathExcluded(candidate.ProjectDirectory, _policy.ExcludedFolders) ||
                IsPathExcluded(candidate.TargetPath, _policy.ExcludedFolders))
            {
                return false;
            }

            // Avoid immediate duplicate back-to-back entries within 3 seconds
            var latest = _entries.FirstOrDefault();
            if (latest != null &&
                latest.Category == candidate.Category &&
                string.Equals(latest.Title, candidate.Title, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(latest.Summary, candidate.Summary, StringComparison.OrdinalIgnoreCase) &&
                (candidate.TimestampUtc - latest.TimestampUtc).TotalSeconds < 3)
            {
                return false;
            }

            candidate = candidate with
            {
                Title = Island.Core.Utilities.SecretRedactor.Redact(candidate.Title),
                Summary = Island.Core.Utilities.SecretRedactor.Redact(candidate.Summary)
            };
            _entries.Insert(0, candidate);
            PruneLocked();
            SaveToDiskLocked();
            return true;
        }
    }

    public IReadOnlyList<DesktopMemoryEntry> Query(
        string? searchText = null,
        DesktopMemoryCategory? category = null,
        string? projectFilter = null,
        string? appFilter = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        int limit = 60)
    {
        lock (_sync)
        {
            IEnumerable<DesktopMemoryEntry> q = _entries;

            if (category.HasValue)
                q = q.Where(e => e.Category == category.Value);

            if (!string.IsNullOrWhiteSpace(projectFilter))
                q = q.Where(e => e.ProjectName.Contains(projectFilter, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(appFilter))
                q = q.Where(e =>
                    e.Application.Contains(appFilter, StringComparison.OrdinalIgnoreCase) ||
                    e.ProviderOrSource.Contains(appFilter, StringComparison.OrdinalIgnoreCase));

            if (fromUtc.HasValue)
                q = q.Where(e => e.TimestampUtc >= fromUtc.Value);

            if (toUtc.HasValue)
                q = q.Where(e => e.TimestampUtc <= toUtc.Value);

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                var term = searchText.Trim();
                q = q.Where(e =>
                    e.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.Summary.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.ProjectName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.Application.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.ProviderOrSource.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.TargetPath.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.Outcome.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            return q.OrderByDescending(e => e.TimestampUtc).Take(Math.Max(1, limit)).ToList();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            SaveToDiskLocked();
        }
    }

    private void PruneLocked()
    {
        int days = Math.Clamp(_policy.RetentionDays, 1, 90);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        _entries.RemoveAll(e => e.TimestampUtc < cutoff);
        if (_entries.Count > 400)
            _entries.RemoveRange(400, _entries.Count - 400);
    }

    private static bool IsCategoryAllowed(DesktopMemoryCategory category, DesktopMemoryPolicy policy) => category switch
    {
        DesktopMemoryCategory.AgentSession => policy.RecordAgentSessions,
        DesktopMemoryCategory.DownloadOrFile => policy.RecordDownloads,
        DesktopMemoryCategory.PerformanceAlert => policy.RecordPerformanceAlerts,
        _ => policy.RecordActivities
    };

    private static bool IsPathExcluded(string? candidatePath, IReadOnlyList<string> excludedFolders)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || excludedFolders.Count == 0)
            return false;

        foreach (var ex in excludedFolders)
        {
            if (string.IsNullOrWhiteSpace(ex))
                continue;
            if (candidatePath.Contains(ex.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_storagePath))
                return;
            var json = File.ReadAllText(_storagePath);
            var loaded = JsonSerializer.Deserialize<List<DesktopMemoryEntry>>(json);
            if (loaded != null)
            {
                lock (_sync)
                {
                    _entries.Clear();
                    _entries.AddRange(loaded.OrderByDescending(e => e.TimestampUtc));
                    PruneLocked();
                }
            }
        }
        catch
        {
            // Recover gracefully on corrupt history file.
        }
    }

    private void SaveToDiskLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(_entries, JsonOptions);
            File.WriteAllText(_storagePath, json);
        }
        catch
        {
            // Non-fatal persistence guard.
        }
    }
}
