using System.Text.Json;
using System.Text.Json.Nodes;
using Tit.Agent.Explain;
using Tit.Agent.Llm;
using Tit.Agent.Sessions;
using Tit.Agent.Tools;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

/// <summary>A model that plays a fixed script, one response per call.</summary>
internal sealed class ScriptModel(params ChatResponse[] script) : IChatModel
{
    private int _next;

    public int Calls => _next;

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct) =>
        Task.FromResult(_next < script.Length ? script[_next++] : new ChatResponse("Готово.", null));

    public static ChatResponse Call(string name, object args) =>
        new(null, [new ToolCall(Guid.NewGuid().ToString("N"), name,
            JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement.Clone())]);

    public static ChatResponse Say(string text) => new(text, null);
}

internal sealed class ThrowingModel : IChatModel
{
    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct) =>
        throw new HttpRequestException("Connection refused (localhost:8080)");
}

/// <summary>Gateway stand-in: each tool returns a prepared envelope.</summary>
internal sealed class MapToolClient : IMcpToolClient
{
    public Dictionary<string, Func<ToolResult>> Results { get; } = new(StringComparer.Ordinal);
    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ToolDescriptor>>(
            Results.Keys.Select(TestCatalog.Descriptor).ToArray());

    public Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step, CancellationToken ct)
    {
        Calls.Add(name);
        return Task.FromResult(Results.TryGetValue(name, out var make)
            ? make()
            : ToolResult.FailResult("TOOL_NOT_ALLOWED", "нет", false, ToolMeta.Create("x")));
    }

    public static ToolResult Ok(string json, string requestId = "req12345abcdef") =>
        ToolResult.OkResult(JsonNode.Parse(json), ToolMeta.Create(requestId));
}

public sealed class ExplainTests
{
    private const string Account = "BY02BPSB30121962750139330010";

    private static AgentSession Session() => new() { Id = "s1", ClientId = 2000000020 };

    private static async Task<Explanation> AskWhy(ToolLoop loop, AgentSession session)
    {
        var result = await loop.RunAsync(session, "почему ты так решил?", default);
        var block = Assert.Single(result.Blocks, b => b.Type == "explain");
        return block.Explanation!;
    }

    [Fact]
    public async Task Balance_answer_is_explained_with_the_fact_and_its_source()
    {
        var tools = new MapToolClient();
        tools.Results["accounts.get_balance"] = () => MapToolClient.Ok(
            $$"""{"accountNumber":"{{Account}}","clientId":2000000020,"currency":{"code":"933","alphaCode":"BYN"},"balance":"24950.00"}""");
        var model = new ScriptModel(
            ScriptModel.Call("accounts.get_balance", new { account = Account }),
            ScriptModel.Say("На счёте 24950.00 BYN."));
        var loop = new ToolLoop(model, tools);
        var session = Session();

        await loop.RunAsync(session, "какой у меня баланс?", default);
        var why = await AskWhy(loop, session);

        Assert.Equal("«какой у меня баланс?»", why.Request);
        var step = Assert.Single(why.Steps);
        Assert.Contains(Account, step.Action);
        Assert.Contains("accounts.get_balance", step.Source);
        Assert.Contains("req12345", step.Source);
        var fact = Assert.Single(why.Facts);
        Assert.Contains("24950.00 BYN", fact.Text);
        Assert.Equal("На счёте 24950.00 BYN.", why.Conclusion);
        Assert.Contains("1 факт", why.Basis);
        Assert.Contains("допущений нет", why.Basis);
        Assert.Empty(why.Assumptions);
        Assert.Equal(2, model.Calls);
    }

