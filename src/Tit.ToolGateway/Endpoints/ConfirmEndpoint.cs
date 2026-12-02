using System.Linq;
using System.Security.Claims;
using Tit.ToolGateway.Auth;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Policy;

namespace Tit.ToolGateway.Endpoints;

public sealed record ConfirmDecisionRequest(string? Decision);

/// <summary>
/// The money channel: UI calls this endpoint directly with the user's JWT.
/// The agent is not in this path and cannot approve its own proposal.
/// </summary>
public static class ConfirmEndpoint
{
    public static IEndpointRouteBuilder MapConfirmEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/gateway/v1/confirmations/{tokenId}", HandleAsync)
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
                documentId = outcome.DocumentId
            }),
            "UNKNOWN" => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error
            }, statusCode: StatusCodes.Status202Accepted),
            "ALREADY_PROCESSED" => Results.Json(new
            {
                status = outcome.Status,
                message = "Подтверждение уже обработано."
            }, statusCode: StatusCodes.Status409Conflict),
            "HASH_MISMATCH" => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error
            }, statusCode: StatusCodes.Status409Conflict),
            "EXPIRED" => Results.Json(new
            {
                status = outcome.Status,
                message = "Срок подтверждения истёк."
            }, statusCode: StatusCodes.Status410Gone),
            "FORBIDDEN" => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error
            }, statusCode: StatusCodes.Status403Forbidden),
            "NOT_FOUND" => Results.Json(new
            {
                status = outcome.Status
            }, statusCode: StatusCodes.Status404NotFound),
            _ => Results.Json(new
            {
                status = outcome.Status,
                error = outcome.Error
            }, statusCode: StatusCodes.Status502BadGateway)
        };
    }
}
