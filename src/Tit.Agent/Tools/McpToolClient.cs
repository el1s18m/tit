using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Client;
using Tit.ToolContracts;

namespace Tit.Agent.Tools;

/// <summary>
/// Talks to the gateway's MCP endpoint using the human's JWT. The agent holds no bank
/// credentials and no route into the bank: every call crosses the gateway policy.
/// </summary>
public sealed class McpToolClient(
    IHttpClientFactory httpClientFactory,
    IHttpContextAccessor httpContextAccessor,
    ToolCatalogCache cache) : IMcpToolClient
{
    public async Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(string token, CancellationToken ct)
    {
        var http = httpContextAccessor.HttpContext;
        var step = Header(http, "X-Step") ?? "IDLE";

        return await cache.GetOrAddAsync(step, async () =>
        {
            await using var client = await ConnectAsync(token, ct);
            var tools = await client.ListToolsAsync(cancellationToken: ct);
            return tools.Select(t => ToDescriptor(t.ProtocolTool)).ToArray();
        }, ct);
    }

    public async Task<ToolResult> CallAsync(string name, JsonElement args, string token, CancellationToken ct)
    {
        await using var client = await ConnectAsync(token, ct);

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

    private async Task<McpClient> ConnectAsync(string token, CancellationToken ct)
    {
        var httpContext = httpContextAccessor.HttpContext;
        var baseAddress = httpClientFactory.CreateClient("gateway").BaseAddress
            ?? new Uri("http://localhost:5090");

        var http = new HttpClient { BaseAddress = baseAddress };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        AddHeader(http, "X-Session-Id", Header(httpContext, "X-Session-Id") ?? "default");
        AddHeader(http, "X-Step", Header(httpContext, "X-Step") ?? "IDLE");

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(baseAddress, "mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["X-Session-Id"] = Header(httpContext, "X-Session-Id") ?? "default",
                    ["X-Step"] = Header(httpContext, "X-Step") ?? "IDLE"
                }
            },
            http);

        return await McpClient.CreateAsync(transport, cancellationToken: ct);
    }

    private static string? Header(HttpContext? context, string name)
    {
        var value = context?.Request.Headers[name].ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static void AddHeader(HttpClient http, string name, string value) =>
        http.DefaultRequestHeaders.TryAddWithoutValidation(name, value);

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
