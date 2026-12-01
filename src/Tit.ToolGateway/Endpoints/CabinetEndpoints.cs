using System.Security.Claims;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Auth;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Cabinet;
using Tit.ToolGateway.Policy;

namespace Tit.ToolGateway.Endpoints;

public sealed record DocumentCreateRequest(IReadOnlyDictionary<string, string?>? Attributes);
public sealed record DocumentPatchRequest(
    IReadOnlyDictionary<string, string?>? Attributes, bool? IsFavorite);

/// <summary>
/// Curated REST facade for the cabinet. The browser talks only to these routes and
/// never learns the bank address or holds a bank token.
/// </summary>
public static class CabinetEndpoints
{
    public static IEndpointRouteBuilder MapCabinetEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/gateway/v1/cabinet").RequireAuthorization();

        api.MapGet("/clients", ListClientsAsync);
        api.MapGet("/dashboard", DashboardAsync);
        api.MapGet("/documents", DocumentsAsync);
        api.MapGet("/documents/{id:long}", GetDocumentAsync);
        api.MapPost("/documents", CreateDocumentAsync);
        api.MapPatch("/documents/{id:long}", UpdateDocumentAsync);
        api.MapPost("/documents/{id:long}/sign", SignAsync);
        api.MapGet("/accounts/{account}/balance", BalanceAsync);

        return app;
    }

    private static async Task<IResult> ListClientsAsync(
        ClaimsPrincipal user,
        IBankApiClient bank,
        BankTokenService bankTokens,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        try
        {
            var clients = await bank.ListClientsAsync(bankTokens.TokenFor(clientId), ct);
            return Results.Ok(clients.Select(CabinetService.ToSummaryView).ToArray());
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static async Task<IResult> DashboardAsync(
        ClaimsPrincipal user,
        CabinetService cabinet,
        BankTokenService bankTokens,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        try
        {
            return Results.Ok(await cabinet.GetDashboardAsync(
                clientId, bankTokens.TokenFor(clientId), ct));
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static async Task<IResult> DocumentsAsync(
        ClaimsPrincipal user,
        CabinetService cabinet,
        BankTokenService bankTokens,
        string? docType,
        int? statusId,
        string? dateFrom,
        string? dateTo,
        bool? isFavorite,
        string? search,
        int? limit,
        int? offset,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        var query = new DocumentQuery(
            docType,
            dateFrom,
            dateTo,
            null,
            Math.Clamp(limit ?? 50, 1, 100),
            statusId,
            isFavorite,
            search,
            Math.Max(offset ?? 0, 0));

        try
        {
            return Results.Ok(await cabinet.GetDocumentsAsync(
                clientId, query, bankTokens.TokenFor(clientId), ct));
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static async Task<IResult> GetDocumentAsync(
        long id,
        ClaimsPrincipal user,
        CabinetService cabinet,
        BankTokenService bankTokens,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        try
        {
            return Results.Ok(await cabinet.GetDocumentAsync(
                clientId, id, bankTokens.TokenFor(clientId), ct));
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static async Task<IResult> CreateDocumentAsync(
        DocumentCreateRequest? request,
        ClaimsPrincipal user,
        CabinetService cabinet,
        BankTokenService bankTokens,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        try
        {
            var document = await cabinet.CreateDocumentAsync(
                clientId, request?.Attributes, bankTokens.TokenFor(clientId), ct);
            return Results.Ok(document);
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static async Task<IResult> UpdateDocumentAsync(
        long id,
        DocumentPatchRequest? request,
        ClaimsPrincipal user,
        CabinetService cabinet,
        BankTokenService bankTokens,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        if (request is null || (request.Attributes is null && request.IsFavorite is null))
        {
            return Results.Json(new { error = "Передайте attributes и/или isFavorite" },
                statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var document = await cabinet.UpdateDocumentAsync(
                clientId, id, request.Attributes, request.IsFavorite,
                bankTokens.TokenFor(clientId), ct);
            return Results.Ok(document);
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static async Task<IResult> SignAsync(
        long id,
        ClaimsPrincipal user,
        CabinetService cabinet,
        BankTokenService bankTokens,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        try
        {
            var document = await cabinet.SignAsync(
                clientId, id, bankTokens.TokenFor(clientId), ct);
            return Results.Ok(document);
        }
        catch (BankApiException ex) when (ex.Status is 408 or 504 or >= 500)
        {
            return Results.Json(
                new { status = "UNKNOWN", error = ex.Code, message = ex.Message },
                statusCode: StatusCodes.Status202Accepted);
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException)
        {
            return Results.Json(
                new
                {
                    status = "UNKNOWN",
                    error = "UNKNOWN_SIGN_OUTCOME",
                    message = "Банк не подтвердил результат подписи. Статус уточняется."
                },
                statusCode: StatusCodes.Status202Accepted);
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static async Task<IResult> BalanceAsync(
        string account,
        ClaimsPrincipal user,
        IBankApiClient bank,
        BankTokenService bankTokens,
        CancellationToken ct)
    {
        if (!TryClient(user, out var clientId, out var error))
            return error!;

        try
        {
            var balance = await bank.GetBalanceAsync(
                account, bankTokens.TokenFor(clientId), ct);
            if (balance.ClientId != clientId)
            {
                return Results.Json(new { error = "Счёт принадлежит другому клиенту" },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(new AccountView(
                balance.AccountNumber, balance.Currency.AlphaCode, balance.Balance, false));
        }
        catch (BankApiException ex)
        {
            return Problem(ex);
        }
    }

    private static bool TryClient(
        ClaimsPrincipal user, out long clientId, out IResult? error)
    {
        try
        {
            clientId = OwnershipGuard.ResolveClientId(user);
            error = null;
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            clientId = 0;
            error = Results.Json(new { error = ex.Message },
                statusCode: StatusCodes.Status401Unauthorized);
            return false;
        }
    }

    private static IResult Problem(BankApiException ex) =>
        Results.Json(
            new { error = ex.Code, message = ex.Message, requestId = ex.RequestId },
            statusCode: ex.Status);
}
