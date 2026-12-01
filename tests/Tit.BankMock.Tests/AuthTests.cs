using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Tit.BankMock.Tests;

public class AuthTests : IClassFixture<BankMockFactory>
{
    private readonly BankMockFactory _factory;

    public AuthTests(BankMockFactory factory) => _factory = factory;

    [Fact]
    public async Task Request_without_token_is_unauthorized()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/clients/2000000020");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Request_with_token_passes_authentication()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await TestToken.ForClientAsync(_factory, 2000000020));

        var response = await client.GetAsync("/api/v1/clients/2000000020");

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Response_echoes_request_id()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await TestToken.ForClientAsync(_factory, 2000000020));

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/clients/2000000020");
        request.Headers.Add("X-Request-ID", "test-request-id-123");

        var response = await client.SendAsync(request);

        Assert.Equal("test-request-id-123", response.Headers.GetValues("X-Request-ID").Single());
    }

    [Fact]
    public async Task Response_generates_request_id_when_missing()
    {
        var response = await _factory.CreateClient().GetAsync("/health");

        Assert.True(response.Headers.Contains("X-Request-ID"));
    }

    [Fact]
    public async Task Dev_token_requires_client_id()
    {
        var response = await _factory.CreateClient().PostAsync("/_dev/token", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, body.RootElement.GetProperty("status").GetInt32());
    }
}

internal static class TestToken
{
    public static async Task<string> ForClientAsync(BankMockFactory factory, long clientId)
    {
        var response = await factory.CreateClient()
            .PostAsync($"/_dev/token?clientId={clientId}&postId=1100000025", null);
        response.EnsureSuccessStatusCode();
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("accessToken").GetString()!;
    }
}
