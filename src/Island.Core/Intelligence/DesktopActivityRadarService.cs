using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace Island.Core.Intelligence;

/// <summary>
/// Detects meaningful desktop activities (builds, compilation, tests, git ops,
/// downloads, archive extractions, installs, renders, and long terminal commands)
/// from real agent events, Downloads filesystem changes, and optional coarse OS process deltas.
/// Never invents percentages or terminal text.
/// </summary>
public sealed class DesktopActivityRadarService : IDisposable
{
    private readonly object _sync = new();
    private readonly List<DesktopActivityEvent> _activities = new();
    private readonly Dictionary<string, DateTimeOffset> _recentDedup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, DesktopActivityEvent> _trackedProcessActivities = new();
    private readonly Dictionary<string, DesktopActivityEvent> _trackedExplorerOps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DesktopActivityEvent> _trackedDownloadActivities = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _downloadsWatcher;
    private DesktopRadarCategoryConfig _config = new();
    private bool _enabled = true;
    private bool _disposed;

    private static readonly HashSet<string> TemporaryDownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".tmp", ".partial", ".opdownload", ".download"
    };

    private static readonly Dictionary<string, (DesktopActivityKind Kind, string Label)> KnownToolProcesses =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["msbuild"] = (DesktopActivityKind.Build, "MSBuild compilation"),
            ["cl"] = (DesktopActivityKind.Compilation, "C/C++ compiler"),
            ["rustc"] = (DesktopActivityKind.Compilation, "Rust compiler"),
            ["cargo"] = (DesktopActivityKind.Build, "Cargo build"),
            ["gradle"] = (DesktopActivityKind.Build, "Gradle build"),
            ["mvn"] = (DesktopActivityKind.Build, "Maven build"),
            ["ffmpeg"] = (DesktopActivityKind.VideoExport, "FFmpeg export / encode"),
            ["blender"] = (DesktopActivityKind.Render, "Blender render"),
            ["handbrakecli"] = (DesktopActivityKind.VideoExport, "HandBrake encode"),
            ["7z"] = (DesktopActivityKind.ArchiveExtract, "7-Zip archive operation"),
            ["7zg"] = (DesktopActivityKind.ArchiveExtract, "7-Zip archive operation"),
            ["msiexec"] = (DesktopActivityKind.Install, "Windows Installer")
        };

    public event EventHandler<DesktopActivityEvent>? ActivityObserved;
    public event EventHandler? ActivitiesChanged;

    public bool IsEnabled
    {
        get { lock (_sync) return _enabled; }
        set { lock (_sync) _enabled = value; }
    }

    public DesktopRadarCategoryConfig Config
    {
        get { lock (_sync) return _config; }
        set { lock (_sync) _config = value ?? new DesktopRadarCategoryConfig(); }
    }

    public void StartDownloadsWatcher(string? downloadsDirectory = null)
    {
        StopDownloadsWatcher();

        var folder = string.IsNullOrWhiteSpace(downloadsDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : downloadsDirectory;

        if (!Directory.Exists(folder))
            return;

        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };
            watcher.Created += OnDownloadFileChanged;
            watcher.Changed += OnDownloadFileChanged;
            watcher.Renamed += OnDownloadFileRenamed;
            _downloadsWatcher = watcher;
        }
        catch
        {
            // Downloads folder access may be restricted in sandboxed contexts; fail gracefully.
        }
    }

    public void StopDownloadsWatcher()
    {
        if (_downloadsWatcher == null)
            return;

        try
        {
            _downloadsWatcher.EnableRaisingEvents = false;
            _downloadsWatcher.Created -= OnDownloadFileChanged;
            _downloadsWatcher.Changed -= OnDownloadFileChanged;
            _downloadsWatcher.Renamed -= OnDownloadFileRenamed;
            _downloadsWatcher.Dispose();
        }
        catch
        {
            // Ignore disposal race
        }
        finally
        {
            _downloadsWatcher = null;
        }
    }

    public DesktopActivityEvent? IngestAgentEvent(AgentEvent evt)
    {
        if (evt == null)
            return null;

        lock (_sync)
        {
            if (!_enabled)
                return null;
        }

        var mapped = ClassifyCommandOrAgentEvent(
            evt.CommandLine,
            evt.ToolName,
            evt.TaskSummary,
            evt.State,
            evt.EventType,
            evt.ProjectName,
            evt.WorkingDirectory,
            evt.FilePath,
            evt.AgentDisplayName,
            evt.SessionId,
            evt.TimestampUtc,
            evt.ErrorMessage,
            evt.TestOutcome);

        if (mapped == null)
            return null;

        return RecordOrUpdateActivity(mapped);
    }

    public DesktopActivityEvent? RecordExplicitActivity(DesktopActivityEvent activity)
    {
        if (activity == null)
            return null;

        lock (_sync)
        {
            if (!_enabled || !_config.IsEnabled(activity.Kind))
                return null;
        }

        return RecordOrUpdateActivity(activity);
    }

    /// <summary>
    /// Drops running entries mirrored from the download tracker once the tracker no longer holds them.
    /// Renames, re-keys and dedup removals change or discard the ID without sending a final event for the old one.
    /// </summary>
    public int RetireDownloadActivities(IReadOnlySet<string> liveDownloadIds)
    {
        lock (_sync)
        {
            return _activities.RemoveAll(a =>
                a.Kind == DesktopActivityKind.Download &&
                a.IsActive &&
                a.SourceSignal == "DownloadIntelligence" &&
                !liveDownloadIds.Contains(a.ActivityId));
        }
    }

    /// <summary>
    /// Classifies an agent command or lifecycle event into a structured desktop activity without guessing progress.
    /// </summary>
    public static DesktopActivityEvent? ClassifyCommandOrAgentEvent(
        string? command,
        string? toolName,
        string? message,
        AgentActivityState state,
        string eventType,
        string projectName,
        string projectDirectory,
        string? filePath,
        string application,
        string sessionKey,
        DateTimeOffset timestampUtc,
        string? errorMessage = null,
        string? testOutcome = null)
    {
        var cmd = (command ?? string.Empty).Trim();
        var msg = (message ?? string.Empty).Trim();

        DesktopActivityKind? kind = null;
        string title = string.Empty;
        string subtitle = string.IsNullOrWhiteSpace(projectName) ? application : projectName;
        var status = state switch
        {
            AgentActivityState.Failed => DesktopActivityStatus.Failed,
            AgentActivityState.Completed => DesktopActivityStatus.Completed,
            AgentActivityState.Cancelled => DesktopActivityStatus.Cancelled,
            _ => DesktopActivityStatus.Running
        };

        bool isPostTool = eventType.Equals("PostToolUse", StringComparison.OrdinalIgnoreCase)
            || eventType.Equals("PostToolUseFailure", StringComparison.OrdinalIgnoreCase)
            || eventType.Equals("TaskComplete", StringComparison.OrdinalIgnoreCase)
            || eventType.Equals("Stop", StringComparison.OrdinalIgnoreCase);

        if (eventType.Equals("PostToolUse", StringComparison.OrdinalIgnoreCase))
            status = DesktopActivityStatus.Completed;
        else if (eventType.Equals("PostToolUseFailure", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(errorMessage))
            status = DesktopActivityStatus.Failed;

        if (!string.IsNullOrWhiteSpace(testOutcome))
        {
            status = testOutcome.StartsWith("Fail", StringComparison.OrdinalIgnoreCase)
                ? DesktopActivityStatus.Failed
                : DesktopActivityStatus.Completed;
        }

        // 1. Tests
        if (state == AgentActivityState.RunningTests || !string.IsNullOrWhiteSpace(testOutcome) || IsTestCommand(cmd) || IsTestCommand(msg))
        {
            kind = DesktopActivityKind.Tests;
            title = status switch
            {
                DesktopActivityStatus.Completed => $"Tests passed{(string.IsNullOrWhiteSpace(projectName) ? "" : $" ({projectName})")}",
                DesktopActivityStatus.Failed => $"Tests failed{(string.IsNullOrWhiteSpace(projectName) ? "" : $" ({projectName})")}",
                _ => $"Running tests{(string.IsNullOrWhiteSpace(projectName) ? "" : $" on {projectName}")}"
            };
            subtitle = !string.IsNullOrWhiteSpace(testOutcome)
                ? testOutcome
                : !string.IsNullOrWhiteSpace(cmd) ? Truncate(cmd, 64) : msg;
        }
        // 2. Git operations
        else if (TryClassifyGitCommand(cmd, out var gitKind, out var gitTitle))
        {
            kind = gitKind;
            title = gitTitle;
            subtitle = !string.IsNullOrWhiteSpace(projectName) ? projectName : cmd;
            if (!isPostTool && status == DesktopActivityStatus.Running)
                status = DesktopActivityStatus.Completed;
        }
        // 3. Builds & Compilers
        else if (IsBuildCommand(cmd))
        {
            kind = DesktopActivityKind.Build;
            title = status switch
            {
                DesktopActivityStatus.Completed => $"Build succeeded{(string.IsNullOrWhiteSpace(projectName) ? "" : $" ({projectName})")}",
                DesktopActivityStatus.Failed => $"Build failed{(string.IsNullOrWhiteSpace(projectName) ? "" : $" ({projectName})")}",
                _ => $"Building {(string.IsNullOrWhiteSpace(projectName) ? "project" : projectName)}"
            };
            subtitle = Truncate(cmd, 64);
        }
        // 4. Archive extraction
        else if (Regex.IsMatch(cmd, @"\b(Expand-Archive|unzip|tar\s+-x|7z\s+x)\b", RegexOptions.IgnoreCase))
        {
            kind = DesktopActivityKind.ArchiveExtract;
            title = status == DesktopActivityStatus.Completed ? "Archive extracted" : "Extracting archive";
            subtitle = Truncate(cmd, 64);
        }
        // 5. Package / app installs
        else if (Regex.IsMatch(cmd, @"\b(winget\s+install|choco\s+install|npm\s+install|pnpm\s+install|pip\s+install|dotnet\s+tool\s+install)\b", RegexOptions.IgnoreCase))
        {
            kind = DesktopActivityKind.Install;
            title = status == DesktopActivityStatus.Completed ? "Install completed" : "Installing dependencies";
            subtitle = Truncate(cmd, 64);
        }
        // 6. Media render/export
        else if (Regex.IsMatch(cmd, @"\b(ffmpeg|handbrake|blender)\b", RegexOptions.IgnoreCase))
        {
            kind = DesktopActivityKind.VideoExport;
            title = status == DesktopActivityStatus.Completed ? "Export completed" : "Rendering / exporting";
            subtitle = Truncate(cmd, 64);
        }
        // 7. Generic long command
        else if (state == AgentActivityState.RunningCommands && !string.IsNullOrWhiteSpace(cmd))
        {
            kind = DesktopActivityKind.TerminalCommand;
            title = status == DesktopActivityStatus.Failed ? "Command failed" :
                    status == DesktopActivityStatus.Completed ? "Command finished" : "Executing command";
            subtitle = Truncate(cmd, 64);
        }

        if (kind == null)
            return null;

        var correlationId = $"{application}:{sessionKey}:{kind}:{NormalizeCorrelationKey(cmd)}";
        return new DesktopActivityEvent
        {
            ActivityId = correlationId,
            Kind = kind.Value,
            Status = status,
            Title = title,
            Subtitle = subtitle,
            Application = application,
            ProjectName = projectName,
            ProjectDirectory = projectDirectory,
            TargetPath = filePath ?? string.Empty,
            SourceSignal = $"Agent:{application}",
            ErrorSummary = errorMessage ?? string.Empty,
            StartedAtUtc = timestampUtc,
            LastUpdatedAtUtc = timestampUtc,
            CompletedAtUtc = status == DesktopActivityStatus.Running ? null : timestampUtc
        };
    }

    public IReadOnlyList<DesktopActivityEvent> SampleExplorerOperations(
        Func<IReadOnlyList<WindowsOperationMonitorService.RawExplorerWindow>>? customScanner = null,
        DateTimeOffset? nowUtc = null)
    {
        lock (_sync)
        {
            if (!_enabled || !_config.MonitorArchivesAndInstalls)
                return Array.Empty<DesktopActivityEvent>();
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var changed = new List<DesktopActivityEvent>();
        var live = WindowsOperationMonitorService.CollectLiveExplorerOperations(customScanner, now);
        var activeIds = new HashSet<string>(live.Select(l => l.ActivityId), StringComparer.OrdinalIgnoreCase);

        foreach (var op in live)
        {
            DesktopActivityEvent enriched;
            lock (_sync)
            {
                if (_trackedExplorerOps.TryGetValue(op.ActivityId, out var prev))
                {
                    enriched = op with { StartedAtUtc = prev.StartedAtUtc };
                }
                else
                {
                    enriched = op;
                }
                _trackedExplorerOps[op.ActivityId] = enriched;
            }

            var rec = RecordOrUpdateActivity(enriched);
            if (rec != null)
                changed.Add(rec);
        }

        List<DesktopActivityEvent> finished;
        lock (_sync)
        {
            finished = _trackedExplorerOps
                .Where(kv => !activeIds.Contains(kv.Key))
                .Select(kv => kv.Value)
                .ToList();
            foreach (var f in finished)
                _trackedExplorerOps.Remove(f.ActivityId);
        }

        foreach (var f in finished)
        {
            var done = f with
            {
                Status = DesktopActivityStatus.Completed,
                ProgressPercent = f.ProgressPercent.HasValue ? 100.0 : null,
                LastUpdatedAtUtc = now,
                CompletedAtUtc = now
            };
            var rec = RecordOrUpdateActivity(done);
            if (rec != null)
                changed.Add(rec);
        }

        return changed;
    }

    /// <summary>
    /// Samples lightweight running developer/build/render/installer/copy/archive processes without blocking UI.
    /// Designed to be called only on an adaptive interval (e.g., every 4-8 seconds when radar/island is active).
    /// </summary>
    public IReadOnlyList<DesktopActivityEvent> SampleActiveBuildAndToolProcesses(
        Func<IReadOnlyList<WindowsOperationMonitorService.RawCommandProcess>>? customCommandScanner = null,
        DateTimeOffset? nowUtc = null)
    {
        lock (_sync)
        {
            if (!_enabled)
                return Array.Empty<DesktopActivityEvent>();
        }

        var observedIds = new HashSet<int>();
        var changed = new List<DesktopActivityEvent>();
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        try
        {
            // 1. Targeted command-line aware process scan (dotnet, npm/node, python/pytest/pip, git, winget, msiexec, robocopy, 7z, tar, powershell)
            var cmdProcs = (customCommandScanner ?? WindowsOperationMonitorService.QueryTargetProcessesWithCommandLines)();
            var uniqueProcs = WindowsOperationMonitorService.CollapseGitLauncherPairs(cmdProcs);
            foreach (var skipped in cmdProcs.Except(uniqueProcs))
                observedIds.Add(skipped.ProcessId);

            foreach (var cp in uniqueProcs)
            {
                var classified = WindowsOperationMonitorService.ClassifyProcessInvocation(cp, now);
                if (classified is null) continue;

                bool enabled;
                lock (_sync) enabled = _config.IsEnabled(classified.Kind);
                if (!enabled) continue;

                observedIds.Add(cp.ProcessId);
                DesktopActivityEvent? existingTracked = null;
                lock (_sync) _trackedProcessActivities.TryGetValue(cp.ProcessId, out existingTracked);
                if (existingTracked is not null)
                {
                    if ((now - existingTracked.LastUpdatedAtUtc).TotalSeconds >= 30.0)
                        TouchActiveTrackedProcessLocked(existingTracked, now);
                    continue;
                }

                lock (_sync) _trackedProcessActivities[cp.ProcessId] = classified;
                var rec = RecordOrUpdateActivity(classified);
                if (rec != null) changed.Add(rec);
            }

            // 2. Fallback check for fast process names if not supplied by custom scanner
            if (customCommandScanner is null)
            {
                foreach (var proc in Process.GetProcesses())
                {
                    try
                    {
                        if (!KnownToolProcesses.TryGetValue(proc.ProcessName, out var info))
                            continue;

                        if (observedIds.Contains(proc.Id))
                            continue;

                        bool enabled;
                        lock (_sync) enabled = _config.IsEnabled(info.Kind);
                        if (!enabled)
                            continue;

                        observedIds.Add(proc.Id);

                        DesktopActivityEvent? existingProc = null;
                        lock (_sync) _trackedProcessActivities.TryGetValue(proc.Id, out existingProc);
                        if (existingProc is not null)
                        {
                            if ((now - existingProc.LastUpdatedAtUtc).TotalSeconds >= 30.0)
                                TouchActiveTrackedProcessLocked(existingProc, now);
                            continue;
                        }

                        DateTimeOffset started = now;
                        try { started = proc.StartTime.ToUniversalTime(); } catch { }

                        var evt = new DesktopActivityEvent
                        {
                            ActivityId = $"proc:{proc.ProcessName}:{proc.Id}",
                            Kind = info.Kind,
                            Status = DesktopActivityStatus.Running,
                            Title = info.Label,
                            Subtitle = $"PID {proc.Id}",
                            Application = proc.ProcessName,
                            SourceSignal = "OS:Process",
                            TelemetryAccuracy = TelemetryAccuracy.Indeterminate,
                            ProcessId = proc.Id,
                            StartedAtUtc = started,
                            LastUpdatedAtUtc = now
                        };

                        lock (_sync)
                        {
                            _trackedProcessActivities[proc.Id] = evt;
                        }

                        var recorded = RecordOrUpdateActivity(evt);
                        if (recorded != null)
                            changed.Add(recorded);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }

            List<DesktopActivityEvent> finished;
            lock (_sync)
            {
                finished = _trackedProcessActivities
                    .Where(kv => !observedIds.Contains(kv.Key))
                    .Select(kv => kv.Value)
                    .ToList();

                foreach (var item in finished)
                {
                    if (item.ProcessId.HasValue)
                        _trackedProcessActivities.Remove(item.ProcessId.Value);
                }
            }

            foreach (var item in finished)
            {
                var done = item with
                {
                    Status = DesktopActivityStatus.Completed,
                    LastUpdatedAtUtc = now,
                    CompletedAtUtc = now
                };
                var recorded = RecordOrUpdateActivity(done);
                if (recorded != null)
                    changed.Add(recorded);
            }
        }
        catch
        {
            // Ignore OS process enumeration errors safely.
        }

        return changed;
    }

    public IReadOnlyList<DesktopActivityEvent> GetRecentActivities(int maxCount = 30)
    {
        lock (_sync)
        {
            return _activities
                .OrderByDescending(a => a.LastUpdatedAtUtc)
                .Take(Math.Max(1, maxCount))
                .ToList();
        }
    }

    public IReadOnlyList<DesktopActivityEvent> GetActiveActivities()
    {
        lock (_sync)
        {
            var cutoff = DateTimeOffset.UtcNow.AddMinutes(-15);
            return _activities
                .Where(a => a.IsActive && a.LastUpdatedAtUtc >= cutoff)
                .OrderByDescending(a => a.LastUpdatedAtUtc)
                .ToList();
        }
    }

    public DesktopActivityEvent? GetPrimaryActivity()
    {
        lock (_sync)
        {
            var cutoff = DateTimeOffset.UtcNow.AddMinutes(-15);
            var running = _activities
                .Where(a => a.IsActive && a.LastUpdatedAtUtc >= cutoff)
                .OrderByDescending(a => a.LastUpdatedAtUtc)
                .FirstOrDefault();

            if (running != null)
                return running;

            var recentCutoff = DateTimeOffset.UtcNow.AddMinutes(-5);
            return _activities
                .Where(a => a.LastUpdatedAtUtc >= recentCutoff)
                .OrderByDescending(a => a.LastUpdatedAtUtc)
                .FirstOrDefault();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _activities.Clear();
            _recentDedup.Clear();
            _trackedProcessActivities.Clear();
            _trackedDownloadActivities.Clear();
        }
        ActivitiesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TouchActiveTrackedProcessLocked(DesktopActivityEvent tracked, DateTimeOffset now)
    {
        lock (_sync)
        {
            var refreshed = tracked with { LastUpdatedAtUtc = now };
            if (tracked.ProcessId.HasValue)
                _trackedProcessActivities[tracked.ProcessId.Value] = refreshed;

            int idx = _activities.FindIndex(a => string.Equals(a.ActivityId, tracked.ActivityId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && _activities[idx].IsActive)
                _activities[idx] = _activities[idx] with { LastUpdatedAtUtc = now };
        }
    }

    private DesktopActivityEvent? RecordOrUpdateActivity(DesktopActivityEvent candidate)
    {
        lock (_sync)
        {
            if (!_config.IsEnabled(candidate.Kind))
                return null;

            var dedupKey = $"{candidate.Kind}|{candidate.Status}|{candidate.Title}|{candidate.Subtitle}";
            if (_recentDedup.TryGetValue(dedupKey, out var lastSeen) &&
                (candidate.LastUpdatedAtUtc - lastSeen).TotalSeconds < 2.0)
            {
                return null;
            }
            _recentDedup[dedupKey] = candidate.LastUpdatedAtUtc;

            var existingIndex = _activities.FindIndex(a =>
                string.Equals(a.ActivityId, candidate.ActivityId, StringComparison.OrdinalIgnoreCase));

            DesktopActivityEvent stored;
            if (existingIndex >= 0)
            {
                var existing = _activities[existingIndex];
                stored = candidate with
                {
                    StartedAtUtc = existing.StartedAtUtc <= candidate.StartedAtUtc
                        ? existing.StartedAtUtc
                        : candidate.StartedAtUtc
                };
                _activities[existingIndex] = stored;
            }
            else
            {
                stored = candidate;
                _activities.Insert(0, stored);
                if (_activities.Count > 120)
                    _activities.RemoveRange(120, _activities.Count - 120);
            }

            if (_recentDedup.Count > 200)
            {
                var old = _recentDedup.Where(kv => (DateTimeOffset.UtcNow - kv.Value).TotalMinutes > 10)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var k in old)
                    _recentDedup.Remove(k);
            }

            ActivityObserved?.Invoke(this, stored);
            ActivitiesChanged?.Invoke(this, EventArgs.Empty);
            return stored;
        }
    }

    private void OnDownloadFileChanged(object sender, FileSystemEventArgs e)
    {
        HandleDownloadEvent(e.FullPath, e.Name ?? Path.GetFileName(e.FullPath), completedRename: false);
    }

    private void OnDownloadFileRenamed(object sender, RenamedEventArgs e)
    {
        HandleDownloadEvent(e.FullPath, e.Name ?? Path.GetFileName(e.FullPath), completedRename: true, oldPath: e.OldFullPath);
    }

    public DesktopActivityEvent? HandleDownloadEvent(
        string fullPath,
        string fileName,
        bool completedRename,
        string? oldPath = null)
    {
        lock (_sync)
        {
            if (!_enabled || !_config.MonitorDownloads)
                return null;
        }

        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(fileName))
            return null;

        var ext = Path.GetExtension(fileName);
        var now = DateTimeOffset.UtcNow;

        long? sizeBytes = null;
        try
        {
            if (File.Exists(fullPath))
                sizeBytes = new FileInfo(fullPath).Length;
        }
        catch
        {
            // Ignore locked file reads
        }

        if (TemporaryDownloadExtensions.Contains(ext))
        {
            var cleanName = Path.GetFileNameWithoutExtension(fileName);
            var dl = new DesktopActivityEvent
            {
                ActivityId = $"dl:{fullPath}",
                Kind = DesktopActivityKind.Download,
                Status = DesktopActivityStatus.Running,
                Title = $"Downloading {cleanName}",
                Subtitle = sizeBytes.HasValue ? FormatByteSize(sizeBytes.Value) : "In progress",
                Application = "Downloads",
                TargetPath = fullPath,
                BytesProcessed = sizeBytes,
                SourceSignal = "OS:DownloadsWatcher",
                StartedAtUtc = now,
                LastUpdatedAtUtc = now
            };
            lock (_sync) _trackedDownloadActivities[fullPath] = dl;
            return RecordOrUpdateActivity(dl);
        }

        if (completedRename && !string.IsNullOrWhiteSpace(oldPath))
        {
            DesktopActivityEvent? prior = null;
            lock (_sync)
            {
                if (_trackedDownloadActivities.TryGetValue(oldPath, out prior))
                    _trackedDownloadActivities.Remove(oldPath);
            }

            if (prior != null)
            {
                var finished = prior with
                {
                    ActivityId = $"dl:{fullPath}",
                    Status = DesktopActivityStatus.Completed,
                    Title = $"Downloaded {fileName}",
                    Subtitle = sizeBytes.HasValue ? FormatByteSize(sizeBytes.Value) : "Saved to Downloads",
                    TargetPath = fullPath,
                    BytesProcessed = sizeBytes,
                    LastUpdatedAtUtc = now,
                    CompletedAtUtc = now
                };
                return RecordOrUpdateActivity(finished);
            }
        }

        if (!fileName.StartsWith(".", StringComparison.Ordinal))
        {
            var evt = new DesktopActivityEvent
            {
                ActivityId = $"dl:{fullPath}",
                Kind = DesktopActivityKind.Download,
                Status = DesktopActivityStatus.Completed,
                Title = $"Downloaded {fileName}",
                Subtitle = sizeBytes.HasValue ? FormatByteSize(sizeBytes.Value) : "Downloads",
                Application = "Downloads",
                TargetPath = fullPath,
                BytesProcessed = sizeBytes,
                SourceSignal = "OS:DownloadsWatcher",
                StartedAtUtc = now,
                LastUpdatedAtUtc = now,
                CompletedAtUtc = now
            };
            return RecordOrUpdateActivity(evt);
        }

        return null;
    }

    private static bool IsTestCommand(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return Regex.IsMatch(
            text,
            @"\b(dotnet\s+test|pytest|vitest|jest|cargo\s+test|go\s+test|npm\s+test|pnpm\s+test|mvn\s+test|gradle\s+test)\b",
            RegexOptions.IgnoreCase);
    }

    private static bool IsBuildCommand(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return Regex.IsMatch(
            text,
            @"\b(dotnet\s+build|dotnet\s+publish|msbuild|npm\s+run\s+build|pnpm\s+build|vite\s+build|cargo\s+build|go\s+build|cmake\s+--build|tsc\b)\b",
            RegexOptions.IgnoreCase);
    }

    private static bool TryClassifyGitCommand(string cmd, out DesktopActivityKind kind, out string title)
    {
        kind = DesktopActivityKind.Other;
        title = string.Empty;
        if (string.IsNullOrWhiteSpace(cmd))
            return false;

        if (Regex.IsMatch(cmd, @"\bgit\s+push\b", RegexOptions.IgnoreCase))
        {
            kind = DesktopActivityKind.GitPush;
            title = "Git push";
            return true;
        }
        if (Regex.IsMatch(cmd, @"\bgit\s+pull\b", RegexOptions.IgnoreCase))
        {
            kind = DesktopActivityKind.GitPull;
            title = "Git pull";
            return true;
        }
        if (Regex.IsMatch(cmd, @"\bgit\s+commit\b", RegexOptions.IgnoreCase))
        {
            kind = DesktopActivityKind.GitCommit;
            title = "Git commit";
            return true;
        }

        return false;
    }

    private static string NormalizeCorrelationKey(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd))
            return "none";
        var cleaned = Regex.Replace(cmd.Trim(), @"\s+", " ");
        return cleaned.Length > 40 ? cleaned[..40] : cleaned;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    private static string FormatByteSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopDownloadsWatcher();
    }
}
