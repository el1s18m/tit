using Tit.Agent.Llm;

namespace Tit.Agent.Sessions;

/// <summary>Dialog state owned by the agent: slots, turns, step and trace. Not draft truth.</summary>
public sealed class AgentSession
{
    public required string Id { get; init; }
    public required long ClientId { get; init; }
    public string AccessToken { get; set; } = "";
    public string State { get; set; } = "IDLE";
    public string Step { get; set; } = "IDLE";
    public Dictionary<string, string?> Slots { get; } = new(StringComparer.Ordinal);
    public List<ChatMessage> Messages { get; } = [];
    public List<string> Trace { get; } = [];
    public string? ActiveDraftId { get; set; }
    public string? ActiveTokenId { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public void ResetStep() => Step = "IDLE";
}

public sealed class SessionStore
{
    private readonly Dictionary<string, AgentSession> _sessions = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public AgentSession Create(long clientId)
    {
        var session = new AgentSession
        {
            Id = Guid.NewGuid().ToString("N"),
            ClientId = clientId
        };

        lock (_gate)
        {
            _sessions[session.Id] = session;
        }

        return session;
    }

    public AgentSession? Get(string id)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(id, out var session) ? session : null;
        }
    }

    public AgentSession GetOrCreate(string id, long clientId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(id, out var existing))
                return existing;

            var session = new AgentSession { Id = id, ClientId = clientId };
            _sessions[id] = session;
            return session;
        }
    }
}
