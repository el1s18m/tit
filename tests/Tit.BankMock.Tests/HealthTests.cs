using System.Net;

namespace Tit.BankMock.Tests;

public sealed class HealthTests(BankMockFactory factory) : IClassFixture<BankMockFactory>
{
    [Fact]
    public async Task Health_returns_ok()
    {
        var response = await factory.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
