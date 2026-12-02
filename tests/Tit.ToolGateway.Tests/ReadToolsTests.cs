using Tit.ToolGateway.Cabinet;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

public sealed class ReadToolsTests
{
    private readonly FakeBankApiClient _fake = new();
    private readonly ToolContextFactory _ctx = new();

    private sealed class ToolContextFactory
    {
        public Tit.ToolContracts.ToolContext Create(long clientId = 2000000020) =>
            FakeBankApiClient.Context(clientId);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task SearchDocuments_maps_query_and_returns_envelope()
    {
        _fake.Documents.Add(FakeBankApiClient.Document(1, "3400.00"));
        _fake.Documents.Add(FakeBankApiClient.Document(2, "500.00"));

        var tool = new DocumentSearchTool(new CabinetService(_fake));
        var result = await tool.InvokeAsync(
            _ctx.Create(),
            FakeBankApiClient.Json("""{"docType":"PAYDOCBY","dateFrom":"2026-11-01","dateTo":"2026-11-30"}"""),
            default);

        Assert.True(result.Ok);
        Assert.Equal(2, result.Data!["count"]!.GetValue<int>());
        Assert.Equal("PAYDOCBY", _fake.LastQuery!.DocType);
        Assert.Equal("2026-11-01", _fake.LastQuery.DateFrom);
        Assert.Equal("2026-11-30", _fake.LastQuery.DateTo);
        Assert.NotNull(result.Meta.RequestId);
        Assert.Equal("1.0", result.Meta.CatalogVersion);
    }

    [Fact]
    public async Task SearchDocuments_limit_above_fifty_is_rejected_by_schema()
    {
        var tool = new DocumentSearchTool(new CabinetService(_fake));
        var result = await tool.InvokeAsync(
            _ctx.Create(), FakeBankApiClient.Json("""{"docType":"PAYDOCBY","limit":101}"""), default);

        Assert.False(result.Ok);
        Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
        Assert.Null(_fake.LastQuery);
    }

    [Fact]
    public async Task SearchDocuments_empty_list_is_ok_with_zero_count()
    {
        var tool = new DocumentSearchTool(new CabinetService(_fake));
        var result = await tool.InvokeAsync(
            _ctx.Create(), FakeBankApiClient.Json("""{"docType":"PAYDOCBY"}"""), default);

        Assert.True(result.Ok);
        Assert.Equal(0, result.Data!["count"]!.GetValue<int>());
        Assert.Empty(result.Data["items"]!.AsArray());
    }

    [Fact]
    public async Task SearchDocuments_filters_by_counterparty_id_locally()
    {
        _fake.Documents.Add(FakeBankApiClient.Document(1, "100.00",
            ("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "100000111")));
        _fake.Documents.Add(FakeBankApiClient.Document(2, "200.00",
            ("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "100000222")));

        var tool = new DocumentSearchTool(new CabinetService(_fake));
        var result = await tool.InvokeAsync(
            _ctx.Create(),
            FakeBankApiClient.Json("""{"docType":"PAYDOCBY","counterpartyId":"100000111"}"""),
            default);

        Assert.True(result.Ok);
        Assert.Equal(1, result.Data!["count"]!.GetValue<int>());
    }

    [Fact]
    public async Task SearchDocuments_resolves_month_with_the_server_clock()
    {
        var tool = new DocumentSearchTool(new CabinetService(_fake),
            new FixedClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero)));

        var result = await tool.InvokeAsync(_ctx.Create(),
            FakeBankApiClient.Json("""{"period":{"month":11}}"""), default);

        Assert.True(result.Ok);
        Assert.Equal("2026-11-01", _fake.LastQuery!.DateFrom);
        Assert.Equal("2026-11-30", _fake.LastQuery.DateTo);
    }

    [Fact]
    public async Task SearchDocuments_rejects_period_together_with_dates()
    {
        var tool = new DocumentSearchTool(new CabinetService(_fake));

        var result = await tool.InvokeAsync(_ctx.Create(),
            FakeBankApiClient.Json("""{"period":{"month":11},"dateFrom":"2026-11-01"}"""), default);

        Assert.False(result.Ok);
        Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
        Assert.Null(_fake.LastQuery);
    }

    [Fact]
    public async Task SearchDocuments_reports_period_and_truncation()
    {
        _fake.Documents.Add(FakeBankApiClient.Document(1, "100.00"));
        _fake.Documents.Add(FakeBankApiClient.Document(2, "200.00"));

        var tool = new DocumentSearchTool(new CabinetService(_fake),
            new FixedClock(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero)));

        var result = await tool.InvokeAsync(_ctx.Create(),
            FakeBankApiClient.Json("""{"period":{"month":11},"limit":1}"""), default);

        Assert.True(result.Ok);
        Assert.Equal("ноябрь 2026", result.Data!["period"]!["label"]!.GetValue<string>());
        Assert.True(result.Data["truncated"]!.GetValue<bool>());
        Assert.Equal(1, result.Data["count"]!.GetValue<int>());
    }

    [Fact]
    public async Task GetBalance_returns_balance()
    {
        const string account = "BY86AKBB10140000000000000000";
        _fake.Accounts[account] = (2000000020, 1234.56m);

        var tool = new AccountGetBalanceTool(_fake);
        var result = await tool.InvokeAsync(
            _ctx.Create(), FakeBankApiClient.Json($$"""{"account":"{{account}}"}"""), default);

        Assert.True(result.Ok);
        Assert.Equal("1234.56", result.Data!["balance"]!.GetValue<string>());
    }

    [Fact]
    public async Task GetCounterparties_returns_items_and_count()
    {
        _fake.Counterparties.Add(new Tit.Bank.Contracts.CounterpartyDto("CP-016", "ООО Бета", "100000111",
            "BY00TEST", "Банк", "BIC"));

        var tool = new CounterpartyFindTool(_fake);
        var result = await tool.InvokeAsync(
            _ctx.Create(), FakeBankApiClient.Json("""{"name":"Бета"}"""), default);

        Assert.True(result.Ok);
        Assert.Equal(1, result.Data!["count"]!.GetValue<int>());
    }

    [Fact]
    public async Task GetClient_injects_client_id_from_context()
    {
        var tool = new ClientGetTool(_fake);
        var result = await tool.InvokeAsync(_ctx.Create(clientId: 2000000030),
            FakeBankApiClient.Json("{}"), default);

        Assert.True(result.Ok);
        Assert.Equal(2000000030, result.Data!["Id"]!.GetValue<long>());
    }
}
