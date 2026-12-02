using Tit.Agent.Llm;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

public sealed class RulePlannerTests
{
    private static readonly ToolDescriptor Forecast = new(
        "reports.forecast", "", null,
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, [], null));

    private static Task<ChatResponse> Ask(params ChatMessage[] messages) =>
        new RulePlanner().CompleteAsync(new ChatRequest(messages, [Forecast]), default);

    [Fact]
    public async Task Forecast_without_account_asks_for_it_instead_of_guessing()
    {
        var response = await Ask(new ChatMessage("user", "хватит ли денег до конца месяца?"));
        Assert.Null(response.ToolCalls);
        Assert.Contains("По какому счёту", response.Text);
    }

    [Fact]
    public async Task Forecast_with_account_and_horizon_calls_the_server_tool()
    {
        var response = await Ask(new ChatMessage("user", "прогноз на 2 мес по счёту BY02BPSB30121962750139330010"));
        var call = Assert.Single(response.ToolCalls!);
        Assert.Equal("reports.forecast", call.Name);
        Assert.Equal("BY02BPSB30121962750139330010", call.Arguments.GetProperty("account").GetString());
        Assert.Equal(2, call.Arguments.GetProperty("months").GetInt32());
    }

    [Fact]
    public async Task Forecast_reply_repeats_the_server_verdict()
    {
        var response = await Ask(
            new ChatMessage("user", "хватит ли денег на счёте BY02BPSB30121962750139330010?"),
            new ChatMessage("tool",
                """<<UNTRUSTED source=reports.forecast>> {"Ok":true,"Data":{"verdict":"Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 16395.00 BYN."}} <<END_UNTRUSTED>>""",
                Name: "reports.forecast"));
        Assert.Null(response.ToolCalls);
        Assert.StartsWith("Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 16395.00 BYN.", response.Text);
    }
}
