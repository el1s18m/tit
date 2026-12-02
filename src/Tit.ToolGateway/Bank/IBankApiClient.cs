using Tit.Bank.Contracts;

namespace Tit.ToolGateway.Bank;

/// <summary>Filters accepted by <c>documents.search</c>. Dates are ISO yyyy-MM-dd.</summary>
public sealed record DocumentQuery(
    string? DocType,
    string? DateFrom,
    string? DateTo,
    string? CounterpartyId,
    int Limit,
    int? StatusId = null,
    bool? IsFavorite = null,
    string? Search = null,
    int Offset = 0);

/// <summary>The gateway's only door to the bank. Implementations never expose raw HTTP to the model.</summary>
public interface IBankApiClient
{
    Task<ClientDto> GetClientAsync(long clientId, string token, CancellationToken ct);

    Task<IReadOnlyList<ClientSummaryDto>> ListClientsAsync(string token, CancellationToken ct);

    Task<IReadOnlyList<CounterpartyDto>> FindCounterpartiesAsync(
        long clientId, string? name, string? unp, string token, CancellationToken ct);

    Task<IReadOnlyList<DocumentDto>> SearchDocumentsAsync(
        long clientId, DocumentQuery query, string token, CancellationToken ct);

    Task<DocumentDto> GetDocumentAsync(
        long clientId, long documentId, string token, CancellationToken ct);

    Task<BalanceDto> GetBalanceAsync(string account, string token, CancellationToken ct);

    Task<long> CreateDocumentAsync(
        long clientId, string idempotencyKey, string token, CancellationToken ct,
        IReadOnlyDictionary<string, string?>? attributes = null);

    Task<DocumentDto> PatchDocumentAsync(
        long clientId, long documentId, IReadOnlyDictionary<string, string?>? attributes,
        bool? isFavorite, string token, CancellationToken ct);

    Task<DocumentDto> SignDocumentAsync(
        long clientId, long documentId, string idempotencyKey, string token, CancellationToken ct);
}

/// <summary>A non-2xx answer from the bank, mapped to a stable code.</summary>
public sealed class BankApiException : Exception
{
    public BankApiException(int status, string code, string message, string? requestId = null)
        : base(message)
    {
        Status = status;
        Code = code;
        RequestId = requestId;
    }

    public int Status { get; }
    public string Code { get; }
    public string? RequestId { get; }
}
