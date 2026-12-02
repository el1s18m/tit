using System.Globalization;
using System.Text.Json;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Tools;

internal static class DraftMapping
{
    public const string AmountAttribute = "COMMON_COLUMNS_AMOUNT";

    public static Dictionary<string, string?> ToDictionary(DocumentDto document) =>
        document.Attributes.ToDictionary(a => a.EnumName, a => a.Value, StringComparer.Ordinal);

    public static string? AmountOf(DocumentDto document) =>
        document.Attributes.FirstOrDefault(a => a.EnumName == AmountAttribute)?.Value;

    public static bool TryParseAmount(string? value, out decimal amount) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);

    public static string Format(decimal amount) =>
        amount.ToString("0.00", CultureInfo.InvariantCulture);
}

/// <summary>Creates a payment draft. Optionally derives requisites from an existing document.</summary>
public sealed class DraftCreateTool(IBankApiClient bank, DraftStore store) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "drafts.create",
        "Создаёт черновик платежа. Сумма из текста пользователя сверяется с суммой выбранного документа; при расхождении возвращается AMOUNT_CONFLICT.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "sourceDocumentId": { "type": "integer", "minimum": 1 },
            "amount": { "type": "string", "minLength": 1, "maxLength": 32 }
          },
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: false, OpenWorld: false),
        new ToolPolicy(SideEffect.Proposal, ["drafts:write"], 1));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));

        long? sourceId = args.TryGetProperty("sourceDocumentId", out var source)
            ? source.GetInt64()
            : null;
        var requestedAmount = args.TryGetProperty("amount", out var amountArg)
            ? amountArg.GetString()
            : null;

        DocumentDto? sourceDocument = null;
        if (sourceId is not null)
        {
            sourceDocument = await bank.GetDocumentAsync(ctx.ClientId, sourceId.Value, ctx.AccessToken, ct);

            if (!string.IsNullOrWhiteSpace(requestedAmount))
            {
                var documentAmount = DraftMapping.AmountOf(sourceDocument);

                if (DraftMapping.TryParseAmount(requestedAmount, out var requested)
                    && DraftMapping.TryParseAmount(documentAmount, out var actual)
                    && requested != actual)
                {
                    return Fail("AMOUNT_CONFLICT",
                        $"Сумма в запросе ({DraftMapping.Format(requested)}) не совпадает с суммой документа ({DraftMapping.Format(actual)}). Уточните, какую сумму использовать.",
                        false, meta);
                }
            }
        }

        var documentId = await bank.CreateDocumentAsync(
            ctx.ClientId, Guid.NewGuid().ToString("N"), ctx.AccessToken, ct);

        var attributes = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (sourceDocument is not null)
        {
            // Copy the payee and payment requisites, but not what the bank stamped on the old
            // document (reference, received/executed dates) or its number and date.
            foreach (var attribute in sourceDocument.Attributes)
            {
                if (!DraftRequisites.SystemOnly.Contains(attribute.EnumName))
                    attributes[attribute.EnumName] = attribute.Value;
            }

            attributes["COMMON_COLUMNS_DOC_DATE"] = DateTime.UtcNow.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            attributes["COMMON_COLUMNS_DOC_NUMBER"] = (documentId % 10_000_000).ToString(CultureInfo.InvariantCulture);
        }

        if (!string.IsNullOrWhiteSpace(requestedAmount))
        {
            if (!DraftMapping.TryParseAmount(requestedAmount, out var parsed))
                return Fail("INVALID_AMOUNT", "Сумма должна быть числом.", false, meta);

            attributes[DraftMapping.AmountAttribute] = DraftMapping.Format(parsed);
        }

        var document = attributes.Count > 0
            ? await bank.PatchDocumentAsync(ctx.ClientId, documentId, attributes, null, ctx.AccessToken, ct)
            : FakeDocument(documentId, ctx.ClientId);

        var snapshot = new DraftSnapshot(
            documentId,
            ctx.ClientId,
            ctx.SessionId,
            DraftMapping.ToDictionary(document),
            DraftStore.StateFromStatus(document.Status.Id));

        store.Put(snapshot);
        return Ok(SnapshotToNode(snapshot), meta);
    }

    internal static DocumentDto FakeDocument(long id, long clientId) => new(
        id, "PAYDOCBY",
        [new AttributeDto("COMMON_COLUMNS_AMOUNT", null)],
        new StatusDto(17000, "Черновик", null, null, null),
        clientId, null, "MOBILE_CLIENT", false);

    internal static object SnapshotToNode(DraftSnapshot snapshot) => new
    {
        draftId = snapshot.DraftId,
        state = snapshot.State,
        attributes = snapshot.Attributes
    };
}

/// <summary>Patches a draft the gateway already owns for this client and session.</summary>
public sealed class DraftUpdateTool(IBankApiClient bank, DraftStore store) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "drafts.update",
        "Обновляет реквизиты черновика. Работает только с черновиком текущей сессии в состоянии DRAFT.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "draftId": { "type": "integer", "minimum": 1 },
            "attributes": { "type": "object" }
          },
          "required": ["draftId", "attributes"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: false, OpenWorld: false),
        new ToolPolicy(SideEffect.Proposal, ["drafts:write"], 1));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var draftId = args.GetProperty("draftId").GetInt64();
        var snapshot = store.GetOwned(draftId, ctx.ClientId, ctx.SessionId);

        if (snapshot is null)
            return Fail("DRAFT_NOT_FOUND", "Черновик не найден в этой сессии.", false, meta);

        if (snapshot.State is not ("DRAFT" or "READY"))
            return Fail("INVALID_STATE", $"Черновик в состоянии {snapshot.State}, правка запрещена.", false, meta);

        var attributes = args.GetProperty("attributes")
            .EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.GetString(),
                StringComparer.Ordinal);

        if (attributes.Count == 0)
            return Fail("INVALID_ARGUMENTS", "Нужен хотя бы один атрибут.", false, meta);

        var document = await bank.PatchDocumentAsync(ctx.ClientId, draftId, attributes, null, ctx.AccessToken, ct);
        var updated = snapshot with
        {
            Attributes = DraftMapping.ToDictionary(document),
            State = DraftStore.StateFromStatus(document.Status.Id)
        };
        store.Update(updated);

        return Ok(DraftCreateTool.SnapshotToNode(updated), meta);
    }
}

/// <summary>Cancels a draft locally: the bank API has no delete, and an unsigned draft is safe.</summary>
public sealed class DraftCancelTool(DraftStore store) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "drafts.cancel",
        "Отменяет черновик в текущей сессии. Отмена локальная: банковский документ не удаляется.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "draftId": { "type": "integer", "minimum": 1 }
          },
          "required": ["draftId"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Proposal, ["drafts:write"], 1));

    protected override Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var draftId = args.GetProperty("draftId").GetInt64();
        var snapshot = store.GetOwned(draftId, ctx.ClientId, ctx.SessionId);

        if (snapshot is null)
            return Task.FromResult(Fail("DRAFT_NOT_FOUND", "Черновик не найден в этой сессии.", false, meta));

        var cancelled = snapshot with { State = "CANCELLED" };
        store.Update(cancelled);

        return Task.FromResult(Ok(DraftCreateTool.SnapshotToNode(cancelled), meta));
    }
}
