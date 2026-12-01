using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

public sealed class FinanceToolsTests
{
    private readonly FakeBankApiClient _fake = new();

    private async Task<Tit.ToolContracts.ToolResult> Calc(string expression)
    {
        var tool = new FinanceCalculateTool();
        return await tool.InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json($$"""{"expression":{{System.Text.Json.JsonSerializer.Serialize(expression)}}}"""),
            default);
    }

    private async Task<Tit.ToolContracts.ToolResult> Forecast(string account, int months)
    {
        var tool = new ReportsForecastTool(_fake);
        return await tool.InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json($$"""{"account":"{{account}}","months":{{months}}}"""),
            default);
    }

    [Fact]
    public async Task Calculate_is_exact()
    {
        var result = await Calc("24950.00-3400.00");
        Assert.True(result.Ok);
        Assert.Equal("21550.00", result.Data!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task Calculate_supports_precedence_and_parentheses()
    {
        var result = await Calc("(100+50)*2/3");
        Assert.True(result.Ok);
        Assert.Equal("100.00", result.Data!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task Calculate_rejects_text()
    {
        var result = await Calc("сто баксов");
        Assert.False(result.Ok);
        Assert.Equal("INVALID_EXPRESSION", result.Error!.Code);
    }

    [Fact]
    public async Task Calculate_rejects_division_by_zero()
    {
        var result = await Calc("10/0");
        Assert.False(result.Ok);
        Assert.Equal("DIVISION_BY_ZERO", result.Error!.Code);
    }

    [Fact]
    public async Task Forecast_returns_inputs_and_projection()
    {
        const string account = "BY02BPSB30121962750139330010";
        _fake.Accounts[account] = (2000000020, 24950m);
        _fake.Documents.Add(FakeBankApiClient.Document(1, "3000.00",
            ("COMMON_COLUMNS_DOC_DATE", "15.10.2026")));
        _fake.Documents.Add(FakeBankApiClient.Document(2, "3000.00",
            ("COMMON_COLUMNS_DOC_DATE", "15.11.2026")));

        var result = await Forecast(account, 3);

        Assert.True(result.Ok);
        Assert.Equal("24950.00", result.Data!["balance"]!.GetValue<string>());
        Assert.NotNull(result.Data["assumptions"]);
        Assert.NotEmpty(result.Data["assumptions"]!.AsArray());
        Assert.NotNull(result.Data["projected"]);
    }

    [Fact]
    public async Task Forecast_rejects_months_out_of_range()
    {
        var result = await Forecast("BY02BPSB30121962750139330010", 99);
        Assert.False(result.Ok);
        Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
    }
}
