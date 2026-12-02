using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Tit.Bank.Contracts;
using Tit.ToolContracts;

namespace Tit.ToolGateway.Bank;

/// <summary>
/// The only implementation that talks HTTP to <c>Tit.BankMock</c>. The user's JWT is
/// forwarded untouched; every request carries a fresh <c>X-Request-ID</c>.
/// </summary>
public sealed class HttpBankApiClient(HttpClient http, TimeSpan? retryDelay = null) : IBankApiClient
{
    /// <summary>One request plus up to two automatic repeats of an idempotent read.</summary>
    public const int MaxAttempts = 3;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly TimeSpan _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(300);

    public async Task<ClientDto> GetClientAsync(long clientId, string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/v1/clients/{clientId}", token, ct);
        return await ReadAsync<ClientDto>(response, ct);
    }

    public async Task<IReadOnlyList<ClientSummaryDto>> ListClientsAsync(
        string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/_dev/clients", token, ct);
        return await ReadAsync<ClientSummaryDto[]>(response, ct);
    }

    public async Task<IReadOnlyList<CounterpartyDto>> FindCounterpartiesAsync(
        long clientId, string? name, string? unp, string token, CancellationToken ct)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(name)) query.Add($"name={Uri.EscapeDataString(name)}");
        if (!string.IsNullOrWhiteSpace(unp)) query.Add($"unp={Uri.EscapeDataString(unp)}");
        var suffix = query.Count == 0 ? "" : "?" + string.Join("&", query);

        using var response = await SendAsync(
            HttpMethod.Get, $"/api/v1/clients/{clientId}/counterparties{suffix}", token, ct);
        return await ReadAsync<CounterpartyDto[]>(response, ct);
    }

    public async Task<IReadOnlyList<DocumentDto>> SearchDocumentsAsync(
        long clientId, DocumentQuery query, string token, CancellationToken ct)
    {
        var parameters = new List<string> { $"limit={Math.Clamp(query.Limit, 1, 100)}" };
        if (!string.IsNullOrWhiteSpace(query.DocType))
            parameters.Add($"docType={Uri.EscapeDataString(query.DocType)}");
        if (!string.IsNullOrWhiteSpace(query.DateFrom)) parameters.Add($"dateFrom={query.DateFrom}");
        if (!string.IsNullOrWhiteSpace(query.DateTo)) parameters.Add($"dateTo={query.DateTo}");
        if (query.StatusId is not null) parameters.Add($"statusId={query.StatusId}");
        if (query.IsFavorite is not null) parameters.Add($"isFavorite={query.IsFavorite.Value.ToString().ToLowerInvariant()}");
        if (query.Offset > 0) parameters.Add($"offset={query.Offset}");

        using var response = await SendAsync(
            HttpMethod.Get, $"/api/v1/clients/{clientId}/documents?{string.Join("&", parameters)}", token, ct);
        return await ReadAsync<DocumentDto[]>(response, ct);
    }

    public async Task<DocumentDto> GetDocumentAsync(
        long clientId, long documentId, string token, CancellationToken ct)
    {
        const int pageSize = 100;
        var offset = 0;

        while (true)
        {
            using var response = await SendAsync(
                HttpMethod.Get,
                $"/api/v1/clients/{clientId}/documents?limit={pageSize}&offset={offset}",
                token, ct);
            var page = await ReadAsync<DocumentDto[]>(response, ct);

            var match = page.FirstOrDefault(d => d.Id == documentId);
            if (match is not null)
                return match;

            if (page.Length < pageSize)
                throw new BankApiException(404, "NOT_FOUND", $"Документ id={documentId} не найден");

            offset += pageSize;
        }
    }

    public async Task<BalanceDto> GetBalanceAsync(string account, string token, CancellationToken ct)
    {
        using var response = await SendAsync(
            HttpMethod.Get, $"/api/v1/accounts/{Uri.EscapeDataString(account)}/balance", token, ct);
        return await ReadAsync<BalanceDto>(response, ct);
    }

    public async Task<long> CreateDocumentAsync(
        long clientId, string idempotencyKey, string token, CancellationToken ct,
        IReadOnlyDictionary<string, string?>? attributes = null)
    {
        var request = new CreateDocumentRequest(
            DocType: "PAYDOCBY",
            ServiceType: "MOBILE_CLIENT",
            CustomerCreatorId: ReadLongClaim(token, "sub"),
            Attributes: attributes?.Select(a => new AttributeInput(a.Key, a.Value)).ToList());

        using var message = NewRequest(
            HttpMethod.Post, $"/api/v1/clients/{clientId}/documents", token);
        message.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        message.Content = JsonContent.Create(request, options: Json);

        using var response = await http.SendAsync(message, ct);
        await EnsureSuccessAsync(response, ct);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return body.RootElement.GetProperty("id").GetInt64();
    }

    public async Task<DocumentDto> PatchDocumentAsync(
        long clientId, long documentId, IReadOnlyDictionary<string, string?>? attributes,
        bool? isFavorite, string token, CancellationToken ct)
    {
        var request = new PatchDocumentRequest(
            IsFavorite: isFavorite,
            Attributes: attributes?
                .Select(a => new AttributeInput(a.Key, a.Value))
                .ToList());

        using var message = NewRequest(
            HttpMethod.Patch, $"/api/v1/clients/{clientId}/documents/{documentId}", token);
        message.Content = JsonContent.Create(request, options: Json);

        using var response = await http.SendAsync(message, ct);
        return await ReadAsync<DocumentDto>(response, ct);
    }

    public async Task<DocumentDto> SignDocumentAsync(
        long clientId, long documentId, string idempotencyKey, string token, CancellationToken ct)
    {
        var signature = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"mock-signature:{documentId}:{idempotencyKey}"));

        var request = new SignDocumentRequest(
            SignerId: ReadLongClaim(token, "sub"),
            PostClientSignerId: ReadLongClaim(token, "post_id"),
            SignType: "GOS_ECP",
            Signature: signature,
            CertificateSerial: ReadClaim(token, "cert_serial"));

        using var message = NewRequest(
            HttpMethod.Post, $"/api/v1/clients/{clientId}/documents/{documentId}/sign", token);
        message.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        message.Content = JsonContent.Create(request, options: Json);

        using var response = await http.SendAsync(message, ct);
        return await ReadAsync<DocumentDto>(response, ct);
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string uri, string token)
    {
        var message = new HttpRequestMessage(method, uri);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Headers.TryAddWithoutValidation("X-Request-ID", Guid.NewGuid().ToString("N"));
        return message;
    }

    /// <summary>
    /// Sends an idempotent read. A transient failure (5xx, 408, 429, timeout, connection error) is retried
    /// up to <see cref="MaxAttempts"/> attempts with a growing pause; every failed attempt is recorded in
    /// <see cref="BankRetryLog"/>. Writes (create, patch) and the signature never come through here and never retry.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string uri, string token, CancellationToken ct)
    {
        var retry = method == HttpMethod.Get;
        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(NewRequest(method, uri, token), ct);
            }
            catch (Exception ex) when (retry && attempt < MaxAttempts
                                       && (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested)))
            {
                BankRetryLog.Record(new BankRetry(attempt, Operation(method, uri),
                    ex is TaskCanceledException ? "банк не ответил вовремя" : "нет соединения с банком", null, null));
                await Task.Delay(_retryDelay * attempt, ct);
                continue;
            }

            if (!retry || attempt >= MaxAttempts || !IsTransient(response.StatusCode))
                return response;

            var requestId = response.Headers.TryGetValues("X-Request-ID", out var ids) ? ids.FirstOrDefault() : null;
            string reason;
            try
            {
                var error = await response.Content.ReadFromJsonAsync<ErrorDto>(Json, ct);
                reason = error?.Message ?? $"{(int)response.StatusCode} {response.ReasonPhrase}";
            }
            catch
            {
                reason = $"{(int)response.StatusCode} {response.ReasonPhrase}";
            }

            BankRetryLog.Record(new BankRetry(attempt, Operation(method, uri), reason, (int)response.StatusCode, requestId));
            response.Dispose();
            await Task.Delay(_retryDelay * attempt, ct);
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        (int)status >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    private static string Operation(HttpMethod method, string uri)
    {
        var path = uri.Split('?')[0];
        return $"{method.Method} {path}";
    }

    private async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        await EnsureSuccessAsync(response, ct);
        var value = await response.Content.ReadFromJsonAsync<T>(Json, ct);
        return value ?? throw new BankApiException(
            (int)response.StatusCode, "INVALID_BANK_RESPONSE", "Пустой ответ банка");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;

        var requestId = response.Headers.TryGetValues("X-Request-ID", out var ids)
            ? ids.FirstOrDefault()
            : null;

        ErrorDto? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<ErrorDto>(Json, ct);
        }
        catch
        {
            // Non-JSON error body: fall through to a status-based message.
        }

        var code = error?.Error ?? response.StatusCode.ToString();
        var message = error?.Message
                      ?? $"Банк вернул {(int)response.StatusCode} {response.ReasonPhrase}";

        throw new BankApiException((int)response.StatusCode, code, message, requestId);
    }

    private static string? ReadClaim(string token, string name)
    {
        var parts = token.Split('.');
        if (parts.Length < 2)
            return null;

        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');

        using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
        return document.RootElement.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.Number ? value.GetRawText() : value.GetString()
            : null;
    }

    private static long ReadLongClaim(string token, string name) =>
        long.TryParse(ReadClaim(token, name), out var value)
            ? value
            : throw new BankApiException((int)HttpStatusCode.Unauthorized,
                "MISSING_CLAIM", $"В токене нет обязательного claim '{name}'");
}
