using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.ToolContracts;
using Tit.ToolGateway.Mcp;
using Tit.ToolGateway.Policy;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

public sealed class PolicyTests
{
    private static readonly JsonNode SearchSchema = JsonNode.Parse("""
    {
      "type": "object",
      "properties": {
        "docType": { "type": "string", "enum": ["PAYDOCBY"] },
        "limit": { "type": "integer", "minimum": 1, "maximum": 50 }
      },
      "required": ["docType"],
      "additionalProperties": false
    }
    """)!;

    private static readonly JsonNode DraftSchema = JsonNode.Parse("""
    {
      "type": "object",
      "properties": {
        "draftId": { "type": "integer", "minimum": 1 },
        "attributes": { "type": "object" }
      },
      "required": ["draftId"],
      "additionalProperties": false
    }
    """)!;

    private readonly ToolCallValidator _v;

    public PolicyTests()
    {
        var registry = new ToolRegistry(
        [
            new StubTool("documents.search", SearchSchema, SideEffect.Read),
            new StubTool("drafts.create", DraftSchema, SideEffect.Proposal),
            new StubTool("drafts.update", DraftSchema, SideEffect.Proposal)
        ]);
        _v = new ToolCallValidator(registry);
    }

    private static ToolContext Ctx(long clientId = 2000000020) => FakeBankApiClient.Context(clientId);

    private static JsonElement Json(string json) => FakeBankApiClient.Json(json);

    [Fact]
    public void Unknown_tool_rejected()
    {
        var result = _v.Validate("bank.rawHttp", Json("{}"), Ctx(), "IDLE");
        Assert.False(result.Allowed);
        Assert.Equal("TOOL_NOT_ALLOWED", result.Error!.Code);
    }

    [Fact]
    public void Extra_property_rejected()
    {
        var result = _v.Validate("documents.search", Json("""{"docType":"PAYDOCBY","hack":1}"""), Ctx(), "IDLE");
        Assert.False(result.Allowed);
        Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
        Assert.Contains("hack", result.Error.Message);
    }

    [Fact]
    public void Draft_update_rejected_outside_draft_state()
    {
        var result = _v.Validate("drafts.update", Json("""{"draftId":1,"attributes":{}}"""), Ctx(), "IDLE");
        Assert.False(result.Allowed);
        Assert.Equal("TOOL_NOT_ALLOWED", result.Error!.Code);
    }

    [Fact]
    public void Draft_update_allowed_in_draft_state()
    {
        var result = _v.Validate("drafts.update", Json("""{"draftId":1,"attributes":{}}"""), Ctx(), "DRAFT");
        Assert.True(result.Allowed);
    }

    [Fact]
    public void Client_id_from_model_is_ignored()
    {
        var result = _v.Validate("documents.search", Json("""{"docType":"PAYDOCBY","clientId":999}"""),
            Ctx(clientId: 20), "IDLE");
        Assert.False(result.Allowed);
        Assert.Equal("FORBIDDEN_ARGUMENT", result.Error!.Code);
    }

    [Fact]
    public void Missing_required_argument_rejected()
    {
        var result = _v.Validate("documents.search", Json("""{"limit":10}"""), Ctx(), "IDLE");
        Assert.False(result.Allowed);
        Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
    }

    [Fact]
    public void Valid_call_allowed()
    {
        Assert.True(_v.Validate("documents.search", Json("""{"docType":"PAYDOCBY"}"""), Ctx(), "IDLE").Allowed);
    }

    private sealed class StubTool(string name, JsonNode schema, SideEffect effect) : ITool
    {
        public ToolDescriptor Descriptor { get; } = new(
            name, "Stub.", schema,
            new ToolAnnotations(effect == SideEffect.Read, false, true, false),
            new ToolPolicy(effect, [], null));

        public Task<ToolResult> InvokeAsync(ToolContext ctx, JsonElement args, CancellationToken ct) =>
            Task.FromResult(ToolResult.OkResult(new JsonObject(), ToolMeta.Create("test")));
    }
}

public sealed class OwnershipGuardTests
{
    [Fact]
    public void Uses_client_id_claim()
    {
        Assert.Equal(2000000030, OwnershipGuard.ResolveClientId(FakeBankApiClient.Context(2000000030).User));
    }

    [Fact]
    public void Falls_back_to_sub_when_client_id_missing()
    {
        var identity = new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("sub", "77")], "test");
        var user = new System.Security.Claims.ClaimsPrincipal(identity);
        Assert.Equal(77, OwnershipGuard.ResolveClientId(user));
    }

    [Fact]
    public void Throws_without_identity()
    {
        var user = new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity());
        Assert.Throws<UnauthorizedAccessException>(() => OwnershipGuard.ResolveClientId(user));
    }
}
