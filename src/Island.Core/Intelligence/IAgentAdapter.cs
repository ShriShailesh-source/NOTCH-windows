namespace Island.Core.Intelligence;

public interface IAgentAdapter
{
    string AdapterId { get; }
    AgentKind AgentKind { get; }
    string DisplayName { get; }

    bool CanHandle(RawAgentBridgeEnvelope envelope);
    AgentEvent? Normalize(RawAgentBridgeEnvelope envelope);
    IReadOnlyList<AgentAction> GetSupportedActions(AgentSession session);
}
