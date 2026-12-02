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

    [Fact]
    public void Spec_active_sets_match_the_design()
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
            new FakeTool("documents.save", SideEffect.Proposal),
            new FakeTool("documents.set_favorite", SideEffect.Proposal),
            new FakeTool("confirmations.request_payment", SideEffect.Proposal),
            new FakeTool("confirmations.get_status", SideEffect.Read),
            new FakeTool("client.get", SideEffect.Read));

        Assert.Equal(8, registry.List("IDLE").Count);
        Assert.Contains(registry.List("IDLE"), d => d.Name == "documents.save");
        Assert.DoesNotContain(registry.List("IDLE"), d => d.Name == "client.get");
        Assert.Contains(registry.List("PREPARE"), d => d.Name == "client.get");
        Assert.Equal(9, registry.List("PREPARE").Count);
        Assert.Equal(10, registry.List(ExposurePolicy.Draft).Count);
        Assert.Contains(registry.List(ExposurePolicy.Draft), d => d.Name == "documents.save");
        Assert.Contains(registry.List(ExposurePolicy.Draft), d => d.Name == "documents.set_favorite");
        Assert.Single(registry.List(ExposurePolicy.AwaitConfirm));
        Assert.Equal(2, registry.List(ExposurePolicy.AwaitReconcile).Count);
    }

    [Fact]
    public void Irreversible_names_are_absent_from_every_step()
    {
        var registry = Build(
            new FakeTool("documents.search", SideEffect.Read),
            new FakeTool("documents.save", SideEffect.Proposal),
            new FakeTool("documents.set_favorite", SideEffect.Proposal),
            new FakeTool("confirmations.request_payment", SideEffect.Proposal));

        foreach (var step in new[]
                 {
                     ExposurePolicy.Idle, ExposurePolicy.Toolloop, ExposurePolicy.Prepare,
                     ExposurePolicy.Draft, ExposurePolicy.AwaitConfirm,
                     ExposurePolicy.AwaitReconcile, ExposurePolicy.Explain
                 })
        {
            Assert.DoesNotContain(registry.List(step), d =>
                d.Name.Contains("sign", StringComparison.OrdinalIgnoreCase)
                || d.Name.Contains("transfer", StringComparison.OrdinalIgnoreCase)
                || d.Name.Contains("approve", StringComparison.OrdinalIgnoreCase));
        }
    }
}
