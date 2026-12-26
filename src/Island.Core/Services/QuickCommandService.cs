using System.Text.RegularExpressions;
using Island.Core.Adaptive;
using Island.Core.Companion;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.SystemControl;

namespace Island.Core.Services;

/// <summary>
/// Deterministic, privacy-safe natural-language query & action router for the ISLAND Quick Command Centre.
/// Executes queries locally against real sessions, desktop radar activities, hardware metrics,
/// calendar events, clipboard previews, and desktop memory.
/// Never auto-executes external agent approvals or destructive actions without explicit confirmation.
/// </summary>
public sealed class QuickCommandService
{
    public QuickCommandResult Evaluate(
        string? rawQuery,
        IReadOnlyList<AgentSession> agentSessions,
        IReadOnlyList<AgentCollisionWarning> collisions,
        IReadOnlyList<DesktopActivityEvent> radarActivities,
        DesktopMemoryService memoryService,
        SystemMetricsSnapshot metrics,
        IReadOnlyList<CalendarEventItem> upcomingEvents,
        ClipboardIntelligenceService? clipboardService = null,
        LauncherIndexService? launcher = null,
        DailyCompanionService? companion = null,
        PersonaAndRecapService? personas = null)
    {
        var query = (rawQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            return new QuickCommandResult
            {
                Query = string.Empty,
                Matched = true,
                Headline = "ISLAND Universal Launcher",
                Detail = "Search apps, files, modules, weather, focus timers, mic, personas, or ask what's on today.",
                Items = BuildDefaultSuggestions(agentSessions, radarActivities, metrics)
            };
        }

        var lower = query.ToLowerInvariant();

        // 0. Natural-language desktop companion & PC controls (v8.0)
        if ((lower.Contains("mute mic") || lower.Contains("mute microphone")) && !lower.Contains("unmute"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Mute Microphone",
                Detail = "Mutes default Windows capture endpoint via Core Audio.",
                ActionKind = "mute_mic"
            };
        }
        if (lower.Contains("unmute mic") || lower.Contains("unmute microphone"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Unmute Microphone",
                Detail = "Restores default Windows capture endpoint audio.",
                ActionKind = "unmute_mic"
            };
        }

        if (lower.Contains("switch to ") && (lower.Contains("workspace") || lower.Contains("persona") || lower.Contains("mode")))
        {
            var matchedPersona = personas?.GetAllPersonas()
                .FirstOrDefault(p => lower.Contains(p.Name.ToLowerInvariant()) || lower.Contains(p.PersonaId.ToLowerInvariant()));
            if (matchedPersona is not null)
            {
                return new QuickCommandResult
                {
                    Query = query,
                    Matched = true,
                    Headline = $"Switch to {matchedPersona.Name} Workspace",
                    Detail = matchedPersona.Description,
                    ActionKind = "switch_persona",
                    ActionTarget = matchedPersona.PersonaId,
                    RequiresConfirmation = true,
                    ConfirmationPrompt = $"Switch to {matchedPersona.Name}? This changes the theme and turns some features on or off."
                };
            }
        }

        var focusMatch = Regex.Match(lower, @"(?:start|focus|timer)\D*(\d{1,3})\s*(?:min|minute|minutes|m)\b");
        if (focusMatch.Success && int.TryParse(focusMatch.Groups[1].Value, out int focusMins))
        {
            int clamped = Math.Clamp(focusMins, 1, 180);
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = $"Start {clamped} minute Focus Session",
                Detail = "Begins Focus live activity timer in compact & expanded island.",
                ActionKind = "start_focus_minutes",
                ActionTarget = clamped.ToString()
            };
        }

