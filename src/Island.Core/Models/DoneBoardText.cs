using Island.Core.Intelligence;

namespace Island.Core.Models;

/// <summary>The short agent names shown on the split-flap "Done" board.</summary>
public static class DoneBoardText
{
    public const string Done = "DONE";

    public static string NameFor(AgentKind? agent) => agent switch
    {
        AgentKind.ClaudeCode => "CLAUDE",
        AgentKind.OpenAICodex => "CODEX",
        AgentKind.Antigravity => "ANTIGRAVITY",
        AgentKind.ChatGPT => "CHATGPT",
        _ => "AGENT"
    };
}
