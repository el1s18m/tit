using Tit.BankMock.Auth;
using Tit.BankMock.Contracts;
using Tit.BankMock.Domain;

namespace Tit.BankMock.Endpoints;

public static class DevEndpoints
{
    /// <summary>
    /// Выдаёт демо-токен. В реальном ДБО токен выдаёт сервер авторизации банка,
    /// здесь он нужен, чтобы агент и тесты ходили с настоящим JWT.
    /// </summary>
    public static IEndpointRouteBuilder MapDevEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/_dev/token", (long? clientId, long? postId, TokenService tokens) =>
        {
            if (clientId is null or <= 0)
                throw new BankApiException(400, "Параметр clientId обязателен и должен быть положительным");

            var token = tokens.Create(clientId.Value, postId ?? 1100000025);
            return Results.Ok(new { accessToken = token, expiresIn = 3600, tokenType = "Bearer" });
        });

        return app;
    }
}
