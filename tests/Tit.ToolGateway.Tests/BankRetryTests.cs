using System.Net.Http.Json;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

/// <summary>Idempotent reads are repeated on transient bank failures; writes never are. Real bank mock, real fault injection.</summary>
public sealed class BankRetryTests : IDisposable
{
    private const string Account = "BY02BPSB30121962750139330010";

    private readonly BankMockHost _host = new();
    private readonly HttpBankApiClient _sut;
    private readonly string _token;

    public BankRetryTests()
    {
        _sut = new HttpBankApiClient(_host.CreateClient(), TimeSpan.FromMilliseconds(1));
        _token = _host.TokenFor(2000000020);
    }

    private async Task InjectAsync(string mode, int count)
    {
        var response = await _host.CreateClient().PostAsJsonAsync("/_mock/faults", new { mode, count });
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task One_500_is_retried_and_recorded()
    {
        await InjectAsync("500", 1);

        using var log = BankRetryLog.Begin();
        var balance = await _sut.GetBalanceAsync(Account, _token, default);

        Assert.Equal("24950.00", balance.Balance);
        var retry = Assert.Single(log.Retries);
        Assert.Equal(1, retry.Attempt);
        Assert.Equal(500, retry.Status);
        Assert.StartsWith("GET /api/v1/accounts/", retry.Operation);
    }

    [Fact]
    public async Task Persistent_500_fails_after_three_attempts()
    {
        await InjectAsync("500", HttpBankApiClient.MaxAttempts);

        using var log = BankRetryLog.Begin();
        var ex = await Assert.ThrowsAsync<BankApiException>(() => _sut.GetBalanceAsync(Account, _token, default));

        Assert.Equal(500, ex.Status);
        Assert.Equal(HttpBankApiClient.MaxAttempts - 1, log.Retries.Count);
    }

    [Fact]
    public async Task Writes_are_never_retried()
    {
        await InjectAsync("500", 1);

        using var log = BankRetryLog.Begin();
        var ex = await Assert.ThrowsAsync<BankApiException>(
            () => _sut.CreateDocumentAsync(2000000020, Guid.NewGuid().ToString("N"), _token, default));

        Assert.Equal(500, ex.Status);
        Assert.Empty(log.Retries);
    }

    [Fact]
    public async Task Tool_result_carries_the_retries_in_meta()
    {
        await InjectAsync("500", 1);

        var result = await new AccountGetBalanceTool(_sut).InvokeAsync(
            FakeBankApiClient.Context(token: _token), FakeBankApiClient.Json($$"""{"account":"{{Account}}"}"""), default);

        Assert.True(result.Ok, result.Error?.Message);
        var retry = Assert.Single(result.Meta.Retries!);
        Assert.Equal(500, retry.Status);
    }

    public void Dispose() => _host.Dispose();
}
