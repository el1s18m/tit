using System.Security.Claims;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Confirmations;

public sealed record ConfirmationToken(
    string Id,
    string SessionId,
    long DraftId,
    string DraftHash,
    DateTimeOffset ExpiresAt,
    bool Used,
    long ClientId,
    string Subject);

public sealed record ConfirmOutcome(string Status, string? DocumentId, ToolError? Error)
{
    public static ConfirmOutcome Of(string status, string? documentId = null, ToolError? error = null) =>
        new(status, documentId, error);
}

/// <summary>
/// Issues single-use confirmation tokens and performs the irreversible sign exactly once.
/// The token is bound to the human's subject and the session; the agent is not a party here.
/// </summary>
public sealed class ConfirmationService(IBankApiClient bank, DraftStore store, TimeProvider clock)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly Dictionary<string, ConfirmationToken> _tokens = new(StringComparer.Ordinal);

    public Task<ConfirmationToken> IssueAsync(DraftSnapshot draft, ToolContext ctx)
    {
        lock (_gate)
        {
            // One pending token per session: an older unspent token is retired.
            foreach (var existing in _tokens.Values
                         .Where(t => t.SessionId == ctx.SessionId && !t.Used)
                         .ToArray())
            {
                _tokens[existing.Id] = existing with { Used = true };
            }

            var token = new ConfirmationToken(
                Id: Guid.NewGuid().ToString("N"),
                SessionId: ctx.SessionId,
                DraftId: draft.DraftId,
                DraftHash: CanonicalDraft.Hash(draft),
                ExpiresAt: clock.GetUtcNow().Add(Ttl),
                Used: false,
                ClientId: draft.ClientId,
                Subject: SubjectOf(ctx.User) ?? draft.ClientId.ToString());

            _tokens[token.Id] = token;
            return Task.FromResult(token);
        }
    }

    public ConfirmationToken? GetToken(string tokenId)
    {
        lock (_gate)
        {
            return _tokens.TryGetValue(tokenId, out var token) ? token : null;
        }
    }

    public async Task<ConfirmOutcome> DecideAsync(
        string tokenId, string decision, ClaimsPrincipal user, string accessToken = "",
        CancellationToken ct = default)
    {
        ConfirmationToken token;

        lock (_gate)
        {
            if (!_tokens.TryGetValue(tokenId, out var existing))
                return ConfirmOutcome.Of("NOT_FOUND");

            if (existing.Used)
                return ConfirmOutcome.Of("ALREADY_PROCESSED");

            if (clock.GetUtcNow() >= existing.ExpiresAt)
            {
                _tokens[tokenId] = existing with { Used = true };
                return ConfirmOutcome.Of("EXPIRED");
            }

            var subject = SubjectOf(user);
            if (!string.Equals(subject, existing.Subject, StringComparison.Ordinal))
                return ConfirmOutcome.Of("FORBIDDEN",
                    error: new ToolError("FORBIDDEN", "Подтверждение принадлежит другому пользователю.", false));

            var draft = store.GetOwned(existing.DraftId, existing.ClientId, existing.SessionId);
            if (draft is null)
                return ConfirmOutcome.Of("NOT_FOUND");

            if (!string.Equals(CanonicalDraft.Hash(draft), existing.DraftHash, StringComparison.Ordinal))
            {
                _tokens[tokenId] = existing with { Used = true };
                return ConfirmOutcome.Of("HASH_MISMATCH",
                    error: new ToolError("HASH_MISMATCH", "Реквизиты изменились после выдачи подтверждения.", false));
            }

            if (string.Equals(decision, "decline", StringComparison.OrdinalIgnoreCase))
            {
                _tokens[tokenId] = existing with { Used = true };
                store.Update(draft with { State = "DECLINED" });
                return ConfirmOutcome.Of("DECLINED");
            }

            // Claim single-use before the irreversible call: a second request must not sign.
            token = existing with { Used = true };
            _tokens[tokenId] = token;
        }

        try
        {
            var document = await bank.SignDocumentAsync(
                token.ClientId, token.DraftId, Guid.NewGuid().ToString("N"), accessToken, ct);

            var draft = store.GetOwned(token.DraftId, token.ClientId, token.SessionId);
            if (draft is not null)
                store.Update(draft with { State = "SIGNED" });

            return ConfirmOutcome.Of("SIGNED", document.Id.ToString());
        }
        catch (BankApiException ex) when (ex.Status is 408 or 504 or >= 500)
        {
            var draft = store.GetOwned(token.DraftId, token.ClientId, token.SessionId);
            if (draft is not null)
                store.Update(draft with { State = "AWAIT_RECONCILE" });

            return ConfirmOutcome.Of("UNKNOWN", error: new ToolError(
                "UNKNOWN_SIGN_OUTCOME",
                "Банк не подтвердил результат подписи. Отправлено, статус уточняется.",
                true));
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException)
        {
            var draft = store.GetOwned(token.DraftId, token.ClientId, token.SessionId);
            if (draft is not null)
                store.Update(draft with { State = "AWAIT_RECONCILE" });

            return ConfirmOutcome.Of("UNKNOWN", error: new ToolError(
                "UNKNOWN_SIGN_OUTCOME",
                "Банк не подтвердил результат подписи. Отправлено, статус уточняется.",
                true));
        }
        catch (BankApiException ex)
        {
            var draft = store.GetOwned(token.DraftId, token.ClientId, token.SessionId);
            if (draft is not null)
                store.Update(draft with { State = "FAILED" });

            return ConfirmOutcome.Of("FAILED", error: new ToolError(ex.Code, ex.Message, false));
        }
    }

    private static string? SubjectOf(ClaimsPrincipal user) =>
        user.FindFirst("sub")?.Value ?? user.FindFirst("client_id")?.Value;
}
