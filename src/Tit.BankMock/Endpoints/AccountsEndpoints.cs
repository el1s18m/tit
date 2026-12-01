using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Contracts;
using Tit.BankMock.Data;
using Tit.BankMock.Domain;
using Tit.BankMock.Infrastructure;

namespace Tit.BankMock.Endpoints;

public static class AccountsEndpoints
{
    public static IEndpointRouteBuilder MapAccountsEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();

        api.MapGet("/accounts/{accountNumber}/balance", GetBalanceAsync);

        return app;
    }

    private static async Task<IResult> GetBalanceAsync(
        string accountNumber, ClaimsPrincipal user, BankDbContext db, CancellationToken ct)
    {
        if (!IbanValidator.HasValidShape(accountNumber))
            throw new BankApiException(400,
                "Некорректный формат IBAN: ожидается 28 символов, начинающихся с BY");

        var account = await db.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.AccountNumber == accountNumber, ct);

        if (account is null)
            throw new BankApiException(404, $"Счет {accountNumber} не найден");

        if (user.ClientId() != account.ClientId)
            throw new BankApiException(403,
                $"Счет {accountNumber} принадлежит другому клиенту");

        return Results.Ok(new BalanceDto(
            account.AccountNumber,
            account.ClientId,
            new CurrencyDto(account.CurrencyCode, account.CurrencyAlpha),
            Money.Format(account.Amount)));
    }
}
