using System.Text.Json;
using System.Text.RegularExpressions;

namespace Island.Core.Intelligence;

public sealed class ClaudeCodeAdapter : IAgentAdapter
{
    public string AdapterId => "claude-code";
    public AgentKind AgentKind => AgentKind.ClaudeCode;
    public string DisplayName => "Claude Code";

    public bool CanHandle(RawAgentBridgeEnvelope envelope)
        => string.Equals(envelope.Source, "claude", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "claude-code", StringComparison.OrdinalIgnoreCase);

    public AgentEvent? Normalize(RawAgentBridgeEnvelope envelope)
    {
        if (!CanHandle(envelope))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(envelope.PayloadJson) ? "{}" : envelope.PayloadJson);
            var root = doc.RootElement;

            string sessionId = AgentJsonHelper.GetString(root, "session_id", "sessionId");
            if (string.IsNullOrWhiteSpace(sessionId))
                sessionId = "claude-default";

            string cwd = AgentJsonHelper.GetString(root, "cwd", "project_dir", "working_directory");
            string project = AgentJsonHelper.GetString(root, "project_name");
            if (string.IsNullOrWhiteSpace(project))
                project = AgentJsonHelper.DeriveProjectName(cwd);

            string hookEvent = !string.IsNullOrWhiteSpace(envelope.HookEvent)
                ? envelope.HookEvent
                : AgentJsonHelper.GetString(root, "hook_event_name", "event", "type");
            if (string.IsNullOrWhiteSpace(hookEvent))
                hookEvent = "Working";

            string toolName = AgentJsonHelper.GetString(root, "tool_name", "toolName");
            string filePath = string.Empty;
            string commandSummary = string.Empty;

            if (root.TryGetProperty("tool_input", out var toolInput) && toolInput.ValueKind == JsonValueKind.Object)
            {
                filePath = AgentJsonHelper.GetString(toolInput, "file_path", "path", "target_file");
                commandSummary = AgentJsonHelper.GetString(toolInput, "command", "cmd");
            }
            if (string.IsNullOrWhiteSpace(filePath))
                filePath = AgentJsonHelper.GetString(root, "file_path", "path");

            string notifType = AgentJsonHelper.GetString(root, "notification_type");
            string message = AgentJsonHelper.GetString(root, "message", "reason", "error");
            string errorMsg = AgentJsonHelper.GetString(root, "error", "error_message");

            bool isToolFailure = false;
            string testOutcome = string.Empty;
            if (root.TryGetProperty("tool_response", out var toolResp) && toolResp.ValueKind == JsonValueKind.Object)
            {
                isToolFailure = AgentJsonHelper.GetBool(toolResp, "is_error", "interrupted");
                string exitCode = AgentJsonHelper.GetString(toolResp, "exit_code", "exitCode");
                if (int.TryParse(exitCode, out int code) && code != 0)
                {
                    isToolFailure = true;
                    if (AgentJsonHelper.LooksLikeTestCommand(commandSummary))
                        testOutcome = $"Failed (exit {code})";
                }
                else if (int.TryParse(exitCode, out int okCode) && okCode == 0 && AgentJsonHelper.LooksLikeTestCommand(commandSummary))
                {
                    testOutcome = "Passed";
                }
            }

            // Only checked for a question here; the reply text itself is never kept
            bool endsWithQuestion = hookEvent.Equals("Stop", StringComparison.OrdinalIgnoreCase) &&
                                    EndsWithQuestion(AgentJsonHelper.GetString(root, "last_assistant_message"));

            var state = MapState(hookEvent, toolName, commandSummary, notifType, isToolFailure, errorMsg);
            if (endsWithQuestion && state == AgentActivityState.Completed)
            {
                state = AgentActivityState.WaitingForUserInput;
                message = "Claude asked you a question";
            }
            string summary = BuildSummary(hookEvent, project, state, toolName, filePath, commandSummary, message);

