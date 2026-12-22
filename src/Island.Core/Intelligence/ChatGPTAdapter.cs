using System.Text.Json;

namespace Island.Core.Intelligence;

/// <summary>
/// Adapter for standalone ChatGPT coding-agent bridge events while preserving cross-provider
/// deduplication against OpenAI Codex desktop sessions.
/// </summary>
public sealed class ChatGPTAdapter : IAgentAdapter
{
    public string AdapterId => "openai-chatgpt";
    public AgentKind AgentKind => AgentKind.ChatGPT;
    public string DisplayName => "ChatGPT";

    public bool CanHandle(RawAgentBridgeEnvelope envelope)
        => string.Equals(envelope.Source, "chatgpt", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "chatgpt-desktop", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "chatgpt-agent", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "chatgpt-browser", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "chatgpt-web", StringComparison.OrdinalIgnoreCase);

    public AgentEvent? Normalize(RawAgentBridgeEnvelope envelope)
    {
        if (!CanHandle(envelope))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(envelope.PayloadJson) ? "{}" : envelope.PayloadJson);
            var root = doc.RootElement;

            bool isBrowserUi = string.Equals(envelope.Source, "chatgpt-browser", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(envelope.Source, "chatgpt-web", StringComparison.OrdinalIgnoreCase);

            string sessionId = AgentJsonHelper.GetString(root, "session_id", "conversation_id", "id");
            if (string.IsNullOrWhiteSpace(sessionId))
                sessionId = isBrowserUi ? "chatgpt-browser-default" : "chatgpt-default";

            // Only treat explicit codex_session_id / linked_codex_session_id as linked Codex sessions (never hijack generic thread_id).
            string linkedCodexId = isBrowserUi
                ? string.Empty
                : AgentJsonHelper.GetString(root, "codex_session_id", "linked_codex_session_id");
            string cwd = AgentJsonHelper.GetString(root, "cwd", "working_directory", "project_dir");
            string project = AgentJsonHelper.GetString(root, "project_name");
            if (string.IsNullOrWhiteSpace(project))
            {
                project = isBrowserUi
                    ? AgentJsonHelper.GetString(root, "browser", "sourceHost")
                    : AgentJsonHelper.DeriveProjectName(cwd);
            }
            if (string.IsNullOrWhiteSpace(project) && isBrowserUi)
                project = "Browser Session";

            string hookEvent = !string.IsNullOrWhiteSpace(envelope.HookEvent)
                ? envelope.HookEvent
                : AgentJsonHelper.GetString(root, "hook_event_name", "event", "type", "state");
            if (string.IsNullOrWhiteSpace(hookEvent))
                hookEvent = isBrowserUi ? "idle" : "Working";

            string toolName = AgentJsonHelper.GetString(root, "tool_name", "toolName");
            string filePath = AgentJsonHelper.GetString(root, "file_path", "path");
            string command = AgentJsonHelper.GetString(root, "command", "cmd");
            string message = AgentJsonHelper.GetString(root, "message", "summary", "reason");
            string errorMsg = AgentJsonHelper.GetString(root, "error", "error_message");
            string statusField = AgentJsonHelper.GetString(root, "status");

            bool failed = string.Equals(statusField, "failed", StringComparison.OrdinalIgnoreCase) ||
                          !string.IsNullOrWhiteSpace(errorMsg);
            bool? tabActive = null;
            if (root.TryGetProperty("tab_active", out var ta) || root.TryGetProperty("tabActive", out ta))
            {
                if (ta.ValueKind == JsonValueKind.True) tabActive = true;
                else if (ta.ValueKind == JsonValueKind.False) tabActive = false;
            }
            string conversationKey = AgentJsonHelper.GetString(root, "conversation_key", "conversationKey");

            var state = MapState(hookEvent, toolName, command, failed);
            string summary = state switch
            {
                AgentActivityState.Initialising => $"ChatGPT started coding on {project}",
                AgentActivityState.EditingFiles => string.IsNullOrWhiteSpace(filePath) ? "ChatGPT editing files" : $"ChatGPT editing {Path.GetFileName(filePath)}",
                AgentActivityState.ReadingFiles => string.IsNullOrWhiteSpace(filePath) ? "ChatGPT reading workspace" : $"ChatGPT reading {Path.GetFileName(filePath)}",
                AgentActivityState.RunningTests => "ChatGPT running tests",
                AgentActivityState.RunningCommands => AntigravityAdapter.DescribeCommandAction(command, false),
                AgentActivityState.Composing => "Composing prompt",
                AgentActivityState.Sending => "Sending message",
                AgentActivityState.Generating => "Conversation active",
                AgentActivityState.Idle => isBrowserUi ? "Conversation idle" : "Idle",
                AgentActivityState.WaitingForApproval => "ChatGPT waiting for approval",
                AgentActivityState.WaitingForUserInput => "ChatGPT waiting for input",
                AgentActivityState.Completed => isBrowserUi ? "Response completed" : "ChatGPT completed task",
                AgentActivityState.Failed => string.IsNullOrWhiteSpace(errorMsg) ? "ChatGPT encountered an error" : errorMsg,
                AgentActivityState.Disconnected => "ChatGPT session closed",
                _ => string.IsNullOrWhiteSpace(message) ? "ChatGPT active" : message
            };

            string explicitTitle = AgentJsonHelper.GetString(root, "task_title", "taskTitle");
            if (string.IsNullOrWhiteSpace(explicitTitle) && isBrowserUi)
            {
                explicitTitle = state switch
                {
                    AgentActivityState.Generating => "Generating response",
                    AgentActivityState.Sending => "Sending message",
                    AgentActivityState.Composing => "Composing prompt",
                    AgentActivityState.Completed => "Response completed",
                    AgentActivityState.Idle => "ChatGPT Present",
                    AgentActivityState.Failed => "Response error",
                    _ => "ChatGPT Browser"
                };
            }

            return new AgentEvent
            {
                Agent = AgentKind.ChatGPT,
                AgentDisplayName = DisplayName,
                SessionId = sessionId,
                LinkedSessionId = linkedCodexId,
                ProjectName = project,
                WorkingDirectory = cwd,
                EventType = isBrowserUi && !hookEvent.StartsWith("browser", StringComparison.OrdinalIgnoreCase)
                    ? $"browser:{hookEvent}"
                    : hookEvent,
                State = state,
                ToolName = toolName,
                FilePath = AgentJsonHelper.SanitizePathOrText(filePath, 260),
                CommandLine = AgentJsonHelper.SanitizePathOrText(command, 180),
                ApprovalRequired = state == AgentActivityState.WaitingForApproval,
                InputRequired = state == AgentActivityState.WaitingForUserInput,
                IsObserved = true,
                TaskSummary = AgentJsonHelper.SanitizePathOrText(summary, 160),
                ErrorMessage = AgentJsonHelper.SanitizePathOrText(errorMsg, 220),
                TimestampUtc = envelope.ReceivedUtc,
                IsSimulated = envelope.IsSimulated,
                // Never emit artificial progress for ChatGPT browser-UI conversation turns
                ReportedProgressPercent = isBrowserUi ? null : AgentJsonHelper.GetNullableDouble(root, "progress", "progress_percent", "percentage"),
                CompletedSteps = isBrowserUi ? null : AgentJsonHelper.GetNullableInt(root, "completed_steps", "completedSteps"),
                TotalSteps = isBrowserUi ? null : AgentJsonHelper.GetNullableInt(root, "total_steps", "totalSteps"),
                TaskTitle = AgentJsonHelper.SanitizePathOrText(explicitTitle, 72),
                ReportedRemainingMilestones = AgentJsonHelper.GetStringArray(root, "remaining_milestones", "remainingMilestones"),
                TabActive = tabActive,
                ConversationKey = AgentJsonHelper.SanitizePathOrText(conversationKey, 32)
            };
        }
        catch
        {
            return null;
        }
    }

    private static AgentActivityState MapState(string hookEvent, string toolName, string command, bool failed)
    {
        if (failed) return AgentActivityState.Failed;

        var ev = hookEvent.Trim().ToLowerInvariant();
        if (ev is "idle" or "page-open" or "tab-ready" or "present") return AgentActivityState.Idle;
        if (ev is "composing" or "typing") return AgentActivityState.Composing;
        if (ev is "sending" or "submitting") return AgentActivityState.Sending;
        if (ev is "generating" or "streaming" or "responding") return AgentActivityState.Generating;
        if (ev is "error") return AgentActivityState.Failed;
        if (ev is "sessionstart" or "task-started") return AgentActivityState.Initialising;
        if (ev is "sessionend" or "session-ended" or "disconnected") return AgentActivityState.Disconnected;
        if (ev is "stop" or "task-completed" or "turn-completed" or "completed" or "response-completed") return AgentActivityState.Completed;
        if (ev is "permissionrequest" or "approval-required") return AgentActivityState.WaitingForApproval;
        if (ev is "user-input-required" or "waiting") return AgentActivityState.WaitingForUserInput;

        var tool = toolName.Trim().ToLowerInvariant();
        if (tool is "edit" or "write" or "apply_patch") return AgentActivityState.EditingFiles;
        if (tool is "read" or "search" or "grep") return AgentActivityState.ReadingFiles;
        if (tool is "bash" or "powershell" or "shell" or "run_command")
            return AgentJsonHelper.LooksLikeTestCommand(command)
                ? AgentActivityState.RunningTests
                : AgentActivityState.RunningCommands;

        return AgentActivityState.Working;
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
            new(AgentActionKind.CopySessionInfo, "Copy Info", $"{session.AgentDisplayName} | {session.ProjectName} | {session.SessionId}", true),
            new(AgentActionKind.CopyErrorMessage, "Copy Error", session.LastErrorMessage, hasErr)
        };
    }
}
