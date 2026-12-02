using System.Text.Json;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Cabinet;

namespace Tit.ToolGateway.Tools;

/// <summary>Searches payment documents. The result uses the same DocumentView as the cabinet.</summary>
public sealed class DocumentSearchTool(CabinetService cabinet, TimeProvider? clock = null) : ToolBase
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private const int MaxPage = 100;

    public override ToolDescriptor Descriptor { get; } = new(
        "documents.search",
        "Ищет документы клиента по типу, периоду, статусу, избранному и тексту. Возвращает те же view-модели, что кабинет. " +
        "statusId: 17000 — черновик, 17010 — готов к подписанию (документы «на подпись»), 17020 — принят банком, " +
        "17030 — отклонён, 17041 — исполнен. В ответе statuses — сколько найдено документов в каждом статусе " +
        "по всем совпадениям, даже если в items попала только часть (truncated = true).",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "docType": { "type": "string", "enum": ["PAYDOCBY"] },
            "statusId": { "type": "integer", "enum": [17000, 17010, 17020, 17030, 17041] },
            "isFavorite": { "type": "boolean" },
            "query": { "type": "string", "minLength": 1, "maxLength": 128 },
            "dateFrom": { "type": "string", "minLength": 10, "maxLength": 10 },
            "dateTo": { "type": "string", "minLength": 10, "maxLength": 10 },
            "period": {
              "type": "object",
              "properties": {
                "month": { "type": "integer", "minimum": 1, "maximum": 12 },
                "year": { "type": "integer", "minimum": 2000, "maximum": 2100 }
              },
              "required": ["month"],
              "additionalProperties": false
            },
            "counterpartyId": { "type": "string", "minLength": 1, "maxLength": 64 },
            "limit": { "type": "integer", "minimum": 1, "maximum": 100 }
          },
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["documents:read"], 100));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));

        var docType = args.TryGetProperty("docType", out var t) ? t.GetString() : null;
        var statusId = args.TryGetProperty("statusId", out var s) ? s.GetInt32() : (int?)null;
        var isFavorite = args.TryGetProperty("isFavorite", out var f) ? f.GetBoolean() : (bool?)null;
        var query = args.TryGetProperty("query", out var q) ? q.GetString() : null;
        var dateFrom = args.TryGetProperty("dateFrom", out var from) ? from.GetString() : null;
        var dateTo = args.TryGetProperty("dateTo", out var to) ? to.GetString() : null;
        var counterpartyId = args.TryGetProperty("counterpartyId", out var c) ? c.GetString() : null;

        ResolvedPeriod? period = null;
        if (args.TryGetProperty("period", out var periodArg))
        {
            if (dateFrom is not null || dateTo is not null)
                return Fail("INVALID_ARGUMENTS",
                    "Укажите либо period, либо dateFrom/dateTo, но не оба.", false, meta);

            var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
            var year = periodArg.TryGetProperty("year", out var y) ? y.GetInt32() : (int?)null;
            if (!PeriodResolver.TryResolveMonth(periodArg.GetProperty("month").GetInt32(), year, today,
                    out period, out var periodError))
                return Fail("INVALID_ARGUMENTS", periodError!, false, meta);

            dateFrom = period.From;
            dateTo = period.To;
        }

        var limit = args.TryGetProperty("limit", out var l) ? l.GetInt32() : 20;
        var effectiveLimit = Math.Clamp(limit, 1, 100);

        // All matches (up to the bank's page maximum), so the status summary covers what did not fit
        // into `items`: a short page of old executed payments must not read as "nothing to sign".
        var all = await cabinet.GetDocumentsAsync(
            ctx.ClientId,
            new DocumentQuery(
                docType, dateFrom, dateTo, counterpartyId,
                MaxPage, statusId, isFavorite, query),
            ctx.AccessToken,
            ct);
        var items = all.Take(effectiveLimit).ToArray();
        var statuses = all
            .GroupBy(d => (d.Status.Id, d.Status.Name))
            .OrderBy(g => g.Key.Id)
            .Select(g => new { statusId = g.Key.Id, name = g.Key.Name, count = g.Count() })
            .ToArray();

        return Ok(new
        {
            items,
            count = items.Length,
            total = all.Length,
            truncated = all.Length > items.Length,
            statuses,
            period,
            filters = new { docType, statusId, isFavorite, query, counterpartyId }
        }, meta);
    }
}

/// <summary>Returns one document by id, used to reconcile statuses and explain a payment.</summary>
public sealed class DocumentGetTool(CabinetService cabinet) : ToolBase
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
        var document = await cabinet.GetDocumentAsync(
            ctx.ClientId, documentId, ctx.AccessToken, ct);
        return Ok(document, meta);
    }
}
