using System.Text.Json;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Cabinet;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Tools;

/// <summary>Requests a human confirmation token. It never signs and never accepts amount changes.</summary>
public sealed class ConfirmRequestPaymentTool(
    ConfirmationService service, DraftStore store, IBankApiClient bank) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "confirmations.request_payment",
        "Выдаёт токен подтверждения для черновика. Подпись делает только человек через UI; повторное использование токена запрещено.",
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
        new ToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: false, OpenWorld: false),
        new ToolPolicy(SideEffect.Proposal, ["confirmations:write"], 1));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var draftId = args.GetProperty("draftId").GetInt64();
        var snapshot = store.GetOwned(draftId, ctx.ClientId, ctx.SessionId);

        if (snapshot is null)
            return Fail("DRAFT_NOT_FOUND", "Черновик не найден в этой сессии.", false, meta);

        if (snapshot.State is not ("DRAFT" or "READY"))
            return Fail("INVALID_STATE", $"Черновик в состоянии {snapshot.State}, подтверждение недоступно.", false, meta);

        // The bank document is the truth: the person is shown exactly what the bank holds,
        // and the token hash is computed over the same requisites.
        var document = await bank.GetDocumentAsync(ctx.ClientId, draftId, ctx.AccessToken, ct);
        var attributes = DraftMapping.ToDictionary(document);
        var missing = DraftRequisites.Missing(attributes);

        if (missing.Count > 0)
        {
            store.Update(snapshot with { Attributes = attributes, State = DraftStore.StateFromStatus(document.Status.Id) });
            return Fail("DRAFT_INCOMPLETE",
                $"Черновик не готов к подписанию: не заполнены {string.Join(", ", missing)}. " +
                "Подтверждение не запрашивалось — сначала дополните реквизиты.",
                false, meta);
        }

        var awaiting = snapshot with { Attributes = attributes, State = "AWAIT_CONFIRM" };
        store.Update(awaiting);

        var token = await service.IssueAsync(awaiting, ctx);
        var balanceCheck = await BalanceCheck.RunAsync(bank, ctx, draftId, attributes, ct);

        return Ok(new
        {
            tokenId = token.Id,
            draftId = token.DraftId,
            state = awaiting.State,
            expiresAt = token.ExpiresAt,
            draftHash = token.DraftHash,
            auditId = token.IssuedAuditId,
            document = CabinetService.ToView(document),
            balanceCheck,
            notice = "Черновик платежа подготовлен. Платёж будет отправлен только после явного подтверждения пользователем."
        }, meta);
    }
}

/// <summary>Status of a confirmation, read from the draft state so the agent can leave AWAIT_CONFIRM.</summary>
public sealed class ConfirmGetStatusTool(
    ConfirmationService service, DraftStore store, TimeProvider clock) : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "confirmations.get_status",
        "Возвращает состояние подтверждения по токену: PENDING, SIGNED, DECLINED, EXPIRED, CANCELLED, FAILED или UNKNOWN, а также кто и когда принял решение.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "tokenId": { "type": "string", "minLength": 1, "maxLength": 64 }
          },
          "required": ["tokenId"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["confirmations:read"], 1));

    protected override Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var tokenId = args.GetProperty("tokenId").GetString()!;
        var token = service.GetToken(tokenId);

        if (token is null)
            return Task.FromResult(Fail("NOT_FOUND", "Подтверждение не найдено.", false, meta));

        var draft = store.GetOwned(token.DraftId, token.ClientId, token.SessionId);
        var status = StatusOf(token, draft);

        return Task.FromResult(Ok(new
        {
            tokenId,
            status,
            draftId = token.DraftId,
            expiresAt = token.ExpiresAt,
            issuedAt = token.IssuedAt,
            decision = token.Decision,
            decidedAt = token.DecidedAt,
            documentId = token.DocumentId,
            requestAuditId = token.IssuedAuditId,
            decisionAuditId = token.DecisionAuditId
        }, meta));
    }

    private string StatusOf(ConfirmationToken token, DraftSnapshot? draft)
    {
        if (draft?.State is "SIGNED" or "EXECUTED" || token.Outcome == "SIGNED")
            return "SIGNED";

        if (draft?.State is "DECLINED" || token.Outcome == "DECLINED")
            return "DECLINED";

        if (token.Outcome == "EXPIRED" || (!token.Used && clock.GetUtcNow() >= token.ExpiresAt))
            return "EXPIRED";

        if (token.Outcome is "HASH_MISMATCH" or "SUPERSEDED")
            return "CANCELLED";

        if (token.Outcome == "FAILED")
            return "FAILED";

        if (draft?.State is "AWAIT_RECONCILE" or "FAILED" or "CANCELLED" or null)
            return "UNKNOWN";

        return token.Used ? "UNKNOWN" : "PENDING";
    }
}
