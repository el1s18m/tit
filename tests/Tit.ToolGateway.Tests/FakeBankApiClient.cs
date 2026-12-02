using System.Security.Claims;
using System.Text.Json;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tests;

public sealed record CreateCall(long ClientId, long CustomerCreatorId, string IdempotencyKey);

public sealed class FakeBankApiClient : IBankApiClient
{
    public List<DocumentDto> Documents { get; } = [];
    public List<ClientSummaryDto> Clients { get; } = [];
    public Dictionary<string, (long ClientId, decimal Amount)> Accounts { get; } = new(StringComparer.Ordinal);
    public List<CounterpartyDto> Counterparties { get; } = [];
    public DocumentQuery? LastQuery { get; private set; }
    public CreateCall? LastCreate { get; private set; }
    public string? LastIdempotencyKey { get; private set; }
    public long? LastPatchedDocumentId { get; private set; }
    public IReadOnlyDictionary<string, string?>? LastPatch { get; private set; }
    public bool? LastPatchIsFavorite { get; private set; }
    public int SignCalls { get; private set; }
    public bool SignThrowsTimeout { get; set; }
    public long NextDocumentId { get; set; } = 20095200;

    public Task<ClientDto> GetClientAsync(long clientId, string token, CancellationToken ct) =>
        Task.FromResult(new ClientDto(
            clientId,
            "Тестовый клиент",
            new BranchDto(1, "BIC", "Отделение"),
            "100000001",
            new ClientTypeDto(1, "ИП", "Индивидуальный предприниматель"),
            new LawAddressDto("Минск", "Беларусь", null, null),
            null,
            Accounts.Where(a => a.Value.ClientId == clientId).Select(a => a.Key).ToArray()));

    public Task<IReadOnlyList<ClientSummaryDto>> ListClientsAsync(string token, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ClientSummaryDto>>(Clients.ToArray());

    public Task<IReadOnlyList<CounterpartyDto>> FindCounterpartiesAsync(
        long clientId, string? name, string? unp, string token, CancellationToken ct)
    {
        IEnumerable<CounterpartyDto> items = Counterparties;
        if (!string.IsNullOrWhiteSpace(name))
            items = items.Where(c => c.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(unp))
            items = items.Where(c => c.Unp == unp);
        return Task.FromResult<IReadOnlyList<CounterpartyDto>>(items.ToArray());
    }

    public Task<IReadOnlyList<DocumentDto>> SearchDocumentsAsync(
        long clientId, DocumentQuery query, string token, CancellationToken ct)
    {
        LastQuery = query;
        IEnumerable<DocumentDto> items = Documents;
        if (query.StatusId is not null)
            items = items.Where(d => d.Status.Id == query.StatusId);
        if (query.IsFavorite is not null)
            items = items.Where(d => d.IsFavorite == query.IsFavorite);
        return Task.FromResult<IReadOnlyList<DocumentDto>>(
            items.Skip(query.Offset).Take(query.Limit).ToArray());
    }

    public Task<DocumentDto> GetDocumentAsync(long clientId, long documentId, string token, CancellationToken ct)
    {
        var document = Documents.FirstOrDefault(d => d.Id == documentId)
                       ?? throw new BankApiException(404, "NOT_FOUND", $"Документ {documentId} не найден");
        if (document.CustomerCreatorId != clientId)
            throw new BankApiException(403, "FORBIDDEN", "Документ принадлежит другому клиенту");
        return Task.FromResult(document);
    }

    public Task<BalanceDto> GetBalanceAsync(string account, string token, CancellationToken ct)
    {
        if (!Accounts.TryGetValue(account, out var info))
            throw new BankApiException(404, "NOT_FOUND", $"Счёт {account} не найден");

        return Task.FromResult(new BalanceDto(account, info.ClientId, new CurrencyDto("933", "BYN"), info.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
    }

    public Task<long> CreateDocumentAsync(
        long clientId, string idempotencyKey, string token, CancellationToken ct,
        IReadOnlyDictionary<string, string?>? attributes = null)
    {
        LastIdempotencyKey = idempotencyKey;
        LastCreate = new CreateCall(clientId, clientId, idempotencyKey);
        var id = NextDocumentId++;
        var document = EmptyDocument(id, clientId);
        if (attributes is { Count: > 0 })
        {
            document = document with
            {
                Attributes = document.Attributes
                    .Where(a => !attributes.ContainsKey(a.EnumName))
                    .Concat(attributes.Select(a => new AttributeDto(a.Key, a.Value)))
                    .ToArray()
            };
        }
        Documents.Add(document);
        return Task.FromResult(id);
    }

    public Task<DocumentDto> PatchDocumentAsync(
        long clientId, long documentId, IReadOnlyDictionary<string, string?>? attributes,
        bool? isFavorite, string token, CancellationToken ct)
    {
        LastPatchedDocumentId = documentId;
        LastPatch = attributes;
        LastPatchIsFavorite = isFavorite;
        var document = Documents.First(d => d.Id == documentId);
        var merged = document.Attributes
            .Where(a => attributes is null || !attributes.ContainsKey(a.EnumName))
            .Concat((attributes ?? new Dictionary<string, string?>())
                .Select(a => new AttributeDto(a.Key, a.Value)))
            .ToArray();
        var updated = document with
        {
            Attributes = merged,
            IsFavorite = isFavorite ?? document.IsFavorite
        };
        Documents[Documents.IndexOf(document)] = updated;
        return Task.FromResult(updated);
    }

    public Task<DocumentDto> SignDocumentAsync(
        long clientId, long documentId, string idempotencyKey, string token, CancellationToken ct)
    {
        if (SignThrowsTimeout)
            throw new BankApiException(504, "TIMEOUT", "Таймаут подписи", "req-timeout");

        SignCalls++;
        var document = Documents.First(d => d.Id == documentId);
        var signed = document with
        {
            Status = new StatusDto(17020, "Принят банком", null, "Success", "#21A19A")
        };
        Documents[Documents.IndexOf(document)] = signed;
        return Task.FromResult(signed);
    }

    public static DocumentDto EmptyDocument(long id, long clientId) => new(
        id,
        "PAYDOCBY",
        [new AttributeDto("COMMON_COLUMNS_AMOUNT", "0.00")],
        new StatusDto(17000, "Черновик", null, null, null),
        clientId,
        null,
        "MOBILE_CLIENT",
        false);

    public static DocumentDto Document(long id, string amount, params (string Name, string? Value)[] extra) => new(
        id,
        "PAYDOCBY",
        new[] { new AttributeDto("COMMON_COLUMNS_AMOUNT", amount) }
            .Concat(extra.Select(e => new AttributeDto(e.Name, e.Value)))
            .ToArray(),
        new StatusDto(17041, "Исполнен", null, null, null),
        2000000020,
        null,
        "MOBILE_CLIENT",
        false);

    public static ToolContext Context(long clientId = 2000000020, string sessionId = "s1",
        string token = "test-token", string subject = "2000000020")
    {
        var identity = new ClaimsIdentity(
            [
                new Claim("sub", subject),
                new Claim("client_id", clientId.ToString()),
                new Claim("post_id", "1100000025"),
                new Claim("cert_serial", "4A1B2C3D4E5F6789")
            ],
            "test");
        return new ToolContext(clientId, sessionId, new ClaimsPrincipal(identity), token);
    }

    public static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
