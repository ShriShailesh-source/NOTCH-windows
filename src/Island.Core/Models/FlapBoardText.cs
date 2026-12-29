using Island.Core.Intelligence;

namespace Island.Core.Models;

/// <summary>The words shown on the split-flap board.</summary>
public static class FlapBoardText
{
    public const string Done = "DONE";
    public const string NeedsYou = "NEEDS YOU";
    public const string TimesUp = "TIME'S UP";

    public static string NameFor(AgentKind? agent) => agent switch
    {
        AgentKind.ClaudeCode => "CLAUDE",
        AgentKind.OpenAICodex => "CODEX",
        AgentKind.Antigravity => "ANTIGRAVITY",
        AgentKind.ChatGPT => "CHATGPT",
        _ => "AGENT"
    };
}
