using System.Net;
using System.Text.Json;

namespace Tit.BankMock.Tests;

public class HealthTests : IClassFixture<BankMockFactory>
{
    private readonly HttpClient _client;

    public HealthTests(BankMockFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Health_returns_ok()
    {
        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
    }
}
