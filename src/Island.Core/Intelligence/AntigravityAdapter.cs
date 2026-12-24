using System.Text.Json;

namespace Island.Core.Intelligence;

/// <summary>
/// Normalizes official Google Antigravity global hooks (~/.gemini/config/hooks.json)
/// using documented camelCase stdin contracts without accessing private prompt contents.
/// </summary>
public sealed class AntigravityAdapter : IAgentAdapter
{
    public string AdapterId => "google-antigravity";
    public AgentKind AgentKind => AgentKind.Antigravity;
    public string DisplayName => "Antigravity";

    public bool CanHandle(RawAgentBridgeEnvelope envelope)
        => string.Equals(envelope.Source, "antigravity", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "agy", StringComparison.OrdinalIgnoreCase)
        || string.Equals(envelope.Source, "google-antigravity", StringComparison.OrdinalIgnoreCase);

    public AgentEvent? Normalize(RawAgentBridgeEnvelope envelope)
    {
        if (!CanHandle(envelope))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(envelope.PayloadJson) ? "{}" : envelope.PayloadJson);
            var root = doc.RootElement;

            string sessionId = AgentJsonHelper.GetString(root, "conversationId", "session_id", "sessionId");
            if (string.IsNullOrWhiteSpace(sessionId))
                sessionId = "antigravity-default";

            string cwd = AgentJsonHelper.GetString(root, "cwd", "working_directory");
            if (string.IsNullOrWhiteSpace(cwd))
                cwd = AgentJsonHelper.GetFirstStringInArray(root, "workspacePaths");

            string project = AgentJsonHelper.GetString(root, "project_name", "projectName");
            if (string.IsNullOrWhiteSpace(project))
                project = AgentJsonHelper.DeriveProjectName(cwd);

            string hookEvent = !string.IsNullOrWhiteSpace(envelope.HookEvent)
                ? envelope.HookEvent
                : AgentJsonHelper.GetString(root, "hookEventName", "hook_event_name", "event");
            if (string.IsNullOrWhiteSpace(hookEvent))
                hookEvent = "Working";

            string modelName = AgentJsonHelper.GetString(root, "modelName", "model");
            string errorMsg = AgentJsonHelper.GetString(root, "error", "errorMessage");
            string terminationReason = AgentJsonHelper.GetString(root, "terminationReason");
            bool fullyIdle = AgentJsonHelper.GetBool(root, "fullyIdle");

            string toolName = string.Empty;
            string filePath = string.Empty;
            string commandLine = string.Empty;
            string focusTitle = string.Empty;
            int? stepsDone = null;
            int? stepsTotal = null;
            string inProgressStepTitle = string.Empty;
            var remainingStepTitles = new List<string>();

