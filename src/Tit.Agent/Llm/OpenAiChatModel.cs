using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace Tit.Agent.Llm;

/// <summary>
/// OpenAI-compatible chat model: llama.cpp (<c>llama-server</c>), LM Studio, vLLM,
/// or any hosted OpenAI API. Configured once at startup via <c>Agent:Llm:*</c>
/// or the standard <c>OPENAI_*</c> environment variables.
/// </summary>
public sealed class OpenAiChatModel(HttpClient http, IConfiguration configuration) : IChatModel
{
    public async Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        var endpoint = ChatCompletionsEndpoint();

        var payload = new JsonObject
        {
            ["model"] = ModelName(),
            ["stream"] = false,
            ["messages"] = new JsonArray(request.Messages.Select(ToMessage).ToArray())
        };

        if (request.Tools.Count > 0)
        {
            payload["tools"] = new JsonArray(request.Tools.Select(ToTool).ToArray());
            payload["tool_choice"] = "auto";
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload)
        };

        var apiKey = ApiKey();
        if (!string.IsNullOrWhiteSpace(apiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var response = await http.SendAsync(message, ct);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;

        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return new ChatResponse(null, null);
        }

        var reply = choices[0].GetProperty("message");
        var text = reply.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString()
            : null;

        List<ToolCall>? calls = null;
        if (reply.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            calls = [];
            foreach (var call in toolCalls.EnumerateArray())
            {
                if (!call.TryGetProperty("function", out var function))
                    continue;

                var name = function.GetProperty("name").GetString()!;
                var arguments = ReadArguments(function);

                calls.Add(new ToolCall(
                    call.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                        ? id.GetString()!
                        : Guid.NewGuid().ToString("N"),
                    name,
                    arguments));
            }
        }

        return new ChatResponse(text, calls);
    }

    private string ChatCompletionsEndpoint()
    {
        var configured = configuration["Agent:Llm:BaseUrl"]
            ?? Environment.GetEnvironmentVariable("OPENAI_BASE_URL")
            ?? "http://localhost:8080";

        var root = configured.TrimEnd('/');

        return root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? $"{root}/chat/completions"
            : $"{root}/v1/chat/completions";
    }

    private string ModelName() =>
        configuration["Agent:Llm:Model"]
        ?? Environment.GetEnvironmentVariable("OPENAI_MODEL")
        ?? "local-model";

    private string? ApiKey() =>
        configuration["Agent:Llm:ApiKey"]
        ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");

    private static JsonElement ReadArguments(JsonElement function)
    {
        if (!function.TryGetProperty("arguments", out var arguments))
            return JsonDocument.Parse("{}").RootElement.Clone();

        return arguments.ValueKind == JsonValueKind.String
            ? JsonDocument.Parse(arguments.GetString() ?? "{}").RootElement.Clone()
            : arguments.Clone();
    }

    private static JsonObject ToMessage(ChatMessage message)
    {
        if (message.Role == "tool")
        {
            return new JsonObject
            {
                ["role"] = "tool",
                ["tool_call_id"] = message.ToolCallId ?? string.Empty,
                ["content"] = message.Content
            };
        }

        var node = new JsonObject
        {
            ["role"] = message.Role,
            ["content"] = message.Content
        };

        if (message.ToolCalls is { Count: > 0 })
        {
            node["tool_calls"] = new JsonArray(message.ToolCalls.Select(call => (JsonNode)new JsonObject
            {
                ["id"] = call.Id,
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = call.Name,
                    ["arguments"] = call.Arguments.GetRawText()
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
