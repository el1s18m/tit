using System.Net;
using System.Text.Json;

namespace Tit.BankMock.Tests;

public sealed class DevClientsTests(BankMockFactory factory) : IClassFixture<BankMockFactory>
{
    [Fact]
    public async Task Dev_clients_lists_ten_organizations()
    {
        var response = await factory.CreateClient().GetAsync("/_dev/clients");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.EnumerateArray().ToArray();

        Assert.Equal(10, items.Length);
        Assert.True(items[0].TryGetProperty("id", out _));
        Assert.True(items[0].TryGetProperty("name", out _));
        Assert.True(items[0].TryGetProperty("unp", out _));
        Assert.True(items[0].TryGetProperty("typeNameShort", out _));
    }
}
