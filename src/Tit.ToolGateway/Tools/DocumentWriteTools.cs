using System.Globalization;
using System.Text.Json;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Cabinet;
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Tools;

/// <summary>
/// Creates or updates a payment draft from a full attribute map. Both the agent and
/// the cabinet path end up in the same bank document, so views stay identical.
/// </summary>
public sealed class DocumentsSaveTool(IBankApiClient bank, DraftStore store) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "documents.save",
        """
        Создаёт или обновляет черновик платежа. Без draftId создаёт новый.
        Передавай реквизиты внутри attributes: amount (число или строка с десятичной точкой),
        currency, purpose, recipient, unp, recipientAccount, bic, debitAccount, docDate (ДД.ММ.ГГГГ).
        Остальные реквизиты передавай строками. Не подставляй вымышленные значения.
        """,
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "draftId": { "type": "integer", "minimum": 1 },
            "attributes": {
              "type": "object",
              "minProperties": 1,
              "additionalProperties": { "type": ["string", "number", "null"] }
            }
          },
          "required": ["attributes"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: false, OpenWorld: false),
        new ToolPolicy(SideEffect.Proposal, ["documents:write"], 1));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));

        var raw = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var property in args.GetProperty("attributes").EnumerateObject())
        {
            string? value;
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Null:
                    value = null;
                    break;
                case JsonValueKind.String:
                    value = property.Value.GetString();
                    break;
                case JsonValueKind.Number when DocumentAttributes.IsAmount(property.Name):
                    if (!property.Value.TryGetDecimal(out var amount))
                        return Fail("INVALID_AMOUNT", "Сумма вне допустимого диапазона.", false, meta);

                    value = amount.ToString(CultureInfo.InvariantCulture);
                    break;
                default:
                    return Fail("INVALID_ARGUMENTS", "Реквизиты платежа, кроме суммы, должны быть переданы текстом.", false, meta);
            }

            if (!raw.TryAdd(property.Name, value))
                return Fail("INVALID_ARGUMENTS", "Один и тот же реквизит платежа передан дважды.", false, meta);
        }

        if (!DocumentAttributes.TryNormalize(raw, out var attributes, out var error))
        {
            var code = error == DocumentAttributes.InvalidAmountMessage ? "INVALID_AMOUNT" : "INVALID_ARGUMENTS";
            return Fail(code, error!, false, meta);
        }

        long? draftId = args.TryGetProperty("draftId", out var id) ? id.GetInt64() : null;

        if (draftId is not null)
        {
            var snapshot = store.GetOwned(draftId.Value, ctx.ClientId, ctx.SessionId);
            if (snapshot is null)
                return Fail("DRAFT_NOT_FOUND", "Черновик не найден в этой сессии.", false, meta);

            if (snapshot.State is not ("DRAFT" or "READY"))
                return Fail("INVALID_STATE",
                    $"Черновик в состоянии {snapshot.State}, правка запрещена.", false, meta);

            var document = await bank.PatchDocumentAsync(
                ctx.ClientId, draftId.Value, attributes, null, ctx.AccessToken, ct);

            var updated = snapshot with
            {
                Attributes = DraftMapping.ToDictionary(document),
                State = DraftStore.StateFromStatus(document.Status.Id)
            };
            store.Update(updated);

            return Ok(new DraftView(updated.DraftId, updated.State, CabinetService.ToView(document)), meta);
        }

        var documentId = await bank.CreateDocumentAsync(
            ctx.ClientId, Guid.NewGuid().ToString("N"), ctx.AccessToken, ct);
        var created = await bank.PatchDocumentAsync(
            ctx.ClientId, documentId, attributes, null, ctx.AccessToken, ct);

        var draft = new DraftSnapshot(
            documentId,
            ctx.ClientId,
            ctx.SessionId,
            DraftMapping.ToDictionary(created),
            DraftStore.StateFromStatus(created.Status.Id));
        store.Put(draft);

        return Ok(new DraftView(draft.DraftId, draft.State, CabinetService.ToView(created)), meta);
    }
}

/// <summary>Marks a document as favorite. Metadata only: no document edits, no signature.</summary>
public sealed class DocumentsSetFavoriteTool(IBankApiClient bank) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "documents.set_favorite",
        "Ставит или снимает отметку «избранное» у документа. Не меняет реквизиты и не подписывает.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "documentId": { "type": "integer", "minimum": 1 },
            "isFavorite": { "type": "boolean" }
          },
          "required": ["documentId", "isFavorite"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Proposal, ["documents:write"], 1));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var documentId = args.GetProperty("documentId").GetInt64();
        var isFavorite = args.GetProperty("isFavorite").GetBoolean();

        var document = await bank.PatchDocumentAsync(
            ctx.ClientId, documentId, null, isFavorite, ctx.AccessToken, ct);

        return Ok(CabinetService.ToView(document), meta);
    }
}