    [Fact]
    public async Task Forecast_explanation_has_numbers_and_separates_facts_from_fragile_assumptions()
    {
        var tools = new MapToolClient();
        tools.Results["reports.forecast"] = () => MapToolClient.Ok($$"""
            {"account":"{{Account}}","currency":"BYN","asOf":"02.12.2026","balance":"24950.00",
             "verdict":"Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 14395.00 BYN.",
             "enough":true,"projected":"14395.00","projectedKnownOnly":"22950.00",
             "horizon":{"to":"31.12.2026","days":29,"label":"до конца месяца"},
             "calculations":[
               "Расход по счёту за 22 дн. (с 11.11.2026 по 02.12.2026) = 1250.00 + 3400.00 + 4200.00 = 8850.00 BYN",
               "Ожидаемый регулярный расход за 29 дн. = 8850.00 × 29 / 30 = 8555.00 BYN",
               "Подготовленные и запланированные списания = 2000.00 + 500.00 = 2500.00 BYN",
               "Прогноз остатка на 31.12.2026 = 24950.00 − 2500.00 − 8555.00 = 13895.00 BYN — денег хватит"],
             "upcoming":{"total":"2500.00","items":[
               {"id":20095200,"date":"01.12.2026","amount":"2000.00","description":"ООО Альфа","status":"Готов к подписанию","source":"bank"},
               {"amount":"500.00","description":"аренда","source":"user"}]},
             "expectedIncome":{"total":"0.00","items":[]},
             "basis":"Средний расход посчитан по 3 исполненным платежам с этого счёта за последние 90 дней на сумму 8850.00 BYN.",
             "gaps":[{"kind":"no_data","what":"Поступления на счёт не учтены: в API банка нет выписки по зачислениям.",
                      "impact":"Если до конца срока придут деньги, фактический остаток будет больше прогноза.",
                      "suggestion":"Назовите ожидаемые поступления — я пересчитаю прогноз с ними."},
                     {"kind":"incomplete","what":"История платежей по счёту есть только за 22 дн.","impact":"Средний расход менее надёжен."}],
             "assumptions":["Траты в ближайшие дни будут в среднем такими же, как в последние 30 дн."]}
            """);
        var loop = new ToolLoop(new ScriptModel(
            ScriptModel.Call("reports.forecast", new { account = Account }),
            ScriptModel.Say("Денег хватит.")), tools);
        var session = Session();

        await loop.RunAsync(session, "хватит ли денег до конца месяца?", default);
        var why = await AskWhy(loop, session);

        Assert.StartsWith("Прогноз посчитан", why.Summary);
        Assert.Contains("13895.00 BYN — денег хватит", why.Summary);
        Assert.Contains(why.Steps, s => s.Action.Contains("до конца месяца") && s.Result.StartsWith("Хватит до конца месяца"));
        Assert.Contains(why.Facts, f => f.Text.Contains("24950.00 BYN") && f.Text.Contains("02.12.2026"));
        Assert.Contains(why.Facts, f => f.Text.Contains("3 исполненным платежам"));
        Assert.Contains(why.Facts, f => f.Text.Contains("№20095200") && f.Text.Contains("2000.00 BYN") && f.Text.Contains("Готов к подписанию"));
        Assert.DoesNotContain(why.Facts, f => f.Text.Contains("аренда"));
        Assert.Contains(why.Assumptions, a => a.Text.Contains("назвали вы: 500.00 BYN (аренда)") && !a.Fragile);
        Assert.Contains(why.Calculations, c => c.Contains("8850.00 × 29 / 30 = 8555.00"));
        Assert.Equal(4, why.Calculations.Count);
        var fragile = Assert.Single(why.Assumptions, a => a.Fragile);
        Assert.NotNull(fragile.Warning);
        Assert.Contains(why.Gaps, g => g.Kind == "no_data" && g.What.Contains("Поступления") && g.Suggestion!.Contains("пересчитаю"));
        Assert.Contains(why.Gaps, g => g.Kind == "incomplete" && g.Impact == "Средний расход менее надёжен.");
        Assert.DoesNotContain(why.Facts, f => f.Text.Contains("в среднем такими же"));
    }

