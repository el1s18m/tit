using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tit.BankMock.Auth;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tests;

public sealed class BankMockHost : WebApplicationFactory<global::Program>
{
    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), $"tit-gateway-bank-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Database:Path", _dbPath);
        builder.UseSetting("Fixtures:Path", Path.Combine(AppContext.BaseDirectory, "Fixtures"));
    }

    public string TokenFor(long clientId) =>
        new TokenService(new ConfigurationBuilder().Build()).Create(clientId, 1100000025);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;
        try { File.Delete(_dbPath); } catch { /* best effort */ }
    }
}

public sealed class HttpBankApiClientTests : IClassFixture<BankMockHost>
{
    private const string Client020Account = "BY02BPSB30121962750139330010";

    private readonly BankMockHost _host;
    private readonly HttpBankApiClient _sut;
    private readonly string _token;

    public HttpBankApiClientTests(BankMockHost host)
    {
        _host = host;
        _token = host.TokenFor(2000000020);
        _sut = new HttpBankApiClient(host.CreateClient());
    }

    [Fact]
    public async Task GetClient_returns_dto()
    {
        var client = await _sut.GetClientAsync(2000000020, _token, default);
        Assert.Equal(2000000020, client.Id);
        Assert.Contains(Client020Account, client.Accounts);
    }

    [Fact]
    public async Task Foreign_account_maps_to_403()
    {
        var token030 = _host.TokenFor(2000000030);
        var ex = await Assert.ThrowsAsync<BankApiException>(
            () => _sut.GetBalanceAsync(Client020Account, token030, default));
        Assert.Equal(403, ex.Status);
    }

    [Fact]
    public async Task Balance_returns_amount_string()
    {
        var balance = await _sut.GetBalanceAsync(Client020Account, _token, default);
        Assert.Equal(Client020Account, balance.AccountNumber);
        Assert.Equal("24950.00", balance.Balance);
    }

    [Fact]
    public async Task SearchDocuments_maps_filters()
    {
        var documents = await _sut.SearchDocumentsAsync(
            2000000020,
            new DocumentQuery("PAYDOCBY", "2026-11-01", "2026-11-30", null, 50),
            _token,
            default);

        Assert.NotEmpty(documents);
        Assert.All(documents, d => Assert.Equal("PAYDOCBY", d.DocType));
    }

    [Fact]
    public async Task Create_document_then_patch_reaches_bank()
    {
        var id = await _sut.CreateDocumentAsync(2000000020, Guid.NewGuid().ToString("N"), _token, default);
        var patched = await _sut.PatchDocumentAsync(
            2000000020, id,
            new Dictionary<string, string?> { ["COMMON_COLUMNS_AMOUNT"] = "10.00" },
            null,
            _token, default);

        Assert.Equal(id, patched.Id);
        Assert.Contains(patched.Attributes, a => a.EnumName == "COMMON_COLUMNS_AMOUNT" && a.Value == "10.00");
    }

    [Fact]
    public async Task Unknown_document_maps_to_404()
    {
        var ex = await Assert.ThrowsAsync<BankApiException>(
            () => _sut.GetDocumentAsync(2000000020, 1, _token, default));
        Assert.Equal(404, ex.Status);
    }

    [Fact]
    public async Task Rejected_create_attributes_do_not_leave_an_empty_document()
    {
        const long clientId = 2000000020;
        var query = new DocumentQuery(null, null, null, null, 100);
        var before = await _sut.SearchDocumentsAsync(clientId, query, _token, default);
        var key = Guid.NewGuid().ToString("N");
        var attributes = new Dictionary<string, string?> { ["COMMON_COLUMNS_CONTRAGENT_ACCOUNT"] = "BY000" };

        var error = await Assert.ThrowsAsync<BankApiException>(
            () => _sut.CreateDocumentAsync(clientId, key, _token, default, attributes));

        Assert.Equal(422, error.Status);
        var after = await _sut.SearchDocumentsAsync(clientId, query, _token, default);
        Assert.Equal(before.Select(d => d.Id), after.Select(d => d.Id));

        attributes["COMMON_COLUMNS_CONTRAGENT_ACCOUNT"] = Client020Account;
        var id = await _sut.CreateDocumentAsync(clientId, key, _token, default, attributes);
        var document = await _sut.GetDocumentAsync(clientId, id, _token, default);
        Assert.Contains(document.Attributes, a =>
            a.EnumName == "COMMON_COLUMNS_CONTRAGENT_ACCOUNT" && a.Value == Client020Account);
        Assert.Equal(id, await _sut.CreateDocumentAsync(clientId, key, _token, default, attributes));
    }
}
