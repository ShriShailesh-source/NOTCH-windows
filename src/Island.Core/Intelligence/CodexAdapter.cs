using System.Text.Json;

namespace Island.Core.Intelligence;

public sealed class CodexAdapter : IAgentAdapter
{
    public string AdapterId => "openai-codex";
    public AgentKind AgentKind => AgentKind.OpenAICodex;
    public string DisplayName => "OpenAI Codex";

    public bool CanHandle(RawAgentBridgeEnvelope envelope)
        => string.Equals(envelope.Source, "codex", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "openai-codex", StringComparison.OrdinalIgnoreCase);

    public AgentEvent? Normalize(RawAgentBridgeEnvelope envelope)
    {
        if (!CanHandle(envelope))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(envelope.PayloadJson) ? "{}" : envelope.PayloadJson);
            var root = doc.RootElement;

            string sessionId = AgentJsonHelper.GetString(root, "session_id", "thread-id", "thread_id", "turn-id", "id");
            if (string.IsNullOrWhiteSpace(sessionId))
                sessionId = "codex-default";

            string cwd = AgentJsonHelper.GetString(root, "cwd", "working_directory", "project_dir");
            string project = AgentJsonHelper.GetString(root, "project_name");
            if (string.IsNullOrWhiteSpace(project))
                project = AgentJsonHelper.DeriveProjectName(cwd);

            string hookEvent = !string.IsNullOrWhiteSpace(envelope.HookEvent)
                ? envelope.HookEvent
                : AgentJsonHelper.GetString(root, "hook_event_name", "type", "event");
            if (string.IsNullOrWhiteSpace(hookEvent))
                hookEvent = "Working";

            string toolName = AgentJsonHelper.GetString(root, "tool_name", "toolName");
            string filePath = AgentJsonHelper.GetString(root, "file_path", "path");
            string command = AgentJsonHelper.GetString(root, "command", "cmd");

