using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Tit.ToolGateway.Auth;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tests;

public sealed class GatewayHost : WebApplicationFactory<Tit.ToolGateway.Program>
{
    public FakeBankApiClient Bank { get; } = new();

    public string TokenFor(long clientId = 2000000020) =>
        new ClientTokenService(new ConfigurationBuilder().Build()).Create(clientId, 1100000025);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBankApiClient>();
            services.AddSingleton<IBankApiClient>(Bank);
        });
    }
}

public sealed class McpServerTests : IClassFixture<GatewayHost>
{
    private readonly GatewayHost _host;

    public McpServerTests(GatewayHost host) => _host = host;

    private async Task<McpClient> ConnectAsync(string token, string step = "IDLE")
    {
        var http = _host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, "mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["X-Step"] = step,
                    ["X-Session-Id"] = "s1"
                }
            },
            http);

        return await McpClient.CreateAsync(transport);
    }

    [Fact]
    public async Task Tools_list_has_no_sign()
    {
        await using var client = await ConnectAsync(_host.TokenFor());
        var tools = await client.ListToolsAsync();

        var names = tools.Select(t => t.Name).ToArray();
        Assert.NotEmpty(names);
        Assert.DoesNotContain("sign", names);
        Assert.DoesNotContain("transfer", names);
        Assert.DoesNotContain("approve", names);
        Assert.Contains("documents.search", names);
    }

    [Fact]
    public async Task Tools_call_requires_auth()
    {
        var response = await _host.CreateClient().PostAsync(
            "/mcp",
            new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Tools_call_returns_envelope()
    {
        _host.Bank.Documents.Add(FakeBankApiClient.Document(1, "3400.00"));

        await using var client = await ConnectAsync(_host.TokenFor());
        var result = await client.CallToolAsync(
            "documents.search",
            new Dictionary<string, object?> { ["docType"] = "PAYDOCBY" });

        Assert.NotEqual(true, result.IsError);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        Assert.Contains("\"ok\":true", text);
        Assert.Contains("\"count\":1", text);
    }

    [Fact]
    public async Task Unknown_tool_is_a_deterministic_error_envelope()
    {
        await using var client = await ConnectAsync(_host.TokenFor());
        var result = await client.CallToolAsync(
            "bank.rawHttp",
            new Dictionary<string, object?>());

        Assert.True(result.IsError);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        Assert.Contains("TOOL_NOT_ALLOWED", text);
    }
}