            string taskTitle = AgentJsonHelper.SanitizePathOrText(AgentJsonHelper.GetString(root, "task_title", "taskTitle", "task_name"), 72);
            int? cSteps = AgentJsonHelper.GetNullableInt(root, "completed_steps", "completedSteps");
            int? tSteps = AgentJsonHelper.GetNullableInt(root, "total_steps", "totalSteps");
            var remMilestones = AgentJsonHelper.GetStringArray(root, "remaining_milestones", "remainingMilestones");
            if (!cSteps.HasValue &&
                (AgentJsonHelper.TryExtractStepsArray(root, out int? arrDone, out int? arrTotal, out string stepTitle, out var arrRem) ||
                 (root.TryGetProperty("tool_input", out var stepTi) &&
                  AgentJsonHelper.TryExtractStepsArray(stepTi, out arrDone, out arrTotal, out stepTitle, out arrRem))))
            {
                cSteps = arrDone;
                tSteps = arrTotal;
                if (string.IsNullOrWhiteSpace(taskTitle) && !string.IsNullOrWhiteSpace(stepTitle))
                    taskTitle = AgentJsonHelper.SanitizePathOrText(stepTitle, 72);
                if (remMilestones.Count == 0 && arrRem.Count > 0)
                    remMilestones = arrRem;
            }

