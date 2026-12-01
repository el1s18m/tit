namespace Tit.Agent.Llm;

public sealed record ChatMessage(
    string Role,
    string Content,
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? Name = null);

public sealed record ToolCall(string Id, string Name, System.Text.Json.JsonElement Arguments);

public sealed record ChatRequest(
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<Tit.ToolContracts.ToolDescriptor> Tools);

public sealed record ChatResponse(string? Text, IReadOnlyList<ToolCall>? ToolCalls);

/// <summary>Local-only model boundary: Ollama or the deterministic rule planner.</summary>
public interface IChatModel
{
    Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct);
}
