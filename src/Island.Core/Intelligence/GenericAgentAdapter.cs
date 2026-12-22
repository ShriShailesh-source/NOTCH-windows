using System.Text.Json;

namespace Island.Core.Intelligence;

/// <summary>
/// Extensible fallback adapter enabling future coding agents or custom local integrations
/// to emit normalized events to ISLAND Intelligence without UI changes.
/// </summary>
public sealed class GenericAgentAdapter : IAgentAdapter
{
    public string AdapterId => "generic-custom";
    public AgentKind AgentKind => AgentKind.Custom;
    public string DisplayName => "Agent";

    public bool CanHandle(RawAgentBridgeEnvelope envelope) => true;

    public AgentEvent? Normalize(RawAgentBridgeEnvelope envelope)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(envelope.PayloadJson) ? "{}" : envelope.PayloadJson);
            var root = doc.RootElement;

            string agentName = AgentJsonHelper.GetString(root, "agent_name", "agent");
            if (string.IsNullOrWhiteSpace(agentName))
                agentName = string.IsNullOrWhiteSpace(envelope.Source) ? "Agent" : envelope.Source;

            string sessionId = AgentJsonHelper.GetString(root, "session_id", "id");
            if (string.IsNullOrWhiteSpace(sessionId))
                sessionId = $"{agentName.ToLowerInvariant()}-default";

            string cwd = AgentJsonHelper.GetString(root, "cwd", "working_directory");
            string project = AgentJsonHelper.GetString(root, "project_name");
            if (string.IsNullOrWhiteSpace(project))
                project = AgentJsonHelper.DeriveProjectName(cwd);

            string rawState = AgentJsonHelper.GetString(root, "state", "status");
            var state = Enum.TryParse<AgentActivityState>(rawState, true, out var parsed)
                ? parsed
                : AgentActivityState.Working;

            string summary = AgentJsonHelper.GetString(root, "summary", "message");
            if (string.IsNullOrWhiteSpace(summary))
                summary = string.IsNullOrWhiteSpace(envelope.HookEvent) ? "Working" : envelope.HookEvent;

            return new AgentEvent
            {
                Agent = AgentKind.Custom,
                AgentDisplayName = agentName,
                SessionId = sessionId,
                ProjectName = project,
                WorkingDirectory = cwd,
                EventType = string.IsNullOrWhiteSpace(envelope.HookEvent) ? "Event" : envelope.HookEvent,
                State = state,
                ToolName = AgentJsonHelper.GetString(root, "tool_name"),
                FilePath = AgentJsonHelper.SanitizePathOrText(AgentJsonHelper.GetString(root, "file_path"), 260),
                TaskSummary = AgentJsonHelper.SanitizePathOrText(summary, 160),
                ErrorMessage = AgentJsonHelper.SanitizePathOrText(AgentJsonHelper.GetString(root, "error"), 220),
                TimestampUtc = envelope.ReceivedUtc,
                IsSimulated = envelope.IsSimulated,
                ReportedProgressPercent = AgentJsonHelper.GetNullableDouble(root, "progress", "progress_percent", "percentage"),
                CompletedSteps = AgentJsonHelper.GetNullableInt(root, "completed_steps", "completedSteps"),
                TotalSteps = AgentJsonHelper.GetNullableInt(root, "total_steps", "totalSteps"),
                TaskTitle = AgentJsonHelper.SanitizePathOrText(AgentJsonHelper.GetString(root, "task_title", "taskTitle"), 72),
                ReportedRemainingMilestones = AgentJsonHelper.GetStringArray(root, "remaining_milestones", "remainingMilestones")
            };
        }
        catch
        {
            return null;
        }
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
            new(AgentActionKind.CopyErrorMessage, "Copy Error", session.LastErrorMessage, hasErr)
        };
    }
}
