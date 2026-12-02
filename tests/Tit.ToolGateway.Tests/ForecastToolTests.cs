using System.Text.Json.Nodes;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

public sealed class ForecastToolTests
{
    private const string Account = "BY02BPSB30121962750139330010";
    private const string OtherAccount = "BY03BPSB30121692710539330020";

    private readonly FakeBankApiClient _fake = new();

    // 02.12.2026: the end of the month is 29 days away.
    private static readonly FixedClock Today = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));

    private async Task<ToolResult> Forecast(string argsJson) =>
        await new ReportsForecastTool(_fake, Today).InvokeAsync(
            FakeBankApiClient.Context(), FakeBankApiClient.Json(argsJson), default);

    private static DocumentDto Doc(long id, string amount, string? account, string date, int status = 17041,
        string counterparty = "ООО Бета")
    {
        var extra = new List<(string, string?)> { ("COMMON_COLUMNS_DOC_DATE", date), ("COMMON_COLUMNS_CONTRAGENT", counterparty) };
        if (account is not null)
            extra.Add(("COMMON_COLUMNS_CUSTOMER_ACCOUNT", account));
        var document = FakeBankApiClient.Document(id, amount, extra.ToArray());
        return status == 17041 ? document : document with { Status = new StatusDto(status, $"status-{status}", null, null, null) };
    }

    private void SeedHistory()
    {
        // The same three November payments from this account as in the bank fixtures.
        _fake.Documents.Add(Doc(1, "1250.00", Account, "11.11.2026", counterparty: "ООО Альфа"));
        _fake.Documents.Add(Doc(2, "3400.00", Account, "13.11.2026"));
        _fake.Documents.Add(Doc(3, "4200.00", Account, "17.11.2026", counterparty: "ООО Гамма"));
    }

    private static string[] Lines(JsonNode data) =>
        data["calculations"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();

    [Fact]
    public async Task Uses_only_this_accounts_executed_history_and_subtracts_prepared_payments()
    {
        _fake.Accounts[Account] = (2000000020, 24950m);
        SeedHistory();
        _fake.Documents.Add(Doc(4, "999.00", OtherAccount, "20.11.2026"));            // another account
        _fake.Documents.Add(Doc(5, "500.00", Account, "01.08.2026"));                 // older than 90 days
        _fake.Documents.Add(Doc(6, "700.00", Account, "25.11.2026", status: 17030));  // rejected by the bank
        _fake.Documents.Add(Doc(7, "2000.00", Account, "01.12.2026", status: 17010, counterparty: "ООО Альфа")); // ready to sign
        _fake.Documents.Add(Doc(8, "0.00", Account, "01.12.2026", status: 17000));    // empty draft
        _fake.Documents.Add(Doc(9, "300.00", null, "20.11.2026"));                    // no debit account

        var result = await Forecast($$"""{"account":"{{Account}}"}""");

        Assert.True(result.Ok, result.Error?.Message);
        var data = result.Data!;
        Assert.Equal("02.12.2026", data["asOf"]!.GetValue<string>());
        Assert.Equal("31.12.2026", data["horizon"]!["to"]!.GetValue<string>());
        Assert.Equal(29, data["horizon"]!["days"]!.GetValue<int>());
        Assert.Equal("8850.00", data["history"]!["total"]!.GetValue<string>());
        Assert.Equal(3, data["history"]!["documentsCount"]!.GetValue<int>());
        Assert.Equal(22, data["history"]!["spanDays"]!.GetValue<int>());
        Assert.Equal(30, data["history"]!["coverageDays"]!.GetValue<int>());
        Assert.Equal("8555.00", data["regularOutflow"]!.GetValue<string>());
        Assert.Equal("8850.00", data["monthlyRate"]!.GetValue<string>());
        Assert.Equal("2000.00", data["upcoming"]!["total"]!.GetValue<string>());
        var upcoming = Assert.Single(data["upcoming"]!["items"]!.AsArray())!;
        Assert.Equal(7, upcoming["id"]!.GetValue<long>());
        Assert.Equal("bank", upcoming["source"]!.GetValue<string>());
        Assert.Equal("14395.00", data["projected"]!.GetValue<string>());
        Assert.True(data["enough"]!.GetValue<bool>());
        Assert.StartsWith("Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 14395.00 BYN",
            data["verdict"]!.GetValue<string>());

        Assert.Equal(
        [
            "Расход по счёту за 22 дн. (с 11.11.2026 по 02.12.2026) = 1250.00 + 3400.00 + 4200.00 = 8850.00 BYN",
            "Ожидаемый регулярный расход за 29 дн. = 8850.00 × 29 / 30 = 8555.00 BYN",
            "Подготовленные и запланированные списания = 2000.00 BYN",
            "Прогноз остатка на 31.12.2026 = 24950.00 − 2000.00 − 8555.00 = 14395.00 BYN — денег хватит"
        ], Lines(data));

        Assert.Contains("Платежи с других счетов клиента (1)", data["basis"]!.GetValue<string>());
        var gaps = data["gaps"]!.AsArray();
        Assert.Contains(gaps, g => g!["what"]!.GetValue<string>().StartsWith("Поступления на счёт не учтены"));
        Assert.Contains(gaps, g => g!["kind"]!.GetValue<string>() == "incomplete"
                                   && g["what"]!.GetValue<string>().Contains("только за 22 дн."));
        Assert.Contains(gaps, g => g!["what"]!.GetValue<string>().StartsWith("1 документ(ов) пропущено"));
        Assert.Contains(data["assumptions"]!.AsArray(), a => a!.GetValue<string>().Contains("расход делится на 30 дней"));
    }

    [Fact]
    public async Task Reports_a_shortfall_with_numbers_and_counts_named_income()
    {
        _fake.Accounts[Account] = (2000000020, 5000m);
        SeedHistory();

        var result = await Forecast(
            $$"""{"account":"{{Account}}","expectedIncome":[{"amount":1000,"note":"оплата от ООО Гамма"}]}""");

        Assert.True(result.Ok, result.Error?.Message);
        var data = result.Data!;
        Assert.False(data["enough"]!.GetValue<bool>());
        Assert.Equal("-2555.00", data["projected"]!.GetValue<string>());
        Assert.Equal("2555.00", data["shortfall"]!.GetValue<string>());
        Assert.Equal("6000.00", data["projectedKnownOnly"]!.GetValue<string>());
        Assert.StartsWith(
            "Не хватит до конца месяца: с учётом обычного расхода (8555.00 BYN) к 31.12.2026 ожидается дефицит 2555.00 BYN.",
            data["verdict"]!.GetValue<string>());
        Assert.Equal(
            "Прогноз остатка на 31.12.2026 = 5000.00 − 0.00 − 8555.00 + 1000.00 = -2555.00 BYN — не хватит, дефицит 2555.00 BYN",
            Lines(data)[^1]);
        Assert.Contains("Ожидаемые поступления (названы вами) = 1000.00 BYN", Lines(data));
        Assert.Contains(data["gaps"]!.AsArray(), g => g!["what"]!.GetValue<string>().StartsWith("Поступления учтены только те, что вы назвали"));
    }

    [Fact]
    public async Task Says_when_even_known_payments_do_not_fit_and_when_history_is_empty()
    {
        _fake.Accounts[Account] = (2000000020, 1000m);

        var result = await Forecast(
            $$"""{"account":"{{Account}}","months":1,"plannedPayments":[{"amount":"5000.00","note":"аренда"}]}""");

        Assert.True(result.Ok, result.Error?.Message);
        var data = result.Data!;
        Assert.Equal("02.01.2027", data["horizon"]!["to"]!.GetValue<string>());
        Assert.Equal(31, data["horizon"]!["days"]!.GetValue<int>());
        Assert.Equal("0.00", data["regularOutflow"]!.GetValue<string>());
        Assert.Equal("-4000.00", data["projected"]!.GetValue<string>());
        Assert.StartsWith("Не хватит даже на уже подготовленные платежи", data["verdict"]!.GetValue<string>());
        var planned = Assert.Single(data["upcoming"]!["items"]!.AsArray())!;
        Assert.Equal("user", planned["source"]!.GetValue<string>());
        Assert.Equal("аренда", planned["description"]!.GetValue<string>());
        Assert.Contains(data["gaps"]!.AsArray(), g => g!["kind"]!.GetValue<string>() == "no_data"
                                                     && g["what"]!.GetValue<string>().Contains("исполненных платежей с этого счёта нет"));
    }

    [Fact]
    public async Task Days_horizon_scales_regular_spending()
    {
        _fake.Accounts[Account] = (2000000020, 24950m);
        SeedHistory();

        var result = await Forecast($$"""{"account":"{{Account}}","days":10}""");

        Assert.True(result.Ok, result.Error?.Message);
        Assert.Equal("12.12.2026", result.Data!["horizon"]!["to"]!.GetValue<string>());
        Assert.Contains("Ожидаемый регулярный расход за 10 дн. = 8850.00 × 10 / 30 = 2950.00 BYN", Lines(result.Data));
        Assert.Equal("22000.00", result.Data["projected"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"account":"BY02BPSB30121962750139330010","months":99}""")]
    [InlineData("""{"account":"BY02BPSB30121962750139330010","months":1,"days":5}""")]
    [InlineData("""{"account":"BY02BPSB30121962750139330010","plannedPayments":[{"amount":-5}]}""")]
    [InlineData("""{"account":"BY02BPSB30121962750139330010","plannedPayments":[{"amount":10.555}]}""")]
    [InlineData("""{"account":"BY02BPSB30121962750139330010","plannedPayments":[{"amount":5,"iban":"x"}]}""")]
    [InlineData("""{"account":"BY02BPSB30121962750139330010","expectedIncome":["тысяча"]}""")]
    [InlineData("""{"account":"BY02BPSB30121962750139330010","plannedPayments":{"amount":5}}""")]
    public async Task Rejects_invalid_arguments(string args)
    {
        _fake.Accounts[Account] = (2000000020, 24950m);
        var result = await Forecast(args);
        Assert.False(result.Ok);
        Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
