using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Tit.BankMock.Contracts;

namespace Tit.BankMock.Tests;

public class DocumentWriteTests : IClassFixture<BankMockFactory>
{
    private readonly BankMockFactory _factory;

    public DocumentWriteTests(BankMockFactory factory) => _factory = factory;

    private async Task<HttpClient> ClientForAsync(long clientId = 2000000020)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await TestToken.ForClientAsync(_factory, clientId));
        return client;
    }

    private static HttpRequestMessage CreateRequest() =>
        new(HttpMethod.Post, "/api/v1/clients/2000000020/documents")
        {
            Content = JsonContent.Create(new CreateDocumentRequest("PAYDOCBY", "MOBILE_CLIENT", 2000000020))
        };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<long> CreateDraftAsync(HttpClient client)
    {
        var request = CreateRequest();
        request.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString());
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Create_without_idempotency_key_returns_400()
    {
        var client = await ClientForAsync();

        var response = await client.SendAsync(CreateRequest());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_returns_201_with_location()
    {
        var client = await ClientForAsync();
        var request = CreateRequest();
        request.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await JsonAsync(response)).GetProperty("id").GetInt64();
        Assert.True(id > 20095221);
        Assert.Contains($"/documents/{id}", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Patch_single_attribute_keeps_other_attributes()
    {
        var client = await ClientForAsync();
        var documentId = await CreateDraftAsync(client);

        var response = await client.PatchAsJsonAsync(
            $"/api/v1/clients/2000000020/documents/{documentId}",
            new PatchDocumentRequest(null,
            [
                new AttributeInput("COMMON_COLUMNS_AMOUNT", "1234.56"),
                new AttributeInput("PAYMENT_PURPOSE", "Оплата по договору")
            ]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var attributes = body.GetProperty("attributes").EnumerateArray().ToList();
        Assert.Contains(attributes, a => a.GetProperty("enumName").GetString() == "COMMON_COLUMNS_AMOUNT"
                                        && a.GetProperty("value").GetString() == "1234.56");
        Assert.Contains(attributes, a => a.GetProperty("enumName").GetString() == "COMMON_COLUMNS_DOC_DATE");
        Assert.Equal(17000, body.GetProperty("status").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Full_patch_moves_draft_to_ready_to_sign()
    {
        var client = await ClientForAsync();
        var documentId = await CreateDraftAsync(client);

        var response = await client.PatchAsJsonAsync(
            $"/api/v1/clients/2000000020/documents/{documentId}", FullPatch());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(17010, body.GetProperty("status").GetProperty("id").GetInt32());
        Assert.Equal("Готов к подписанию", body.GetProperty("status").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Duplicate_enum_name_in_patch_returns_400()
    {
        var client = await ClientForAsync();
        var documentId = await CreateDraftAsync(client);

        var response = await client.PatchAsJsonAsync(
            $"/api/v1/clients/2000000020/documents/{documentId}",
            new PatchDocumentRequest(null,
            [
                new AttributeInput("PAYMENT_PURPOSE", "a"),
                new AttributeInput("PAYMENT_PURPOSE", "b")
            ]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Negative_amount_returns_422()
    {
        var client = await ClientForAsync();
        var documentId = await CreateDraftAsync(client);

        var response = await client.PatchAsJsonAsync(
            $"/api/v1/clients/2000000020/documents/{documentId}",
            new PatchDocumentRequest(null, [new AttributeInput("COMMON_COLUMNS_AMOUNT", "-5")]));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Malformed_counterparty_iban_returns_422()
    {
        var client = await ClientForAsync();
        var documentId = await CreateDraftAsync(client);

        var response = await client.PatchAsJsonAsync(
            $"/api/v1/clients/2000000020/documents/{documentId}",
            new PatchDocumentRequest(null, [new AttributeInput("COMMON_COLUMNS_CONTRAGENT_ACCOUNT", "123")]));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Patch_of_executed_document_returns_409()
    {
        var client = await ClientForAsync();

        var response = await client.PatchAsJsonAsync(
            "/api/v1/clients/2000000020/documents/20095192",
            new PatchDocumentRequest(null, [new AttributeInput("PAYMENT_PURPOSE", "new")]));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Patch_of_foreign_document_returns_404()
    {
        var client = await ClientForAsync();

        var response = await client.PatchAsJsonAsync(
            "/api/v1/clients/2000000020/documents/20095198",
            new PatchDocumentRequest(null, [new AttributeInput("PAYMENT_PURPOSE", "new")]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_attribute_returns_400()
    {
        var client = await ClientForAsync();
        var documentId = await CreateDraftAsync(client);

        var response = await client.PatchAsJsonAsync(
            $"/api/v1/clients/2000000020/documents/{documentId}",
            new PatchDocumentRequest(null, [new AttributeInput("NOT_A_FIELD", "x")]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    internal static PatchDocumentRequest FullPatch() => new(null,
    [
        new("COMMON_COLUMNS_DOC_DATE", "24.11.2026"),
        new("COMMON_COLUMNS_DOC_NUMBER", "2026112"),
        new("COMMON_COLUMNS_CUSTOMER_ACCOUNT", "BY02BPSB30121962750139330010"),
        new("COMMON_COLUMNS_AMOUNT", "3400.00"),
        new("PAYMENT_PURPOSE", "Оплата по договору № 45 от 05.11.2026 за услуги"),
        new("COMMON_COLUMNS_CONTRAGENT", "ООО Бета"),
        new("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "200000102"),
        new("COMMON_COLUMNS_CONTRAGENT_ACCOUNT", "BY02BPSB30121962750118273645"),
        new("COMMON_COLUMNS_CONTRAGENT_BANK_BIC", "BPSBBY2X")
    ]);
}
