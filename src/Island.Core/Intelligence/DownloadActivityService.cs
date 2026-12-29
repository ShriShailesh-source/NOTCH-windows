using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Island.Core.Services;

namespace Island.Core.Intelligence;

/// <summary>
/// Dedicated download intelligence service aggregating:
/// 1) Multi-directory FileSystemWatcher tracking partial (.crdownload/.part/.opdownload/...) & direct downloads
/// 2) Win32 Restart Manager open-handle PID attribution (Chrome/Edge/Brave/Firefox/curl/PowerShell/winget)
/// 3) Optional browser extension WebExtension events (/api/v1/downloads) merged without duplicates
/// 4) Official Windows BITS (IBackgroundCopyManager COM) job transfers
/// 5) NTFS Zone.Identifier safe hostname extraction, real EMA byte speed, and honest ETA/confidence.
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
        public bool IsExplicitExternalFeed { get; set; }
        public bool HasConfirmedOwner { get; set; }
        public bool IsOpaqueTempName { get; set; }
        public string? CompanionTempPath { get; set; }
    }

    private static readonly HashSet<string> PartialExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".tmp", ".partial", ".opdownload", ".download", ".!qb", ".aria2", ".fdmdownload", ".idm"
    };

    private static readonly HashSet<string> IgnoredHiddenPrefixes = new(StringComparer.Ordinal)
    {
        ".", "~$"
    };

    private static readonly HashSet<string> EditableDocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".txt", ".md", ".rtf", ".log", ".one", ".psd"
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, DownloadTrackerState> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DownloadStatus> _knownBitsStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DownloadItem> _completedRecent = new();
    // Final path -> size of files already reported as completed, so later touches of the same file are not a new download
    private readonly Dictionary<string, long> _finishedFileSizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly List<string> _watchedDirectories = new();

    private readonly Func<string> _browserDetector;
    private readonly Func<string, string> _zoneDomainReader;
    private readonly Func<string, string> _fileOwnerDetector;
    private readonly Func<IReadOnlyList<BitsDownloadSnapshot>> _bitsProvider;
    private readonly Func<IReadOnlyList<string>> _directoryDiscoverer;

    private string _primaryWatchedDirectory = string.Empty;
    private bool _enabled = true;
    private bool _disposed;

    public event EventHandler<DownloadItem>? DownloadUpdated;
    public event EventHandler? DownloadsChanged;

    public DownloadActivityService(
        Func<string>? customBrowserDetector = null,
        Func<string, string>? customZoneDomainReader = null,
        Func<string, string>? customFileOwnerDetector = null,
        Func<IReadOnlyList<BitsDownloadSnapshot>>? customBitsProvider = null,
        Func<IReadOnlyList<string>>? customDirectoryDiscoverer = null)
    {
        _browserDetector = customBrowserDetector ?? DetectRunningBrowserName;
        _zoneDomainReader = customZoneDomainReader ?? ReadZoneHostDomainSafe;
        _fileOwnerDetector = customFileOwnerDetector ?? WindowsNativeDownloadHelper.TryIdentifyOwningApplication;
        _bitsProvider = customBitsProvider ?? WindowsNativeDownloadHelper.QueryCurrentUserBitsDownloads;
        _directoryDiscoverer = customDirectoryDiscoverer ?? DiscoverBrowserDownloadDirectories;
    }

    public bool IsEnabled
    {
        get { lock (_sync) return _enabled; }
        set { lock (_sync) _enabled = value; }
    }

    public IReadOnlyList<string> WatchedDirectories
    {
        get { lock (_sync) return _watchedDirectories.ToList(); }
    }

    public void StartMonitoring(string? downloadsDirectory = null)
    {
        StopMonitoring();

        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(downloadsDirectory))
        {
            if (Directory.Exists(downloadsDirectory))
                dirs.Add(downloadsDirectory);
        }
        else
        {
            var defaultDownloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(defaultDownloads))
                dirs.Add(defaultDownloads);

            foreach (var extra in _directoryDiscoverer())
            {
                if (!string.IsNullOrWhiteSpace(extra) &&
                    Directory.Exists(extra) &&
                    !dirs.Contains(extra, StringComparer.OrdinalIgnoreCase))
                {
                    dirs.Add(extra);
                }
            }
        }

        if (dirs.Count == 0)
            return;

        _primaryWatchedDirectory = dirs[0];
        lock (_sync)
        {
            _watchedDirectories.Clear();
            _watchedDirectories.AddRange(dirs);
        }

        foreach (var folder in dirs)
        {
            ScanExistingPartialDownloads(folder);
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    InternalBufferSize = 32768,
                    EnableRaisingEvents = true
                };
                watcher.Created += OnWatcherChanged;
                watcher.Changed += OnWatcherChanged;
                watcher.Renamed += OnWatcherRenamed;
                watcher.Deleted += OnWatcherDeleted;
                _watchers.Add(watcher);
            }
            catch
            {
                // Directory access may be restricted; degrade gracefully without errors
            }
        }
    }

    public void StopMonitoring()
    {
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Created -= OnWatcherChanged;
                watcher.Changed -= OnWatcherChanged;
                watcher.Renamed -= OnWatcherRenamed;
                watcher.Deleted -= OnWatcherDeleted;
                watcher.Dispose();
            }
            catch
            {
            }
        }
        _watchers.Clear();
        lock (_sync)
        {
            _watchedDirectories.Clear();
        }
    }

    public void ScanExistingPartialDownloads(string? folder = null, DateTimeOffset? nowUtc = null)
    {
        var dirs = !string.IsNullOrWhiteSpace(folder)
            ? new[] { folder }
            : (_watchedDirectories.Count > 0
                ? _watchedDirectories.ToArray()
                : (!string.IsNullOrWhiteSpace(_primaryWatchedDirectory) ? new[] { _primaryWatchedDirectory } : Array.Empty<string>()));

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                continue;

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
    }

    /// <summary>
    /// Samples Windows BITS background transfer jobs owned by the current user (zero elevation needed).
    /// Reports new active/paused jobs and tracks transitions to Completed/Cancelled/Failed.
    /// </summary>
    public bool SyncBitsDownloads(DateTimeOffset? nowUtc = null)
    {
        lock (_sync)
        {
            if (!_enabled)
                return false;
        }

        IReadOnlyList<BitsDownloadSnapshot> jobs;
        try
        {
            jobs = _bitsProvider();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"BITS download query failed: {ex.Message}");
            return false;
        }

        if (jobs.Count == 0)
            return false;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        bool anyUpdated = false;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var job in jobs)
        {
            seenIds.Add(job.JobId);
            bool alreadyTracked;
            DownloadStatus prevStatus;
            lock (_sync)
            {
                alreadyTracked = _knownBitsStates.TryGetValue(job.JobId, out prevStatus);
            }

            if (!alreadyTracked && job.Status is DownloadStatus.Completed or DownloadStatus.Cancelled)
                continue;

            lock (_sync)
            {
                _knownBitsStates[job.JobId] = job.Status;
            }

            string key = string.IsNullOrWhiteSpace(job.TargetPath) ? $"bits:{job.JobId}" : job.TargetPath;
            var emitted = ReportApplicationDownload(
                keyOrPath: key,
                fileName: job.FileName,
                sourceApplication: "Windows BITS",
                bytesDownloaded: job.BytesTransferred,
                totalBytes: job.TotalBytes,
                status: job.Status,
                safeDomain: job.SafeDomain,
                errorReason: job.ErrorReason,
                destinationPath: job.TargetPath,
                nowUtc: now);

            if (emitted is not null && (!alreadyTracked || prevStatus != job.Status || job.Status == DownloadStatus.Downloading))
                anyUpdated = true;
        }

        return anyUpdated;
    }

    /// <summary>
    /// Explicit application/browser/agent download feed where source, total size, or domain are known reliably.
    /// Correlates automatically with any FileSystemWatcher partial/final tracker for the same destination path
    /// so browser WebExtension API events enrich disk downloads rather than creating duplicate entries.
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
        DateTimeOffset? nowUtc = null,
        string? destinationPath = null)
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
        string resolvedDestPath = !string.IsNullOrWhiteSpace(destinationPath) ? destinationPath : keyOrPath;
        string destLabel = Path.GetDirectoryName(resolvedDestPath) is { Length: > 0 } dir && Path.IsPathRooted(resolvedDestPath)
            ? Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : "Downloads";
        if (string.IsNullOrWhiteSpace(destLabel)) destLabel = "Downloads";

        DownloadItem result;
        bool shouldEmit = false;
        bool logTransition = false;

        lock (_sync)
        {
            string lookupKey = ResolveCorrelatedTrackerKeyLocked(keyOrPath, destinationPath, fileName, sourceApplication) ?? keyOrPath;

            if (_byPath.TryGetValue(lookupKey, out var existing))
            {
                var dt = Math.Max(0.1, (now - existing.LastSampleUtc).TotalSeconds);
                long? effectiveTotal = totalBytes is > 0 ? totalBytes : existing.Item.TotalBytes;
                bool isBitsFeed = string.Equals(sourceApplication, "Windows BITS", StringComparison.OrdinalIgnoreCase);
                bool resettingBaseline = !existing.IsExplicitExternalFeed || (!existing.Item.TotalBytes.HasValue && totalBytes is > 0);
                long effectiveBytes = (resettingBaseline || isBitsFeed)
                    ? bytesDownloaded
                    : (existing.IsExplicitExternalFeed && effectiveTotal.HasValue
                        ? (status == DownloadStatus.Downloading ? Math.Max(bytesDownloaded, existing.Item.BytesDownloaded) : bytesDownloaded)
                        : Math.Max(bytesDownloaded, status == DownloadStatus.Downloading ? existing.Item.BytesDownloaded : bytesDownloaded));
                if (!isBitsFeed && !effectiveTotal.HasValue && lookupKey != keyOrPath && status == DownloadStatus.Downloading && File.Exists(lookupKey))
                    effectiveBytes = Math.Max(effectiveBytes, TryReadFileLength(lookupKey) ?? 0);

                long delta = resettingBaseline ? 0 : Math.Max(0, effectiveBytes - existing.LastSampleBytes);
                double? speed = status == DownloadStatus.Paused || resettingBaseline ? null : existing.Item.SpeedBytesPerSecond;
                if (delta > 0 && status == DownloadStatus.Downloading)
                {
                    double instant = delta / dt;
                    speed = speed.HasValue ? (0.35 * instant + 0.65 * speed.Value) : instant;
                    existing.LastGrowthUtc = now;
                }
                else if (status == DownloadStatus.Downloading && (existing.Item.Status == DownloadStatus.Paused || resettingBaseline))
                {
                    // Resumed from Pause or transitioned from disk preallocation -> reset baseline cleanly
                    existing.LastGrowthUtc = now;
                    existing.LastSampleUtc = now;
                    existing.LastSampleBytes = effectiveBytes;
                }

                TimeSpan? eta = ComputeEta(effectiveBytes, effectiveTotal, speed, status);

                var updated = existing.Item with
                {
                    DownloadId = existing.IsExplicitExternalFeed ? existing.Item.DownloadId : $"dl:{keyOrPath}",
                    FileName = string.IsNullOrWhiteSpace(fileName) ? existing.Item.FileName : fileName,
                    DestinationPath = !string.IsNullOrWhiteSpace(destinationPath) ? destinationPath : existing.Item.DestinationPath,
                    SourceApplication = string.IsNullOrWhiteSpace(sourceApplication) ? existing.Item.SourceApplication : sourceApplication,
                    SafeDomain = string.IsNullOrWhiteSpace(cleanDomain) ? existing.Item.SafeDomain : cleanDomain,
                    BytesDownloaded = effectiveBytes,
                    TotalBytes = effectiveTotal,
                    SpeedBytesPerSecond = status == DownloadStatus.Downloading ? speed : null,
                    EstimatedRemaining = eta,
                    Status = status,
                    ErrorReason = errorReason ?? string.Empty,
                    IsConfirmedDownload = true,
                    LastUpdatedUtc = now,
                    CompletedUtc = status is DownloadStatus.Downloading or DownloadStatus.Paused ? null : now
                };

                // Skip redundant duplicate update within 120ms if bytes/status/total unchanged
                if (updated.BytesDownloaded == existing.Item.BytesDownloaded &&
                    updated.Status == existing.Item.Status &&
                    updated.TotalBytes == existing.Item.TotalBytes &&
                    string.Equals(updated.FileName, existing.Item.FileName, StringComparison.Ordinal) &&
                    (now - existing.Item.LastUpdatedUtc).TotalMilliseconds < 120)
                {
                    return existing.Item;
                }

                logTransition = updated.Status != existing.Item.Status || !string.Equals(updated.FileName, existing.Item.FileName, StringComparison.Ordinal);

                existing.Item = updated;
                existing.IsExplicitExternalFeed = true;
                existing.IsOpaqueTempName = false;
                existing.LastSampleBytes = effectiveBytes;
                existing.LastSampleUtc = now;
                if (status == DownloadStatus.Paused)
                    existing.LastGrowthUtc = now;

                // Re-key temp watcher entry cleanly under stable external ID so subsequent extension/temp ticks stay 1:1
                if (!string.Equals(lookupKey, keyOrPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(existing.CompanionTempPath) && Path.IsPathRooted(lookupKey))
                        existing.CompanionTempPath = lookupKey;
                    _byPath.Remove(lookupKey);
                    _byPath[keyOrPath] = existing;
                    lookupKey = keyOrPath;
                }

                // Purge any extra unattached BIT*.tmp placeholders in the same directory owned by Windows BITS
                if (string.Equals(sourceApplication, "Windows BITS", StringComparison.OrdinalIgnoreCase))
                {
                    string? targetDir = Path.GetDirectoryName(resolvedDestPath);
                    foreach (var extraKey in _byPath.Where(kv =>
                        !string.Equals(kv.Key, lookupKey, StringComparison.OrdinalIgnoreCase) &&
                        !kv.Value.IsExplicitExternalFeed &&
                        kv.Value.IsOpaqueTempName &&
                        string.Equals(kv.Value.Item.SourceApplication, "Windows BITS", StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrWhiteSpace(targetDir) ||
                         string.Equals(Path.GetDirectoryName(kv.Value.Item.DestinationPath), targetDir, StringComparison.OrdinalIgnoreCase)))
                        .Select(kv => kv.Key)
                        .ToList())
                    {
                        _byPath.Remove(extraKey);
                    }
                }

                result = updated;
                shouldEmit = true;

                if (!updated.IsActive)
                {
                    _byPath.Remove(lookupKey);
                    ArchiveFinishedLocked(updated);
                }
            }
            else
            {
                var item = new DownloadItem
                {
                    DownloadId = $"dl:{keyOrPath}",
                    FileName = fileName,
                    DestinationPath = resolvedDestPath,
                    DestinationLabel = destLabel,
                    SourceApplication = string.IsNullOrWhiteSpace(sourceApplication) ? "App" : sourceApplication,
                    SafeDomain = cleanDomain,
                    BytesDownloaded = bytesDownloaded,
                    TotalBytes = totalBytes is > 0 ? totalBytes : null,
                    Status = status,
                    ErrorReason = errorReason ?? string.Empty,
                    IsConfirmedDownload = true,
                    StartedUtc = now,
                    LastUpdatedUtc = now,
                    CompletedUtc = status is DownloadStatus.Downloading or DownloadStatus.Paused ? null : now
                };

                if (item.IsActive)
                {
                    _byPath[keyOrPath] = new DownloadTrackerState
                    {
                        Item = item,
                        LastSampleBytes = bytesDownloaded,
                        LastSampleUtc = now,
                        LastGrowthUtc = now,
                        GrowthSamples = 2,
                        IsExplicitExternalFeed = true
                    };
                }
                else
                {
                    ArchiveFinishedLocked(item);
                }

                result = item;
                shouldEmit = true;
                logTransition = true;
            }
        }

        if (shouldEmit)
        {
            if (logTransition)
            {
                AppLogger.Info($"Download[{result.SourceApplication}]: status={result.Status} file='{result.FileName}' bytes={result.BytesDownloaded}/{result.TotalBytes?.ToString() ?? "?"} pct={(result.ProgressPercent.HasValue ? $"{result.ProgressPercent.Value:F1}%" : "unknown")}");
            }
            DownloadUpdated?.Invoke(this, result);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
        }
        return result;
    }

    public DownloadItem? IngestBrowserDownloadPayload(string payloadJson, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("events", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                DownloadItem? last = null;
                foreach (var el in arr.EnumerateArray())
                    last = IngestBrowserDownloadElement(el, nowUtc) ?? last;
                return last;
            }
            if (root.ValueKind == JsonValueKind.Array)
            {
                DownloadItem? last = null;
                foreach (var el in root.EnumerateArray())
                    last = IngestBrowserDownloadElement(el, nowUtc) ?? last;
                return last;
            }
            return IngestBrowserDownloadElement(root, nowUtc);
        }
        catch
        {
            return null;
        }
    }

    private DownloadItem? IngestBrowserDownloadElement(JsonElement root, DateTimeOffset? nowUtc)
    {
        string rawId = AgentJsonHelper.GetString(root, "downloadId", "id");
        string fullPath = AgentJsonHelper.GetString(root, "filename", "fullPath", "destinationPath");
        string fileName = AgentJsonHelper.GetString(root, "fileName", "displayName");
        if (string.IsNullOrWhiteSpace(fileName) && !string.IsNullOrWhiteSpace(fullPath))
            fileName = Path.GetFileName(fullPath);

        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        string browser = AgentJsonHelper.GetString(root, "browser", "sourceApplication");
        if (string.IsNullOrWhiteSpace(browser)) browser = "Browser";

        long bytesReceived = AgentJsonHelper.GetLong(root, "bytesReceived", "bytesDownloaded") ?? 0;
        long? totalBytes = AgentJsonHelper.GetLong(root, "totalBytes");
        if (totalBytes is <= 0) totalBytes = null;

        string stateRaw = AgentJsonHelper.GetString(root, "state", "status").ToLowerInvariant();
        bool paused = AgentJsonHelper.GetBool(root, "paused");
        string error = AgentJsonHelper.GetString(root, "error", "errorReason");
        string safeDomain = AgentJsonHelper.GetString(root, "safeDomain", "domain", "host");

        var status = stateRaw switch
        {
            "complete" or "completed" => DownloadStatus.Completed,
            "cancelled" or "canceled" or "erased" => DownloadStatus.Cancelled,
            "paused" => DownloadStatus.Paused,
            "interrupted" => error.Contains("CANCEL", StringComparison.OrdinalIgnoreCase)
                ? DownloadStatus.Cancelled
                : (!string.IsNullOrWhiteSpace(error) ? DownloadStatus.Failed : DownloadStatus.Interrupted),
            "failed" or "error" => DownloadStatus.Failed,
            _ => paused ? DownloadStatus.Paused : DownloadStatus.Downloading
        };

        string stableKey = !string.IsNullOrWhiteSpace(rawId)
            ? $"ext:{browser.ToLowerInvariant()}:{rawId}"
            : (!string.IsNullOrWhiteSpace(fullPath) ? fullPath : $"ext:{browser.ToLowerInvariant()}:{fileName}");

        return ReportApplicationDownload(
            keyOrPath: stableKey,
            fileName: fileName,
            sourceApplication: browser,
            bytesDownloaded: bytesReceived,
            totalBytes: totalBytes,
            status: status,
            safeDomain: safeDomain,
            errorReason: error,
            nowUtc: nowUtc,
            destinationPath: !string.IsNullOrWhiteSpace(fullPath) ? fullPath : null);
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

        // Browsers and virus scanners touch a file again after its final rename
        lock (_sync)
        {
            if (!isPartial && !_byPath.ContainsKey(fullPath) &&
                _finishedFileSizes.TryGetValue(fullPath, out long finishedSize) && finishedSize == bytes)
            {
                return null;
            }
        }

        string rawStrippedName = isPartial ? StripPartialExtension(fileName) : fileName;
        bool isOpaqueTemp = isPartial && IsOpaqueTempDownloadName(rawStrippedName);
        bool isBitsTemp = isPartial && Regex.IsMatch(rawStrippedName, @"^BIT[0-9A-F]{3,5}$", RegexOptions.IgnoreCase);
        string displayFileName = FormatFriendlyDownloadName(rawStrippedName);
        string domain = _zoneDomainReader(fullPath);

        string sourceApp = !string.IsNullOrWhiteSpace(knownSourceApp) ? knownSourceApp : string.Empty;
        if (string.IsNullOrWhiteSpace(sourceApp) && File.Exists(fullPath))
            sourceApp = _fileOwnerDetector(fullPath);
        if (string.IsNullOrWhiteSpace(sourceApp) && isBitsTemp)
            sourceApp = "Windows BITS";
        bool hasDirectDownloaderOwner = !string.IsNullOrWhiteSpace(sourceApp);
        if (string.IsNullOrWhiteSpace(sourceApp))
            sourceApp = isOpaqueTemp ? "Browser" : InferSourceApp(ext, _browserDetector);

        // A document being saved in Downloads is not a download unless something says it came from the web.
        if (!isPartial && !hasDirectDownloaderOwner && string.IsNullOrEmpty(domain) && EditableDocumentExtensions.Contains(ext))
        {
            lock (_sync)
            {
                if (!_byPath.ContainsKey(fullPath))
                    return null;
            }
        }

        DownloadItem? emitted = null;

        lock (_sync)
        {
            if (_byPath.TryGetValue(fullPath, out var tracker))
            {
                long monotonicBytes = Math.Max(bytes, tracker.Item.BytesDownloaded);
                if (monotonicBytes == tracker.Item.BytesDownloaded &&
                    string.Equals(displayFileName, tracker.Item.FileName, StringComparison.Ordinal) &&
                    (now - tracker.Item.LastUpdatedUtc).TotalMilliseconds < 200)
                {
                    return tracker.Item;
                }

                bool grew = monotonicBytes > tracker.LastSampleBytes;
                if (grew)
                {
                    tracker.GrowthSamples++;
                    tracker.LastGrowthUtc = now;
                }

                double dt = Math.Max(0.2, (now - tracker.LastSampleUtc).TotalSeconds);
                double? speed = tracker.Item.SpeedBytesPerSecond;
                if (grew)
                {
                    double instant = (monotonicBytes - tracker.LastSampleBytes) / dt;
                    speed = speed.HasValue ? (0.35 * instant + 0.65 * speed.Value) : instant;
                }

                bool confirmed = tracker.Item.IsConfirmedDownload || (isPartial && !ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)) || hasDirectDownloaderOwner || tracker.GrowthSamples >= 2;
                TimeSpan? eta = ComputeEta(monotonicBytes, tracker.Item.TotalBytes, speed, DownloadStatus.Downloading);

                // Keep better real name if incoming is still an opaque temp placeholder
                string resolvedName = !isOpaqueTemp
                    ? displayFileName
                    : tracker.Item.FileName;

                if (hasDirectDownloaderOwner)
                    tracker.HasConfirmedOwner = true;

                // Always allow a real RestartManager PID lock to upgrade an earlier browser-process guess
                string resolvedSource = hasDirectDownloaderOwner && (!tracker.HasConfirmedOwner || tracker.Item.SourceApplication is "Downloads" or "Browser" or "")
                    ? sourceApp
                    : (hasDirectDownloaderOwner && !string.Equals(tracker.Item.SourceApplication, sourceApp, StringComparison.Ordinal) && tracker.Item.SourceApplication is "Chrome" or "Edge" or "Brave" or "Firefox"
                        ? sourceApp
                        : (!isOpaqueTemp && tracker.Item.SourceApplication == "Browser" ? InferSourceApp(ext, _browserDetector) : tracker.Item.SourceApplication));

                var updated = tracker.Item with
                {
                    FileName = resolvedName,
                    BytesDownloaded = Math.Max(monotonicBytes, tracker.IsExplicitExternalFeed ? tracker.Item.BytesDownloaded : monotonicBytes),
                    SpeedBytesPerSecond = speed,
                    EstimatedRemaining = eta,
                    SafeDomain = string.IsNullOrEmpty(domain) ? tracker.Item.SafeDomain : domain,
                    SourceApplication = resolvedSource,
                    Status = grew ? DownloadStatus.Downloading : tracker.Item.Status,
                    IsConfirmedDownload = confirmed,
                    LastUpdatedUtc = now
                };

                tracker.Item = updated;
                tracker.IsOpaqueTempName = isOpaqueTemp && tracker.IsOpaqueTempName;
                tracker.LastSampleBytes = updated.BytesDownloaded;
                tracker.LastSampleUtc = now;
                if (confirmed)
                    emitted = updated;
            }
            else
            {
                if (isPartial)
                {
                    string strippedTargetPath = Path.Combine(Path.GetDirectoryName(fullPath) ?? string.Empty, rawStrippedName);
                    string? correlatedKey = FindExplicitTrackerByDestinationLocked(strippedTargetPath);
                    if (correlatedKey is not null && _byPath.TryGetValue(correlatedKey, out var existingExplicit))
                    {
                        existingExplicit.CompanionTempPath = fullPath;
                        var updatedExplicit = existingExplicit.Item with
                        {
                            BytesDownloaded = existingExplicit.Item.TotalBytes.HasValue
                                ? existingExplicit.Item.BytesDownloaded
                                : Math.Max(bytes, existingExplicit.Item.BytesDownloaded),
                            SafeDomain = string.IsNullOrEmpty(domain) ? existingExplicit.Item.SafeDomain : domain,
                            LastUpdatedUtc = now
                        };
                        existingExplicit.Item = updatedExplicit;
                        emitted = updatedExplicit;
                        goto DoneLock;
                    }

                    // Bidirectional dedup: if explicit extension/BITS tracker is already tracking this folder (e.g., before GUID.tmp / BIT*.tmp appeared), link it without spawning a second card!
                    if (isOpaqueTemp)
                    {
                        string? dir = Path.GetDirectoryName(fullPath);
                        var linkedExplicit = _byPath.Values.FirstOrDefault(v =>
                            v.IsExplicitExternalFeed &&
                            v.Item.IsActive &&
                            (string.IsNullOrWhiteSpace(v.Item.DestinationPath) ||
                             !Path.IsPathRooted(v.Item.DestinationPath) ||
                             string.Equals(Path.GetDirectoryName(v.Item.DestinationPath), dir, StringComparison.OrdinalIgnoreCase)) &&
                            (isBitsTemp && string.Equals(v.Item.SourceApplication, "Windows BITS", StringComparison.OrdinalIgnoreCase) ||
                             ((string.IsNullOrEmpty(v.CompanionTempPath) ||
                               string.Equals(v.CompanionTempPath, fullPath, StringComparison.OrdinalIgnoreCase) ||
                               !File.Exists(v.CompanionTempPath)) &&
                              (!hasDirectDownloaderOwner ||
                               string.Equals(v.Item.SourceApplication, sourceApp, StringComparison.OrdinalIgnoreCase)))));

                        if (linkedExplicit is not null)
                        {
                            if (string.IsNullOrEmpty(linkedExplicit.CompanionTempPath))
                                linkedExplicit.CompanionTempPath = fullPath;
                            var updatedLinked = linkedExplicit.Item with
                            {
                                SafeDomain = string.IsNullOrEmpty(domain) ? linkedExplicit.Item.SafeDomain : domain,
                                LastUpdatedUtc = now
                            };
                            linkedExplicit.Item = updatedLinked;
                            emitted = updatedLinked;
                            goto DoneLock;
                        }
                    }
                }

                // Confirm immediately for partial extensions or live downloader PID handles
                // .tmp files are used by all kinds of programs, so wait to see one grow.
                bool instantConfirm = (isPartial && !ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)) || hasDirectDownloaderOwner;
                var initial = new DownloadItem
                {
                    DownloadId = $"dl:{fullPath}",
                    FileName = displayFileName,
                    DestinationPath = fullPath,
                    DestinationLabel = Path.GetDirectoryName(fullPath) is { Length: > 0 } d ? Path.GetFileName(d) : "Downloads",
                    SourceApplication = sourceApp,
                    SafeDomain = domain,
                    BytesDownloaded = bytes,
                    TotalBytes = null,
                    Status = DownloadStatus.Downloading,
                    IsConfirmedDownload = instantConfirm,
                    StartedUtc = now,
                    LastUpdatedUtc = now
                };

                _byPath[fullPath] = new DownloadTrackerState
                {
                    Item = initial,
                    LastSampleBytes = bytes,
                    LastSampleUtc = now,
                    LastGrowthUtc = now,
                    GrowthSamples = instantConfirm ? 2 : 1,
                    HasConfirmedOwner = hasDirectDownloaderOwner,
                    IsOpaqueTempName = isOpaqueTemp
                };

                if (instantConfirm)
                    emitted = initial;
            }
        DoneLock:;
        }

        if (emitted is not null)
        {
            DownloadUpdated?.Invoke(this, emitted);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
            if (isBitsTemp)
                _ = Task.Run(() => { try { SyncBitsDownloads(); } catch { } });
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
            lock (_sync)
            {
                if (_byPath.Remove(oldPath, out var t))
                    _byPath[newPath] = t;
            }
            return HandleFileActivity(newPath, newFileName, observedBytes, isPartialOverride: true, nowUtc: now);
        }

        long bytes = observedBytes ?? TryReadFileLength(newPath) ?? 0;
        string domain = _zoneDomainReader(newPath);
        string owner = File.Exists(newPath) ? _fileOwnerDetector(newPath) : string.Empty;
        DownloadItem completed;

        lock (_sync)
        {
            string? companionMatchKey = _byPath
                .FirstOrDefault(kv => string.Equals(kv.Value.CompanionTempPath, oldPath, StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(kv.Value.Item.DestinationPath, newPath, StringComparison.OrdinalIgnoreCase))
                .Key;

            if (_byPath.Remove(oldPath, out var prev) ||
                (!string.IsNullOrEmpty(companionMatchKey) && _byPath.Remove(companionMatchKey, out prev)))
            {
                long finalBytes = Math.Max(bytes, prev.Item.BytesDownloaded);
                completed = prev.Item with
                {
                    DownloadId = prev.IsExplicitExternalFeed ? prev.Item.DownloadId : $"dl:{newPath}",
                    FileName = newFileName,
                    DestinationPath = newPath,
                    SafeDomain = string.IsNullOrEmpty(domain) ? prev.Item.SafeDomain : domain,
                    SourceApplication = !string.IsNullOrEmpty(owner) ? owner : prev.Item.SourceApplication,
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
                    DestinationLabel = Path.GetDirectoryName(newPath) is { Length: > 0 } d ? Path.GetFileName(d) : "Downloads",
                    SourceApplication = !string.IsNullOrEmpty(owner) ? owner : _browserDetector(),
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

            // Firefox creates an empty file under the final name while the .part file grows
            if (_byPath.TryGetValue(newPath, out var placeholder) && !placeholder.IsExplicitExternalFeed)
                _byPath.Remove(newPath);

            ArchiveFinishedLocked(completed);
        }

        AppLogger.Info($"Download[{completed.SourceApplication}]: status={completed.Status} file='{completed.FileName}' bytes={completed.BytesDownloaded}/{completed.TotalBytes?.ToString() ?? "?"}");
        DownloadUpdated?.Invoke(this, completed);
        DownloadsChanged?.Invoke(this, EventArgs.Empty);
        return completed;
    }

    public DownloadItem? HandleFileDeleted(string fullPath, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var fileName = Path.GetFileName(fullPath);
        var ext = Path.GetExtension(fileName);

        // Firefox / curl / aria2 replace-on-complete race: .part is deleted right after the final file is populated
        if (PartialExtensions.Contains(ext))
        {
            string strippedName = StripPartialExtension(fileName);
            string strippedPath = Path.Combine(Path.GetDirectoryName(fullPath) ?? string.Empty, strippedName);
            long? finalLen = TryReadFileLength(strippedPath);
            if (finalLen is > 0)
            {
                return HandleFileRenamed(fullPath, strippedPath, strippedName, finalLen, now);
            }
        }

        DownloadItem? cancelled = null;
        lock (_sync)
        {
            _finishedFileSizes.Remove(fullPath);
            if (_byPath.Remove(fullPath, out var tracker) && tracker.Item.IsConfirmedDownload)
            {
                if (tracker.IsExplicitExternalFeed)
                {
                    // Explicit browser extension feed owns cancellation/completion transitions cleanly
                    _byPath[fullPath] = tracker;
                    return null;
                }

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

    private static readonly TimeSpan ExternalFeedSilenceTimeout = TimeSpan.FromMinutes(2);

    // How long a file under its final name must stop growing before it can count as finished
    private static readonly TimeSpan DirectFileSettleTime = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Samples active downloads on disk (even when FileSystemWatcher misses buffered OS size writes),
    /// transitions Paused <-> Downloading on disk changes, completes files written straight to their final name,
    /// and detects stalled/interrupted downloads cleanly.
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

                if (!tracker.IsExplicitExternalFeed && File.Exists(path))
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
                            Status = DownloadStatus.Downloading,
                            IsConfirmedDownload = confirmed,
                            LastUpdatedUtc = now
                        };

                        if (confirmed)
                            updates.Add(tracker.Item);
                        continue;
                    }
                }
                else if (tracker.IsExplicitExternalFeed &&
                         !string.IsNullOrWhiteSpace(tracker.Item.DestinationPath) &&
                         tracker.Item.Status == DownloadStatus.Downloading)
                {
                    // Check companion disk bytes so speed updates even if extension reports coarse ticks
                    long? diskBytes = TryReadFileLength(tracker.Item.DestinationPath);
                    if (!diskBytes.HasValue)
                    {
                        foreach (var pext in new[] { ".crdownload", ".part" })
                        {
                            diskBytes = TryReadFileLength(tracker.Item.DestinationPath + pext);
                            if (diskBytes.HasValue) break;
                        }
                    }

                    if (diskBytes.HasValue && diskBytes.Value > tracker.Item.BytesDownloaded)
                    {
                        double dt = Math.Max(0.25, (now - tracker.LastSampleUtc).TotalSeconds);
                        double instant = (diskBytes.Value - tracker.Item.BytesDownloaded) / dt;
                        double speed = tracker.Item.SpeedBytesPerSecond.HasValue
                            ? (0.35 * instant + 0.65 * tracker.Item.SpeedBytesPerSecond.Value)
                            : instant;

                        tracker.LastSampleBytes = diskBytes.Value;
                        tracker.LastSampleUtc = now;
                        tracker.LastGrowthUtc = now;
                        tracker.Item = tracker.Item with
                        {
                            BytesDownloaded = diskBytes.Value,
                            SpeedBytesPerSecond = speed,
                            EstimatedRemaining = ComputeEta(diskBytes.Value, tracker.Item.TotalBytes, speed, DownloadStatus.Downloading),
                            LastUpdatedUtc = now
                        };
                        updates.Add(tracker.Item);
                        continue;
                    }
                }

                // Paused downloads do NOT time out as Interrupted
                if (tracker.Item.Status == DownloadStatus.Paused)
                    continue;

                // No rename marks the end of a file written straight to its final name,
                // so it is finished once it stops growing and the writer has closed it.
                if (!tracker.IsExplicitExternalFeed &&
                    tracker.Item.IsConfirmedDownload &&
                    tracker.Item.BytesDownloaded > 0 &&
                    !PartialExtensions.Contains(Path.GetExtension(path)) &&
                    (now - tracker.LastGrowthUtc) >= DirectFileSettleTime &&
                    IsClosedByWriter(path))
                {
                    var completed = tracker.Item with
                    {
                        TotalBytes = tracker.Item.BytesDownloaded,
                        SpeedBytesPerSecond = null,
                        EstimatedRemaining = null,
                        Status = DownloadStatus.Completed,
                        LastUpdatedUtc = now,
                        CompletedUtc = now
                    };
                    _byPath.Remove(path);
                    ArchiveFinishedLocked(completed);
                    updates.Add(completed);
                    continue;
                }

                // External feeds report repeatedly while active (the extension polls every 500 ms),
                // so a long silence means the browser or job went away without a final event.
                bool externalFeedSilent = tracker.IsExplicitExternalFeed &&
                    (now - tracker.Item.LastUpdatedUtc) >= ExternalFeedSilenceTimeout;

                if (externalFeedSilent ||
                    (!tracker.IsExplicitExternalFeed &&
                     tracker.Item.IsConfirmedDownload &&
                     (now - tracker.LastGrowthUtc) >= timeout))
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
                    _byPath.Remove(path);
                }
            }
        }

        if (updates.Count > 0)
        {
            foreach (var u in updates)
            {
                if (!u.IsActive)
                    AppLogger.Info($"Download[{u.SourceApplication}]: status={u.Status} file='{u.FileName}' bytes={u.BytesDownloaded}/{u.TotalBytes?.ToString() ?? "?"}");
                DownloadUpdated?.Invoke(this, u);
            }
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
                .OrderByDescending(d => d.Status == DownloadStatus.Downloading)
                .ThenByDescending(d => d.LastUpdatedUtc)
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

    private string? ResolveCorrelatedTrackerKeyLocked(string keyOrPath, string? destinationPath, string fileName, string sourceApplication)
    {
        if (_byPath.ContainsKey(keyOrPath))
            return keyOrPath;

        if (!string.IsNullOrWhiteSpace(destinationPath))
        {
            if (_byPath.ContainsKey(destinationPath))
                return destinationPath;

            foreach (var suffix in PartialExtensions)
            {
                string withPartial = destinationPath + suffix;
                if (_byPath.ContainsKey(withPartial))
                    return withPartial;
            }
        }

        // Match matching target filename OR single matching opaque temp file (GUID.tmp / BITxxxx.tmp) in the same folder
        if (!string.IsNullOrWhiteSpace(destinationPath))
        {
            string? dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                foreach (var kv in _byPath)
                {
                    if (!kv.Value.IsExplicitExternalFeed &&
                        string.Equals(Path.GetDirectoryName(kv.Value.Item.DestinationPath), dir, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(kv.Value.Item.FileName, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        return kv.Key;
                    }
                }

                var opaqueCandidates = _byPath
                    .Where(kv => !kv.Value.IsExplicitExternalFeed &&
                                 kv.Value.IsOpaqueTempName &&
                                 string.Equals(Path.GetDirectoryName(kv.Value.Item.DestinationPath), dir, StringComparison.OrdinalIgnoreCase) &&
                                 (!kv.Value.HasConfirmedOwner ||
                                  string.Equals(kv.Value.Item.SourceApplication, sourceApplication, StringComparison.OrdinalIgnoreCase) ||
                                  (sourceApplication == "Windows BITS" && Path.GetFileName(kv.Key).StartsWith("BIT", StringComparison.OrdinalIgnoreCase))))
                    .Select(kv => kv.Key)
                    .ToList();

                if (opaqueCandidates.Count >= 1)
                {
                    var exactOwner = opaqueCandidates.FirstOrDefault(k =>
                        string.Equals(_byPath[k].Item.SourceApplication, sourceApplication, StringComparison.OrdinalIgnoreCase));
                    return exactOwner ?? opaqueCandidates[0];
                }
            }
        }

        return null;
    }

    private string? FindExplicitTrackerByDestinationLocked(string strippedDestinationPath)
    {
        foreach (var kv in _byPath)
        {
            if (kv.Value.IsExplicitExternalFeed &&
                string.Equals(kv.Value.Item.DestinationPath, strippedDestinationPath, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Key;
            }
        }
        return null;
    }

    private void ArchiveFinishedLocked(DownloadItem item)
    {
        _completedRecent.RemoveAll(d => string.Equals(d.DownloadId, item.DownloadId, StringComparison.OrdinalIgnoreCase));
        _completedRecent.Insert(0, item);
        if (_completedRecent.Count > 40)
            _completedRecent.RemoveRange(40, _completedRecent.Count - 40);

        if (item.Status == DownloadStatus.Completed && Path.IsPathRooted(item.DestinationPath))
        {
            if (_finishedFileSizes.Count >= 200)
                _finishedFileSizes.Clear();
            _finishedFileSizes[item.DestinationPath] = TryReadFileLength(item.DestinationPath) ?? item.BytesDownloaded;
        }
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

    private static bool IsOpaqueTempDownloadName(string strippedName)
    {
        if (string.IsNullOrWhiteSpace(strippedName)) return false;
        if (strippedName.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase)) return true;
        if (Regex.IsMatch(strippedName, @"^BIT[0-9A-F]{3,5}$", RegexOptions.IgnoreCase)) return true;
        if (Guid.TryParse(strippedName, out _)) return true;
        return false;
    }

    private static string FormatFriendlyDownloadName(string strippedName)
    {
        if (string.IsNullOrWhiteSpace(strippedName)) return "Downloading...";
        if (Regex.IsMatch(strippedName, @"^BIT[0-9A-F]{3,5}$", RegexOptions.IgnoreCase)) return "Windows Transfer";
        if (Guid.TryParse(strippedName, out _)) return "Browser Download";
        if (strippedName.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase)) return "Preparing download...";
        return strippedName;
    }

    private static string InferSourceApp(string ext, Func<string> browserDetector)
    {
        if (ext.Equals(".part", StringComparison.OrdinalIgnoreCase))
            return "Firefox";
        if (ext.Equals(".opdownload", StringComparison.OrdinalIgnoreCase))
            return "Opera";
        if (ext.Equals(".!qb", StringComparison.OrdinalIgnoreCase))
            return "qBittorrent";
        if (ext.Equals(".aria2", StringComparison.OrdinalIgnoreCase))
            return "aria2";
        if (ext.Equals(".fdmdownload", StringComparison.OrdinalIgnoreCase))
            return "FDM";
        if (ext.Equals(".idm", StringComparison.OrdinalIgnoreCase))
            return "IDM";

        var detected = browserDetector();
        return string.IsNullOrWhiteSpace(detected) ? "Browser" : detected;
    }

    private static IReadOnlyList<string> DiscoverBrowserDownloadDirectories()
    {
        var discovered = new List<string>();
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] chromiumPrefs =
            {
                Path.Combine(localAppData, @"Google\Chrome\User Data\Default\Preferences"),
                Path.Combine(localAppData, @"Microsoft\Edge\User Data\Default\Preferences"),
                Path.Combine(localAppData, @"BraveSoftware\Brave-Browser\User Data\Default\Preferences")
            };

            foreach (var prefPath in chromiumPrefs)
            {
                if (!File.Exists(prefPath)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(prefPath));
                    if (doc.RootElement.TryGetProperty("download", out var dl) &&
                        dl.TryGetProperty("default_directory", out var dirProp) &&
                        dirProp.ValueKind == JsonValueKind.String)
                    {
                        string? dir = dirProp.GetString();
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !discovered.Contains(dir, StringComparer.OrdinalIgnoreCase))
                            discovered.Add(dir);
                    }
                }
                catch { }
            }

            string ffProfilesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ffProfilesDir))
            {
                foreach (var profileDir in Directory.EnumerateDirectories(ffProfilesDir))
                {
                    string prefsJs = Path.Combine(profileDir, "prefs.js");
                    if (!File.Exists(prefsJs)) continue;
                    try
                    {
                        foreach (var line in File.ReadLines(prefsJs))
                        {
                            var m = Regex.Match(line, @"user_pref\(""browser\.download\.dir"",\s*""([^""]+)""\)");
                            if (m.Success)
                            {
                                string dir = m.Groups[1].Value.Replace(@"\\", @"\");
                                if (Directory.Exists(dir) && !discovered.Contains(dir, StringComparer.OrdinalIgnoreCase))
                                    discovered.Add(dir);
                            }
                        }
                    }
                    catch { }
                }
            }
        }
        catch
        {
        }
        return discovered;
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

        var trimmed = raw.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.Host;

        if (!trimmed.Contains('/') && !trimmed.Contains(' ') && trimmed.Contains('.'))
            return trimmed;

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

    /// <summary>True when no process has the file open for writing.</summary>
    private static bool IsClosedByWriter(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return true;
        }
        catch
        {
            return false;
        }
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
