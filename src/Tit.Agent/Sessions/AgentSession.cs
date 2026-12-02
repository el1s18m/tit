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

    /// <summary>Structured record of every turn: what was asked, done, found and missing.</summary>
    public List<Explain.TurnTrace> Turns { get; } = [];

    public void ResetStep() => Step = "IDLE";

    /// <summary>The latest turn that did real work (not a "почему?" question).</summary>
    public Explain.TurnTrace? LastScenarioTurn => Turns.LastOrDefault(t => !t.IsExplain);

    /// <summary>
    /// Turns of the current scenario, oldest first: the latest working turn plus the turns it
    /// continues (an answer to a clarifying question, a pending confirmation).
    /// </summary>
    public IReadOnlyList<Explain.TurnTrace> CurrentScenario()
    {
        var work = Turns.Where(t => !t.IsExplain).ToList();
        if (work.Count == 0)
            return [];

        var start = work.Count - 1;
        while (start > 0 && work[start].ContinuesPrevious)
            start--;

        return work.GetRange(start, work.Count - start);
    }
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
