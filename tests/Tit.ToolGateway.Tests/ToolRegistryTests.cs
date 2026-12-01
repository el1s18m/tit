using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.ToolContracts;
using Tit.ToolGateway.Mcp;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

public sealed class ToolRegistryTests
{
    private static ToolRegistry Build(params ITool[] tools) => new(tools);

    private static ToolDescriptor Simple(string name, SideEffect effect, string? description = null) => new(
        name,
        description ?? "Test tool.",
        JsonNode.Parse("""{"type":"object","properties":{},"additionalProperties":false}""")!,
        new ToolAnnotations(effect == SideEffect.Read, false, true, false),
        new ToolPolicy(effect, [], null));

    private sealed class FakeTool(string name, SideEffect effect) : ITool
    {
        public ToolDescriptor Descriptor { get; } = Simple(name, effect);

        public Task<ToolResult> InvokeAsync(ToolContext ctx, JsonElement args, CancellationToken ct) =>
            Task.FromResult(ToolResult.OkResult(new JsonObject(), ToolMeta.Create("test")));
    }

    [Theory]
    [InlineData("sign")]
    [InlineData("transfer")]
    [InlineData("approve")]
    [InlineData("documents.sign")]
    public void Registry_has_no_irreversible_tool(string forbidden)
    {
        var registry = Build(
            new FakeTool("documents.search", SideEffect.Read),
            new FakeTool("drafts.create", SideEffect.Proposal));

        Assert.DoesNotContain(registry.List("IDLE"), d => d.Name.Equals(forbidden, StringComparison.OrdinalIgnoreCase));
        Assert.Throws<InvalidOperationException>(() => Build(new FakeTool(forbidden, SideEffect.Proposal)));
    }

    [Fact]
    public void Every_tool_is_read_proposal_or_pure()
    {
        var registry = Build(
            new FakeTool("documents.search", SideEffect.Read),
            new FakeTool("drafts.create", SideEffect.Proposal),
            new FakeTool("finance.calculate", SideEffect.Pure));

        Assert.All(registry.List("IDLE"), d =>
            Assert.Contains(d.Policy.SideEffect, new[] { SideEffect.Read, SideEffect.Proposal, SideEffect.Pure }));
    }

    [Fact]
    public void Core_exposure_is_at_most_ten_tools()
    {
        var registry = Build(
            new FakeTool("documents.search", SideEffect.Read),
            new FakeTool("documents.get", SideEffect.Read),
            new FakeTool("counterparties.find", SideEffect.Read),
            new FakeTool("accounts.get_balance", SideEffect.Read),
            new FakeTool("finance.calculate", SideEffect.Pure),
            new FakeTool("reports.forecast", SideEffect.Read),
            new FakeTool("drafts.create", SideEffect.Proposal),
            new FakeTool("drafts.update", SideEffect.Proposal),
            new FakeTool("drafts.cancel", SideEffect.Proposal),
            new FakeTool("confirmations.request_payment", SideEffect.Proposal),
            new FakeTool("confirmations.get_status", SideEffect.Read));

        Assert.True(registry.List("IDLE").Count <= 10);
        Assert.True(registry.List(ExposurePolicy.Draft).Count <= 10);
        Assert.True(registry.List(ExposurePolicy.AwaitConfirm).Count <= 10);
    }

    [Fact]
    public void Unknown_step_has_empty_exposure()
    {
        var registry = Build(new FakeTool("documents.search", SideEffect.Read));
        Assert.Empty(registry.List("NOT_A_STEP"));
    }

    [Fact]
    public void Draft_state_exposes_mutating_tools_only_there()
    {
        var registry = Build(
            new FakeTool("drafts.create", SideEffect.Proposal),
            new FakeTool("drafts.update", SideEffect.Proposal),
            new FakeTool("drafts.cancel", SideEffect.Proposal),
            new FakeTool("confirmations.request_payment", SideEffect.Proposal));

        Assert.DoesNotContain(registry.List("IDLE"), d => d.Name == "drafts.update");
        Assert.Contains(registry.List(ExposurePolicy.Draft), d => d.Name == "drafts.update");
        Assert.DoesNotContain(registry.List(ExposurePolicy.AwaitConfirm), d => d.Name == "drafts.update");
    }
}
