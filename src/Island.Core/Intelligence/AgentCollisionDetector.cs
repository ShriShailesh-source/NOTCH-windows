using System.IO;

namespace Island.Core.Intelligence;

/// <summary>
/// Detects evidence-based resource collisions across concurrent AI agent sessions.
/// Never claims a collision merely because two agents share the same repository:
/// requires overlapping normalized file writes within an active/recent window or an
/// active edit colliding with an overlapping git/repo mutation command in the same directory.
/// </summary>
public sealed class AgentCollisionDetector
{
    private static readonly TimeSpan FileCollisionWindow = TimeSpan.FromMinutes(3);

    public IReadOnlyList<AgentCollisionWarning> DetectCollisions(
        IReadOnlyList<AgentSession> sessions,
        IReadOnlyList<AgentEvent> recentTimeline,
        DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var warnings = new List<AgentCollisionWarning>();

        var candidateSessions = sessions
            .Where(s => s.State is not (AgentActivityState.Completed or AgentActivityState.Cancelled or AgentActivityState.Disconnected)
                        || (now - s.UpdatedUtc) <= FileCollisionWindow)
            .ToList();

        if (candidateSessions.Count < 2)
            return warnings;

        // 1. Concurrent modification of the exact same normalized file path by >= 2 distinct sessions
        var fileTouches = new Dictionary<string, List<(AgentSession Session, string RawPath, DateTimeOffset Timestamp)>>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var session in candidateSessions)
        {
            var touchedInSession = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(session.ActiveFilePath) &&
                session.State is AgentActivityState.EditingFiles or AgentActivityState.Working or AgentActivityState.WaitingForApproval)
            {
                var norm = NormalizePath(session.ActiveFilePath, session.WorkingDirectory);
                if (!string.IsNullOrWhiteSpace(norm) && touchedInSession.Add(norm))
                {
                    AddTouch(fileTouches, norm, session, session.ActiveFilePath, session.UpdatedUtc);
                }
            }

