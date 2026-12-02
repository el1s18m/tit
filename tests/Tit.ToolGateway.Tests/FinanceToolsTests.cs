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
}
