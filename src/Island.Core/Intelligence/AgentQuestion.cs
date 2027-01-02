using System.Globalization;
using System.Text.Json;

namespace Island.Core.Intelligence;

/// <summary>An agent asking if it may do something, while it still waits to hear from ISLAND.
/// The agent asks in its own window at the same time, and the first answer counts.</summary>
public sealed class AgentQuestion
{
    private static readonly string[] CommandParts = ["command", "description", "timeout", "run_in_background", "dangerouslyDisableSandbox"];

    private readonly TaskCompletionSource<bool?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public required string Title { get; init; }
    /// <summary>Exactly what would be allowed, never shortened.</summary>
    public required string Detail { get; init; }
    /// <summary>The helper agent that asks, or empty for the main one.</summary>
    public string Asker { get; init; } = string.Empty;
    public Guid Id { get; } = Guid.NewGuid();
    public bool IsOpen => !_answer.Task.IsCompleted;

    /// <summary>True to allow, false to refuse, null when ISLAND has nothing to say.</summary>
    public Task<bool?> Answer => _answer.Task;

    public event EventHandler? Closed;

    public bool Reply(bool allow) => Close(allow);
    public void Withdraw() => Close(null);

    private bool Close(bool? answer)
    {
        if (!_answer.TrySetResult(answer))
            return false;
        Closed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Null unless a few words can show all there is to agree to. Anything else is answered in the agent's own window.</summary>
    public static AgentQuestion? From(RawAgentBridgeEnvelope envelope)
    {
        if (!envelope.Source.Equals("claude", StringComparison.OrdinalIgnoreCase) || envelope.HookEvent != "PermissionRequest")
            return null;
        try
        {
            using var json = JsonDocument.Parse(envelope.PayloadJson);
            var root = json.RootElement;
            if (!root.TryGetProperty("tool_input", out var input) || input.ValueKind != JsonValueKind.Object)
                return null;

            string tool = Text(root, "tool_name");
            bool outsideSandbox = input.TryGetProperty("dangerouslyDisableSandbox", out var free) && free.ValueKind != JsonValueKind.False;
            bool onlyKnownParts = input.EnumerateObject().All(p => CommandParts.Contains(p.Name));
            (string title, string detail) = tool switch
            {
                "Bash" or "PowerShell" when onlyKnownParts && !outsideSandbox => ("Run this command?", Text(input, "command")),
                "Edit" or "MultiEdit" or "Write" => ("Change this file?", Text(input, "file_path")),
                "NotebookEdit" => ("Change this file?", Text(input, "notebook_path")),
                "Read" => ("Read this file?", Text(input, "file_path")),
                "WebFetch" => ("Open this web page?", Text(input, "url")),
                _ => (string.Empty, string.Empty)
            };
            return detail.Trim().Length == 0 || !IsPlain(detail) ? null
                : new AgentQuestion { Title = title, Detail = detail.Replace("\r\n", "\n"), Asker = Text(root, "agent_id") };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Invisible characters could make a command look like another one
    private static bool IsPlain(string text) => text.Replace("\r\n", "\n").EnumerateRunes().All(r => r.Value is '\n' or '\t'
        || System.Text.Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
        && (r.Value == ' ' || !System.Text.Rune.IsWhiteSpace(r)));

    private static string Text(JsonElement from, string name)
        => from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}
