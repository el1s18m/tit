using System.Text.Json;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tools;

/// <summary>Profile of the authenticated client. Identity comes from the token, never from arguments.</summary>
public sealed class ClientGetTool(IBankApiClient bank) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "client.get",
        "Возвращает профиль текущего клиента и список его счетов. Идентификатор клиента берётся из токена.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {},
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["clients:read"], null));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var client = await bank.GetClientAsync(ctx.ClientId, ctx.AccessToken, ct);
        return Ok(client, meta);
    }
}