        if (lower.Contains("open my notes") || lower == "notes" || lower.Contains("quick note"))
        {
            var notes = companion?.QueryNotes().Take(4).ToList() ?? new();
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = notes.Count > 0 ? $"Notes ({notes.Count} shown)" : "Open Quick Notes",
                Detail = notes.Count > 0 ? notes[0].Title : "Create and pin local notes inside Daily Companion.",
                ActionKind = "open_module:notes",
                Items = notes.Select(n => new QuickCommandResultItem
                {
                    Label = n.Title,
                    Detail = string.IsNullOrWhiteSpace(n.Body) ? "Note" : n.Body.Replace('\n', ' '),
                    ActionKind = "open_module:notes",
                    TimestampUtc = n.UpdatedUtc
                }).ToList()
            };
        }

        if (lower.Contains("what do i have today") || lower.Contains("briefing") || lower == "today")
        {
            var todayTasks = companion?.QueryTasks(includeCompleted: false, todayOnly: true).Take(4).ToList() ?? new();
            var todayEvents = upcomingEvents.Where(e => e.StartTime.LocalDateTime.Date == DateTime.Today).Take(4).ToList();
            var items = todayEvents.Select(e => new QuickCommandResultItem
            {
                Label = e.Subject,
                Detail = e.TimeSummary,
                ActionKind = "open_calendar",
                TimestampUtc = e.StartTime.ToUniversalTime()
            }).Concat(todayTasks.Select(t => new QuickCommandResultItem
            {
                Label = t.Title,
                Detail = $"Task · {t.Priority} · {t.Category}",
                ActionKind = "open_module:tasks"
            })).ToList();

            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = items.Count > 0 ? $"{todayEvents.Count} event(s), {todayTasks.Count} task(s) for today" : "Clear schedule today",
                Detail = "Open Daily Companion Briefing for full weather, tasks, and reminders.",
                ActionKind = "open_module:daily-briefing",
                Items = items
            };
        }

        if (lower.Contains("create a reminder") || lower.StartsWith("remind me"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Create Reminder",
                Detail = $"Schedule \"{query}\" inside Daily Companion.",
                ActionKind = "create_reminder",
                ActionTarget = query,
                RequiresConfirmation = true,
                ConfirmationPrompt = $"Add reminder for {Island.Core.Utilities.ReminderTimeParser.Parse(query, DateTime.Now):ddd} {ClockFormat.Short(Island.Core.Utilities.ReminderTimeParser.Parse(query, DateTime.Now))}: \"{query}\"?"
            };
        }

        if (lower is "tools" or "calculator" or "qr" or "color picker" || lower.Contains("mini tools"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Open Mini Tools",
                Detail = "Calculator, unit converter, offline QR generator, and screen color picker.",
                ActionKind = "open_module:mini-tools"
            };
        }

        if (lower.Contains("file drop") || lower.Contains("drop zone"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Open File Drop Zone",
                Detail = "Drag files for quick ZIP, copy, move, or Explorer actions.",
                ActionKind = "open_module:file-drop"
            };
        }

        if (lower.Contains("control centre") || lower.Contains("audio") || lower.Contains("volume") || lower.Contains("network") || lower.Contains("wifi"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Open PC Control Centre",
                Detail = "Master & per-app audio, network latency, brightness, and Windows shortcuts.",
                ActionKind = "open_control_centre"
            };
        }

        // 1. Direct safe navigation / UI commands (some require confirmation preview)
        if (lower.Contains("clear history") || lower.Contains("clear memory") || lower.Contains("wipe memory"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Clear activity history?",
                Detail = "Removes stored local activity history while keeping settings and calendar events.",
                ActionKind = "clear_desktop_memory",
                RequiresConfirmation = true,
                ConfirmationPrompt = "Delete the saved downloads and builds history from this PC?"
            };
        }

        if (lower is "settings" || lower.Contains("open settings") || lower.Contains("preferences"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Open ISLAND Settings",
                Detail = "Adjust appearance, intelligence adapters, ROG telemetry, clipboard privacy, and hotkeys.",
                ActionKind = "open_settings"
            };
        }

        if (lower.StartsWith("focus") || lower.Contains("study mode") || lower.Contains("start timer"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = "Toggle Study Focus Mode",
                Detail = "Switches adaptive context to Study Focus (reduces non-critical notifications).",
                ActionKind = "toggle_focus",
                RequiresConfirmation = false
            };
        }

        if (lower.Contains("calendar") || lower.Contains("schedule") || lower.Contains("next event") || lower.Contains("meeting"))
        {
            var next = upcomingEvents
                .Where(e => e.EndTime >= DateTimeOffset.Now)
                .OrderBy(e => e.StartTime)
                .Take(4)
                .ToList();

            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = next.Count > 0
                    ? $"Next: {next[0].Subject} ({next[0].StartTime.LocalDateTime:MMM d} {ClockFormat.Short(next[0].StartTime.LocalDateTime)})"
                    : "No upcoming calendar events",
                Detail = next.Count > 0
                    ? $"{next.Count} upcoming event(s) in local calendar"
                    : "Open Calendar view to add an event.",
                ActionKind = "open_calendar",
                Items = next.Select(e => new QuickCommandResultItem
                {
                    Label = e.Subject,
                    Detail = e.TimeSummary,
                    ActionKind = "open_calendar",
                    TimestampUtc = e.StartTime.ToUniversalTime()
                }).ToList()
            };
        }

        // 2. GPU / CPU / Hardware / Temperature / Battery / RAM
        if (HasWord(lower, "gpu|temp|temps|temperature|thermal|thermals|cpu|ram|battery|vram"))
        {
            string gpuName = string.IsNullOrWhiteSpace(metrics.GpuName) ? "GPU"
                : metrics.GpuName.Replace("NVIDIA GeForce ", "").Replace(" Laptop GPU", "");
            string gpuSummary = metrics.IsGpuAvailable
                ? "GPU" + (metrics.IsGpuTemperatureAvailable ? $" · {metrics.GpuTemperatureCelsius:F0}°C" : "") + $" · {metrics.GpuPercent:F0}% load"
                : "GPU reading unavailable";

            var gpuDetail = new List<string> { gpuName };
            if (metrics.IsVramAvailable) gpuDetail.Add($"{metrics.VramUsedMb / 1024.0:F1}/{metrics.VramTotalMb / 1024.0:F1} GB VRAM");
            if (metrics.IsGpuPowerAvailable) gpuDetail.Add($"{metrics.GpuPowerWatts:F1} W");

            var cpu = new QuickCommandResultItem { Label = $"CPU · {metrics.CpuPercent:F0}%", Detail = metrics.IsCpuFrequencyAvailable ? $"{metrics.CpuFrequencyGHz:F2} GHz · {metrics.LogicalProcessorCount} threads" : $"{metrics.LogicalProcessorCount} logical threads" };
            var gpu = new QuickCommandResultItem { Label = gpuSummary, Detail = string.Join(" · ", gpuDetail) };
            var ram = new QuickCommandResultItem { Label = $"Memory · {metrics.RamPercent:F0}% ({metrics.MemoryPressureLabel})", Detail = $"{MetricsFormatter.FormatBytesToGb(metrics.RamUsedBytes)} / {MetricsFormatter.FormatBytesToGb(metrics.RamTotalBytes)}" };
            var battery = new QuickCommandResultItem
            {
                Label = metrics.IsBatteryPresent ? $"Battery · {metrics.BatteryPercent}%" : "AC Power",
                Detail = !metrics.IsBatteryPresent ? "No battery" : metrics.IsCharging ? "Charging" : metrics.PowerLineOnline ? "Plugged in" : "On battery"
            };

            var items = new List<QuickCommandResultItem> { cpu, gpu, ram, battery };
            if (metrics.DiskTotalGb > 0)
                items.Add(new QuickCommandResultItem { Label = $"Disk {metrics.SystemDriveLabel}", Detail = $"{metrics.DiskFreeGb:F1} GB free" });

            // The thing that was asked about goes first
            var asked = HasWord(lower, "battery") ? battery
                : HasWord(lower, "ram") ? ram
                : HasWord(lower, "gpu|vram|temp|temps|temperature|thermal|thermals") ? gpu
                : cpu;
            items.Remove(asked);
            items.Insert(0, asked);

            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = asked.Label,
                Detail = $"CPU {metrics.CpuPercent:F0}% · RAM {metrics.RamPercent:F0}%",
                ActionKind = "open_system",
                Items = items
            };
        }

        // 3. Collision / Agent / Codex / Claude / Antigravity queries
        if (lower.Contains("collision") || lower.Contains("conflict") || lower.Contains("overlap"))
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = collisions.Count > 0
                    ? $"{collisions.Count} active agent collision warning(s)"
                    : "No overlapping agent file conflicts detected",
                Detail = collisions.Count > 0 ? collisions[0].EvidenceSummary : "Concurrent sessions are working on non-overlapping files.",
                ActionKind = "open_agents",
                Items = collisions.Select(c => new QuickCommandResultItem
                {
                    Label = $"{c.CollisionType} · {c.ProjectName}",
                    Detail = c.EvidenceSummary,
                    TargetPath = c.FilePath,
                    ActionKind = "open_path",
                    TimestampUtc = c.DetectedAtUtc
                }).ToList()
            };
        }

        if (lower.Contains("agent") || lower.Contains("claude") || lower.Contains("codex") || lower.Contains("antigravity") || lower.Contains("chatgpt"))
        {
            var filtered = agentSessions.Where(s =>
                (!lower.Contains("claude") || s.Agent == AgentKind.ClaudeCode) &&
                (!lower.Contains("codex") || s.Agent == AgentKind.OpenAICodex) &&
                (!lower.Contains("antigravity") || s.Agent == AgentKind.Antigravity) &&
                (!lower.Contains("chatgpt") || s.Agent == AgentKind.ChatGPT))
                .ToList();

            var top = filtered.FirstOrDefault();
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = top != null
                    ? $"{top.AgentDisplayName} · {top.ProjectName} ({top.CompactStatusText})"
                    : "No matching agent sessions",
                Detail = $"{filtered.Count(s => s.IsActive)} active / {filtered.Count} total session(s)",
                ActionKind = "open_agents",
                Items = filtered.Take(5).Select(s => new QuickCommandResultItem
                {
                    Label = $"{s.AgentDisplayName} — {s.ProjectName}",
                    Detail = $"{s.CompactStatusText} · {s.CurrentActivity}",
                    TargetPath = s.WorkingDirectory,
                    ActionKind = string.IsNullOrWhiteSpace(s.WorkingDirectory) ? "open_agents" : "open_path",
                    TimestampUtc = s.UpdatedUtc
                }).ToList()
            };
        }

        // 4. Downloads
        if (lower.Contains("download"))
        {
            var dls = radarActivities
                .Where(a => a.Kind == DesktopActivityKind.Download)
                .OrderByDescending(a => a.LastUpdatedAtUtc)
                .Take(5)
                .ToList();

            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = dls.Count > 0 ? dls[0].Title : "No recent downloads observed",
                Detail = dls.Count > 0 ? dls[0].Subtitle : "Downloads watcher tracks Chrome/Edge/system downloads live.",
                // Enter only shows the list; a file is opened by picking it.
                ActionKind = "open_radar",
                ActionTarget = null,
                Items = dls.Select(d => new QuickCommandResultItem
                {
                    Label = d.Title,
                    Detail = d.Subtitle,
                    TargetPath = d.TargetPath,
                    ActionKind = "open_path",
                    TimestampUtc = d.LastUpdatedAtUtc
                }).ToList()
            };
        }

        // 5. Latest build / test / git fail or failure query
        if (HasWord(lower, "builds?|built|tests?|fail|failed|failing|git|push|pushed|commits?"))
        {
            var matches = radarActivities
                .Where(a =>
                    (!lower.Contains("fail") || a.Status == DesktopActivityStatus.Failed) &&
                    (!lower.Contains("build") || a.Kind is DesktopActivityKind.Build or DesktopActivityKind.Compilation) &&
                    (!lower.Contains("test") || a.Kind == DesktopActivityKind.Tests) &&
                    (!HasWord(lower, "git|push|pushed|commits?") || a.Kind is DesktopActivityKind.GitCommit or DesktopActivityKind.GitPush or DesktopActivityKind.GitPull))
                .OrderByDescending(a => a.LastUpdatedAtUtc)
                .Take(6)
                .ToList();

            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = matches.Count > 0 ? $"{matches[0].DisplayBadge}: {matches[0].Title}" : "No matching build/git/test activity yet",
                Detail = matches.Count > 0 ? matches[0].Subtitle : "Try another word, or start a build or agent task.",
                ActionKind = "open_radar",
                Items = matches.Select(m => new QuickCommandResultItem
                {
                    Label = $"{m.DisplayBadge} · {m.Title}",
                    Detail = m.Subtitle,
                    TargetPath = string.IsNullOrWhiteSpace(m.TargetPath) ? m.ProjectDirectory : m.TargetPath,
                    ActionKind = string.IsNullOrWhiteSpace(m.ProjectDirectory) && string.IsNullOrWhiteSpace(m.TargetPath) ? "open_radar" : "open_path",
                    TimestampUtc = m.LastUpdatedAtUtc
                }).ToList()
            };
        }

        // 6. Clipboard preview query
        if (lower.Contains("clipboard") || lower.Contains("copied") || lower.Contains("clip"))
        {
            var entries = clipboardService?.GetRecentEntries(5) ?? Array.Empty<ClipboardPreviewEntry>();
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = clipboardService?.IsEnabled == true
                    ? (entries.Count > 0 ? $"Latest clip: {entries[0].Title}" : "Smart Clipboard is active (no clips captured yet)")
                    : "Smart Clipboard is currently disabled (opt-in for privacy)",
                Detail = entries.Count > 0 ? entries[0].SecondaryNote : "Enable Smart Clipboard in Settings to preview clips locally.",
                ActionKind = "open_clipboard",
                Items = entries.Select(c => new QuickCommandResultItem
                {
                    Label = $"{c.Kind}: {c.Title}",
                    Detail = c.SecondaryNote,
                    TimestampUtc = c.CapturedAtUtc
                }).ToList()
            };
        }

        // 7. Generic fallback search across Desktop Memory + Sessions + Projects
        var memoryHits = memoryService.Query(searchText: query, limit: 5);
        var projectMatch = agentSessions.FirstOrDefault(s =>
            s.ProjectName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            s.WorkingDirectory.Contains(query, StringComparison.OrdinalIgnoreCase));

        if (projectMatch != null)
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = $"Project {projectMatch.ProjectName} ({projectMatch.AgentDisplayName})",
                Detail = projectMatch.WorkingDirectory,
                ActionKind = string.IsNullOrWhiteSpace(projectMatch.WorkingDirectory) ? "open_agents" : "open_path",
                ActionTarget = projectMatch.WorkingDirectory,
                Items = memoryHits.Select(m => new QuickCommandResultItem
                {
                    Label = m.Title,
                    Detail = $"{m.ProjectName} · {m.Outcome}",
                    TargetPath = string.IsNullOrWhiteSpace(m.TargetPath) ? m.ProjectDirectory : m.TargetPath,
                    ActionKind = "open_path",
                    TimestampUtc = m.TimestampUtc
                }).ToList()
            };
        }

        if (memoryHits.Count > 0)
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = $"Found {memoryHits.Count} memory match(es) for \"{query}\"",
                Detail = memoryHits[0].Summary,
                ActionKind = "open_memory",
                Items = memoryHits.Select(m => new QuickCommandResultItem
                {
                    Label = m.Title,
                    Detail = $"{m.Category} · {m.Summary}",
                    TargetPath = string.IsNullOrWhiteSpace(m.TargetPath) ? m.ProjectDirectory : m.TargetPath,
                    ActionKind = string.IsNullOrWhiteSpace(m.TargetPath) && string.IsNullOrWhiteSpace(m.ProjectDirectory) ? "open_memory" : "open_path",
                    TimestampUtc = m.TimestampUtc
                }).ToList()
            };
        }

        // 8. Universal Launcher search across installed apps, files, modules, and Windows shortcuts
        var launcherHits = launcher?.Search(query, 6) ?? Array.Empty<LauncherEntry>();
        if (launcherHits.Count > 0)
        {
            return new QuickCommandResult
            {
                Query = query,
                Matched = true,
                Headline = launcherHits[0].Title,
                Detail = launcherHits[0].Subtitle,
                ActionKind = launcherHits[0].ActionKind,
                ActionTarget = launcherHits[0].TargetPath,
                Items = launcherHits.Select(h => new QuickCommandResultItem
                {
                    Label = h.Title,
                    Detail = h.Subtitle,
                    ActionKind = h.ActionKind,
                    TargetPath = h.TargetPath
                }).ToList()
            };
        }

        return new QuickCommandResult
        {
            Query = query,
            Matched = false,
            Headline = $"No matches for \"{query}\"",
            Detail = "Try: \"gpu temp\", \"last failed build\", \"recent downloads\", \"agents\", \"focus\", or a project name."
        };
    }

    private static IReadOnlyList<QuickCommandResultItem> BuildDefaultSuggestions(
        IReadOnlyList<AgentSession> sessions,
        IReadOnlyList<DesktopActivityEvent> radar,
        SystemMetricsSnapshot metrics)
    {
        var list = new List<QuickCommandResultItem>
        {
            new()
            {
                Label = "Check GPU & CPU telemetry",
                Detail = metrics.IsGpuAvailable
                    ? $"RTX/GPU {metrics.GpuPercent:F0}%{(metrics.IsGpuTemperatureAvailable ? $" · {metrics.GpuTemperatureCelsius:F0}°C" : "")}"
                    : $"CPU {metrics.CpuPercent:F0}% · RAM {metrics.RamPercent:F0}%",
                ActionKind = "open_system"
            },
            new()
            {
                Label = $"Active AI Agents ({sessions.Count(s => s.IsActive)})",
                Detail = sessions.FirstOrDefault()?.CurrentActivity ?? "View Codex, Claude Code & Antigravity status",
                ActionKind = "open_agents"
            },
            new()
            {
                Label = "Recent activity",
                Detail = radar.FirstOrDefault()?.Title ?? "Builds, tests, git pushes & downloads",
                ActionKind = "open_radar"
            },
            new()
            {
                Label = "Toggle Study Focus Mode",
                Detail = "Switch adaptive context to focus mode",
                ActionKind = "toggle_focus"
            }
        };

        return list;
    }

    private static bool HasWord(string text, string alternatives)
        => Regex.IsMatch(text, $@"\b(?:{alternatives})\b", RegexOptions.CultureInvariant);
}
