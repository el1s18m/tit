using System.Security.Claims;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Audit;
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
    string Subject,
    DateTimeOffset? IssuedAt = null,
    string? IssuedAuditId = null,
    string? Decision = null,
    DateTimeOffset? DecidedAt = null,
    string? DecisionAuditId = null,
    string? Outcome = null,
    string? DocumentId = null);

public sealed record ConfirmOutcome(string Status, string? DocumentId, ToolError? Error, string? AuditId = null)
{
    public static ConfirmOutcome Of(
        string status, string? documentId = null, ToolError? error = null, string? auditId = null) =>
        new(status, documentId, error, auditId);
}

/// <summary>
/// Issues single-use confirmation tokens and performs the irreversible sign exactly once.
/// The token is bound to the human's subject, the session and the hash of the requisites
/// the human was shown; the agent is not a party here. Every step lands in the audit journal:
/// request, decision (approve / decline), silence (expiry), refusal and the bank's answer.
/// </summary>
public sealed class ConfirmationService(
    IBankApiClient bank, DraftStore store, TimeProvider clock, GatewayAudit? audit = null)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly Dictionary<string, ConfirmationToken> _tokens = new(StringComparer.Ordinal);
    private readonly GatewayAudit _audit = audit ?? new GatewayAudit(null, clock);

    public Task<ConfirmationToken> IssueAsync(DraftSnapshot draft, ToolContext ctx)
    {
        ExpireStale();

        ConfirmationToken token;
        var superseded = new List<ConfirmationToken>();

        lock (_gate)
        {
            // One pending token per session: an older unspent token is retired.
            foreach (var existing in _tokens.Values
                         .Where(t => t.SessionId == ctx.SessionId && !t.Used)
                         .ToArray())
            {
                _tokens[existing.Id] = existing with { Used = true, Outcome = "SUPERSEDED" };
                superseded.Add(existing);
            }

            var now = clock.GetUtcNow();
            token = new ConfirmationToken(
                Id: Guid.NewGuid().ToString("N"),
                SessionId: ctx.SessionId,
                DraftId: draft.DraftId,
                DraftHash: CanonicalDraft.Hash(draft),
                ExpiresAt: now.Add(Ttl),
                Used: false,
                ClientId: draft.ClientId,
                Subject: SubjectOf(ctx.User) ?? draft.ClientId.ToString(),
                IssuedAt: now);

            _tokens[token.Id] = token;
        }

        foreach (var old in superseded)
        {
            _audit.Write("CONFIRMATION_SUPERSEDED", old.ClientId, old.SessionId, new
            {
                tokenId = old.Id,
                draftId = old.DraftId,
                replacedBy = token.Id,
                note = "Старый запрос подтверждения отозван новым; по нему подписать нельзя."
            });
        }

        var auditId = _audit.Write("CONFIRMATION_REQUESTED", token.ClientId, token.SessionId, new
        {
            tokenId = token.Id,
            draftId = token.DraftId,
            draftHash = token.DraftHash,
            expiresAt = token.ExpiresAt,
            requestedBy = "agent",
            approver = token.Subject,
            requisites = DraftRequisites.Summary(draft.Attributes),
            note = "Реквизиты предъявлены человеку; подпись возможна только его явным решением."
        });

        lock (_gate)
        {
            token = _tokens[token.Id] with { IssuedAuditId = auditId };
            _tokens[token.Id] = token;
        }

        return Task.FromResult(token);
    }

    public ConfirmationToken? GetToken(string tokenId)
    {
        ExpireStale();

        lock (_gate)
        {
            return _tokens.TryGetValue(tokenId, out var token) ? token : null;
        }
    }

    /// <summary>
    /// Silence is a "no": an unanswered token expires, the draft is not signed, and the
    /// expiry itself is recorded. Called on every access and by a background sweep.
    /// </summary>
    public int ExpireStale()
    {
        var expired = new List<ConfirmationToken>();
        var now = clock.GetUtcNow();

        lock (_gate)
        {
            foreach (var token in _tokens.Values.Where(t => !t.Used && now >= t.ExpiresAt).ToArray())
            {
                var updated = token with { Used = true, Outcome = "EXPIRED", DecidedAt = now };
                _tokens[token.Id] = updated;
                expired.Add(updated);

                var draft = store.GetOwned(token.DraftId, token.ClientId, token.SessionId);
                if (draft?.State == "AWAIT_CONFIRM")
                    store.Update(draft with { State = "READY" });
            }
        }

        foreach (var token in expired)
        {
            var auditId = _audit.Write("CONFIRMATION_EXPIRED", token.ClientId, token.SessionId, new
            {
                tokenId = token.Id,
                draftId = token.DraftId,
                expiresAt = token.ExpiresAt,
                reason = "Пользователь не ответил за отведённое время.",
                result = "Платёж не отправлен."
            });

            lock (_gate)
            {
                _tokens[token.Id] = _tokens[token.Id] with { DecisionAuditId = auditId };
            }
        }

        return expired.Count;
    }

    public async Task<ConfirmOutcome> DecideAsync(
        string tokenId, string decision, ClaimsPrincipal user, string accessToken = "",
        CancellationToken ct = default)
    {
        ExpireStale();

        var approve = !string.Equals(decision, "decline", StringComparison.OrdinalIgnoreCase);
        var subject = SubjectOf(user);
        var callerClientId = ClientIdOf(user);
        ConfirmationToken token;
        DraftSnapshot draft;

        lock (_gate)
        {
            if (!_tokens.TryGetValue(tokenId, out var existing))
                return Refuse("NOT_FOUND", callerClientId, null, tokenId, "Подтверждение не найдено.");

            token = existing;

            if (existing.Outcome == "EXPIRED")
                return Refuse("EXPIRED", existing.ClientId, existing.SessionId, tokenId,
                    "Срок подтверждения истёк, платёж не отправлен.", existing.DraftId);

            if (existing.Used)
                return Refuse("ALREADY_PROCESSED", existing.ClientId, existing.SessionId, tokenId,
                    $"Решение по подтверждению уже принято ({existing.Outcome ?? existing.Decision ?? "обработано"}).",
                    existing.DraftId);

            if (!string.Equals(subject, existing.Subject, StringComparison.Ordinal))
                return Refuse("FORBIDDEN", existing.ClientId, existing.SessionId, tokenId,
                    "Подтверждение принадлежит другому пользователю.", existing.DraftId,
                    new ToolError("FORBIDDEN", "Подтверждение принадлежит другому пользователю.", false));

            var owned = store.GetOwned(existing.DraftId, existing.ClientId, existing.SessionId);
            if (owned is null)
                return Refuse("NOT_FOUND", existing.ClientId, existing.SessionId, tokenId,
                    "Черновик подтверждения не найден.", existing.DraftId);

            draft = owned;

            if (!string.Equals(CanonicalDraft.Hash(owned), existing.DraftHash, StringComparison.Ordinal))
            {
                _tokens[tokenId] = existing with { Used = true, Outcome = "HASH_MISMATCH" };
                return Refuse("HASH_MISMATCH", existing.ClientId, existing.SessionId, tokenId,
                    "Реквизиты изменились после выдачи подтверждения.", existing.DraftId,
                    new ToolError("HASH_MISMATCH", "Реквизиты изменились после выдачи подтверждения.", false));
            }

            if (!approve)
            {
                var now = clock.GetUtcNow();
                token = existing with { Used = true, Decision = "decline", DecidedAt = now, Outcome = "DECLINED" };
                _tokens[tokenId] = token;
                store.Update(owned with { State = "DECLINED" });
            }
        }

        if (!approve)
        {
            var declineId = _audit.Write("CONFIRMATION_DECLINED", token.ClientId, token.SessionId, new
            {
                tokenId,
                draftId = token.DraftId,
                decision = "decline",
                decidedBy = subject,
                decidedAt = token.DecidedAt,
                channel = "ui",
                requisites = DraftRequisites.Summary(draft.Attributes),
                result = "Платёж не отправлен: пользователь отказался."
            });
            Remember(tokenId, t => t with { DecisionAuditId = declineId });
            return ConfirmOutcome.Of("DECLINED", auditId: declineId);
        }

        // The person approves what they saw. Re-read the document from the bank and make sure
        // its requisites still hash to what was shown, so a change made elsewhere cannot be signed.
        DocumentDto fresh;
        try
        {
            fresh = await bank.GetDocumentAsync(token.ClientId, token.DraftId, accessToken, ct);
        }
        catch (BankApiException ex) when (ex.Status == 404)
        {
            return Refuse("NOT_FOUND", token.ClientId, token.SessionId, tokenId,
                "Документ не найден в банке.", token.DraftId);
        }
        catch (Exception ex) when (ex is BankApiException or TaskCanceledException or TimeoutException or HttpRequestException)
        {
            _audit.Write("CONFIRMATION_DEFERRED", token.ClientId, token.SessionId, new
            {
                tokenId,
                draftId = token.DraftId,
                reason = "Не удалось перепроверить реквизиты в банке перед подписью.",
                result = "Подпись не выполнялась, подтверждение остаётся в силе — можно повторить."
            });
            return ConfirmOutcome.Of("BANK_UNAVAILABLE", error: new ToolError(
                "BANK_UNAVAILABLE",
                "Банк сейчас не отвечает, поэтому подпись не выполнялась. Подтверждение остаётся в силе — повторите через минуту.",
                true));
        }

        var freshSnapshot = draft with
        {
            Attributes = fresh.Attributes.ToDictionary(a => a.EnumName, a => a.Value, StringComparer.Ordinal)
        };

        if (!string.Equals(CanonicalDraft.Hash(freshSnapshot), token.DraftHash, StringComparison.Ordinal))
        {
            Remember(tokenId, t => t with { Used = true, Outcome = "HASH_MISMATCH" });
            return Refuse("HASH_MISMATCH", token.ClientId, token.SessionId, tokenId,
                "Реквизиты документа в банке изменились после того, как их показали пользователю.", token.DraftId,
                new ToolError("HASH_MISMATCH",
                    "Реквизиты документа изменились после показа вам, поэтому подпись отменена. Запросите подтверждение заново.",
                    false));
        }

        // Claim single-use before the irreversible call: a second request must not sign.
        lock (_gate)
        {
            var current = _tokens[tokenId];
            if (current.Outcome == "EXPIRED" || clock.GetUtcNow() >= current.ExpiresAt)
                return Refuse("EXPIRED", current.ClientId, current.SessionId, tokenId,
                    "Срок подтверждения истёк, платёж не отправлен.", current.DraftId);

            if (current.Used)
                return Refuse("ALREADY_PROCESSED", current.ClientId, current.SessionId, tokenId,
                    "Решение по подтверждению уже принято.", current.DraftId);

            token = current with { Used = true, Decision = "approve", DecidedAt = clock.GetUtcNow() };
            _tokens[tokenId] = token;
        }

        var approveId = _audit.Write("CONFIRMATION_APPROVED", token.ClientId, token.SessionId, new
        {
            tokenId,
            draftId = token.DraftId,
            decision = "approve",
            decidedBy = subject,
            decidedAt = token.DecidedAt,
            channel = "ui",
            draftHash = token.DraftHash,
            requisites = DraftRequisites.Summary(freshSnapshot.Attributes),
            note = "Явное подтверждение человека получено до отправки в банк."
        });
        Remember(tokenId, t => t with { DecisionAuditId = approveId });

        try
        {
            var document = await bank.SignDocumentAsync(
                token.ClientId, token.DraftId, Guid.NewGuid().ToString("N"), accessToken, ct);

            Update(token, "SIGNED");
            Remember(tokenId, t => t with { Outcome = "SIGNED", DocumentId = document.Id.ToString() });
            _audit.Write("PAYMENT_SIGNED", token.ClientId, token.SessionId, new
            {
                tokenId,
                draftId = token.DraftId,
                documentId = document.Id,
                bankStatus = new { id = document.Status.Id, name = document.Status.Name },
                confirmationEventId = approveId
            });

            return ConfirmOutcome.Of("SIGNED", document.Id.ToString(), auditId: approveId);
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException
                                   || ex is BankApiException { Status: 408 or 504 or >= 500 })
        {
            Update(token, "AWAIT_RECONCILE");
            Remember(tokenId, t => t with { Outcome = "UNKNOWN" });
            _audit.Write("PAYMENT_SIGN_UNKNOWN", token.ClientId, token.SessionId, new
            {
                tokenId,
                draftId = token.DraftId,
                error = ex.Message,
                note = "Банк не подтвердил результат. Автоповтора нет; нужна сверка статуса документа.",
                confirmationEventId = approveId
            });

            return ConfirmOutcome.Of("UNKNOWN", error: new ToolError(
                "UNKNOWN_SIGN_OUTCOME",
                "Банк не подтвердил результат подписи. Отправлено, статус уточняется.",
                true), auditId: approveId);
        }
        catch (BankApiException ex)
        {
            Update(token, "FAILED");
            Remember(tokenId, t => t with { Outcome = "FAILED" });
            _audit.Write("PAYMENT_SIGN_FAILED", token.ClientId, token.SessionId, new
            {
                tokenId,
                draftId = token.DraftId,
                httpStatus = ex.Status,
                code = ex.Code,
                error = ex.Message,
                confirmationEventId = approveId
            });

            return ConfirmOutcome.Of("FAILED", error: new ToolError(ex.Code, ex.Message, false), auditId: approveId);
        }
    }

    private ConfirmOutcome Refuse(
        string status, long clientId, string? sessionId, string tokenId, string reason,
        long? draftId = null, ToolError? error = null)
    {
        var auditId = _audit.Write("CONFIRMATION_REFUSED", clientId, sessionId, new
        {
            tokenId,
            draftId,
            status,
            reason,
            result = "Подпись не выполнялась."
        });

        return ConfirmOutcome.Of(status, error: error, auditId: auditId);
    }

    private void Update(ConfirmationToken token, string state)
    {
        var draft = store.GetOwned(token.DraftId, token.ClientId, token.SessionId);
        if (draft is not null)
            store.Update(draft with { State = state });
    }

    private void Remember(string tokenId, Func<ConfirmationToken, ConfirmationToken> change)
    {
        lock (_gate)
        {
            if (_tokens.TryGetValue(tokenId, out var token))
                _tokens[tokenId] = change(token);
        }
    }

    private static string? SubjectOf(ClaimsPrincipal user) =>
        user.FindFirst("sub")?.Value ?? user.FindFirst("client_id")?.Value;

    private static long ClientIdOf(ClaimsPrincipal user) =>
        long.TryParse(user.FindFirst("client_id")?.Value ?? user.FindFirst("sub")?.Value, out var id) ? id : 0;
}

/// <summary>Sweeps unanswered confirmations so silence is recorded even if nobody asks again.</summary>
public sealed class ConfirmationExpiryService(ConfirmationService service) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                service.ExpireStale();
            }
            catch
            {
                // The sweep is best-effort; access paths expire tokens too.
            }
        }
    }
}
