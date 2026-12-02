using System.Security.Claims;
using Tit.ToolGateway.Audit;
using Tit.ToolGateway.Auth;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Policy;

namespace Tit.ToolGateway.Endpoints;

public sealed record ConfirmDecisionRequest(string? Decision);

/// <summary>
/// The money channel: UI calls this endpoint directly with the user's JWT.
/// The agent is not in this path and cannot approve its own proposal.
/// Every answer carries <c>auditId</c> — the journal record of this decision.
/// </summary>
public static class ConfirmEndpoint
{
    public static IEndpointRouteBuilder MapConfirmEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/gateway/v1/confirmations/{tokenId}", HandleAsync)
            .RequireAuthorization();

        app.MapGet("/api/gateway/v1/audit", AuditAsync)
            .RequireAuthorization();

        return app;
    }

    private static async Task<IResult> HandleAsync(
        string tokenId,
        ConfirmDecisionRequest request,
        ClaimsPrincipal user,
        ConfirmationService service,
        BankTokenService bankTokens,
        HttpContext http,
        CancellationToken ct)
    {
        var decision = request.Decision?.Trim().ToLowerInvariant();
        if (decision is not ("approve" or "decline"))
        {
            return Results.Json(new { error = "decision должен быть approve или decline" },
                statusCode: StatusCodes.Status400BadRequest);
        }

        long clientId;
        try
        {
            clientId = OwnershipGuard.ResolveClientId(user);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status401Unauthorized);
        }

        var bankToken = bankTokens.TokenFor(clientId);
        var outcome = await service.DecideAsync(tokenId, decision, user, bankToken, ct);

        return outcome.Status switch
        {
            "SIGNED" or "DECLINED" => Results.Ok(new
            {
                status = outcome.Status,
                documentId = outcome.DocumentId,
                auditId = outcome.AuditId
            }),
            "UNKNOWN" => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error,
                auditId = outcome.AuditId
            }, statusCode: StatusCodes.Status202Accepted),
            "ALREADY_PROCESSED" => Results.Json(new
            {
                status = outcome.Status,
                message = "Подтверждение уже обработано.",
                auditId = outcome.AuditId
            }, statusCode: StatusCodes.Status409Conflict),
            "HASH_MISMATCH" => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error,
                auditId = outcome.AuditId
            }, statusCode: StatusCodes.Status409Conflict),
            "EXPIRED" => Results.Json(new
            {
                status = outcome.Status,
                message = "Срок подтверждения истёк. Платёж не отправлен.",
                auditId = outcome.AuditId
            }, statusCode: StatusCodes.Status410Gone),
            "FORBIDDEN" => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error,
                auditId = outcome.AuditId
            }, statusCode: StatusCodes.Status403Forbidden),
            "NOT_FOUND" => Results.Json(new
            {
                status = outcome.Status,
                auditId = outcome.AuditId
            }, statusCode: StatusCodes.Status404NotFound),
            "BANK_UNAVAILABLE" => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error
            }, statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error,
                auditId = outcome.AuditId
            }, statusCode: StatusCodes.Status502BadGateway)
        };
    }

    /// <summary>The caller's own audit journal (newest first). Filter with <c>?action=CONFIRMATION</c>.</summary>
    private static IResult AuditAsync(
        ClaimsPrincipal user, GatewayAudit audit, int? limit, string? action)
    {
        long clientId;
        try
        {
            clientId = OwnershipGuard.ResolveClientId(user);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status401Unauthorized);
        }

        var items = audit.Recent(clientId, limit ?? 100, string.IsNullOrWhiteSpace(action) ? null : action);
        return Results.Ok(new { items, count = items.Count });
    }
}
