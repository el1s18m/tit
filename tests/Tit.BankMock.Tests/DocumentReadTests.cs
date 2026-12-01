using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Tit.BankMock.Tests;

public class DocumentReadTests : IClassFixture<BankMockFactory>
{
    private readonly BankMockFactory _factory;

    public DocumentReadTests(BankMockFactory factory) => _factory = factory;

    private async Task<HttpClient> ClientForAsync(long clientId)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await TestToken.ForClientAsync(_factory, clientId));
        return client;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task Lists_client_documents_sorted_by_id()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/clients/2000000020/documents");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(6, body.GetArrayLength());
        var ids = body.EnumerateArray().Select(d => d.GetProperty("id").GetInt64()).ToArray();
        Assert.Equal(ids.Order(), ids);
        Assert.Equal(20095192, ids[0]);
    }

    [Fact]
    public async Task Date_to_is_inclusive()
    {
        var client = await ClientForAsync(2000000020);

        var body = await JsonAsync(await client.GetAsync(
            "/api/v1/clients/2000000020/documents?dateFrom=2026-11-13&dateTo=2026-11-13"));

        Assert.Equal(1, body.GetArrayLength());
        Assert.Equal(20095194, body[0].GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task Pagination_limits_and_offsets()
    {
        var client = await ClientForAsync(2000000020);

        var page = await JsonAsync(await client.GetAsync(
            "/api/v1/clients/2000000020/documents?limit=2&offset=2"));

        Assert.Equal(2, page.GetArrayLength());
        Assert.Equal(20095194, page[0].GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task Status_filter_returns_only_matching_documents()
    {
        var client = await ClientForAsync(2000000020);

        var body = await JsonAsync(await client.GetAsync(
            "/api/v1/clients/2000000020/documents?statusId=17041"));

        Assert.Equal(6, body.GetArrayLength());
        Assert.All(body.EnumerateArray(),
            d => Assert.Equal(17041, d.GetProperty("status").GetProperty("id").GetInt32()));
    }

    [Fact]
    public async Task Document_contains_full_eav_attributes()
    {
        var client = await ClientForAsync(2000000020);

        var body = await JsonAsync(await client.GetAsync("/api/v1/clients/2000000020/documents"));

        var doc = body.EnumerateArray().First(d => d.GetProperty("id").GetInt64() == 20095194);
        var amount = doc.GetProperty("attributes").EnumerateArray()
            .Single(a => a.GetProperty("enumName").GetString() == "COMMON_COLUMNS_AMOUNT");
        Assert.Equal("3400.00", amount.GetProperty("value").GetString());
        Assert.Equal("Исполнен", doc.GetProperty("status").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Invalid_date_returns_400()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/clients/2000000020/documents?dateFrom=not-a-date");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Balance_is_formatted_with_invariant_culture()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/accounts/BY02BPSB30121962750139330010/balance");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("24950.00", body.GetProperty("balance").GetString());
        Assert.Equal("BYN", body.GetProperty("currency").GetProperty("alphaCode").GetString());
        Assert.Equal(2000000020, body.GetProperty("clientId").GetInt64());
    }

    [Fact]
    public async Task Unknown_account_returns_404()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/accounts/BY00BPSB30121962750139330099/balance");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Malformed_account_returns_400()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/accounts/XX1/balance");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
