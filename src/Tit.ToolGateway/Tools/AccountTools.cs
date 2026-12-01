using System.Text.Json;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tools;

/// <summary>Balance of one of the authenticated client's accounts.</summary>
public sealed class AccountGetBalanceTool(IBankApiClient bank) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "accounts.get_balance",
        "Возвращает баланс счёта клиента. Чужой счёт отклоняется на стороне банка.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "account": { "type": "string", "minLength": 28, "maxLength": 34 }
          },
          "required": ["account"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["accounts:read"], 1));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var account = args.GetProperty("account").GetString()!;
        var balance = await bank.GetBalanceAsync(account, ctx.AccessToken, ct);
        return Ok(balance, meta);
    }
}
