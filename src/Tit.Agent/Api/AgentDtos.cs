using Tit.Agent.Llm;

namespace Tit.Agent.Api;

public sealed record SessionCreateResponse(string SessionId, long ClientId, DateTimeOffset ExpiresAt);

public sealed record MessageRequest(string? Text);

public sealed record MessageResponse(
    string SessionId, IReadOnlyList<TurnBlock> Blocks, string State);

public sealed record TraceResponse(IReadOnlyList<string> Trace);

public sealed record ExplainResponse(string SessionId, Tit.Agent.Explain.Explanation Explanation);
