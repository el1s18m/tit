using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Auth;
using Tit.Bank.Contracts;
using Tit.BankMock.Data;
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

        // Переключатель организаций в кабинете: короткий список без токена.
        app.MapGet("/_dev/clients", async (BankDbContext db, CancellationToken ct) =>
        {
            var clients = await db.Clients
                .AsNoTracking()
                .OrderBy(c => c.Id)
                .Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    unp = c.Unp,
                    typeNameShort = c.TypeNameShort
                })
                .ToListAsync(ct);

            return Results.Ok(clients);
        });

        return app;
    }
}
