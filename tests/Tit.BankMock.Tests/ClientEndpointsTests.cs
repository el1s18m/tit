using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Tit.BankMock.Tests;

public class ClientEndpointsTests : IClassFixture<BankMockFactory>
{
    private readonly BankMockFactory _factory;

    public ClientEndpointsTests(BankMockFactory factory) => _factory = factory;

    private async Task<HttpClient> ClientForAsync(long clientId)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await TestToken.ForClientAsync(_factory, clientId));
        return client;
    }

    [Fact]
    public async Task Get_client_returns_profile_and_accounts()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/clients/2000000020");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2000000020, body.RootElement.GetProperty("Id").GetInt64());
        Assert.Equal("791006979", body.RootElement.GetProperty("unp").GetString());
        Assert.Equal(2, body.RootElement.GetProperty("accounts").GetArrayLength());
        Assert.Equal("ИП", body.RootElement.GetProperty("type").GetProperty("nameShort").GetString());
    }

    [Fact]
    public async Task Unknown_client_returns_error_envelope()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/clients/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(404, body.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("/api/v1/clients/999999", body.RootElement.GetProperty("path").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("message").GetString()));
    }

    [Fact]
    public async Task Foreign_client_is_forbidden()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/clients/2000000021");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Counterparties_can_be_filtered_by_name_case_insensitively()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/clients/2000000020/counterparties?name=альфа");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, body.RootElement.GetArrayLength());
        Assert.Equal("ООО Альфа", body.RootElement[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Duplicate_unp_returns_both_counterparties()
    {
        var client = await ClientForAsync(2000000030);

        var response = await client.GetAsync("/api/v1/clients/2000000030/counterparties?unp=200000107");

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, body.RootElement.GetArrayLength());
        Assert.All(body.RootElement.EnumerateArray(),
            item => Assert.Equal("ООО АСТРА", item.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Counterparties_for_unknown_client_return_404()
    {
        var client = await ClientForAsync(2000000020);

        var response = await client.GetAsync("/api/v1/clients/999999/counterparties");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
