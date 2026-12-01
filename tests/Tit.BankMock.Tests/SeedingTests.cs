using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tit.BankMock.Data;

namespace Tit.BankMock.Tests;

public class SeedingTests : IClassFixture<BankMockFactory>
{
    private readonly BankMockFactory _factory;

    public SeedingTests(BankMockFactory factory) => _factory = factory;

    [Fact]
    public async Task Seeds_clients_counterparties_balances_and_documents()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BankDbContext>();

        Assert.Equal(10, await db.Clients.CountAsync());
        Assert.Equal(15, await db.Accounts.CountAsync());
        Assert.Equal(18, await db.Counterparties.CountAsync());
        Assert.Equal(30, await db.Documents.CountAsync());
    }

    [Fact]
    public async Task Document_20095192_has_expected_eav_attributes()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BankDbContext>();

        var amounts = await db.DocumentAttributes
            .Where(a => a.DocumentId == 20095192 && a.EnumName == "COMMON_COLUMNS_AMOUNT")
            .Select(a => a.Value)
            .SingleAsync();

        Assert.Equal("1250.00", amounts);
    }

    [Fact]
    public async Task Client_020_has_two_accounts_with_balances()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BankDbContext>();

        var accounts = await db.Accounts
            .Where(a => a.ClientId == 2000000020)
            .OrderBy(a => a.AccountNumber)
            .ToListAsync();

        Assert.Equal(2, accounts.Count);
        Assert.Equal(24950.00m, accounts[0].Amount);
        Assert.Equal(19830.00m, accounts[1].Amount);
    }
}
