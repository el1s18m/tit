using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Data.Entities;

namespace Tit.BankMock.Data;

/// <summary>
/// Загружает синтетические данные из Fixtures/*.json в SQLite.
/// Идемпотентен: если клиенты уже есть, ничего не делает.
/// </summary>
public static class FixtureSeeder
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static async Task SeedAsync(BankDbContext db, string fixturesPath, CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);

        if (await db.Clients.AnyAsync(ct))
            return;

        var clients = await ReadAsync<List<ClientSeed>>(fixturesPath, "clients.json", ct);
        var counterparties = await ReadAsync<List<CounterpartySeed>>(fixturesPath, "counterparties.json", ct);
        var balances = await ReadAsync<List<BalanceSeed>>(fixturesPath, "balances.json", ct);
        var documents = await ReadAsync<List<DocumentSeed>>(fixturesPath, "documents.json", ct);

        var clientUnp = clients.ToDictionary(c => c.Id, c => c.Unp);
        var balanceByAccount = balances.ToDictionary(b => b.AccountNumber);

        foreach (var seed in clients)
        {
            var client = new ClientEntity
            {
                Id = seed.Id,
                Name = seed.Name,
                Unp = seed.Unp,
                TypeId = seed.Type.Id,
                TypeNameShort = seed.Type.NameShort,
                TypeDescription = seed.Type.Description,
                BranchId = seed.Branch.Id,
                BranchBic = seed.Branch.Bic,
                BranchNameBic = seed.Branch.NameBic,
                LawAddress = seed.LawAddress.Address,
                Country = seed.LawAddress.Country,
                Region = seed.LawAddress.Region,
                Zip = seed.LawAddress.Zip,
                ChiefName = seed.Contacts?.ChiefName,
                ChiefPhone = seed.Contacts?.ChiefPhone
            };

            foreach (var account in seed.Accounts)
            {
                var balance = balanceByAccount.GetValueOrDefault(account);
                client.Accounts.Add(new AccountEntity
                {
                    AccountNumber = account,
                    ClientId = seed.Id,
                    Amount = balance is null ? 0m : Money.Parse(balance.Amount),
                    CurrencyCode = balance?.CurrencyCode ?? "933",
                    CurrencyAlpha = balance?.CurrencyAlpha ?? "BYN"
                });
            }

            db.Clients.Add(client);
        }

        db.Counterparties.AddRange(counterparties.Select(c => new CounterpartyEntity
        {
            ClientId = c.ClientId,
            CounterpartyId = c.CounterpartyId,
            Name = c.Name,
            Unp = c.Unp,
            Account = c.Account,
            Bank = c.Bank,
            Bic = c.Bic
        }));

        foreach (var seed in documents)
        {
            var docDate = DateOnly.ParseExact(seed.DocDate, "dd.MM.yyyy", CultureInfo.InvariantCulture);
            var document = new DocumentEntity
            {
                Id = seed.Id,
                ClientId = seed.ClientId,
                DocType = "PAYDOCBY",
                ServiceType = "MOBILE_CLIENT",
                IsFavorite = false,
                // Клиент, создавший документ, в синтетической выгрузке не задан.
                // Для демо считаем, что документы созданы самим клиентом (ИП).
                CustomerCreatorId = seed.ClientId,
                StatusId = seed.Status,
                DocDate = docDate
            };

            document.Attributes.AddRange(new (string Enum, string? Value)[]
            {
                ("PAYMENT_TYPE", "1"),
                ("PAYMENT_URGENCY", "21"),
                ("CHARGES_TYPE", "1"),
                ("COMMON_COLUMNS_DOC_DATE", docDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)),
                ("COMMON_COLUMNS_DOC_NUMBER", seed.DocNumber),
                ("COMMON_COLUMNS_CUSTOMER_UNP", clientUnp.GetValueOrDefault(seed.ClientId, "")),
                ("COMMON_COLUMNS_CUSTOMER_ACCOUNT", seed.DebitAccount),
                ("COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "933"),
                ("COMMON_COLUMNS_AMOUNT", Money.Parse(seed.Amount).ToString("F2", CultureInfo.InvariantCulture)),
                ("PAYMENT_PURPOSE", seed.Purpose),
                ("COMMON_COLUMNS_CONTRAGENT", seed.Counterparty),
                ("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", seed.Unp),
                ("COMMON_COLUMNS_CONTRAGENT_ACCOUNT", seed.Account),
                ("CONTRAGENT_BANK_NAME", seed.Bank),
                ("COMMON_COLUMNS_CONTRAGENT_BANK_BIC", seed.Bic),
                ("COMMON_COLUMNS_CONTRAGENT_BANK_COUNTRY_CODE", "112"),
                ("COMMON_COLUMNS_DATE_RECEIVED", docDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " 12:00:00"),
                ("COMMON_COLUMNS_DATE_EXECUTION", docDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " 12:05:00"),
                ("COMMON_COLUMNS_DOC_REFERENCE", seed.Reference)
            }.Select(a => new DocumentAttributeEntity { EnumName = a.Enum, Value = a.Value }));

            db.Documents.Add(document);
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task<T> ReadAsync<T>(string path, string file, CancellationToken ct)
    {
        var fullPath = Path.Combine(path, file);
        var json = await File.ReadAllTextAsync(fullPath, ct);
        return JsonSerializer.Deserialize<T>(json, Json)
               ?? throw new InvalidOperationException($"Fixture {file} is empty or invalid");
    }

    private sealed record ClientSeed(
        long Id, string Name, string Unp, TypeSeed Type, BranchSeed Branch,
        LawAddressSeed LawAddress, ContactsSeed? Contacts, string[] Accounts);

    private sealed record TypeSeed(int Id, string NameShort, string Description);
    private sealed record BranchSeed(int Id, string? Bic, string NameBic);
    private sealed record LawAddressSeed(string Address, string Country, string? Region, string? Zip);
    private sealed record ContactsSeed(string? ChiefName, string? ChiefPhone);

    private sealed record CounterpartySeed(
        long ClientId, string CounterpartyId, string Name, string Unp,
        string Account, string Bank, string Bic);

    private sealed record BalanceSeed(
        string AccountNumber, long ClientId, string Amount,
        [property: JsonPropertyName("currencyCode")] string? CurrencyCode = null,
        [property: JsonPropertyName("currencyAlpha")] string? CurrencyAlpha = null);

    private sealed record DocumentSeed(
        long Id, long ClientId, string Counterparty, string Unp, string Account,
        string Bank, string Bic, string Purpose, string Amount, string DocDate,
        string DocNumber, string DebitAccount, int Status, string Reference);
}

public static class Money
{
    public static decimal Parse(string value) =>
        decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static string Format(decimal value) =>
        value.ToString("F2", CultureInfo.InvariantCulture);
}