            if (root.TryGetProperty("toolCall", out var toolCall) && toolCall.ValueKind == JsonValueKind.Object)
            {
                toolName = AgentJsonHelper.GetString(toolCall, "name");
                if (toolCall.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Object)
                {
                    filePath = AgentJsonHelper.GetString(args, "TargetFile", "Path", "AbsolutePath", "SearchDirectory", "file_path");
                    commandLine = AgentJsonHelper.GetString(args, "CommandLine", "command");
                    focusTitle = AgentJsonHelper.GetString(args, "focus");

                    if (toolName.Equals("update_steps", StringComparison.OrdinalIgnoreCase) &&
                        args.TryGetProperty("steps", out var stepsArr) &&
                        stepsArr.ValueKind == JsonValueKind.Array)
                    {
                        int done = 0;
                        int total = 0;
                        foreach (var stItem in stepsArr.EnumerateArray())
                        {
                            if (stItem.ValueKind != JsonValueKind.Object) continue;
                            string title = AgentJsonHelper.GetString(stItem, "title");
                            string stStatus = AgentJsonHelper.GetString(stItem, "status").ToLowerInvariant();
                            total++;
                            if (stStatus is "done" or "skipped")
                                done++;
                            else if (stStatus == "in_progress" && string.IsNullOrWhiteSpace(inProgressStepTitle))
                                inProgressStepTitle = title;
                            else if (stStatus == "pending" && !string.IsNullOrWhiteSpace(title))
                                remainingStepTitles.Add(title);
                        }
                        if (total > 0)
                        {
                            // Keep in-progress work strictly below 100% until Stop confirms completion
                            stepsDone = done >= total ? total - 1 : done;
                            stepsTotal = total;
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(toolName))
                toolName = AgentJsonHelper.GetString(root, "tool_name", "toolName");

            string testOutcome = string.Empty;
            bool failed = !string.IsNullOrWhiteSpace(errorMsg) ||
                          string.Equals(terminationReason, "ERROR", StringComparison.OrdinalIgnoreCase);

            if (string.Equals(hookEvent, "PostToolUse", StringComparison.OrdinalIgnoreCase) &&
                AgentJsonHelper.LooksLikeTestCommand(commandLine))
            {
                testOutcome = failed ? "Failed" : "Passed";
            }

            var state = MapState(hookEvent, toolName, commandLine, terminationReason, failed, fullyIdle);
            string resolvedTaskTitle = !string.IsNullOrWhiteSpace(focusTitle)
                ? focusTitle
                : (!string.IsNullOrWhiteSpace(inProgressStepTitle)
                    ? inProgressStepTitle
                    : AgentJsonHelper.GetString(root, "taskTitle", "task_title", "taskName"));

            string summary = BuildSummary(state, project, toolName, filePath, commandLine, errorMsg, terminationReason, focusTitle, inProgressStepTitle);

            return new AgentEvent
            {
                Agent = AgentKind.Antigravity,
                AgentDisplayName = DisplayName,
                SessionId = sessionId,
                ProjectName = project,
                WorkingDirectory = cwd,
                EventType = hookEvent,
                State = state,
                ToolName = toolName,
                FilePath = AgentJsonHelper.SanitizePathOrText(filePath, 260),
                CommandLine = AgentJsonHelper.SanitizePathOrText(commandLine, 180),
                ModelName = AgentJsonHelper.SanitizePathOrText(modelName, 60),
                ApprovalRequired = state == AgentActivityState.WaitingForApproval,
                InputRequired = state == AgentActivityState.WaitingForUserInput,
                IsObserved = true,
                TaskSummary = AgentJsonHelper.SanitizePathOrText(summary, 160),
                ErrorMessage = AgentJsonHelper.SanitizePathOrText(errorMsg, 220),
                TestOutcome = testOutcome,
                TimestampUtc = envelope.ReceivedUtc,
                IsSimulated = envelope.IsSimulated,
                ReportedProgressPercent = AgentJsonHelper.GetNullableDouble(root, "progress", "progressPercent", "percentage"),
                CompletedSteps = stepsDone ?? AgentJsonHelper.GetNullableInt(root, "completedSteps", "completed_steps"),
                TotalSteps = stepsTotal ?? AgentJsonHelper.GetNullableInt(root, "totalSteps", "total_steps"),
                TaskTitle = AgentJsonHelper.SanitizePathOrText(resolvedTaskTitle, 72),
                ReportedRemainingMilestones = remainingStepTitles.Count > 0
                    ? remainingStepTitles
                    : AgentJsonHelper.GetStringArray(root, "remainingMilestones", "remaining_milestones")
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
        string commandLine,
        string terminationReason,
        bool failed,
        bool fullyIdle)
    {
        if (string.Equals(terminationReason, "USER_CANCELED", StringComparison.OrdinalIgnoreCase))
            return AgentActivityState.Cancelled;

        if (failed)
            return AgentActivityState.Failed;

        var ev = hookEvent.Trim().ToLowerInvariant();
        if (ev is "sessionstart")
            return AgentActivityState.Initialising;
        if (ev is "stop")
            return AgentActivityState.Completed;
        if (ev is "permissionrequest")
            return AgentActivityState.WaitingForApproval;
        if (ev is "preinvocation" or "postinvocation")
            return AgentActivityState.Working;

        var tool = toolName.Trim().ToLowerInvariant();
        if (tool is "write_to_file" or "replace_file_content" or "multi_replace_file_content" or "edit_file" or "write_file" or "edit" or "write")
            return AgentActivityState.EditingFiles;
        if (tool is "view_file" or "view_file_outline" or "view_code_item" or "find_by_name" or "grep_search" or "list_dir" or "read_file")
            return AgentActivityState.ReadingFiles;
        if (tool is "run_command" or "command_status" or "send_command_input")
            return AgentJsonHelper.LooksLikeTestCommand(commandLine)
                ? AgentActivityState.RunningTests
                : AgentActivityState.RunningCommands;

        return fullyIdle ? AgentActivityState.Completed : AgentActivityState.Working;
    }

    private static string BuildSummary(
        AgentActivityState state,
        string project,
        string toolName,
        string filePath,
        string commandLine,
        string errorMsg,
        string terminationReason,
        string focusTitle,
        string inProgressStepTitle)
    {
        if (!string.IsNullOrWhiteSpace(focusTitle) && toolName.Equals("update_focus", StringComparison.OrdinalIgnoreCase))
            return AgentJsonHelper.SanitizePathOrText(focusTitle, 72);
        if (!string.IsNullOrWhiteSpace(inProgressStepTitle) && toolName.Equals("update_steps", StringComparison.OrdinalIgnoreCase))
            return AgentJsonHelper.SanitizePathOrText(inProgressStepTitle, 72);

        string fileName = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetFileName(filePath);
        return state switch
        {
            AgentActivityState.Initialising => $"Started working on {project}",
            AgentActivityState.ReadingFiles => string.IsNullOrEmpty(fileName) ? "Inspecting workspace files" : $"Inspecting {fileName}",
            AgentActivityState.EditingFiles => string.IsNullOrEmpty(fileName) ? "Editing workspace files" : $"Editing {fileName}",
            AgentActivityState.RunningTests => DescribeCommandAction(commandLine, isTest: true),
            AgentActivityState.RunningCommands => DescribeCommandAction(commandLine, isTest: false),
            AgentActivityState.WaitingForApproval => "Waiting for permission approval",
            AgentActivityState.WaitingForUserInput => "Waiting for your input",
            AgentActivityState.Completed => "Completed task",
            AgentActivityState.Cancelled => "Task cancelled",
            AgentActivityState.Failed => string.IsNullOrWhiteSpace(errorMsg) ? $"Failed ({terminationReason})" : errorMsg,
            _ => "Planning next implementation step"
        };
    }

    public static string DescribeCommandAction(string commandLine, bool isTest = false)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return isTest ? "Running backend tests" : "Executing command";

        var lower = commandLine.ToLowerInvariant();
        if (isTest || AgentJsonHelper.LooksLikeTestCommand(commandLine))
        {
            if (lower.Contains("dotnet test")) return "Executing dotnet test";
            if (lower.Contains("pytest")) return "Executing pytest";
            if (lower.Contains("npm test") || lower.Contains("pnpm test") || lower.Contains("vitest") || lower.Contains("jest"))
                return "Running JavaScript tests";
            return "Running automated tests";
        }

        if (lower.Contains("dotnet publish")) return "Building release package";
        if (lower.Contains("dotnet build") || lower.Contains("msbuild") || lower.Contains("vite build") || lower.Contains("npm run build"))
            return "Building project";
        if (lower.Contains("install-island") || lower.Contains("msiexec"))
            return "Installing application package";
        if (lower.Contains("get-content") || lower.Contains("select-string") || lower.Contains("get-process") || lower.Contains("win32_process"))
            return "Inspecting runtime logs & processes";
        if (lower.Contains("--qa-render") || lower.Contains("--qa-verify-ui") || lower.Contains("--qa-profile"))
            return "Running UI visual QA & profiler";
        if (lower.Contains("git status") || lower.Contains("git diff") || lower.Contains("git log"))
            return "Checking git repository status";
        if (lower.Contains("git commit") || lower.Contains("git push"))
            return "Updating git repository";

        var firstToken = commandLine.Trim().Split(new[] { ' ', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        firstToken = firstToken.Trim('"', '\'', '&');

        // PowerShell scripts often open with a variable, bracket or "if": name the real cmdlet instead
        if (firstToken.Length > 0 && (!char.IsLetter(firstToken[0]) && firstToken[0] is '$' or '(' or '[' or '{' or '@' ||
                                      firstToken.Equals("if", StringComparison.OrdinalIgnoreCase)))
        {
            var cmdlet = System.Text.RegularExpressions.Regex.Match(commandLine,
                @"\b(New|Set|Add|Remove|Copy|Move|Rename|Out|Start|Stop|Invoke|Write)-[A-Za-z]+");
            return cmdlet.Success ? $"Running {cmdlet.Value}" : "Running a command";
        }

        return string.IsNullOrWhiteSpace(firstToken) || firstToken.Length > 28
            ? "Executing terminal command"
            : $"Running {firstToken}";
    }

    public static string? FindExecutablePath()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Antigravity",
            "Antigravity.exe");
        return File.Exists(path) ? path : null;
    }

    public IReadOnlyList<AgentAction> GetSupportedActions(AgentSession session)
    {
        bool hasDir = !string.IsNullOrWhiteSpace(session.WorkingDirectory) && Directory.Exists(session.WorkingDirectory);
        bool hasFile = !string.IsNullOrWhiteSpace(session.ActiveFilePath) && File.Exists(session.ActiveFilePath);
        bool hasErr = !string.IsNullOrWhiteSpace(session.LastErrorMessage);
        var exe = FindExecutablePath();

        return new List<AgentAction>
        {
            new(AgentActionKind.OpenProjectDirectory, "Open Folder", session.WorkingDirectory, hasDir),
            new(AgentActionKind.OpenActiveFile, "Open File", session.ActiveFilePath, hasFile),
            new(AgentActionKind.OpenTerminal, "Terminal", session.WorkingDirectory, hasDir),
            new(AgentActionKind.OpenAgentApp, "Open App", exe ?? string.Empty, exe is not null),
            new(AgentActionKind.CopySessionInfo, "Copy Info", $"{session.AgentDisplayName} | {session.ProjectName} | {session.SessionId}", true),
            new(AgentActionKind.CopyErrorMessage, "Copy Error", session.LastErrorMessage, hasErr)
        };
    }
}
