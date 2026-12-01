using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using Tit.ToolGateway.Auth;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tests;

public sealed class AuthTests
{
    private sealed class Host : WebApplicationFactory<Tit.ToolGateway.Program>
    {
        public FakeBankApiClient Bank { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Gateway:DevAuth:Enabled"] = "true",
                    ["ClientAuth:Key"] = "tit-gateway-client-development-key"
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBankApiClient>();
                services.AddSingleton<IBankApiClient>(Bank);
            });
        }
    }

    private static JwtSecurityToken Decode(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token);

    [Fact]
    public async Task Dev_login_returns_client_token_usable_for_mcp()
    {
        using var host = new Host();
        var response = await host.CreateClient().PostAsJsonAsync(
            "/api/gateway/v1/auth/dev-login", new { clientId = 2000000020 });

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = json.RootElement.GetProperty("accessToken").GetString()!;

        var decoded = Decode(token);
        Assert.Equal("tit-gateway", decoded.Issuer);
        Assert.Contains("tit-clients", decoded.Audiences);
        Assert.Equal("2000000020", decoded.Claims.Single(c => c.Type == "client_id").Value);

        var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "mcp"),
                TransportMode = HttpTransportMode.StreamableHttp
            }, http);
        await using var mcp = await McpClient.CreateAsync(transport);
        Assert.NotEmpty(await mcp.ListToolsAsync());
    }

    [Fact]
    public async Task Dev_login_rejects_missing_client()
    {
        using var host = new Host();
        var response = await host.CreateClient().PostAsJsonAsync(
            "/api/gateway/v1/auth/dev-login", new { clientId = 0 });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void Client_and_bank_tokens_use_different_issuers()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ClientAuth:Key"] = "tit-gateway-client-development-key",
                ["Auth:Key"] = "tit-bank-mock-development-key-change-in-production"
            }).Build();

        var client = new ClientTokenService(config).Create(2000000020);
        var bank = new BankTokenService(config, TimeProvider.System).TokenFor(2000000020);

        Assert.Equal("tit-gateway", Decode(client).Issuer);
        Assert.Equal("tit-bank-mock", Decode(bank).Issuer);
        Assert.NotEqual(client, bank);
    }

    [Fact]
    public void Bank_token_carries_signer_claims()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Auth:Key"] = "tit-bank-mock-development-key-change-in-production"
            }).Build();

        var token = Decode(new BankTokenService(config, TimeProvider.System).TokenFor(2000000020));

        Assert.Equal("2000000020", token.Claims.Single(c => c.Type == "sub").Value);
        Assert.Equal("2000000020", token.Claims.Single(c => c.Type == "client_id").Value);
        Assert.Equal("1100000025", token.Claims.Single(c => c.Type == "post_id").Value);
    }
}
