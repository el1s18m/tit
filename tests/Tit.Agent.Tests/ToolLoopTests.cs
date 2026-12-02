using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.Agent.Llm;
using Tit.Agent.Prompt;
using Tit.Agent.Sessions;
using Tit.Agent.Tools;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

internal static class TestCatalog
{
    public static ToolDescriptor Descriptor(string name) => new(
        name,
        "Тестовый инструмент.",
        JsonNode.Parse("""{"type":"object","properties":{},"additionalProperties":false}""")!,
        new ToolAnnotations(true, false, true, false),
        new ToolPolicy(SideEffect.Read, [], null));

    public static readonly IReadOnlyList<ToolDescriptor> Tools =
    [
        Descriptor("documents.search"),
        Descriptor("accounts.get_balance")
    ];
}

internal sealed class FakeToolClient(IReadOnlyList<ToolDescriptor>? tools = null) : IMcpToolClient
{
    private readonly IReadOnlyList<ToolDescriptor> _tools = tools ?? TestCatalog.Tools;

    public List<string> Calls { get; } = [];
    public List<(string SessionId, string Step)> Contexts { get; } = [];

    public Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct)
    {
        Contexts.Add((sessionId, step));
        return Task.FromResult(_tools);
    }

    public Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step,
        CancellationToken ct)
    {
        Calls.Add(name);
        Contexts.Add((sessionId, step));
        return Task.FromResult(ToolResult.OkResult(
            new JsonObject { ["count"] = 1 },
            ToolMeta.Create("test")));
    }
}

internal sealed class AlwaysToolModel : IChatModel
{
    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct) =>
        Task.FromResult(new ChatResponse(null,
        [
            new ToolCall("c1", "documents.search", JsonDocument.Parse("{}").RootElement.Clone())
        ]));
}

internal sealed class CallsToolModel(string toolName) : IChatModel
{
    private bool _called;

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        if (_called)
            return Task.FromResult(new ChatResponse("Готово.", null));

        _called = true;
        return Task.FromResult(new ChatResponse(null,
        [
            new ToolCall("c1", toolName, JsonDocument.Parse("{}").RootElement.Clone())
        ]));
    }
}

public sealed class ToolLoopTests
{
    [Fact]
    public void Prompt_forbids_internal_names_in_answers()
    {
        var prompt = SystemPromptBuilder.Build(Ctx());
        Assert.Contains("Не называй инструменты", prompt);
        Assert.Contains("коды ошибок", prompt);
    }

    [Fact]
    public void Prompt_explains_what_an_empty_result_means()
    {
        var prompt = SystemPromptBuilder.Build(Ctx());
        Assert.Contains("ничего не нашлось", prompt);
        Assert.Contains("Не утверждай, что операций не было", prompt);
    }

    [Fact]
    public void Prompt_states_today()
    {
        var prompt = SystemPromptBuilder.Build(Ctx());
        Assert.Matches(@"Сегодня: \d{2}\.\d{2}\.\d{4}", prompt);
    }

    [Fact]
    public async Task Tool_failure_ends_the_turn_without_model_paraphrase()
    {
        var model = new ScriptModel(ScriptModel.Call("documents.search", new { }), ScriptModel.Say("Повтор ошибки"));
        var client = new ScriptedToolClient(_ => ToolResult.FailResult(
            "BANK_ERROR", "read-only amount", false, ToolMeta.Create("test")));
        var result = await Loop(model, client).RunAsync(S, "покажи платежи", default);
        Assert.Equal(1, model.Calls);
        var block = Assert.Single(result.Blocks);
        Assert.Equal("error", block.Type);
        Assert.DoesNotContain("amount", block.Error!.Message);
    }

    [Fact]
    public async Task Failed_batch_drops_unexecuted_calls_and_premature_answer()
    {
        var search = ScriptModel.Call("documents.search", new { }).ToolCalls!.Single();
        var skipped = search with { Id = "next" };
        var model = new ScriptModel(new ChatResponse("Готово", [search, skipped]));
        var client = new ScriptedToolClient(_ => ToolResult.FailResult(
            "BANK_ERROR", "Банк вернул 500", false, ToolMeta.Create("test")));
        var session = S;

        var result = await Loop(model, client).RunAsync(session, "найди документы", default);

        Assert.Equal("error", Assert.Single(result.Blocks).Type);
        Assert.Single(client.Calls);
        var proposal = Assert.Single(session.Messages, m => m.ToolCalls is { Count: > 0 });
        Assert.Equal(search.Id, Assert.Single(proposal.ToolCalls!).Id);
        Assert.Equal(string.Empty, proposal.Content);
    }

