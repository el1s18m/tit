using System.Text.Json.Nodes;
using Tit.Agent.Llm;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

public sealed class RulePlannerTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);

    private static ToolDescriptor Tool(string name) => new(
        name, "", new JsonObject(),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, [], null));

    private static Task<ChatResponse> Ask(string[] tools, params ChatMessage[] messages) =>
        new RulePlanner().CompleteAsync(new ChatRequest(messages, tools.Select(Tool).ToArray()), default);

    [Fact]
    public async Task Forecast_without_account_and_without_profile_tool_asks_for_the_account()
    {
        var response = await Ask(["reports.forecast"], new ChatMessage("user", "хватит ли денег до конца месяца?"));
        Assert.Null(response.ToolCalls);
        Assert.Contains("По какому счёту", response.Text);
    }

    [Fact]
    public async Task Forecast_with_account_and_horizon_calls_the_server_tool()
    {
        var response = await Ask(["reports.forecast"],
            new ChatMessage("user", "прогноз на 2 мес по счёту BY02BPSB30121962750139330010"));
        var call = Assert.Single(response.ToolCalls!);
        Assert.Equal("reports.forecast", call.Name);
        Assert.Equal("BY02BPSB30121962750139330010", call.Arguments.GetProperty("account").GetString());
        Assert.Equal(2, call.Arguments.GetProperty("months").GetInt32());
    }

    [Fact]
    public async Task Forecast_reply_repeats_the_server_verdict()
    {
        var data = JsonNode.Parse("""{"account":"BY02BPSB30121962750139330010","verdict":"Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 16395.00 BYN."}""");
        var response = await Ask(["reports.forecast"],
            new ChatMessage("user", "хватит ли денег на счёте BY02BPSB30121962750139330010?"),
            new ChatMessage("tool", "<<UNTRUSTED>>…", Name: "reports.forecast",
                Result: ToolResult.OkResult(data, ToolMeta.Create("r1"))));
        Assert.Null(response.ToolCalls);
        Assert.StartsWith("Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 16395.00 BYN.", response.Text);
    }

    [Fact]
    public async Task Unavailable_tool_is_not_proposed()
    {
        var response = await Ask(["confirmations.get_status"], new ChatMessage("user", "Сколько я заплатил Гамме в ноябре?"));
        Assert.Null(response.ToolCalls);
        Assert.Contains("недоступно", response.Text);
    }

    [Theory]
    [InlineData("Сколько я заплатил Гамме в ноябре?", "Гамм", null, 2026, 11)]
    [InlineData("Оплати счёт от ООО Бета за ноябрь", "Бет", null, 2026, 11)]
    [InlineData("Оплати ООО Ромашка 500 BYN", "Ромашк", "500", null, null)]
    [InlineData("Хватит ли мне денег на оплату ООО Альфа на 1250 BYN?", "Альф", "1250", null, null)]
    [InlineData("покажи платежи «Гамма» за март 2025", "Гамм", null, 2025, 3)]
    public void Query_reads_counterparty_amount_and_month(string text, string counterparty, string? amount, int? year, int? month)
    {
        var q = RulePlanner.Query.Parse(text, Today);

        Assert.Equal(counterparty, q.Counterparty);
        Assert.Equal(amount is null ? null : decimal.Parse(amount), q.Amount);
        if (year is null)
        {
            Assert.Null(q.Period);
        }
        else
        {
            Assert.Equal(new DateOnly(year.Value, month!.Value, 1), q.Period!.From);
            Assert.Equal(new DateOnly(year.Value, month.Value, 1).AddMonths(1).AddDays(-1), q.Period.To);
        }
    }

    [Fact]
    public void A_month_later_than_today_means_last_year()
    {
        var q = RulePlanner.Query.Parse("платежи Гамме за декабрь", new DateOnly(2026, 6, 1));
        Assert.Equal(new DateOnly(2025, 12, 1), q.Period!.From);
    }

    [Fact]
    public void Document_choice_and_new_amount_are_read_from_a_choice_button()
    {
        var q = RulePlanner.Query.Parse("Документ №20095193, новая сумма 500.00 BYN", Today);
        Assert.Equal(20095193, q.DocumentId);
        Assert.Equal(500m, q.NewAmount);

        var same = RulePlanner.Query.Parse("Документ №20095194 — 3400.00 BYN, 13.11.2026", Today);
        Assert.Equal(20095194, same.DocumentId);
        Assert.Null(same.NewAmount);
    }
}
