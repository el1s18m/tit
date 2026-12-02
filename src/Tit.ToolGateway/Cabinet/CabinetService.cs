using System.Globalization;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Cabinet;

/// <summary>
/// One projection from bank DTOs to the shared view models. Cabinet REST and MCP tools
/// both call this service, so the UI and the agent cannot drift apart.
/// </summary>
public sealed class CabinetService(IBankApiClient bank)
{
    private const string AmountAttribute = "COMMON_COLUMNS_AMOUNT";
    private const int DashboardLimit = 100;

    public async Task<DashboardView> GetDashboardAsync(
        long clientId, string token, CancellationToken ct)
    {
        var client = await bank.GetClientAsync(clientId, token, ct);
        var counterparties = await bank.FindCounterpartiesAsync(clientId, null, null, token, ct);
        var documents = await bank.SearchDocumentsAsync(
            clientId, new DocumentQuery(null, null, null, null, DashboardLimit), token, ct);

        var accounts = new List<AccountView>();
        for (var i = 0; i < client.Accounts.Length; i++)
        {
            var balance = await bank.GetBalanceAsync(client.Accounts[i], token, ct);
            accounts.Add(new AccountView(
                balance.AccountNumber,
                CurrencyName(balance.Currency),
                balance.Balance,
                i == 0));
        }

        return new DashboardView(
            ToClientView(client),
            accounts.ToArray(),
            counterparties.Select(ToView).ToArray(),
            documents.Select(ToView).ToArray());
    }

    public async Task<DocumentView[]> GetDocumentsAsync(
        long clientId, DocumentQuery query, string token, CancellationToken ct)
    {
        IReadOnlyList<DocumentDto> documents;

        var localFilter = !string.IsNullOrWhiteSpace(query.Search)
                          || !string.IsNullOrWhiteSpace(query.CounterpartyId);

        if (!localFilter)
        {
            documents = await bank.SearchDocumentsAsync(clientId, query, token, ct);
        }
        else
        {
            // The mock has no full-text or counterparty lookup inside the document list:
            // fetch a page and filter here.
            var page = await bank.SearchDocumentsAsync(
                clientId,
                query with { Limit = DashboardLimit, Offset = 0 },
                token, ct);
            documents = page
                .Where(d => string.IsNullOrWhiteSpace(query.Search) || MatchesSearch(d, query.Search))
                .Where(d => string.IsNullOrWhiteSpace(query.CounterpartyId)
                            || MatchesCounterparty(d, query.CounterpartyId))
                .Skip(query.Offset)
                .Take(query.Limit)
                .ToArray();
        }

        return documents.Select(ToView).ToArray();
    }

    public async Task<DocumentView> GetDocumentAsync(
        long clientId, long documentId, string token, CancellationToken ct)
    {
        var document = await bank.GetDocumentAsync(clientId, documentId, token, ct);
        return ToView(document);
    }

    public async Task<DocumentView> CreateDocumentAsync(
        long clientId, IReadOnlyDictionary<string, string?>? attributes,
        string token, CancellationToken ct)
    {
        var documentId = await bank.CreateDocumentAsync(
            clientId, Guid.NewGuid().ToString("N"), token, ct);

        DocumentDto document;
        if (attributes is { Count: > 0 })
        {
            document = await bank.PatchDocumentAsync(
                clientId, documentId, attributes, null, token, ct);
        }
        else
        {
            document = await bank.GetDocumentAsync(clientId, documentId, token, ct);
        }

        return ToView(document);
    }

    public async Task<DocumentView> UpdateDocumentAsync(
        long clientId, long documentId, IReadOnlyDictionary<string, string?>? attributes,
        bool? isFavorite, string token, CancellationToken ct)
    {
        var document = await bank.PatchDocumentAsync(
            clientId, documentId, attributes, isFavorite, token, ct);
        return ToView(document);
    }

    public async Task<DocumentView> SignAsync(
        long clientId, long documentId, string token, CancellationToken ct)
    {
        var document = await bank.GetDocumentAsync(clientId, documentId, token, ct);

        if (document.Status.Id != 17010)
        {
            throw new BankApiException(409, "NOT_READY",
                $"Документ нельзя подписать: текущий статус '{document.Status.Name}' ({document.Status.Id})");
        }

        var signed = await bank.SignDocumentAsync(
            clientId, documentId, Guid.NewGuid().ToString("N"), token, ct);
        return ToView(signed);
    }

    public static DocumentView ToView(DocumentDto document)
    {
        var attributes = document.Attributes
            .GroupBy(a => a.EnumName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);

        return new DocumentView(
            document.Id,
            document.DocType,
            new StatusView(
                document.Status.Id,
                document.Status.Name,
                document.Status.IconName,
                document.Status.StatusColor),
            document.IsFavorite,
            Value(attributes, "COMMON_COLUMNS_DOC_NUMBER"),
            Value(attributes, "COMMON_COLUMNS_DOC_DATE"),
            PositiveAmount(Value(attributes, AmountAttribute)),
            CurrencyOf(Value(attributes, "COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE")),
            new CounterpartyView(
                Value(attributes, "COMMON_COLUMNS_CONTRAGENT"),
                Value(attributes, "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"),
                Value(attributes, "COMMON_COLUMNS_CONTRAGENT_ACCOUNT"),
                Value(attributes, "CONTRAGENT_BANK_NAME"),
                Value(attributes, "COMMON_COLUMNS_CONTRAGENT_BANK_BIC")),
            Value(attributes, "COMMON_COLUMNS_CUSTOMER_ACCOUNT"),
            Value(attributes, "PAYMENT_PURPOSE"),
            document.Attributes.Select(a => new AttributeView(a.EnumName, a.Value)).ToArray());
    }

    public static ClientView ToClientView(ClientDto client) => new(
        client.Id,
        client.Name,
        client.Unp,
        client.Branch.Bic ?? string.Empty,
        client.Branch.NameBic,
        client.LawAddress.Address,
        client.Accounts);

    public static CounterpartyView ToView(CounterpartyDto counterparty) => new(
        counterparty.Name,
        counterparty.Unp,
        counterparty.Account,
        counterparty.Bank,
        counterparty.Bic);

    public static ClientSummaryView ToSummaryView(ClientSummaryDto client) => new(
        client.Id,
        client.Name,
        client.Unp,
        client.TypeNameShort);

    private static bool MatchesSearch(DocumentDto document, string search)
    {
        foreach (var attribute in document.Attributes)
        {
            if (attribute.Value is not null
                && attribute.Value.Contains(search, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return document.Id.ToString(CultureInfo.InvariantCulture).Contains(search, StringComparison.Ordinal);
    }

    private static bool MatchesCounterparty(DocumentDto document, string counterpartyId) =>
        document.Attributes.Any(a =>
            (a.EnumName is "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"
                or "COMMON_COLUMNS_CONTRAGENT_ACCOUNT")
            && string.Equals(a.Value, counterpartyId, StringComparison.OrdinalIgnoreCase));

    private static string? Value(IReadOnlyDictionary<string, string?> attributes, string name) =>
        attributes.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    private static string? PositiveAmount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            ? Math.Abs(amount).ToString("0.00", CultureInfo.InvariantCulture)
            : value;
    }

    private static string? CurrencyOf(string? code) => code switch
    {
        "933" => "BYN",
        "840" => "USD",
        "978" => "EUR",
        null or "" => null,
        _ => code
    };

    private static string CurrencyName(CurrencyDto currency) =>
        string.IsNullOrWhiteSpace(currency.AlphaCode) ? currency.Code : currency.AlphaCode;
}