    [Fact]
    public async Task Bank_500_explanation_says_what_failed_why_and_what_it_means()
    {
        var tools = new MapToolClient();
        tools.Results["documents.search"] = () => ToolResult.FailResult(
            "BANK_ERROR", "Банк вернул 500.", true, ToolMeta.Create("req-500"));
        var loop = new ToolLoop(new ScriptModel(
            ScriptModel.Call("documents.search", new { counterpartyId = "200000102" }),
            ScriptModel.Say("Банк сейчас недоступен.")), tools);
        var session = Session();

        var turn = await loop.RunAsync(session, "покажи платежи Бете", default);
        var error = Assert.Single(turn.Blocks, b => b.Type == "error").Error!;
        Assert.Equal("BANK_ERROR", error.Code);
        Assert.Contains("получить список платёжных документов", error.Message);
        Assert.Contains("Повторите", error.Message);

        var why = await AskWhy(loop, session);
        Assert.StartsWith("Я не смог выполнить запрос", why.Summary);
        var gap = Assert.Single(why.Gaps);
        Assert.Equal("api_error", gap.Kind);
        Assert.Contains("получить список платёжных документов", gap.What);
        Assert.DoesNotContain("BANK_ERROR", gap.What);
        Assert.Contains("не могу назвать платежи", gap.Impact);
        Assert.NotNull(gap.Suggestion);
        Assert.Empty(why.Facts);
        Assert.Contains("ошибкой", why.Basis);
        Assert.Equal("error", why.Steps[0].Status);
    }

    [Fact]
    public async Task Empty_result_is_a_gap_with_an_alternative_not_a_conclusion()
    {
        var tools = new MapToolClient();
        tools.Results["documents.search"] = () => MapToolClient.Ok("""{"items":[],"count":0}""");
        var loop = new ToolLoop(new ScriptModel(
            ScriptModel.Call("documents.search", new { counterpartyId = "200000103", dateFrom = "2026-10-01", dateTo = "2026-10-31" }),
            ScriptModel.Say("За октябрь платежей Гамме нет. Посмотреть за другой период?")), tools);
        var session = Session();

        await loop.RunAsync(session, "платежи Гамме за октябрь", default);
        var why = await AskWhy(loop, session);

        var gap = Assert.Single(why.Gaps, g => g.Kind == "no_data");
        Assert.Contains("01.10.2026 – 31.10.2026", gap.What);
        Assert.Contains("не подставляю данные", gap.Impact);
        Assert.Contains("Расширьте период", gap.Suggestion);
        Assert.Equal("empty", why.Steps[0].Status);
        Assert.Contains("Фактов нет", why.Basis);
    }

    [Fact]
    public async Task Ambiguous_payment_is_clarified_without_calling_the_model_and_explained()
    {
        var tools = new MapToolClient();
        var loop = new ToolLoop(new ThrowingModel(), tools);
        var session = Session();

        var turn = await loop.RunAsync(session, "переведи денег", default);

        var text = Assert.Single(turn.Blocks, b => b.Type == "text").Text!;
        Assert.Contains("Укажите сумму и получателя", text);
        Assert.Empty(tools.Calls);

        var why = await AskWhy(loop, session);
        Assert.StartsWith("Я задал уточняющий вопрос", why.Summary);
        Assert.Contains("не действую на основе предположений", why.Summary);
        var gap = Assert.Single(why.Gaps);
        Assert.Equal("ambiguous", gap.Kind);
        Assert.Contains("сумма, получатель", gap.What);
        Assert.Contains(why.Steps, s => s.Status == "clarification");
        Assert.Contains("уточнить запрос", why.Basis);
    }

    [Fact]
    public async Task Negative_amount_is_rejected_with_a_request_to_fix_it()
    {
        var loop = new ToolLoop(new ThrowingModel(), new MapToolClient());
        var session = Session();

        var turn = await loop.RunAsync(session, "переведи ООО Бета -500 рублей", default);

        Assert.Contains("больше нуля", turn.Blocks[0].Text);
        var why = await AskWhy(loop, session);
        Assert.Contains("отрицательная или нулевая сумма", why.Gaps[0].Impact);
    }

