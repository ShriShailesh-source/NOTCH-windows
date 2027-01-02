using System.Text.RegularExpressions;

namespace Island.Core.Intelligence;

/// <summary>
/// Deterministic event deduplicator, human-readable activity summarizer, milestone tracker,
/// and strict progress-invariant validator for AgentSession instances.
/// Never invents completion percentages, never displays 100% while active, and never uses project names as task titles.
/// </summary>
public static class AgentActivityAggregator
{
    private static readonly Regex FractionRegex = new(@"(?:\b(\d+)\s*(?:/|of)\s*(\d+)\s*(?:tests?|steps?|cases?|tasks?|files?|items?|passed)?\b|\[\s*(\d+)\s*/\s*(\d+)\s*\])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Resets per-turn progress &amp; activity fields cleanly when a new task begins on an existing session
    /// after a prior turn finished (prevents 100% or Completed carryover into new Working turns).
    /// </summary>
    public static void BeginNewTaskTurn(AgentSession session, DateTimeOffset startedUtc)
    {
        session.TurnIndex++;
        session.TaskStartedUtc = startedUtc;
        session.EndedUtc = null;
        session.CompletedAtUtc = null;
        session.ProgressPercent = null;
        session.CompletedSteps = null;
        session.TotalSteps = null;
        session.ProgressSource = "Indeterminate";
        session.EstimatedRemaining = null;
        session.CompletionEstimateText = "Completion time unavailable";
        session.TaskTitle = string.Empty;
        session.LastErrorMessage = string.Empty;
        session.TestOutcome = string.Empty;
        session.LastConcreteOperationKey = string.Empty;
        session.ConsecutivePlanningCount = 0;
        session.ConsecutiveSameOperationCount = 0;
        session.CompletedMilestones.Clear();
        session.RemainingMilestones.Clear();
        session.ReadFiles.Clear();
        session.ChangedFiles.Clear();
        session.RecentCommands.Clear();
        session.TestsExecuted.Clear();
    }

    public static bool ApplyAggregatedEvent(AgentSession session, AgentEvent ev, AgentActivityState previousState)
    {
        session.IsStale = false;
        session.LastMeaningfulEventUtc = ev.TimestampUtc;

        bool isGenericPlanning = IsGenericPlanningEvent(ev);
        string opKey = BuildOperationKey(ev);

        bool stateChanged = previousState != ev.State;
        bool sameOperation = !string.IsNullOrEmpty(opKey) &&
                             string.Equals(session.LastConcreteOperationKey, opKey, StringComparison.OrdinalIgnoreCase);

        if (isGenericPlanning)
        {
            session.ConsecutivePlanningCount++;
            session.ConsecutiveSameOperationCount = 0;
        }
        else
        {
            session.ConsecutivePlanningCount = 0;
            session.ConsecutiveSameOperationCount = sameOperation ? session.ConsecutiveSameOperationCount + 1 : 1;
            session.LastConcreteOperationKey = opKey;
        }

        // Track inspected and modified files cleanly
        if (!string.IsNullOrWhiteSpace(ev.FilePath))
        {
            if (ev.State == AgentActivityState.ReadingFiles &&
                !session.ReadFiles.Contains(ev.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                session.ReadFiles.Add(ev.FilePath);
                if (session.ReadFiles.Count > 30)
                    session.ReadFiles.RemoveAt(0);
            }
            else if (ev.State == AgentActivityState.EditingFiles &&
                     !session.ChangedFiles.Contains(ev.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                session.ChangedFiles.Add(ev.FilePath);
                if (session.ChangedFiles.Count > 30)
                    session.ChangedFiles.RemoveAt(0);
            }
        }

        // Track test runs executed in this turn
        if (ev.State == AgentActivityState.RunningTests || !string.IsNullOrWhiteSpace(ev.TestOutcome))
        {
            string testEntry = !string.IsNullOrWhiteSpace(ev.TestOutcome)
                ? (!string.IsNullOrWhiteSpace(ev.CommandLine)
                    ? $"{AntigravityAdapter.DescribeCommandAction(ev.CommandLine, true)} · {ev.TestOutcome}"
                    : $"Tests {ev.TestOutcome}")
                : AntigravityAdapter.DescribeCommandAction(ev.CommandLine, true);

            if (!session.TestsExecuted.Contains(testEntry, StringComparer.OrdinalIgnoreCase))
            {
                session.TestsExecuted.Add(testEntry);
                if (session.TestsExecuted.Count > 12)
                    session.TestsExecuted.RemoveAt(0);
            }
        }

        // Never use ProjectName as the task title! Use explicit TaskTitle/focus/step, or concrete operation workflow.
        session.TaskTitle = DeriveTaskTitle(session, ev);

        // Compute clear, real-time activity for "Currently:" (prioritizes concrete current tool action over generic labels)
        string currentAction = BuildCurrentActionLabel(ev, isGenericPlanning);
        session.LastActionLabel = currentAction;
        session.SummarizedActivity = BuildSummarizedActivity(session, ev, isGenericPlanning);
        session.CurrentActivity = currentAction;
        session.LastEventSummary = currentAction;

        UpdateMilestones(session, ev);
        UpdateProgressAndEstimate(session, ev);
        session.EnforceProgressInvariant();

        bool suppressAsRedundant = (isGenericPlanning && !stateChanged && session.ConsecutivePlanningCount > 1)
            || (!isGenericPlanning && sameOperation && !stateChanged && session.ConsecutiveSameOperationCount > 2 && string.IsNullOrWhiteSpace(ev.ErrorMessage) && string.IsNullOrWhiteSpace(ev.TestOutcome));

        if (suppressAsRedundant)
            session.RawEventsSuppressedCount++;

        return !suppressAsRedundant;
    }

    public static string NormalizeRawSummary(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Working";

        var t = raw.Trim();
        if (t.Contains("Thinking / planning next step", StringComparison.OrdinalIgnoreCase) ||
            t.Equals("PreInvocation", StringComparison.OrdinalIgnoreCase) ||
            t.Equals("PostInvocation", StringComparison.OrdinalIgnoreCase))
        {
            return "Planning next implementation step";
        }
        return t;
    }

    public static string SanitizeText(string? raw, int maxLen = 54)
        => AgentJsonHelper.SanitizePathOrText(raw ?? string.Empty, maxLen);

    private static bool IsGenericPlanningEvent(AgentEvent ev)
    {
        if (ev.State != AgentActivityState.Working)
            return false;

        if (!string.IsNullOrWhiteSpace(ev.FilePath) ||
            !string.IsNullOrWhiteSpace(ev.CommandLine) ||
            !string.IsNullOrWhiteSpace(ev.ErrorMessage) ||
            !string.IsNullOrWhiteSpace(ev.TestOutcome) ||
            !string.IsNullOrWhiteSpace(ev.TaskTitle))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(ev.ToolName)
            || ev.ToolName.Equals("update_focus", StringComparison.OrdinalIgnoreCase)
            || ev.ToolName.Equals("update_steps", StringComparison.OrdinalIgnoreCase)
            || ev.EventType.Equals("PreInvocation", StringComparison.OrdinalIgnoreCase)
            || ev.EventType.Equals("PostInvocation", StringComparison.OrdinalIgnoreCase)
            || ev.TaskSummary.Contains("Thinking / planning", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildOperationKey(AgentEvent ev)
    {
        if (!string.IsNullOrWhiteSpace(ev.CommandLine))
            return $"cmd:{ev.State}:{ev.CommandLine.Trim()}";
        if (!string.IsNullOrWhiteSpace(ev.FilePath))
            return $"file:{ev.State}:{ev.FilePath.Trim()}";
        return $"{ev.State}:{ev.ToolName}";
    }

    // Shown only until something better is known; the tests title would be wrong once they are over
    private const string StandInTitle = "Coding task";
    private const string TestsTitle = "Running tests";

    private static string DeriveTaskTitle(AgentSession session, AgentEvent ev)
    {
        // Priority 1: Genuine live TaskTitle (from update_focus, update_steps, or explicit payload)
        if (!string.IsNullOrWhiteSpace(ev.TaskTitle))
            return AgentJsonHelper.SanitizePathOrText(ev.TaskTitle, 72);

        // Priority 2: Keep an already-established meaningful task headline (never "Working in Project")
        if (!string.IsNullOrWhiteSpace(session.TaskTitle) &&
            !session.TaskTitle.StartsWith("Working in ", StringComparison.OrdinalIgnoreCase) &&
            session.TaskTitle is not (StandInTitle or TestsTitle) &&
            !session.TaskTitle.Contains("Activity unavailable", StringComparison.OrdinalIgnoreCase))
        {
            return session.TaskTitle;
        }

        // Priority 3: Derive clean workflow headline from actual action (NEVER project name alone)
        if (ev.State == AgentActivityState.RunningTests)
            return TestsTitle;

        if (!string.IsNullOrWhiteSpace(ev.CommandLine))
            return AntigravityAdapter.DescribeCommandAction(ev.CommandLine, isTest: false);

        if (ev.State == AgentActivityState.EditingFiles && !string.IsNullOrWhiteSpace(ev.FilePath))
            return $"Editing {Path.GetFileName(ev.FilePath)}";

        if (ev.State == AgentActivityState.ReadingFiles && !string.IsNullOrWhiteSpace(ev.FilePath))
            return $"Inspecting {Path.GetFileName(ev.FilePath)}";

        if (ev.State == AgentActivityState.WaitingForApproval)
            return "Awaiting Permission Approval";

        if (ev.State == AgentActivityState.WaitingForUserInput)
            return "Waiting for Input";

        return StandInTitle;
    }

    private static string BuildCurrentActionLabel(AgentEvent ev, bool isGenericPlanning)
    {
        string file = string.IsNullOrWhiteSpace(ev.FilePath) ? string.Empty : Path.GetFileName(ev.FilePath);

        return ev.State switch
        {
            AgentActivityState.WaitingForApproval => string.IsNullOrWhiteSpace(ev.CommandLine)
                ? "Awaiting permission to execute tool"
                : $"Awaiting permission: {AntigravityAdapter.DescribeCommandAction(ev.CommandLine, false)}",
            AgentActivityState.WaitingForUserInput => "Waiting for user input",
            AgentActivityState.Failed => string.IsNullOrWhiteSpace(ev.ErrorMessage) ? "Task failed" : AgentJsonHelper.SanitizePathOrText(ev.ErrorMessage, 68),
            AgentActivityState.Completed => string.IsNullOrWhiteSpace(ev.TestOutcome) ? "Task completed" : $"Completed · Tests {ev.TestOutcome}",
            AgentActivityState.Cancelled => "Task cancelled",
            AgentActivityState.RunningTests => !string.IsNullOrWhiteSpace(ev.TestOutcome)
                ? $"Tests {ev.TestOutcome}"
                : AntigravityAdapter.DescribeCommandAction(ev.CommandLine, true),
            AgentActivityState.RunningCommands => AntigravityAdapter.DescribeCommandAction(ev.CommandLine, false),
            AgentActivityState.EditingFiles => string.IsNullOrEmpty(file) ? "Editing workspace files" : $"Editing {file}",
            AgentActivityState.ReadingFiles => string.IsNullOrEmpty(file) ? "Inspecting workspace files" : $"Inspecting {file}",
            AgentActivityState.Initialising => "Initializing task",
            _ when isGenericPlanning => !string.IsNullOrWhiteSpace(ev.TaskTitle)
                ? AgentJsonHelper.SanitizePathOrText(ev.TaskTitle, 64)
                : "Planning next implementation step",
            _ => NormalizeRawSummary(ev.TaskSummary)
        };
    }

    private static string BuildSummarizedActivity(AgentSession session, AgentEvent ev, bool isGenericPlanning)
    {
        if (ev.State == AgentActivityState.EditingFiles && session.ChangedFiles.Count > 1)
            return $"Editing {session.ChangedFiles.Count} files";

        if (ev.State == AgentActivityState.ReadingFiles && session.ReadFiles.Count > 1)
            return $"Inspecting {session.ReadFiles.Count} files";

        if (isGenericPlanning)
            return "Planning next implementation step";

        if (ev.State == AgentActivityState.RunningCommands && session.ConsecutiveSameOperationCount > 1)
            return $"{session.LastActionLabel} ({session.ConsecutiveSameOperationCount} ops)";

        return session.LastActionLabel;
    }

    private static void UpdateMilestones(AgentSession session, AgentEvent ev)
    {
        static void AddUnique(List<string> list, string item)
        {
            if (!list.Contains(item, StringComparer.OrdinalIgnoreCase))
                list.Add(item);
        }

        if (session.CompletedMilestones.Count == 0 && ev.State != AgentActivityState.Discovered)
            AddUnique(session.CompletedMilestones, "Task started");

        if (session.ReadFiles.Count > 0)
            AddUnique(session.CompletedMilestones, session.ReadFiles.Count == 1 ? "Inspected workspace" : $"Inspected {session.ReadFiles.Count} files");

        if (session.ChangedFiles.Count > 0)
        {
            int editIdx = session.CompletedMilestones.FindIndex(m => m.StartsWith("Edited ", StringComparison.OrdinalIgnoreCase));
            string editText = session.ChangedFiles.Count == 1 ? "Edited 1 file" : $"Edited {session.ChangedFiles.Count} files";
            if (editIdx >= 0)
                session.CompletedMilestones[editIdx] = editText;
            else
                session.CompletedMilestones.Add(editText);
        }

        if (ev.State == AgentActivityState.RunningCommands && !string.IsNullOrWhiteSpace(ev.CommandLine))
        {
            if (ev.CommandLine.Contains("build", StringComparison.OrdinalIgnoreCase) || ev.CommandLine.Contains("publish", StringComparison.OrdinalIgnoreCase))
                AddUnique(session.CompletedMilestones, "Executed build");
            else
                AddUnique(session.CompletedMilestones, "Executed command");
        }

        if (!string.IsNullOrWhiteSpace(ev.TestOutcome))
            AddUnique(session.CompletedMilestones, $"Tests {ev.TestOutcome}");
        else if (ev.State == AgentActivityState.RunningTests)
            AddUnique(session.CompletedMilestones, "Running tests");

        if (ev.State == AgentActivityState.Completed)
            AddUnique(session.CompletedMilestones, "Completed");
        else if (ev.State == AgentActivityState.Failed)
            AddUnique(session.CompletedMilestones, "Encountered error");

        if (ev.ReportedRemainingMilestones.Count > 0)
        {
            session.RemainingMilestones.Clear();
            foreach (var rm in ev.ReportedRemainingMilestones)
            {
                if (!string.IsNullOrWhiteSpace(rm))
                    session.RemainingMilestones.Add(rm);
            }
        }
        else if (ev.State == AgentActivityState.Completed)
        {
            session.RemainingMilestones.Clear();
        }

        session.CurrentMilestone = session.CurrentActivity;
    }

    private static void UpdateProgressAndEstimate(AgentSession session, AgentEvent ev)
    {
        if (ev.State == AgentActivityState.Completed)
        {
            session.CompletedAtUtc ??= ev.TimestampUtc;
            session.ProgressPercent = 100.0;
            session.ProgressSource = "Completed";
            session.EstimatedRemaining = TimeSpan.Zero;
            session.CompletionEstimateText = $"Completed {ClockFormat.Short(ev.TimestampUtc.LocalDateTime)}";
            return;
        }

        if (ev.State is AgentActivityState.Failed or AgentActivityState.Cancelled or AgentActivityState.Disconnected)
        {
            session.CompletedAtUtc = null;
            session.ProgressPercent = null;
            session.ProgressSource = ev.State.ToString();
            session.EstimatedRemaining = null;
            session.CompletionEstimateText = ev.State == AgentActivityState.Failed ? "Failed" : "Completion time unavailable";
            return;
        }

        session.CompletedAtUtc = null;

        // 1. Explicit provider progress percentage (strictly < 100% while active!)
        if (ev.ReportedProgressPercent.HasValue)
        {
            double pct = Math.Clamp(ev.ReportedProgressPercent.Value, 0.0, 99.0);
            session.ProgressPercent = pct;
            session.CompletedSteps = ev.CompletedSteps ?? session.CompletedSteps;
            session.TotalSteps = ev.TotalSteps ?? session.TotalSteps;
            session.ProgressSource = "Reported progress";
        }
        // 2. Explicit completed / total step ratio (capped strictly < 100% until Stop confirms Completed)
        else if (ev.CompletedSteps.HasValue && ev.TotalSteps.HasValue && ev.TotalSteps.Value > 0)
        {
            int done = Math.Clamp(ev.CompletedSteps.Value, 0, ev.TotalSteps.Value);
            session.CompletedSteps = done;
            session.TotalSteps = ev.TotalSteps.Value;
            double pct = done * 100.0 / ev.TotalSteps.Value;
            session.ProgressPercent = done >= ev.TotalSteps.Value ? 99.0 : pct;
            session.ProgressSource = $"{done}/{ev.TotalSteps.Value} steps";
        }
        // 3. Real fraction inside TestOutcome or TaskSummary (e.g., "14/28 tests")
        else if (TryExtractDenominator($"{ev.TestOutcome} {ev.TaskSummary}", out int doneCount, out int totalCount))
        {
            session.CompletedSteps = doneCount;
            session.TotalSteps = totalCount;
            double pct = doneCount * 100.0 / totalCount;
            session.ProgressPercent = doneCount >= totalCount ? 99.0 : pct;
            session.ProgressSource = $"{doneCount}/{totalCount} steps";
        }

        // Compute conservative linear ETA ONLY when real progress > 5% (or >= 1 step done) with >= 5s observed elapsed time
        bool hasEnoughProgress = session.ProgressPercent is > 5.0 and < 100.0 ||
                                 (session.CompletedSteps is >= 1 && session.TotalSteps is > 1 && session.ProgressPercent is > 0.0 and < 100.0);
        if (hasEnoughProgress)
        {
            double elapsedSec = (ev.TimestampUtc - session.TaskStartedUtc).TotalSeconds;
            if (elapsedSec >= 5.0)
            {
                double remainingSec = elapsedSec * ((100.0 - session.ProgressPercent!.Value) / session.ProgressPercent.Value);
                if (remainingSec > 0 && remainingSec < 14400)
                {
                    var eta = TimeSpan.FromSeconds(remainingSec);
                    session.EstimatedRemaining = eta;
                    session.CompletionEstimateText = $"~{DownloadItem.FormatEta(eta)} remaining (est.)";
                    return;
                }
            }
        }

        session.EstimatedRemaining = null;
        session.CompletionEstimateText = "Completion time unavailable";
    }

    private static bool TryExtractDenominator(string text, out int done, out int total)
    {
        done = 0;
        total = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var m = FractionRegex.Match(text);
        if (!m.Success)
            return false;

        string gDone = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value;
        string gTotal = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[4].Value;
        if (int.TryParse(gDone, out done) &&
            int.TryParse(gTotal, out total) &&
            total > 0 &&
            done >= 0 &&
            done <= total)
        {
            return true;
        }
        return false;
    }
}
