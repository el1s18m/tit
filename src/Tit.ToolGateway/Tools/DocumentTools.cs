using System.Text.Json;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tools;

/// <summary>Searches payment documents by type, period and counterparty.</summary>
public sealed class DocumentSearchTool(IBankApiClient bank) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "documents.search",
        "Ищет документы клиента по типу, периоду и контрагенту. Вызывать перед созданием черновика, чтобы опираться на реальные данные.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "docType": { "type": "string", "enum": ["PAYDOCBY"] },
            "dateFrom": { "type": "string", "minLength": 10, "maxLength": 10 },
            "dateTo": { "type": "string", "minLength": 10, "maxLength": 10 },
            "counterpartyId": { "type": "string", "minLength": 1, "maxLength": 64 },
            "limit": { "type": "integer", "minimum": 1, "maximum": 50 }
          },
          "required": ["docType"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["documents:read"], 50));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var docType = args.GetProperty("docType").GetString()!;
        var dateFrom = args.TryGetProperty("dateFrom", out var f) ? f.GetString() : null;
        var dateTo = args.TryGetProperty("dateTo", out var t) ? t.GetString() : null;
        var counterpartyId = args.TryGetProperty("counterpartyId", out var c) ? c.GetString() : null;
        var limit = args.TryGetProperty("limit", out var l) ? l.GetInt32() : 20;

        var query = new DocumentQuery(docType, dateFrom, dateTo, counterpartyId, limit);
        var items = await bank.SearchDocumentsAsync(ctx.ClientId, query, ctx.AccessToken, ct);

        if (!string.IsNullOrWhiteSpace(counterpartyId))
            items = items.Where(d => MatchesCounterparty(d, counterpartyId)).ToArray();

        var selected = items.Take(limit).ToArray();
        return Ok(new { items = selected, count = selected.Length }, meta);
    }

    private static bool MatchesCounterparty(DocumentDto document, string counterpartyId) =>
        document.Attributes.Any(a =>
            (a.EnumName is "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER" or "COMMON_COLUMNS_CONTRAGENT_ACCOUNT")
            && string.Equals(a.Value, counterpartyId, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Returns one document by id, used to reconcile statuses.</summary>
public sealed class DocumentGetTool(IBankApiClient bank) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "documents.get",
        "Возвращает документ по идентификатору. Используется для сверки статуса после неопределённого ответа банка.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "documentId": { "type": "integer", "minimum": 1 }
          },
          "required": ["documentId"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["documents:read"], 1));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var documentId = args.GetProperty("documentId").GetInt64();
        var document = await bank.GetDocumentAsync(ctx.ClientId, documentId, ctx.AccessToken, ct);
        return Ok(document, meta);
    }
}