    [Fact]
    public async Task Answer_to_a_clarifying_question_continues_the_same_scenario()
    {
        var tools = new MapToolClient();
        tools.Results["counterparties.find"] = () => MapToolClient.Ok(
            """{"items":[{"counterpartyId":"CP-002","name":"ООО Бета","unp":"200000102","account":"BY02BPSB30121962750118273645","bank":"ОАО 'СБЕР БАНК' Г.МИНСК","bic":"BPSBBY2X"}],"count":1}""");
        var loop = new ToolLoop(new ScriptModel(
            ScriptModel.Call("counterparties.find", new { name = "Бета" }),
            ScriptModel.Say("Нашёл ООО Бета.")), tools);
        var session = Session();

        await loop.RunAsync(session, "переведи денег", default);
        await loop.RunAsync(session, "ООО Бета 3400", default);
        var why = await AskWhy(loop, session);

        Assert.Equal("«переведи денег» → «ООО Бета 3400»", why.Request);
        Assert.Contains(why.Steps, s => s.Status == "clarification");
        Assert.Contains(why.Facts, f => f.Text.Contains("200000102"));
        Assert.Equal("Нашёл ООО Бета.", why.Conclusion);
    }

    [Fact]
    public async Task Model_question_after_several_matches_is_explained_as_ambiguity()
    {
        var tools = new MapToolClient();
        tools.Results["counterparties.find"] = () => MapToolClient.Ok("""
            {"items":[
              {"counterpartyId":"CP-007","name":"ООО АСТРА","unp":"200000107","account":"BY96BPSB30121962750139390000","bank":"Б","bic":"BPSBBY2X"},
              {"counterpartyId":"CP-007","name":"ООО АСТРА","unp":"200000107","account":"BY47BPSB30121962750139400000","bank":"Б","bic":"BPSBBY2X"}],
             "count":2}
            """);
        var loop = new ToolLoop(new ScriptModel(
            ScriptModel.Call("counterparties.find", new { name = "АСТРА" }),
            ScriptModel.Say("У ООО АСТРА два счёта. На какой платить?")), tools);
        var session = Session();

        await loop.RunAsync(session, "подготовь платёж ООО АСТРА 1000", default);
        var why = await AskWhy(loop, session);

        Assert.StartsWith("Я задал уточняющий вопрос", why.Summary);
        Assert.Contains("несколько контрагентов", why.Summary);
        Assert.Contains(why.Gaps, g => g.Kind == "ambiguous");
    }

    [Fact]
    public async Task Payment_explanation_shows_requisites_and_human_decision_from_the_audit()
    {
        var status = "PENDING";
        var tools = new MapToolClient();
        tools.Results["confirmations.request_payment"] = () => MapToolClient.Ok("""
            {"tokenId":"tok-1","draftId":700,"state":"AWAIT_CONFIRM","expiresAt":"2026-12-02T10:05:00Z","auditId":"aud-request",
             "document":{"id":700,"docType":"PAYDOCBY","status":{"id":17010,"name":"Готов к подписанию"},"isFavorite":false,
               "number":"2026120","date":"02.12.2026","amount":"3400.00","currency":"BYN",
               "counterparty":{"name":"ООО Бета","unp":"200000102","account":"BY02BPSB30121962750118273645","bank":"ОАО 'СБЕР БАНК' Г.МИНСК","bic":"BPSBBY2X"},
               "debitAccount":"BY02BPSB30121962750139330010","purpose":"Оплата по счёту №15","attributes":[]}}
            """);
        tools.Results["confirmations.get_status"] = () => MapToolClient.Ok($$"""
            {"tokenId":"tok-1","status":"{{status}}","draftId":700,"decision":"approve",
             "decidedAt":"2026-12-02T10:01:00Z","documentId":"700","decisionAuditId":"aud-approve"}
            """);
        var loop = new ToolLoop(new ScriptModel(
            ScriptModel.Call("confirmations.request_payment", new { draftId = 700 })), tools);
        var session = Session();

        var turn = await loop.RunAsync(session, "оплати ООО Бета 3400 по счёту №15", default);
        Assert.Contains(turn.Blocks, b => b.Type == "text" && b.Text == ToolLoop.ConfirmNotice);
        Assert.Contains(turn.Blocks, b => b.Type == "confirm");

        var pending = await loop.ExplainAsync(session, default);
        Assert.Equal("PENDING", pending.Confirmation!.Status);
        Assert.Equal("aud-request", pending.Confirmation.AuditRef);
        Assert.Contains("не будет отправлен без вашего явного", pending.Confirmation.Text);
        var requisites = Assert.Single(pending.Facts, f => f.Text.StartsWith("Предъявленные реквизиты"));
        foreach (var part in new[] { "3400.00", "ООО Бета", "200000102", "BY02BPSB30121962750118273645", "BPSBBY2X", "Оплата по счёту №15", "BY02BPSB30121962750139330010" })
            Assert.Contains(part, requisites.Text);

        status = "SIGNED";
        var why = await AskWhy(loop, session);

        Assert.Equal("SIGNED", why.Confirmation!.Status);
        Assert.Contains("явно подтвердили", why.Confirmation.Text);
        Assert.DoesNotContain("aud-approve", why.Confirmation.Text);
        Assert.Equal("aud-approve", why.Confirmation.AuditRef);
        Assert.Equal("IDLE", session.State);
        Assert.StartsWith("Я подготовил черновик", why.Summary);
    }

