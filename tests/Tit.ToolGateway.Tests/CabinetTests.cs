using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Tit.Bank.Contracts;
using Tit.ToolGateway.Auth;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tests;

public sealed class CabinetTests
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
                    ["ClientAuth:Key"] = ClientTokenService.DefaultKey
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBankApiClient>();
                services.AddSingleton<IBankApiClient>(Bank);
            });
        }
    }

    private static HttpClient Authorized(Host host, long clientId = 2000000020)
    {
        var http = host.CreateClient();
        var token = new ClientTokenService(new ConfigurationBuilder().Build()).Create(clientId);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static DocumentDto ReadyDocument(long id = 555) => new(
        id,
        "PAYDOCBY",
        [
            new AttributeDto("COMMON_COLUMNS_AMOUNT", "3400.00"),
            new AttributeDto("COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "933"),
            new AttributeDto("COMMON_COLUMNS_DOC_NUMBER", "15"),
            new AttributeDto("COMMON_COLUMNS_DOC_DATE", "15.10.2026"),
            new AttributeDto("COMMON_COLUMNS_CONTRAGENT", "ООО Бета"),
            new AttributeDto("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "100000111"),
            new AttributeDto("PAYMENT_PURPOSE", "Оплата по счёту № 15")
        ],
        new StatusDto(17010, "Готов к подписанию", null, "Warning", "#F5A623"),
        2000000020,
        null,
        "MOBILE_CLIENT",
        false);

    [Fact]
    public async Task Dashboard_requires_token()
    {
        using var host = new Host();
        var response = await host.CreateClient().GetAsync("/api/gateway/v1/cabinet/dashboard");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Dashboard_projects_bank_data_into_view_models()
    {
        using var host = new Host();
        host.Bank.Accounts["BY02BPSB30121962750139330010"] = (2000000020, 24950.00m);
        host.Bank.Documents.Add(ReadyDocument());
        host.Bank.Counterparties.Add(new CounterpartyDto(
            "cp-beta", "ООО Бета", "100000111", "BY00BPSB30121962750139330099", "БПС-Банк", "BPSBBY2X"));

        var response = await Authorized(host).GetAsync("/api/gateway/v1/cabinet/dashboard");
        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;

        Assert.Equal("Тестовый клиент", root.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal("BIC", root.GetProperty("client").GetProperty("branchBic").GetString());

        var accounts = root.GetProperty("accounts").EnumerateArray().ToArray();
        Assert.Equal("24950.00", accounts[0].GetProperty("balance").GetString());
        Assert.Equal("BYN", accounts[0].GetProperty("currency").GetString());
        Assert.True(accounts[0].GetProperty("isPrimary").GetBoolean());

        var documents = root.GetProperty("documents").EnumerateArray().ToArray();
        Assert.Equal("3400.00", documents[0].GetProperty("amount").GetString());
        Assert.Equal("BYN", documents[0].GetProperty("currency").GetString());
        Assert.Equal("ООО Бета", documents[0].GetProperty("counterparty").GetProperty("name").GetString());
        Assert.Equal(17010, documents[0].GetProperty("status").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Sign_rejects_document_that_is_not_ready()
    {
        using var host = new Host();
        host.Bank.Documents.Add(FakeBankApiClient.Document(700, "10.00"));

        var response = await Authorized(host).PostAsync(
            "/api/gateway/v1/cabinet/documents/700/sign", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, host.Bank.SignCalls);
    }

    [Fact]
    public async Task Sign_returns_updated_document()
    {
        using var host = new Host();
        host.Bank.Documents.Add(ReadyDocument());

        var response = await Authorized(host).PostAsync(
            "/api/gateway/v1/cabinet/documents/555/sign", null);
        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(555, json.RootElement.GetProperty("id").GetInt64());
        Assert.Equal(17020, json.RootElement.GetProperty("status").GetProperty("id").GetInt32());
        Assert.Equal(1, host.Bank.SignCalls);
    }

    [Fact]
    public async Task Sign_timeout_returns_202_unknown()
    {
        using var host = new Host();
        host.Bank.Documents.Add(ReadyDocument());
        host.Bank.SignThrowsTimeout = true;

        var response = await Authorized(host).PostAsync(
            "/api/gateway/v1/cabinet/documents/555/sign", null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("UNKNOWN", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Documents_forward_filters_to_bank()
    {
        using var host = new Host();
        host.Bank.Documents.Add(ReadyDocument());

        var response = await Authorized(host).GetAsync(
            "/api/gateway/v1/cabinet/documents?statusId=17010&isFavorite=false&limit=5&offset=10");
        response.EnsureSuccessStatusCode();

        Assert.Equal(17010, host.Bank.LastQuery!.StatusId);
        Assert.False(host.Bank.LastQuery.IsFavorite);
        Assert.Equal(5, host.Bank.LastQuery.Limit);
        Assert.Equal(10, host.Bank.LastQuery.Offset);
    }

    [Fact]
    public async Task Create_document_returns_view_with_bank_status()
    {
        using var host = new Host();
        var response = await Authorized(host).PostAsJsonAsync(
            "/api/gateway/v1/cabinet/documents",
            new { attributes = new Dictionary<string, string?>
            {
                ["COMMON_COLUMNS_AMOUNT"] = "500.00",
                ["COMMON_COLUMNS_CONTRAGENT"] = "ООО Ромашка"
            } });

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("500.00", json.RootElement.GetProperty("amount").GetString());
        Assert.Equal("ООО Ромашка", json.RootElement.GetProperty("counterparty").GetProperty("name").GetString());
        Assert.Equal(2000000020, host.Bank.LastCreate!.ClientId);
    }

    [Fact]
    public async Task Patch_can_toggle_favorite_without_attributes()
    {
        using var host = new Host();
        host.Bank.Documents.Add(ReadyDocument());

        var response = await Authorized(host).PatchAsJsonAsync(
            "/api/gateway/v1/cabinet/documents/555", new { isFavorite = true });

        response.EnsureSuccessStatusCode();
        Assert.True(host.Bank.LastPatchIsFavorite);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public async Task Document_of_another_client_is_forbidden()
    {
        using var host = new Host();
        host.Bank.Documents.Add(ReadyDocument());

        var response = await Authorized(host, 2000000030).GetAsync(
            "/api/gateway/v1/cabinet/documents/555");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Clients_lists_organizations_from_bank()
    {
        using var host = new Host();
        host.Bank.Clients.Add(new ClientSummaryDto(2000000020, "ИП Демо", "100000001", "ИП"));

        var response = await Authorized(host).GetAsync("/api/gateway/v1/cabinet/clients");
        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.EnumerateArray().ToArray();
        Assert.Single(items);
        Assert.Equal("ИП Демо", items[0].GetProperty("name").GetString());
        Assert.Equal("ИП", items[0].GetProperty("type").GetString());
    }
}
