using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Tit.Agent.Llm;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

internal sealed class StubHttpHandler(string responseJson, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
{
    public HttpRequestMessage? LastRequest { get; private set; }
    public string? LastBody { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRequest = request;
        LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        };
    }
}

public sealed class OpenAiChatModelTests
{
    private static IConfiguration Config(
        string baseUrl = "http://llm.local:8080/v1",
        string model = "test-model",
        string apiKey = "secret") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:Llm:BaseUrl"] = baseUrl,
            ["Agent:Llm:Model"] = model,
            ["Agent:Llm:ApiKey"] = apiKey
        }).Build();

    private static ChatRequest Request(params ChatMessage[] messages) => new(
        messages,
        [new ToolDescriptor(
            "documents.search",
            "Ищет документы.",
            System.Text.Json.Nodes.JsonNode.Parse("""{"type":"object","properties":{}}""")!,
            new ToolAnnotations(true, false, true, false),
            new ToolPolicy(SideEffect.Read, [], null))]);

    [Fact]
    public async Task Sends_openai_request_and_parses_text_and_tool_calls()
    {
        const string response = """
        {
          "choices": [
            {
              "message": {
                "role": "assistant",
                "content": "Ищу документы.",
                "tool_calls": [
                  {
                    "id": "call_1",
                    "type": "function",
                    "function": {
                      "name": "documents.search",
                      "arguments": "{\"docType\":\"PAYDOCBY\"}"
                    }
                  }
                ]
              }
            }
          ]
        }
        """;

        var handler = new StubHttpHandler(response);
        var model = new OpenAiChatModel(new HttpClient(handler), Config());

        var result = await model.CompleteAsync(
            Request(new ChatMessage("user", "найди операции")), default);

        Assert.Equal("Ищу документы.", result.Text);
        var call = Assert.Single(result.ToolCalls!);
        Assert.Equal("call_1", call.Id);
        Assert.Equal("documents.search", call.Name);
        Assert.Equal("PAYDOCBY", call.Arguments.GetProperty("docType").GetString());

        Assert.Equal("http://llm.local:8080/v1/chat/completions", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "secret"),
            handler.LastRequest.Headers.Authorization);

        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("test-model", body.RootElement.GetProperty("model").GetString());
        Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal("auto", body.RootElement.GetProperty("tool_choice").GetString());
        Assert.Equal("documents.search",
            body.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Appends_v1_when_base_url_has_no_v1()
    {
        var handler = new StubHttpHandler("""{"choices":[{"message":{"role":"assistant","content":"ok"}}]}""");
        var model = new OpenAiChatModel(
            new HttpClient(handler), Config(baseUrl: "http://localhost:8080"));

        await model.CompleteAsync(Request(new ChatMessage("user", "привет")), default);

        Assert.Equal("http://localhost:8080/v1/chat/completions",
            handler.LastRequest!.RequestUri!.ToString());
    }

    [Fact]
    public async Task Tool_messages_carry_tool_call_id_for_openai()
    {
        var handler = new StubHttpHandler("""{"choices":[{"message":{"role":"assistant","content":"ok"}}]}""");
        var model = new OpenAiChatModel(new HttpClient(handler), Config());

        await model.CompleteAsync(Request(
            new ChatMessage("user", "найди"),
            new ChatMessage("tool", "{\"ok\":true}", ToolCallId: "call_9", Name: "documents.search")),
            default);

        using var body = JsonDocument.Parse(handler.LastBody!);
        var toolMessage = body.RootElement.GetProperty("messages")[1];
        Assert.Equal("tool", toolMessage.GetProperty("role").GetString());
        Assert.Equal("call_9", toolMessage.GetProperty("tool_call_id").GetString());
    }

    [Fact]
    public async Task Omits_authorization_when_api_key_is_empty()
    {
        var handler = new StubHttpHandler("""{"choices":[{"message":{"role":"assistant","content":"ok"}}]}""");
        var model = new OpenAiChatModel(new HttpClient(handler), Config(apiKey: ""));

        await model.CompleteAsync(Request(new ChatMessage("user", "привет")), default);

        Assert.Null(handler.LastRequest!.Headers.Authorization);
    }
}