    [Fact]
    public async Task Model_outage_is_reported_in_plain_language_and_explained()
    {
        var loop = new ToolLoop(new ThrowingModel(), new MapToolClient());
        var session = Session();

        var turn = await loop.RunAsync(session, "какой у меня баланс?", default);

        var error = Assert.Single(turn.Blocks, b => b.Type == "error").Error!;
        Assert.Equal("MODEL_UNAVAILABLE", error.Code);
        Assert.Contains("платежи не создавались", error.Message);
        Assert.DoesNotContain("localhost", error.Message);

        var why = await AskWhy(loop, session);
        Assert.Contains(why.Gaps, g => g.Kind == "api_error" && g.What.Contains("языковая модель"));
    }

    [Fact]
    public async Task Explaining_before_any_action_says_so()
    {
        var why = await AskWhy(new ToolLoop(new ThrowingModel(), new MapToolClient()), Session());

        Assert.Same(Explanation.Nothing, why);
    }

    [Fact]
    public async Task Explanation_is_consistent_across_chat_and_endpoint()
    {
        var tools = new MapToolClient();
        tools.Results["accounts.get_balance"] = () => MapToolClient.Ok(
            $$"""{"accountNumber":"{{Account}}","clientId":2000000020,"currency":{"code":"933","alphaCode":"BYN"},"balance":"100.00"}""");
        var loop = new ToolLoop(new ScriptModel(
            ScriptModel.Call("accounts.get_balance", new { account = Account }),
            ScriptModel.Say("100.00 BYN.")), tools);
        var session = Session();
        await loop.RunAsync(session, "баланс?", default);

        var viaChat = await AskWhy(loop, session);
        var viaButton = await loop.ExplainAsync(session, default);

        Assert.Equal(viaChat.ToText(), viaButton.ToText());
    }

    [Theory]
    [InlineData("почему ты так решил?", true)]
    [InlineData("Почему так?", true)]
    [InlineData("Что сделано", true)]
    [InlineData("что ты сделал?", true)]
    [InlineData("объясни, как ты посчитал", true)]
    [InlineData("на каком основании такой прогноз?", true)]
    [InlineData("покажи платежи Бете", false)]
    [InlineData("почему банк в прошлом году брал комиссию за ведение счёта по тарифу бизнес", false)]
    public void Explain_intent_is_recognised(string text, bool expected) =>
        Assert.Equal(expected, ExplainIntent.IsExplainRequest(text));

    [Theory]
    [InlineData("переведи денег", true)]
    [InlineData("оплати", true)]
    [InlineData("оплати счёт от ООО Бета за ноябрь", false)]
    [InlineData("переведи Бете 3400", false)]
    [InlineData("покажи баланс", false)]
    public void Payment_gate_only_fires_without_amount_and_recipient(string text, bool gated) =>
        Assert.Equal(gated, RequestAnalyzer.Gate(text) is not null);

    [Fact]
    public void Describe_filters_names_the_resolved_period()
    {
        using var json = System.Text.Json.JsonDocument.Parse("""{"period":{"month":11,"year":2026}}""");
        var text = Tit.Agent.Explain.ResultInterpreter.DescribeFilters(json.RootElement);
        Assert.Contains("ноябрь 2026", text);
    }
}