            if (root.TryGetProperty("tool_input", out var ti) && ti.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrWhiteSpace(filePath))
                    filePath = AgentJsonHelper.GetString(ti, "file_path", "path");
                if (string.IsNullOrWhiteSpace(command))
                    command = AgentJsonHelper.GetString(ti, "command", "cmd");
            }

            string message = AgentJsonHelper.GetString(root, "message", "last-assistant-message", "reason");
            string errorMsg = AgentJsonHelper.GetString(root, "error", "error_message");
            string statusField = AgentJsonHelper.GetString(root, "status");
            bool failed = string.Equals(statusField, "failed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(hookEvent, "task-failed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(hookEvent, "PostToolUseFailure", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(errorMsg);

            string testOutcome = string.Empty;
            if (root.TryGetProperty("tool_response", out var tr) && tr.ValueKind == JsonValueKind.Object)
            {
                string exitCode = AgentJsonHelper.GetString(tr, "exit_code", "exitCode");
                if (int.TryParse(exitCode, out int code) && code != 0)
                {
                    failed = true;
                    if (AgentJsonHelper.LooksLikeTestCommand(command))
                        testOutcome = $"Failed (exit {code})";
                }
                else if (int.TryParse(exitCode, out int okCode) && okCode == 0 && AgentJsonHelper.LooksLikeTestCommand(command))
                {
                    testOutcome = "Passed";
                }
            }

            var state = MapState(hookEvent, toolName, command, failed, statusField);
            string summary = BuildSummary(state, toolName, filePath, command, message);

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
                Agent = AgentKind.OpenAICodex,
                AgentDisplayName = DisplayName,
                SessionId = sessionId,
                ProjectName = project,
                WorkingDirectory = cwd,
                EventType = hookEvent,
                State = state,
                ToolName = toolName,
                FilePath = AgentJsonHelper.SanitizePathOrText(filePath, 260),
                CommandLine = AgentJsonHelper.SanitizePathOrText(command, 180),
                ApprovalRequired = state == AgentActivityState.WaitingForApproval,
                InputRequired = state == AgentActivityState.WaitingForUserInput,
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

    private static AgentActivityState MapState(
        string hookEvent,
        string toolName,
        string command,
        bool failed,
        string statusField)
    {
        if (failed)
            return AgentActivityState.Failed;

        var ev = hookEvent.Trim().ToLowerInvariant();
        if (ev is "sessionstart" or "task-started")
            return AgentActivityState.Initialising;
        if (ev is "sessionend" or "session-ended")
            return AgentActivityState.Disconnected;
        if (ev is "stop" or "agent-turn-complete" or "task-completed")
            return AgentActivityState.Completed;
        if (ev is "permissionrequest" or "approval-required")
            return AgentActivityState.WaitingForApproval;
        if (ev is "agent-waiting" or "user-input-required")
            return AgentActivityState.WaitingForUserInput;
        if (string.Equals(statusField, "cancelled", StringComparison.OrdinalIgnoreCase))
            return AgentActivityState.Cancelled;

        var tool = toolName.Trim().ToLowerInvariant();
        if (tool is "apply_patch" or "write" or "edit" or "write_file" or "patch")
            return AgentActivityState.EditingFiles;
        if (tool is "read" or "read_file" or "view_image" or "search" or "grep" or "glob")
            return AgentActivityState.ReadingFiles;
        if (tool is "bash" or "shell" or "powershell" or "exec_command")
            return AgentJsonHelper.LooksLikeTestCommand(command)
                ? AgentActivityState.RunningTests
                : AgentActivityState.RunningCommands;

        return AgentActivityState.Working;
    }

    private static string BuildSummary(
        AgentActivityState state,
        string toolName,
        string filePath,
        string command,
        string message)
    {
        string fileName = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetFileName(filePath);
        return state switch
        {
            AgentActivityState.Initialising => "Codex task started",
            AgentActivityState.ReadingFiles => string.IsNullOrEmpty(fileName) ? "Inspecting files" : $"Reading {fileName}",
            AgentActivityState.EditingFiles => string.IsNullOrEmpty(fileName) ? "Applying patch" : $"Editing {fileName}",
            AgentActivityState.RunningTests => "Running tests",
            AgentActivityState.RunningCommands => AntigravityAdapter.DescribeCommandAction(command, false),
            AgentActivityState.WaitingForApproval => "Approval required",
            AgentActivityState.WaitingForUserInput => "Waiting for input",
            AgentActivityState.Completed => string.IsNullOrWhiteSpace(message)
                ? "Turn complete"
                : AgentJsonHelper.SanitizePathOrText(message, 72),
            AgentActivityState.Failed => string.IsNullOrWhiteSpace(message) ? "Task failed" : message,
            AgentActivityState.Disconnected => "Session ended",
            _ => string.IsNullOrWhiteSpace(toolName) ? "Working" : $"Using {toolName}"
        };
    }

    public IReadOnlyList<AgentAction> GetSupportedActions(AgentSession session)
    {
        bool hasDir = !string.IsNullOrWhiteSpace(session.WorkingDirectory) && Directory.Exists(session.WorkingDirectory);
        bool hasFile = !string.IsNullOrWhiteSpace(session.ActiveFilePath) && File.Exists(session.ActiveFilePath);
        bool hasErr = !string.IsNullOrWhiteSpace(session.LastErrorMessage);

        return new List<AgentAction>
        {
            new(AgentActionKind.OpenProjectDirectory, "Open Folder", session.WorkingDirectory, hasDir),
            new(AgentActionKind.OpenActiveFile, "Open File", session.ActiveFilePath, hasFile),
            new(AgentActionKind.OpenTerminal, "Terminal", session.WorkingDirectory, hasDir),
            new(AgentActionKind.CopySessionInfo, "Copy Info", $"{session.AgentDisplayName} | {session.ProjectName} | {session.SessionId}", true),
            new(AgentActionKind.CopyErrorMessage, "Copy Error", session.LastErrorMessage, hasErr)
        };
    }
}