    private static PromptContext Ctx(string step = "IDLE") => new(
        2000000020, step, "IDLE", new Dictionary<string, string?>(), TestCatalog.Tools);

    private static ToolLoop Loop(IChatModel model, IMcpToolClient? client = null) =>
        new(model, client ?? new FakeToolClient());

    private static AgentSession S => new() { Id = "s1", ClientId = 2000000020 };

    [Fact]
    public void Prompt_contains_role_and_non_execution_rule()
    {
        var prompt = SystemPromptBuilder.Build(Ctx());
        Assert.Contains("не исполняешь платежи", prompt);
    }

    [Fact]
    public void Prompt_passes_only_active_tools()
    {
        var prompt = SystemPromptBuilder.Build(Ctx());
        Assert.Contains("documents.search", prompt);
        Assert.DoesNotContain("sign", prompt);
        Assert.DoesNotContain("transfer", prompt);
    }

    [Fact]
    public void Prompt_lists_empty_state_honestly()
    {
        var prompt = SystemPromptBuilder.Build(new PromptContext(
            1, "AWAIT_CONFIRM", "AWAIT_CONFIRM", new Dictionary<string, string?>(), []));
        Assert.Contains("Нет доступных инструментов", prompt);
        Assert.Contains("AWAIT_CONFIRM", prompt);
    }

    [Fact]
    public async Task Loop_stops_at_max_steps()
    {
        var result = await Loop(new AlwaysToolModel()).RunAsync(S, "x", default);
        Assert.True(result.StoppedByLimit);
        Assert.Contains("STEP_LIMIT_REACHED", result.Trace);
    }

    [Fact]
    public async Task Loop_never_calls_forbidden_tool()
    {
        var client = new FakeToolClient();
        var result = await Loop(new CallsToolModel("sign"), client).RunAsync(S, "x", default);

        Assert.Contains(result.Trace, t => t.Contains("TOOL_NOT_ALLOWED"));
        Assert.DoesNotContain("sign", client.Calls);
    }

    [Fact]
    public async Task Loop_executes_allowed_tool_and_returns_blocks()
    {
        var client = new FakeToolClient();
        var result = await Loop(new CallsToolModel("documents.search"), client).RunAsync(S, "x", default);

        Assert.Equal(["documents.search"], client.Calls);
        Assert.Contains("TOOL_CALL_ALLOWED:documents.search", result.Trace);
        Assert.Contains(result.Blocks, b => b.Type == "text");
    }

    [Fact]
    public async Task Loop_forwards_the_session_id_and_current_step()
    {
        var client = new FakeToolClient();
        var session = S;
        session.Step = "DRAFT";

        await Loop(new CallsToolModel("documents.search"), client).RunAsync(session, "x", default);

        Assert.NotEmpty(client.Contexts);
        Assert.All(client.Contexts, c => Assert.Equal("s1", c.SessionId));
        Assert.Contains(client.Contexts, c => c.Step == "DRAFT");
    }

    [Fact]
    public async Task Loop_emits_error_block_for_unknown_tool()
    {
        var result = await Loop(new CallsToolModel("sign")).RunAsync(S, "x", default);

        var block = Assert.Single(result.Blocks);
        Assert.Equal("error", block.Type);
        Assert.Equal("TOOL_NOT_ALLOWED", block.Error!.Code);
    }

    [Fact]
    public async Task Loop_reconciles_await_confirm_to_idle_after_signed()
    {
        var session = S;
        session.State = "AWAIT_CONFIRM";
        session.Step = "AWAIT_CONFIRM";
        session.ActiveTokenId = "t1";

        var result = await Loop(new TextModel("Готово."), new StatusToolClient("SIGNED"))
            .RunAsync(session, "что с платежом?", default);

        Assert.Equal("IDLE", session.State);
        Assert.Equal("IDLE", session.Step);
        Assert.Null(session.ActiveTokenId);
        Assert.Contains("CONFIRM_STATUS:SIGNED", result.Trace);
        Assert.Contains(result.Blocks, b => b.Type == "text" && b.Text!.Contains("подписан"));
    }
}

internal sealed class StatusToolClient(string status) : IMcpToolClient
{
    public Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ToolDescriptor>>(
            [TestCatalog.Descriptor("confirmations.get_status")]);

    public Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step,
        CancellationToken ct) =>
        Task.FromResult(ToolResult.OkResult(
            new JsonObject { ["status"] = status, ["tokenId"] = "t1" },
            ToolMeta.Create("test")));
}
