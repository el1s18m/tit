using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Contracts;
using Tit.BankMock.Data;
using Tit.BankMock.Data.Entities;
using Tit.BankMock.Domain;
using Tit.BankMock.Infrastructure;

namespace Tit.BankMock.Endpoints;

public static class ClientsEndpoints
{
    public static IEndpointRouteBuilder MapClientsEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();

        api.MapGet("/clients/{id:long}", GetClientAsync);
        api.MapGet("/clients/{id:long}/counterparties", GetCounterpartiesAsync);

        return app;
    }

    private static async Task<IResult> GetClientAsync(
        long id, ClaimsPrincipal user, BankDbContext db, CancellationToken ct)
    {
        var client = await db.Clients
            .AsNoTracking()
            .Include(c => c.Accounts)
            .FirstOrDefaultAsync(c => c.Id == id, ct);

        if (client is null)
            throw new BankApiException(404, $"Клиент с id={id} не найден в системе");

        user.EnsureOwnClient(id);

        return Results.Ok(ToDto(client));
    }

    private static async Task<IResult> GetCounterpartiesAsync(
        long id, string? unp, string? name, ClaimsPrincipal user, BankDbContext db, CancellationToken ct)
    {
        var exists = await db.Clients.AnyAsync(c => c.Id == id, ct);
        if (!exists)
            throw new BankApiException(404, $"Клиент с id={id} не найден в системе");

        user.EnsureOwnClient(id);

        // Справочник маленький (десятки записей), поэтому фильтруем в памяти:
        // SQLite LIKE не умеет регистронезависимый поиск по кириллице.
        var items = await db.Counterparties
            .AsNoTracking()
            .Where(c => c.ClientId == id)
            .ToListAsync(ct);

        IEnumerable<CounterpartyEntity> filtered = items;

        if (!string.IsNullOrWhiteSpace(unp))
            filtered = filtered.Where(c => c.Unp == unp.Trim());

        if (!string.IsNullOrWhiteSpace(name))
            filtered = filtered.Where(c => c.Name.Contains(name.Trim(), StringComparison.OrdinalIgnoreCase));

        return Results.Ok(filtered.Select(ToDto).ToArray());
    }

    private static ClientDto ToDto(ClientEntity client) => new(
        client.Id,
        client.Name,
        new BranchDto(client.BranchId, client.BranchBic, client.BranchNameBic),
        client.Unp,
        new ClientTypeDto(client.TypeId, client.TypeNameShort, client.TypeDescription),
        new LawAddressDto(client.LawAddress, client.Country, client.Region, client.Zip),
        client.ChiefName is null && client.ChiefPhone is null
            ? null
            : new ContactsDto(client.ChiefName, client.ChiefPhone),
        client.Accounts
            .OrderBy(a => a.AccountNumber, StringComparer.Ordinal)
            .Select(a => a.AccountNumber)
            .ToArray());

    private static CounterpartyDto ToDto(CounterpartyEntity c) => new(
        c.CounterpartyId, c.Name, c.Unp, c.Account, c.Bank, c.Bic);
}