            foreach (var evt in recentTimeline)
            {
                if (!evt.SessionKey.Equals(session.SessionKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if ((now - evt.TimestampUtc) > FileCollisionWindow)
                    continue;
                if (string.IsNullOrWhiteSpace(evt.FilePath))
                    continue;
                if (!IsMutatingFileEvent(evt))
                    continue;

                var norm = NormalizePath(evt.FilePath, evt.WorkingDirectory);
                if (!string.IsNullOrWhiteSpace(norm) && touchedInSession.Add(norm))
                {
                    AddTouch(fileTouches, norm, session, evt.FilePath, evt.TimestampUtc);
                }
            }
        }

        foreach (var (normPath, entries) in fileTouches)
        {
            if (entries.Count < 2)
                continue;

            var newest = entries.Max(e => e.Timestamp);
            var oldest = entries.Min(e => e.Timestamp);
            if ((newest - oldest) > FileCollisionWindow)
                continue;

            var primary = entries[0].Session;
            var providers = entries.Select(e => e.Session.AgentDisplayName).Distinct().ToList();
            var sessionKeys = entries.Select(e => e.Session.SessionKey).Distinct().ToList();
            var fileName = Path.GetFileName(entries[0].RawPath);

            warnings.Add(new AgentCollisionWarning
            {
                CollisionId = $"file:{normPath}",
                Severity = "Warning",
                CollisionType = "ConcurrentFileWrite",
                ProjectName = primary.ProjectName,
                ProjectDirectory = primary.WorkingDirectory,
                FilePath = entries[0].RawPath,
                EvidenceSummary = $"{string.Join(" & ", providers)} touched {fileName} within {(int)Math.Max(1, (newest - oldest).TotalSeconds)}s",
                InvolvedSessionKeys = sessionKeys,
                InvolvedProviders = providers,
                DetectedAtUtc = newest
            });
        }

        // 2. Same project directory: one agent actively editing files while another executes a mutating git repo command
        var byDirectory = candidateSessions
            .Where(s => !string.IsNullOrWhiteSpace(s.WorkingDirectory) && s.IsActive)
            .GroupBy(s => NormalizeDirectory(s.WorkingDirectory), StringComparer.OrdinalIgnoreCase);

        foreach (var group in byDirectory)
        {
            var list = group.ToList();
            if (list.Count < 2)
                continue;

            var editors = list.Where(s => s.State == AgentActivityState.EditingFiles).ToList();
            var destructiveCmdAgents = list.Where(s =>
                s.State == AgentActivityState.RunningCommands &&
                IsMutatingRepoCommand(s.LastCommand)).ToList();

            if (editors.Count > 0 && destructiveCmdAgents.Count > 0)
            {
                var ed = editors[0];
                var cmdAgent = destructiveCmdAgents[0];
                if (!ed.SessionKey.Equals(cmdAgent.SessionKey, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(new AgentCollisionWarning
                    {
                        CollisionId = $"repo-op:{group.Key}",
                        Severity = "Caution",
                        CollisionType = "OverlappingEditAndCommand",
                        ProjectName = ed.ProjectName,
                        ProjectDirectory = ed.WorkingDirectory,
                        FilePath = ed.ActiveFilePath ?? string.Empty,
                        EvidenceSummary = $"{ed.AgentDisplayName} editing {Path.GetFileName(string.IsNullOrWhiteSpace(ed.ActiveFilePath) ? "file" : ed.ActiveFilePath)} while {cmdAgent.AgentDisplayName} runs \"{Truncate(cmdAgent.LastCommand ?? "", 32)}\"",
                        InvolvedSessionKeys = new[] { ed.SessionKey, cmdAgent.SessionKey },
                        InvolvedProviders = new[] { ed.AgentDisplayName, cmdAgent.AgentDisplayName }.Distinct().ToList(),
                        DetectedAtUtc = now
                    });
                }
            }
        }

        return warnings
            .OrderByDescending(w => w.DetectedAtUtc)
            .ToList();
    }

    private static void AddTouch(
        Dictionary<string, List<(AgentSession Session, string RawPath, DateTimeOffset Timestamp)>> dict,
        string normPath,
        AgentSession session,
        string rawPath,
        DateTimeOffset ts)
    {
        if (!dict.TryGetValue(normPath, out var list))
        {
            list = new List<(AgentSession, string, DateTimeOffset)>();
            dict[normPath] = list;
        }
        list.Add((session, rawPath, ts));
    }

    private static bool IsMutatingFileEvent(AgentEvent evt)
    {
        if (evt.State == AgentActivityState.EditingFiles)
            return true;

        var tool = evt.ToolName ?? string.Empty;
        return tool.Contains("Edit", StringComparison.OrdinalIgnoreCase)
            || tool.Contains("Write", StringComparison.OrdinalIgnoreCase)
            || tool.Contains("Replace", StringComparison.OrdinalIgnoreCase)
            || tool.Contains("Patch", StringComparison.OrdinalIgnoreCase)
            || tool.Contains("Create", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMutatingRepoCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return false;

        return command.Contains("git checkout", StringComparison.OrdinalIgnoreCase)
            || command.Contains("git reset", StringComparison.OrdinalIgnoreCase)
            || command.Contains("git rebase", StringComparison.OrdinalIgnoreCase)
            || command.Contains("git merge", StringComparison.OrdinalIgnoreCase)
            || command.Contains("git pull", StringComparison.OrdinalIgnoreCase)
            || command.Contains("git stash", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path, string? projectDir)
    {
        try
        {
            var p = path.Trim().Replace('/', Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(p) && !string.IsNullOrWhiteSpace(projectDir))
                p = Path.Combine(projectDir.Trim(), p);
            return Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch
        {
            return path.Trim().Replace('/', '\\');
        }
    }

    private static string NormalizeDirectory(string dir)
    {
        try
        {
            return Path.GetFullPath(dir.Trim()).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch
        {
            return dir.Trim().TrimEnd('\\', '/');
        }
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";
}