            return new AgentEvent
            {
                Agent = AgentKind.ClaudeCode,
                AgentDisplayName = DisplayName,
                SessionId = sessionId,
                ProjectName = project,
                WorkingDirectory = cwd,
                EventType = hookEvent,
                State = state,
                ToolName = toolName,
                FilePath = AgentJsonHelper.SanitizePathOrText(filePath, 260),
                CommandLine = AgentJsonHelper.SanitizePathOrText(commandSummary, 180),
                ApprovalRequired = state == AgentActivityState.WaitingForApproval,
                InputRequired = state == AgentActivityState.WaitingForUserInput,
                IsIdleReminder = hookEvent.Equals("Notification", StringComparison.OrdinalIgnoreCase) &&
                                 notifType.Equals("idle_prompt", StringComparison.OrdinalIgnoreCase),
                IsObserved = true,
                TaskSummary = AgentJsonHelper.SanitizePathOrText(summary, 160),
                ErrorMessage = AgentJsonHelper.SanitizePathOrText(errorMsg, 220),
                TestOutcome = testOutcome,
                TimestampUtc = envelope.ReceivedUtc,
                IsSimulated = envelope.IsSimulated,
                ReportedProgressPercent = AgentJsonHelper.GetNullableDouble(root, "progress", "progress_percent", "percentage"),
                CompletedSteps = cSteps,
                TotalSteps = tSteps,
                TaskTitle = taskTitle,
                ReportedRemainingMilestones = remMilestones
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>True when the last paragraph of a reply asks something. Code blocks and quoted text do not count.</summary>
    internal static bool EndsWithQuestion(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
            return false;

        string text = Regex.Replace(reply.Replace("\r\n", "\n"), @"```.*?(```|\z)", string.Empty, RegexOptions.Singleline);
        string? last = Regex.Split(text, @"\n\s*\n")
            .Select(p => p.Trim())
            .LastOrDefault(p => p.Length > 0 && !p.StartsWith('>'));

        // A question mark inside a link or a word is not the end of a sentence
        return last is not null && Regex.IsMatch(last, @"[?？][""'”’)\]*_`]*(\s|$)");
    }

    private static AgentActivityState MapState(
        string hookEvent,
        string toolName,
        string command,
        string notifType,
        bool isToolFailure,
        string errorMsg)
    {
        if (!string.IsNullOrWhiteSpace(errorMsg) || isToolFailure)
            return AgentActivityState.Failed;

        var ev = hookEvent.Trim().ToLowerInvariant();
        if (ev is "sessionstart")
            return AgentActivityState.Initialising;
        if (ev is "sessionend")
            return AgentActivityState.Disconnected;
        if (ev is "stop" or "subagentstop")
            return AgentActivityState.Completed;
        if (ev is "posttoolusefailure")
            return AgentActivityState.Failed;
        // Claude asks its multiple-choice questions through this tool
        if (ev is "pretooluse" or "permissionrequest" && toolName.Equals("AskUserQuestion", StringComparison.OrdinalIgnoreCase))
            return AgentActivityState.WaitingForUserInput;
        if (ev is "permissionrequest")
            return AgentActivityState.WaitingForApproval;
        if (ev is "notification")
        {
            var nt = notifType.ToLowerInvariant();
            if (nt.Contains("permission"))
                return AgentActivityState.WaitingForApproval;
            if (nt.Contains("idle") || nt.Contains("input") || nt.Contains("elicitation"))
                return AgentActivityState.WaitingForUserInput;
            return AgentActivityState.Working;
        }

        if (ev is "userpromptsubmit")
            return AgentActivityState.Working;

        // PreToolUse / PostToolUse mapping
        var tool = toolName.Trim().ToLowerInvariant();
        if (tool is "read" or "glob" or "grep" or "ls" or "view_file" or "find_by_name")
            return AgentActivityState.ReadingFiles;
        if (tool is "edit" or "write" or "multiedit" or "notebookedit" or "write_to_file" or "replace_file_content")
            return AgentActivityState.EditingFiles;
        if (tool is "bash" or "powershell" or "run_command" or "shell")
            return AgentJsonHelper.LooksLikeTestCommand(command)
                ? AgentActivityState.RunningTests
                : AgentActivityState.RunningCommands;

        return AgentActivityState.Working;
    }

    private static string BuildSummary(
        string hookEvent,
        string project,
        AgentActivityState state,
        string toolName,
        string filePath,
        string command,
        string message)
    {
        string fileName = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetFileName(filePath);
        return state switch
        {
            AgentActivityState.Initialising => $"Claude Code started working on {project}",
            AgentActivityState.ReadingFiles => string.IsNullOrEmpty(fileName) ? "Claude is inspecting workspace files" : $"Claude is reading {fileName}",
            AgentActivityState.EditingFiles => string.IsNullOrEmpty(fileName) ? "Claude is editing files" : $"Claude is editing {fileName}",
            AgentActivityState.RunningTests => "Claude is running tests",
            AgentActivityState.RunningCommands => AntigravityAdapter.DescribeCommandAction(command, false),
            AgentActivityState.WaitingForApproval => string.IsNullOrWhiteSpace(message) ? "Claude is waiting for permission" : message,
            AgentActivityState.WaitingForUserInput => string.IsNullOrWhiteSpace(message) ? "Claude is waiting for input" : message,
            AgentActivityState.Completed => "Claude completed the requested task",
            AgentActivityState.Failed => string.IsNullOrWhiteSpace(message) ? $"Claude tool {toolName} failed" : message,
            AgentActivityState.Disconnected => "Claude session ended",
            _ => string.IsNullOrWhiteSpace(toolName) ? $"Claude: {hookEvent}" : $"Claude using {toolName}"
        };
    }

    public IReadOnlyList<AgentAction> GetSupportedActions(AgentSession session)
    {
        bool hasDir = !string.IsNullOrWhiteSpace(session.WorkingDirectory) && Directory.Exists(session.WorkingDirectory);
        bool hasFile = !string.IsNullOrWhiteSpace(session.ActiveFilePath) && File.Exists(session.ActiveFilePath);
        bool hasErr = !string.IsNullOrWhiteSpace(session.LastErrorMessage);
        string claudeExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");

        return new List<AgentAction>
        {
            new(AgentActionKind.OpenProjectDirectory, "Open Folder", session.WorkingDirectory, hasDir),
            new(AgentActionKind.OpenActiveFile, "Open File", session.ActiveFilePath, hasFile),
            new(AgentActionKind.OpenTerminal, "Terminal", session.WorkingDirectory, hasDir),
            new(AgentActionKind.OpenAgentApp, "Open CLI", claudeExe, File.Exists(claudeExe)),
            new(AgentActionKind.CopySessionInfo, "Copy Info", $"{session.AgentDisplayName} | {session.ProjectName} | {session.SessionId}", true),
            new(AgentActionKind.CopyErrorMessage, "Copy Error", session.LastErrorMessage, hasErr)
        };
    }
}
