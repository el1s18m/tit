using System.Text.Json;
using Tit.ToolContracts;

namespace Tit.Agent.Tools;

/// <summary>The agent's only outward capability besides the LLM: list and call gateway tools.</summary>
public interface IMcpToolClient
{
    Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct);

    Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step,
        CancellationToken ct);
}
