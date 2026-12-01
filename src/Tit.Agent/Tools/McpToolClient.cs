using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using Tit.ToolContracts;

namespace Tit.Agent.Tools;

/// <summary>
/// Talks to the gateway's MCP endpoint using the human's JWT. Session and step come
/// from the agent's own session, never from the incoming browser request.
/// </summary>
public sealed class McpToolClient(
    IHttpClientFactory httpClientFactory,
    ToolCatalogCache cache) : IMcpToolClient
{
    public async Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct)
    {
        return await cache.GetOrAddAsync(step, async () =>
        {
            await using var client = await ConnectAsync(token, sessionId, step, ct);
            var tools = await client.ListToolsAsync(cancellationToken: ct);
            return tools.Select(t => ToDescriptor(t.ProtocolTool)).ToArray();
        }, ct);
    }

    public async Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step,
        CancellationToken ct)
    {
        await using var client = await ConnectAsync(token, sessionId, step, ct);

        var result = await client.CallToolAsync(
            name,
            JsonSerializer.Deserialize<Dictionary<string, object?>>(args.GetRawText()) ?? [],
            cancellationToken: ct);

        var text = result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>()
            .Select(b => b.Text)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(text))
            return ToolResult.FailResult("EMPTY_RESULT", "Gateway вернул пустой ответ.", true, ToolMeta.Create("agent"));

        var envelope = JsonSerializer.Deserialize<ToolResult>(text, EnvelopeJson);
        return envelope ?? ToolResult.FailResult(
            "INVALID_RESULT", "Gateway вернул ответ неизвестного формата.", true, ToolMeta.Create("agent"));
    }

    private async Task<McpClient> ConnectAsync(
        string token, string sessionId, string step, CancellationToken ct)
    {
        var http = httpClientFactory.CreateClient("gateway");
        var baseAddress = http.BaseAddress ?? new Uri("http://localhost:5090");
        http.BaseAddress = baseAddress;

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(baseAddress, "mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["X-Session-Id"] = string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId,
                    ["X-Step"] = string.IsNullOrWhiteSpace(step) ? "IDLE" : step
                }
            },
            http);

        return await McpClient.CreateAsync(transport, cancellationToken: ct);
    }

    internal static ToolDescriptor ToDescriptor(ModelContextProtocol.Protocol.Tool tool) =>
        new(
            tool.Name,
            tool.Description ?? string.Empty,
            JsonNode.Parse(tool.InputSchema.GetRawText()) ?? new JsonObject(),
            new ToolAnnotations(
                tool.Annotations?.ReadOnlyHint ?? false,
                tool.Annotations?.DestructiveHint ?? false,
                tool.Annotations?.IdempotentHint ?? false,
                tool.Annotations?.OpenWorldHint ?? false),
            new ToolPolicy(SideEffect.Read, [], null));

    private static readonly JsonSerializerOptions EnvelopeJson = new(JsonSerializerDefaults.Web);
}
