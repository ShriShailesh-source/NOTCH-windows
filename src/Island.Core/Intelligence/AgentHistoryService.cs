using System.Text.Json;
using System.Text.Json.Serialization;
using Island.Core.Services;

namespace Island.Core.Intelligence;

public sealed class AgentHistoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly List<AgentHistoryEntry> _entries = new();
    private readonly List<AgentEvent> _timeline = new();
    /// <summary>When off, nothing new is saved. What was saved before stays until it is cleared.</summary>
    public bool Enabled { get; set; } = true;
    public string HistoryFilePath { get; }
    public string TimelineFilePath { get; }

    public AgentHistoryService(string? customPath = null)
    {
        HistoryFilePath = string.IsNullOrWhiteSpace(customPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ISLAND",
                "agent-history.json")
            : customPath;

        TimelineFilePath = Path.Combine(
            Path.GetDirectoryName(HistoryFilePath) ?? ".",
            Path.GetFileNameWithoutExtension(HistoryFilePath) + "-timeline.json");

        LoadInternal();
        LoadTimelineInternal();
    }

    public void RecordOrUpdateSession(AgentSession session, int retentionDays = 14)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!Enabled)
            return;

        lock (_sync)
        {
            var existing = _entries.FirstOrDefault(e => string.Equals(e.SessionKey, session.SessionKey, StringComparison.Ordinal));
            if (existing is null)
            {
                existing = new AgentHistoryEntry
                {
                    SessionKey = session.SessionKey,
                    Agent = session.Agent,
                    AgentDisplayName = session.AgentDisplayName,
                    StartedUtc = session.StartedUtc,
                    IsSimulated = session.IsSimulated
                };
                _entries.Insert(0, existing);
            }

            existing.ProjectName = session.ProjectName;
            existing.WorkingDirectory = session.WorkingDirectory;
            if (!string.IsNullOrWhiteSpace(session.TaskTitle))
                existing.TaskTitle = session.TaskTitle;
            existing.EndedUtc = session.EndedUtc;
            existing.DurationSeconds = session.Elapsed.TotalSeconds;
            existing.FinalState = session.State;
            existing.EventCount = session.EventCount;
            existing.LastSummary = !string.IsNullOrWhiteSpace(session.LastActionLabel) ? session.LastActionLabel : session.LastEventSummary;
            existing.LastError = session.LastErrorMessage;
            existing.TestOutcome = session.TestOutcome;
            existing.TimelineNotes = session.RecentEvents
                .TakeLast(12)
                .Select(ev => $"{ClockFormat.Long(ev.TimestampUtc.LocalDateTime)} · {AgentActivityAggregator.NormalizeRawSummary(ev.TaskSummary)}")
                .ToList();

            PruneLocked(retentionDays);
            SaveInternalLocked();
        }
    }

    public IReadOnlyList<AgentHistoryEntry> Query(
        AgentKind? agentFilter = null,
        string? projectFilter = null,
        DateOnly? dateFilter = null)
    {
        lock (_sync)
        {
            IEnumerable<AgentHistoryEntry> q = _entries;

            if (agentFilter.HasValue)
                q = q.Where(e => e.Agent == agentFilter.Value);

            if (!string.IsNullOrWhiteSpace(projectFilter))
            {
                var term = projectFilter.Trim();
                q = q.Where(e => e.ProjectName.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            if (dateFilter.HasValue)
            {
                q = q.Where(e => DateOnly.FromDateTime(e.StartedUtc.LocalDateTime) == dateFilter.Value);
            }

            return q.OrderByDescending(e => e.StartedUtc).ToList();
        }
    }

    public void RecordTimelineEvent(AgentEvent ev, int retentionDays = 14)
    {
        ArgumentNullException.ThrowIfNull(ev);
        if (!Enabled)
            return;

        lock (_sync)
        {
            _timeline.Insert(0, ev);
            var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Clamp(retentionDays, 1, 90));
            _timeline.RemoveAll(t => t.TimestampUtc < cutoff);
            if (_timeline.Count > 150)
                _timeline.RemoveRange(150, _timeline.Count - 150);

            SaveTimelineInternalLocked();
        }
    }

    public IReadOnlyList<AgentEvent> QueryTimeline(AgentKind? providerFilter = null, string? projectFilter = null, int limit = 60)
    {
        lock (_sync)
        {
            IEnumerable<AgentEvent> q = _timeline;
            if (providerFilter.HasValue)
                q = q.Where(e => e.Agent == providerFilter.Value);

            if (!string.IsNullOrWhiteSpace(projectFilter))
            {
                var term = projectFilter.Trim();
                q = q.Where(e => e.ProjectName.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            return q.OrderByDescending(e => e.TimestampUtc).Take(limit).ToList();
        }
    }

    public void ClearHistory()
    {
        lock (_sync)
        {
            _entries.Clear();
            _timeline.Clear();
            SaveInternalLocked();
            SaveTimelineInternalLocked();
        }
    }

    public void Prune(int retentionDays)
    {
        lock (_sync)
        {
            PruneLocked(retentionDays);
            SaveInternalLocked();
        }
    }

    private void PruneLocked(int retentionDays)
    {
        retentionDays = Math.Clamp(retentionDays, 1, 90);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays);
        _entries.RemoveAll(e => e.StartedUtc < cutoff);
        if (_entries.Count > 200)
            _entries.RemoveRange(200, _entries.Count - 200);
    }

    private void LoadInternal()
    {
        try
        {
            if (File.Exists(HistoryFilePath))
            {
                var json = File.ReadAllText(HistoryFilePath);
                var loaded = JsonSerializer.Deserialize<List<AgentHistoryEntry>>(json, JsonOptions);
                if (loaded is not null)
                {
                    lock (_sync)
                    {
                        _entries.Clear();
                        _entries.AddRange(loaded);
                        // Any sessions left active from an abrupt shutdown become Disconnected cleanly
                        foreach (var item in _entries)
                        {
                            if (item.FinalState is not (AgentActivityState.Completed or AgentActivityState.Failed or AgentActivityState.Cancelled or AgentActivityState.Disconnected))
                            {
                                item.FinalState = AgentActivityState.Disconnected;
                                item.EndedUtc ??= item.StartedUtc.AddSeconds(item.DurationSeconds);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not load agent history: {ex.Message}");
        }
    }

    private void SaveInternalLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(HistoryFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmp = HistoryFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, JsonOptions));
            File.Move(tmp, HistoryFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not save agent history: {ex.Message}");
        }
    }

    private void LoadTimelineInternal()
    {
        try
        {
            if (File.Exists(TimelineFilePath))
            {
                var loaded = JsonSerializer.Deserialize<List<AgentEvent>>(File.ReadAllText(TimelineFilePath), JsonOptions);
                if (loaded is not null)
                {
                    lock (_sync)
                    {
                        _timeline.Clear();
                        _timeline.AddRange(loaded.OrderByDescending(x => x.TimestampUtc).Take(150));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not load agent timeline: {ex.Message}");
        }
    }

    private void SaveTimelineInternalLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(TimelineFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmp = TimelineFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_timeline, JsonOptions));
            File.Move(tmp, TimelineFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not save agent timeline: {ex.Message}");
        }
    }
}
