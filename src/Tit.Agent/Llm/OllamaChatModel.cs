using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace Tit.Agent.Llm;

/// <summary>Local Ollama chat model. Disabled unless <c>Agent:Llm:Enabled</c> is true.</summary>
public sealed class OllamaChatModel(HttpClient http, IConfiguration configuration) : IChatModel
{
    public async Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["model"] = configuration["Agent:Llm:Model"] ?? "qwen2.5:7b",
            ["stream"] = false,
            ["messages"] = new JsonArray(request.Messages.Select(ToMessage).ToArray()),
            ["tools"] = new JsonArray(request.Tools.Select(ToTool).ToArray())
        };

        var baseUrl = configuration["Agent:Llm:BaseUrl"] ?? "http://localhost:11434";
        using var response = await http.PostAsJsonAsync($"{baseUrl.TrimEnd('/')}/api/chat", payload, ct);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var message = document.RootElement.GetProperty("message");

        var text = message.TryGetProperty("content", out var content) ? content.GetString() : null;

        List<ToolCall>? calls = null;
        if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            calls = [];
            foreach (var call in toolCalls.EnumerateArray())
            {
                if (!call.TryGetProperty("function", out var function))
                    continue;

                var name = function.GetProperty("name").GetString()!;
                var arguments = function.TryGetProperty("arguments", out var args)
                    ? args.Clone()
                    : JsonDocument.Parse("{}").RootElement.Clone();

                calls.Add(new ToolCall(Guid.NewGuid().ToString("N"), name, arguments));
            }
        }

        return new ChatResponse(text, calls);
    }

    private static JsonObject ToMessage(ChatMessage message)
    {
        var node = new JsonObject
        {
            ["role"] = message.Role,
            ["content"] = message.Content
        };

        if (message.ToolCalls is { Count: > 0 })
        {
            node["tool_calls"] = new JsonArray(message.ToolCalls.Select(call => (JsonNode)new JsonObject
            {
                ["function"] = new JsonObject
                {
                    ["name"] = call.Name,
                    ["arguments"] = JsonNode.Parse(call.Arguments.GetRawText())
                }
            }).ToArray());
        }

        return node;
    }

    private static JsonObject ToTool(Tit.ToolContracts.ToolDescriptor descriptor) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = descriptor.Name,
            ["description"] = descriptor.Description,
            ["parameters"] = JsonNode.Parse(descriptor.InputSchema.ToJsonString())
        }
    };
}
