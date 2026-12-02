using System.Text.Json;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tools;

/// <summary>Searches the client's counterparties by name or UNP.</summary>
public sealed class CounterpartyFindTool(IBankApiClient bank) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "counterparties.find",
        "Ищет контрагентов клиента по названию или УНП. Без аргументов возвращает весь справочник контрагентов " +
        "(«какие есть контрагенты»). Пустой результат — не ошибка, а повод уточнить запрос.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string", "minLength": 1, "maxLength": 200 },
            "unp": { "type": "string", "minLength": 1, "maxLength": 32 },
            "limit": { "type": "integer", "minimum": 1, "maximum": 50 }
          },
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["counterparties:read"], 50));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var name = args.TryGetProperty("name", out var n) ? n.GetString() : null;
        var unp = args.TryGetProperty("unp", out var u) ? u.GetString() : null;
        var limit = args.TryGetProperty("limit", out var l) ? l.GetInt32() : 20;

        var items = await bank.FindCounterpartiesAsync(ctx.ClientId, name, unp, ctx.AccessToken, ct);
        var selected = items.Take(limit).ToArray();

        return Ok(new { items = selected, count = selected.Length }, meta);
    }
}
