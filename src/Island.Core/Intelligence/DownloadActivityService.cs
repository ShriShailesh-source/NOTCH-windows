using System.Diagnostics;
using System.IO;

namespace Island.Core.Intelligence;

/// <summary>
/// Dedicated download intelligence service aggregating browser/app downloads,
/// NTFS Zone.Identifier domain metadata (host only, never sensitive URLs),
/// real byte-rate speed (EMA), ETA when total size is known, and interruption/cancellation states.
/// </summary>
public sealed class DownloadActivityService : IDisposable
{
    private sealed class DownloadTrackerState
    {
        public required DownloadItem Item { get; set; }
        public long LastSampleBytes { get; set; }
        public DateTimeOffset LastSampleUtc { get; set; }
        public DateTimeOffset LastGrowthUtc { get; set; }
        public int GrowthSamples { get; set; }
    }

    private static readonly HashSet<string> PartialExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".tmp", ".partial", ".opdownload", ".download", ".!qb"
    };

    private static readonly HashSet<string> IgnoredHiddenPrefixes = new(StringComparer.Ordinal)
    {
        ".", "~$"
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, DownloadTrackerState> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DownloadItem> _completedRecent = new();
    private readonly Func<string> _browserDetector;
    private readonly Func<string, string> _zoneDomainReader;

    private FileSystemWatcher? _watcher;
    private string _watchedDirectory = string.Empty;
    private bool _enabled = true;
    private bool _disposed;

    public event EventHandler<DownloadItem>? DownloadUpdated;
    public event EventHandler? DownloadsChanged;

    public DownloadActivityService(
        Func<string>? customBrowserDetector = null,
        Func<string, string>? customZoneDomainReader = null)
    {
        _browserDetector = customBrowserDetector ?? DetectRunningBrowserName;
        _zoneDomainReader = customZoneDomainReader ?? ReadZoneHostDomainSafe;
    }

    public bool IsEnabled
    {
        get { lock (_sync) return _enabled; }
        set { lock (_sync) _enabled = value; }
    }

    public void StartMonitoring(string? downloadsDirectory = null)
    {
        StopMonitoring();

        var folder = string.IsNullOrWhiteSpace(downloadsDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : downloadsDirectory;

        if (!Directory.Exists(folder))
            return;

        _watchedDirectory = folder;
        ScanExistingPartialDownloads(folder);

        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };
            watcher.Created += OnWatcherChanged;
            watcher.Changed += OnWatcherChanged;
            watcher.Renamed += OnWatcherRenamed;
            watcher.Deleted += OnWatcherDeleted;
            _watcher = watcher;
        }
        catch
        {
            // Directory access may be restricted; degrade gracefully without errors
        }
    }

    public void StopMonitoring()
    {
        if (_watcher is null)
            return;

        try
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Created -= OnWatcherChanged;
            _watcher.Changed -= OnWatcherChanged;
            _watcher.Renamed -= OnWatcherRenamed;
            _watcher.Deleted -= OnWatcherDeleted;
            _watcher.Dispose();
        }
        catch
        {
        }
        finally
        {
            _watcher = null;
        }
    }

    public void ScanExistingPartialDownloads(string? folder = null, DateTimeOffset? nowUtc = null)
    {
        var dir = folder ?? _watchedDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        try
        {
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(path);
                if (PartialExtensions.Contains(Path.GetExtension(name)))
                {
                    long bytes = TryReadFileLength(path) ?? 0;
                    HandleFileActivity(path, name, bytes, isPartialOverride: true, nowUtc: now);
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// Explicit application/browser/agent download feed where source, total size, or domain are known reliably.
    /// </summary>
    public DownloadItem? ReportApplicationDownload(
        string keyOrPath,
        string fileName,
        string sourceApplication,
        long bytesDownloaded,
        long? totalBytes = null,
        DownloadStatus status = DownloadStatus.Downloading,
        string? safeDomain = null,
        string? errorReason = null,
        DateTimeOffset? nowUtc = null)
    {
        lock (_sync)
        {
            if (!_enabled)
                return null;
        }

        if (string.IsNullOrWhiteSpace(keyOrPath) || string.IsNullOrWhiteSpace(fileName))
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        string cleanDomain = SanitizeDomain(safeDomain);
        string destLabel = Path.GetDirectoryName(keyOrPath) is { Length: > 0 } dir
            ? Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : "Downloads";
        if (string.IsNullOrWhiteSpace(destLabel)) destLabel = "Downloads";

        DownloadItem result;
        bool shouldEmit = false;

        lock (_sync)
        {
            if (_byPath.TryGetValue(keyOrPath, out var existing))
            {
                var dt = Math.Max(0.1, (now - existing.LastSampleUtc).TotalSeconds);
                long delta = Math.Max(0, bytesDownloaded - existing.LastSampleBytes);
                double? speed = existing.Item.SpeedBytesPerSecond;
                if (delta > 0 && status == DownloadStatus.Downloading)
                {
                    double instant = delta / dt;
                    speed = speed.HasValue ? (0.35 * instant + 0.65 * speed.Value) : instant;
                    existing.LastGrowthUtc = now;
                }

                long? effectiveTotal = totalBytes ?? existing.Item.TotalBytes;
                TimeSpan? eta = ComputeEta(bytesDownloaded, effectiveTotal, speed, status);

                var updated = existing.Item with
                {
                    FileName = fileName,
                    SourceApplication = string.IsNullOrWhiteSpace(sourceApplication) ? existing.Item.SourceApplication : sourceApplication,
                    SafeDomain = string.IsNullOrWhiteSpace(cleanDomain) ? existing.Item.SafeDomain : cleanDomain,
                    BytesDownloaded = bytesDownloaded,
                    TotalBytes = effectiveTotal,
                    SpeedBytesPerSecond = status == DownloadStatus.Downloading ? speed : null,
                    EstimatedRemaining = eta,
                    Status = status,
                    ErrorReason = errorReason ?? string.Empty,
                    IsConfirmedDownload = true,
                    LastUpdatedUtc = now,
                    CompletedUtc = status is DownloadStatus.Downloading ? null : now
                };

                // Skip redundant duplicate update within 150ms if bytes/status unchanged
                if (updated.BytesDownloaded == existing.Item.BytesDownloaded &&
                    updated.Status == existing.Item.Status &&
                    (now - existing.Item.LastUpdatedUtc).TotalMilliseconds < 150)
                {
                    return existing.Item;
                }

                existing.Item = updated;
                existing.LastSampleBytes = bytesDownloaded;
                existing.LastSampleUtc = now;
                result = updated;
                shouldEmit = true;

                if (!updated.IsActive)
                {
                    _byPath.Remove(keyOrPath);
                    ArchiveFinishedLocked(updated);
                }
            }
            else
            {
                var item = new DownloadItem
                {
                    DownloadId = $"dl:{keyOrPath}",
                    FileName = fileName,
                    DestinationPath = keyOrPath,
                    DestinationLabel = destLabel,
                    SourceApplication = string.IsNullOrWhiteSpace(sourceApplication) ? "App" : sourceApplication,
                    SafeDomain = cleanDomain,
                    BytesDownloaded = bytesDownloaded,
                    TotalBytes = totalBytes,
                    Status = status,
                    ErrorReason = errorReason ?? string.Empty,
                    IsConfirmedDownload = true,
                    StartedUtc = now,
                    LastUpdatedUtc = now,
                    CompletedUtc = status == DownloadStatus.Downloading ? null : now
                };

                if (item.IsActive)
                {
                    _byPath[keyOrPath] = new DownloadTrackerState
                    {
                        Item = item,
                        LastSampleBytes = bytesDownloaded,
                        LastSampleUtc = now,
                        LastGrowthUtc = now,
                        GrowthSamples = 2
                    };
                }
                else
                {
                    ArchiveFinishedLocked(item);
                }

                result = item;
                shouldEmit = true;
            }
        }

        if (shouldEmit)
        {
            DownloadUpdated?.Invoke(this, result);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
        }
        return result;
    }

    public DownloadItem? HandleFileActivity(
        string fullPath,
        string fileName,
        long? observedBytes = null,
        bool? isPartialOverride = null,
        string? knownSourceApp = null,
        DateTimeOffset? nowUtc = null)
    {
        lock (_sync)
        {
            if (!_enabled)
                return null;
        }

        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(fileName))
            return null;

        if (IgnoredHiddenPrefixes.Any(p => fileName.StartsWith(p, StringComparison.Ordinal)))
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var ext = Path.GetExtension(fileName);
        bool isPartial = isPartialOverride ?? PartialExtensions.Contains(ext);
        long bytes = observedBytes ?? TryReadFileLength(fullPath) ?? 0;

        string displayFileName = isPartial ? StripPartialExtension(fileName) : fileName;
        string sourceApp = !string.IsNullOrWhiteSpace(knownSourceApp)
            ? knownSourceApp
            : InferSourceApp(ext, _browserDetector);
        string domain = _zoneDomainReader(fullPath);

        DownloadItem? emitted = null;

        lock (_sync)
        {
            if (_byPath.TryGetValue(fullPath, out var tracker))
            {
                // Deduplicate rapid FS changed burst within 250ms if size hasn't grown
                if (bytes == tracker.Item.BytesDownloaded &&
                    (now - tracker.Item.LastUpdatedUtc).TotalMilliseconds < 250)
                {
                    return tracker.Item;
                }

                bool grew = bytes > tracker.LastSampleBytes;
                if (grew)
                {
                    tracker.GrowthSamples++;
                    tracker.LastGrowthUtc = now;
                }

                double dt = Math.Max(0.2, (now - tracker.LastSampleUtc).TotalSeconds);
                double? speed = tracker.Item.SpeedBytesPerSecond;
                if (grew)
                {
                    double instant = (bytes - tracker.LastSampleBytes) / dt;
                    speed = speed.HasValue ? (0.35 * instant + 0.65 * speed.Value) : instant;
                }

                bool confirmed = tracker.Item.IsConfirmedDownload || isPartial || tracker.GrowthSamples >= 2;
                TimeSpan? eta = ComputeEta(bytes, tracker.Item.TotalBytes, speed, DownloadStatus.Downloading);

                var updated = tracker.Item with
                {
                    BytesDownloaded = bytes,
                    SpeedBytesPerSecond = speed,
                    EstimatedRemaining = eta,
                    SafeDomain = string.IsNullOrEmpty(domain) ? tracker.Item.SafeDomain : domain,
                    SourceApplication = tracker.Item.SourceApplication == "Downloads" ? sourceApp : tracker.Item.SourceApplication,
                    Status = DownloadStatus.Downloading,
                    IsConfirmedDownload = confirmed,
                    LastUpdatedUtc = now
                };

                tracker.Item = updated;
                tracker.LastSampleBytes = bytes;
                tracker.LastSampleUtc = now;
                if (confirmed)
                    emitted = updated;
            }
            else
            {
                // Non-partial newly touched file: start unconfirmed until sustained growth or rename-completion proves download
                var initial = new DownloadItem
                {
                    DownloadId = $"dl:{fullPath}",
                    FileName = displayFileName,
                    DestinationPath = fullPath,
                    DestinationLabel = "Downloads",
                    SourceApplication = sourceApp,
                    SafeDomain = domain,
                    BytesDownloaded = bytes,
                    TotalBytes = null,
                    Status = DownloadStatus.Downloading,
                    IsConfirmedDownload = isPartial,
                    StartedUtc = now,
                    LastUpdatedUtc = now
                };

                _byPath[fullPath] = new DownloadTrackerState
                {
                    Item = initial,
                    LastSampleBytes = bytes,
                    LastSampleUtc = now,
                    LastGrowthUtc = now,
                    GrowthSamples = isPartial ? 2 : 1
                };

                if (isPartial)
                    emitted = initial;
            }
        }

        if (emitted is not null)
        {
            DownloadUpdated?.Invoke(this, emitted);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
        }

        return emitted;
    }

    public DownloadItem? HandleFileRenamed(
        string oldPath,
        string newPath,
        string newFileName,
        long? observedBytes = null,
        DateTimeOffset? nowUtc = null)
    {
        lock (_sync)
        {
            if (!_enabled)
                return null;
        }

        if (string.IsNullOrWhiteSpace(newPath) || string.IsNullOrWhiteSpace(newFileName))
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var ext = Path.GetExtension(newFileName);
        if (PartialExtensions.Contains(ext))
        {
            // Renamed between temporary names; preserve tracking state
            lock (_sync)
            {
                if (_byPath.Remove(oldPath, out var t))
                    _byPath[newPath] = t;
            }
            return HandleFileActivity(newPath, newFileName, observedBytes, isPartialOverride: true, nowUtc: now);
        }

        long bytes = observedBytes ?? TryReadFileLength(newPath) ?? 0;
        string domain = _zoneDomainReader(newPath);
        DownloadItem completed;

        lock (_sync)
        {
            if (_byPath.Remove(oldPath, out var prev))
            {
                long finalBytes = Math.Max(bytes, prev.Item.BytesDownloaded);
                completed = prev.Item with
                {
                    DownloadId = $"dl:{newPath}",
                    FileName = newFileName,
                    DestinationPath = newPath,
                    SafeDomain = string.IsNullOrEmpty(domain) ? prev.Item.SafeDomain : domain,
                    BytesDownloaded = finalBytes,
                    TotalBytes = prev.Item.TotalBytes ?? (finalBytes > 0 ? finalBytes : null),
                    SpeedBytesPerSecond = null,
                    EstimatedRemaining = null,
                    Status = DownloadStatus.Completed,
                    IsConfirmedDownload = true,
                    LastUpdatedUtc = now,
                    CompletedUtc = now
                };
            }
            else if (_byPath.Remove(newPath, out var same))
            {
                long finalBytes = Math.Max(bytes, same.Item.BytesDownloaded);
                completed = same.Item with
                {
                    FileName = newFileName,
                    SafeDomain = string.IsNullOrEmpty(domain) ? same.Item.SafeDomain : domain,
                    BytesDownloaded = finalBytes,
                    TotalBytes = same.Item.TotalBytes ?? (finalBytes > 0 ? finalBytes : null),
                    SpeedBytesPerSecond = null,
                    EstimatedRemaining = null,
                    Status = DownloadStatus.Completed,
                    IsConfirmedDownload = true,
                    LastUpdatedUtc = now,
                    CompletedUtc = now
                };
            }
            else
            {
                completed = new DownloadItem
                {
                    DownloadId = $"dl:{newPath}",
                    FileName = newFileName,
                    DestinationPath = newPath,
                    DestinationLabel = "Downloads",
                    SourceApplication = _browserDetector(),
                    SafeDomain = domain,
                    BytesDownloaded = bytes,
                    TotalBytes = bytes > 0 ? bytes : null,
                    Status = DownloadStatus.Completed,
                    IsConfirmedDownload = true,
                    StartedUtc = now,
                    LastUpdatedUtc = now,
                    CompletedUtc = now
                };
            }

            ArchiveFinishedLocked(completed);
        }

        DownloadUpdated?.Invoke(this, completed);
        DownloadsChanged?.Invoke(this, EventArgs.Empty);
        return completed;
    }

    public DownloadItem? HandleFileDeleted(string fullPath, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        DownloadItem? cancelled = null;

        lock (_sync)
        {
            if (_byPath.Remove(fullPath, out var tracker) && tracker.Item.IsConfirmedDownload)
            {
                cancelled = tracker.Item with
                {
                    Status = DownloadStatus.Cancelled,
                    SpeedBytesPerSecond = null,
                    EstimatedRemaining = null,
                    LastUpdatedUtc = now,
                    CompletedUtc = now
                };
                ArchiveFinishedLocked(cancelled);
            }
        }

        if (cancelled is not null)
        {
            DownloadUpdated?.Invoke(this, cancelled);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
        }
        return cancelled;
    }

    /// <summary>
    /// Samples active partial downloads on disk (even when FileSystemWatcher misses buffered OS size writes)
    /// and detects stalled/interrupted downloads cleanly without false alerts.
    /// </summary>
    public bool RefreshActiveDownloads(DateTimeOffset? nowUtc = null, TimeSpan? interruptionTimeout = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var timeout = interruptionTimeout ?? TimeSpan.FromSeconds(25);
        var updates = new List<DownloadItem>();

        lock (_sync)
        {
            foreach (var kv in _byPath.ToList())
            {
                var path = kv.Key;
                var tracker = kv.Value;

                if (File.Exists(path))
                {
                    long? currentLen = TryReadFileLength(path);
                    if (currentLen.HasValue && currentLen.Value > tracker.LastSampleBytes)
                    {
                        double dt = Math.Max(0.25, (now - tracker.LastSampleUtc).TotalSeconds);
                        double instant = (currentLen.Value - tracker.LastSampleBytes) / dt;
                        double speed = tracker.Item.SpeedBytesPerSecond.HasValue
                            ? (0.35 * instant + 0.65 * tracker.Item.SpeedBytesPerSecond.Value)
                            : instant;

                        tracker.GrowthSamples++;
                        tracker.LastSampleBytes = currentLen.Value;
                        tracker.LastSampleUtc = now;
                        tracker.LastGrowthUtc = now;

                        bool confirmed = tracker.Item.IsConfirmedDownload || tracker.GrowthSamples >= 2;
                        tracker.Item = tracker.Item with
                        {
                            BytesDownloaded = currentLen.Value,
                            SpeedBytesPerSecond = speed,
                            EstimatedRemaining = ComputeEta(currentLen.Value, tracker.Item.TotalBytes, speed, DownloadStatus.Downloading),
                            IsConfirmedDownload = confirmed,
                            LastUpdatedUtc = now
                        };

                        if (confirmed)
                            updates.Add(tracker.Item);
                        continue;
                    }
                }

                // Check stalled / interrupted threshold
                if (tracker.Item.IsConfirmedDownload &&
                    (now - tracker.LastGrowthUtc) >= timeout)
                {
                    var interrupted = tracker.Item with
                    {
                        Status = DownloadStatus.Interrupted,
                        SpeedBytesPerSecond = null,
                        EstimatedRemaining = null,
                        LastUpdatedUtc = now
                    };
                    _byPath.Remove(path);
                    ArchiveFinishedLocked(interrupted);
                    updates.Add(interrupted);
                }
                else if (!tracker.Item.IsConfirmedDownload &&
                         (now - tracker.LastGrowthUtc) >= TimeSpan.FromSeconds(10))
                {
                    // Drop unconfirmed transient non-download file touches quietly
                    _byPath.Remove(path);
                }
            }
        }

        if (updates.Count > 0)
        {
            foreach (var u in updates)
                DownloadUpdated?.Invoke(this, u);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        return false;
    }

    public IReadOnlyList<DownloadItem> GetActiveDownloads()
    {
        lock (_sync)
        {
            return _byPath.Values
                .Where(t => t.Item.IsConfirmedDownload && t.Item.IsActive)
                .Select(t => t.Item)
                .OrderByDescending(d => d.LastUpdatedUtc)
                .ToList();
        }
    }

    public IReadOnlyList<DownloadItem> GetRecentDownloads(int maxCount = 20)
    {
        lock (_sync)
        {
            return _completedRecent
                .OrderByDescending(d => d.CompletedUtc ?? d.LastUpdatedUtc)
                .Take(Math.Max(1, maxCount))
                .ToList();
        }
    }

    public void ClearHistory()
    {
        lock (_sync)
        {
            _completedRecent.Clear();
        }
        DownloadsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ArchiveFinishedLocked(DownloadItem item)
    {
        _completedRecent.RemoveAll(d => string.Equals(d.DownloadId, item.DownloadId, StringComparison.OrdinalIgnoreCase));
        _completedRecent.Insert(0, item);
        if (_completedRecent.Count > 40)
            _completedRecent.RemoveRange(40, _completedRecent.Count - 40);
    }

    private static TimeSpan? ComputeEta(long downloaded, long? total, double? speedBps, DownloadStatus status)
    {
        if (status != DownloadStatus.Downloading || !total.HasValue || total.Value <= downloaded)
            return null;

        if (!speedBps.HasValue || speedBps.Value < 512)
            return null;

        double seconds = (total.Value - downloaded) / speedBps.Value;
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0 || seconds > 86400)
            return null;

        return TimeSpan.FromSeconds(seconds);
    }

    private static string StripPartialExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(ext) && PartialExtensions.Contains(ext))
            return Path.GetFileNameWithoutExtension(fileName);
        return fileName;
    }

    private static string InferSourceApp(string ext, Func<string> browserDetector)
    {
        if (ext.Equals(".part", StringComparison.OrdinalIgnoreCase))
            return "Firefox";
        if (ext.Equals(".opdownload", StringComparison.OrdinalIgnoreCase))
            return "Opera";
        if (ext.Equals(".!qb", StringComparison.OrdinalIgnoreCase))
            return "qBittorrent";

        var detected = browserDetector();
        return string.IsNullOrWhiteSpace(detected) ? "Browser" : detected;
    }

    private static string DetectRunningBrowserName()
    {
        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
                    if (proc.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return "Edge";
                    if (proc.ProcessName.Equals("brave", StringComparison.OrdinalIgnoreCase)) return "Brave";
                    if (proc.ProcessName.Equals("firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
        }
        return "Browser";
    }

    private static string ReadZoneHostDomainSafe(string fullPath)
    {
        try
        {
            // Read Windows NTFS Zone.Identifier stream cleanly, keeping ONLY host domain (never query/path tokens)
            var adsPath = $"{fullPath}:Zone.Identifier";
            if (!File.Exists(adsPath))
                return string.Empty;

            foreach (var line in File.ReadLines(adsPath))
            {
                if (line.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase))
                {
                    var rawUrl = line["HostUrl=".Length..].Trim();
                    return SanitizeDomain(rawUrl);
                }
            }
        }
        catch
        {
        }
        return string.Empty;
    }

    private static string SanitizeDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        if (Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.Host;

        return string.Empty;
    }

    private static long? TryReadFileLength(string path)
    {
        try
        {
            if (File.Exists(path))
                return new FileInfo(path).Length;
        }
        catch
        {
        }
        return null;
    }

    private void OnWatcherChanged(object sender, FileSystemEventArgs e)
        => HandleFileActivity(e.FullPath, e.Name ?? Path.GetFileName(e.FullPath));

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
        => HandleFileRenamed(e.OldFullPath, e.FullPath, e.Name ?? Path.GetFileName(e.FullPath));

    private void OnWatcherDeleted(object sender, FileSystemEventArgs e)
        => HandleFileDeleted(e.FullPath);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopMonitoring();
    }
}
