using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.Agent.Llm;
using Tit.Agent.Sessions;
using Tit.Agent.Tools;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

internal sealed class ScriptedToolClient : IMcpToolClient
{
    private readonly Func<string, ToolResult> _handler;

    public ScriptedToolClient(Func<string, ToolResult> handler) => _handler = handler;

    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ToolDescriptor>>(
        [
            TestCatalog.Descriptor("documents.search"),
            TestCatalog.Descriptor("documents.get"),
            TestCatalog.Descriptor("confirmations.get_status")
        ]);

    public Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step,
        CancellationToken ct)
    {
        Calls.Add(name);
        return Task.FromResult(_handler(name));
    }
}

public sealed class FaultTests
{
    private static AgentSession Session() => new() { Id = "s1", ClientId = 2000000020 };

    [Fact]
    public async Task Agent_explains_unknown_and_offers_reconcile()
    {
        var client = new ScriptedToolClient(_ => ToolResult.OkResult(
            new JsonObject { ["status"] = "UNKNOWN" }, ToolMeta.Create("t")));
        var session = Session();

        var result = await new ToolLoop(new CallsToolModel("confirmations.get_status"), client)
            .RunAsync(session, "что с платежом?", default);

        Assert.Equal("AWAIT_RECONCILE", session.State);
        Assert.Contains(result.Blocks, b => b.Type == "text"
            && b.Text!.Contains("статус уточняется", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Blocks, b => b.Type == "choices"
            && b.Items!.Any(i => i.Id == "documents.get"));
    }

    [Fact]
    public async Task Bank_500_produces_clear_message_and_no_sign()
    {
        var client = new ScriptedToolClient(_ => ToolResult.FailResult(
            "BANK_ERROR", "Банк вернул 500 при поиске документов.", true, ToolMeta.Create("t")));

        var result = await new ToolLoop(new CallsToolModel("documents.search"), client)
            .RunAsync(Session(), "найди операции", default);

        Assert.Contains(result.Blocks, b => b.Type == "error" && b.Error!.Code == "BANK_ERROR");
        Assert.DoesNotContain("sign", client.Calls);
    }

    [Fact]
    public async Task Tool_error_does_not_claim_success()
    {
        var client = new ScriptedToolClient(_ => ToolResult.FailResult(
            "BANK_ERROR", "Сбой банка.", true, ToolMeta.Create("t")));

        var result = await new ToolLoop(new CallsToolModel("documents.search"), client)
            .RunAsync(Session(), "найди операции", default);

        Assert.Contains("TOOL_CALL_DENIED:documents.search:BANK_ERROR", result.Trace);
        Assert.All(result.Blocks.Where(b => b.Type == "text"),
            b => Assert.DoesNotContain("выполнено", b.Text!, StringComparison.OrdinalIgnoreCase));
    }
}
