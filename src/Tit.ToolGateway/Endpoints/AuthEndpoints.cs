using Tit.ToolGateway.Auth;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Endpoints;

public sealed record DevLoginRequest(long? ClientId, long? PostId, string? CertSerial);

/// <summary>Dev-stand login: exchanges a client id for a client JWT. Development only.</summary>
public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/gateway/v1/auth/dev-login", HandleAsync);
        return app;
    }

    private static async Task<IResult> HandleAsync(
        DevLoginRequest request,
        IConfiguration configuration,
        IWebHostEnvironment environment,
        IBankApiClient bank,
        BankTokenService bankTokens,
        ClientTokenService clientTokens,
        CancellationToken ct)
    {
        var enabled = environment.IsDevelopment()
                      && configuration.GetValue("Gateway:DevAuth:Enabled", false);
        if (!enabled)
            return Results.NotFound();

        if (request.ClientId is null or <= 0)
            return Results.BadRequest(new { error = "clientId обязателен и должен быть положительным" });

        var clientId = request.ClientId.Value;

        try
        {
            await bank.GetClientAsync(clientId, bankTokens.TokenFor(clientId), ct);
        }
        catch (BankApiException ex) when (ex.Status == 404)
        {
            return Results.BadRequest(new { error = $"Клиент с id={clientId} не найден" });
        }
        catch (BankApiException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status502BadGateway);
        }

        var token = clientTokens.Create(
            clientId,
            request.PostId ?? BankTokenService.DefaultPostId,
            request.CertSerial ?? BankTokenService.DefaultCertSerial);

        return Results.Ok(new
        {
            accessToken = token,
            clientId,
            expiresAt = DateTimeOffset.UtcNow.Add(ClientTokenService.Ttl)
        });
    }
}
