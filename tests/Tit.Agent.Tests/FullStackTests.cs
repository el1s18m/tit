using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Tit.Agent.Llm;
using Tit.ToolGateway.Bank;
using Tit.ToolGateway.Tools;

namespace Tit.Agent.Tests;

/// <summary>
/// Real bank mock (fixtures from the ТЗ) + real gateway + real agent; only the LLM is scripted.
/// Covers the money path end to end: data from the bank → draft → human decision → explanation → audit.
/// </summary>
public sealed partial class FullStackTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tit-e2e-{Guid.NewGuid():N}.db");
    private readonly string _auditPath = Path.Combine(Path.GetTempPath(), $"tit-e2e-audit-{Guid.NewGuid():N}.jsonl");
    private readonly WebApplicationFactory<global::Program> _bank;
    private readonly WebApplicationFactory<Tit.ToolGateway.Program> _gateway;
    private readonly WebApplicationFactory<Tit.Agent.Program> _agent;

    private static readonly FixedClock ForecastDay = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    public FullStackTests()
    {
        _bank = new WebApplicationFactory<global::Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:Path", _dbPath);
            b.UseSetting("Fixtures:Path", Path.Combine(AppContext.BaseDirectory, "Fixtures"));
            b.UseSetting("Logging:RequestLogPath", Path.Combine(Path.GetTempPath(), $"tit-e2e-bank-{Guid.NewGuid():N}.jsonl"));
        });
        var bankHttp = _bank.CreateClient();

        _gateway = new WebApplicationFactory<Tit.ToolGateway.Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Audit:Path", _auditPath);
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBankApiClient>();
                services.AddSingleton<IBankApiClient>(new HttpBankApiClient(bankHttp, TimeSpan.FromMilliseconds(10)));
                // The forecast is pinned to 02.12.2026 so the fixture history (November 2026) stays in its window.
                var forecast = services.Single(d => d.ServiceType == typeof(ITool) && d.ImplementationType == typeof(ReportsForecastTool));
                services.Remove(forecast);
                services.AddSingleton<ITool>(sp => new ReportsForecastTool(sp.GetRequiredService<IBankApiClient>(), ForecastDay));
            });
        });
        var gatewayBase = _gateway.CreateClient().BaseAddress!;

        _agent = new WebApplicationFactory<Tit.Agent.Program>().WithWebHostBuilder(b =>
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IChatModel>();
                services.AddSingleton<IChatModel, PaymentFlowModel>();
                services.AddHttpClient("gateway", http => http.BaseAddress = gatewayBase)
                    .ConfigurePrimaryHttpMessageHandler(() => _gateway.Server.CreateHandler());
            }));

        // The same agent without any LLM: the deterministic RulePlanner drives the tool loop (demo on any machine).
        _offline = new WebApplicationFactory<Tit.Agent.Program>().WithWebHostBuilder(b =>
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IChatModel>();
                services.AddSingleton<IChatModel>(new RulePlanner(ForecastDay));
                services.AddHttpClient("gateway", http => http.BaseAddress = gatewayBase)
                    .ConfigurePrimaryHttpMessageHandler(() => _gateway.Server.CreateHandler());
            }));
        _human = new WebApplicationFactory<Tit.Agent.Program>().WithWebHostBuilder(b =>
        {
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<IChatModel>();
                services.AddSingleton<IChatModel, HumanAttributeNamesModel>();
                services.AddHttpClient("gateway", http => http.BaseAddress = gatewayBase)
                    .ConfigurePrimaryHttpMessageHandler(() => _gateway.Server.CreateHandler());
            });
        });
    }

    private readonly WebApplicationFactory<Tit.Agent.Program> _human;
    private readonly WebApplicationFactory<Tit.Agent.Program> _offline;

    /// <summary>Scripted model: search Бета's payments → draft from the 3400.00 one → ask for confirmation.</summary>
    private sealed partial class PaymentFlowModel : IChatModel
    {
        private int _round;

        public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
        {
            // Forecast questions go through the offline rule planner, as in a demo without an LLM.
            if (request.Messages.Last(m => m.Role == "user").Content.Contains("хватит"))
                return new RulePlanner().CompleteAsync(request, ct);

            var last = request.Messages[^1];
            if (last.Role == "user")
                _round = 0;
            _round++;

            if (last.Content.Contains("сбой"))
                return _round == 1
                    ? Task.FromResult(ScriptModel.Call("documents.search", new { counterpartyId = "200000102" }))
                    : Task.FromResult(ScriptModel.Say("Не получилось получить платежи."));

            return _round switch
            {
                1 => Task.FromResult(ScriptModel.Call("documents.search", new { counterpartyId = "200000102", limit = 50 })),
                2 when last.Content.Contains("3400.00") =>
                    Task.FromResult(ScriptModel.Call("drafts.create", new { sourceDocumentId = 20095194 })),
                3 when DraftId().Match(last.Content) is { Success: true } m =>
                    Task.FromResult(ScriptModel.Call("confirmations.request_payment", new { draftId = long.Parse(m.Groups[1].Value) })),
                _ => Task.FromResult(ScriptModel.Say("Черновик готов. Проверьте реквизиты и подтвердите."))
            };
        }

        [GeneratedRegex(@"""draftId"":(\d+)")]
        private static partial Regex DraftId();
    }

    private HttpClient Agent() => Authorized(_agent.CreateClient());
    private HttpClient Gateway() => Authorized(_gateway.CreateClient());

    private static HttpClient Authorized(HttpClient client)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create());
        return client;
    }

    private async Task<JsonNode> Say(string text, string session = "e2e")
    {
        var response = await Agent().PostAsJsonAsync($"/api/agent/v1/sessions/{session}/messages", new { text });
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static JsonNode Block(JsonNode reply, string type) =>
        reply["blocks"]!.AsArray().First(b => b!["type"]!.GetValue<string>() == type)!;

    private async Task<JsonNode> Offline(string text, string session = "offline")
    {
        var response = await Authorized(_offline.CreateClient())
            .PostAsJsonAsync($"/api/agent/v1/sessions/{session}/messages", new { text });
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static string Text(JsonNode reply) => string.Join(" ", reply["blocks"]!.AsArray()
        .Where(b => b!["type"]!.GetValue<string>() == "text")
        .Select(b => b!["text"]!.GetValue<string>()));

    private static string[] Choices(JsonNode reply) =>
        Block(reply, "choices")["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>()).ToArray();

    private async Task InjectBankFault(string mode, int count) =>
        (await _bank.CreateClient().PostAsJsonAsync("/_mock/faults", new { mode, count })).EnsureSuccessStatusCode();

    // ------------------------------------------------------------ demo scenarios without an LLM

    [Fact]
    public async Task Offline_how_much_was_paid_to_gamma_in_november_is_summed_by_the_server()
    {
        var reply = await Offline("Сколько я заплатил Гамме в ноябре?");

        var text = Text(reply);
        Assert.Contains("вы заплатили ООО Гамма 10950.80 BYN", text);
        Assert.Contains("№20095196 от 17.11.2026 на 4200.00 BYN", text);
        Assert.Contains("№20095197 от 18.11.2026 на 6750.80 BYN", text);

        var why = Block(await Offline("почему ты так решил?"), "explain")["explanation"]!;
        var steps = why["steps"]!.AsArray().Select(s => s!["action"]!.GetValue<string>()).ToArray();
        Assert.Equal(3, steps.Length); // counterparty → documents → exact sum
        Assert.Contains(why["calculations"]!.AsArray(), c => c!.GetValue<string>().Contains("10950.80"));
    }

    [Fact]
    public async Task Offline_beta_november_offers_both_payments_then_drafts_the_chosen_one_for_confirmation()
    {
        var reply = await Offline("Оплати счёт от ООО Бета за ноябрь");

        Assert.Equal("IDLE", reply["state"]!.GetValue<string>());
        Assert.Contains("Какой платёж взять за основу?", Text(reply));
        var choices = Choices(reply);
        Assert.Equal(2, choices.Length);
        Assert.Contains(choices, c => c.StartsWith("Документ №20095194 — 3400.00 BYN"));
        Assert.Contains(choices, c => c.StartsWith("Документ №20095195 — 1950.00 BYN"));

        var chosen = await Offline(choices.First(c => c.Contains("20095194")));

        Assert.Equal("AWAIT_CONFIRM", chosen["state"]!.GetValue<string>());
        var confirm = Block(chosen, "confirm")["confirm"]!;
        Assert.Equal("3400.00", confirm["document"]!["amount"]!.GetValue<string>());
        Assert.Equal("ООО Бета", confirm["document"]!["counterparty"]!["name"]!.GetValue<string>());
        Assert.Equal("ok", confirm["balance"]!["status"]!.GetValue<string>());
        Assert.Contains("останется 21550.00 BYN", confirm["balance"]!["text"]!.GetValue<string>());
        Assert.Contains("без вашего решения платёж не будет отправлен", Text(chosen));

        var why = Block(await Offline("почему так?"), "explain")["explanation"]!;
        Assert.Equal("PENDING", why["confirmation"]!["status"]!.GetValue<string>());
        Assert.Contains(why["calculations"]!.AsArray(), c => c!.GetValue<string>() == "Остаток после платежа = 24950.00 − 3400.00 = 21550.00 BYN");
    }

    [Fact]
    public async Task Offline_unknown_counterparty_gets_alternatives_and_a_new_amount_needs_an_explicit_choice()
    {
        var reply = await Offline("Оплати ООО Ромашка 500 BYN");

        Assert.Contains("нет в вашем справочнике", Text(reply));
        var alternatives = Choices(reply);
        Assert.Contains("Оплати ООО Альфа 500.00 BYN", alternatives);
        Assert.Equal("IDLE", reply["state"]!.GetValue<string>());

        var templates = Choices(await Offline("Оплати ООО Альфа 500.00 BYN"));
        Assert.Contains("Документ №20095193, новая сумма 500.00 BYN", templates);

        var drafted = await Offline("Документ №20095193, новая сумма 500.00 BYN");

        Assert.Equal("AWAIT_CONFIRM", drafted["state"]!.GetValue<string>());
        var document = Block(drafted, "confirm")["confirm"]!["document"]!;
        Assert.Equal("500.00", document["amount"]!.GetValue<string>());
        Assert.Equal("ООО Альфа", document["counterparty"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Offline_payment_larger_than_the_balance_is_flagged_before_confirmation()
    {
        await Offline("Оплати ООО Альфа 30000 BYN");
        var drafted = await Offline("Документ №20095193, новая сумма 30000.00 BYN");

        var balance = Block(drafted, "confirm")["confirm"]!["balance"]!;
        Assert.Equal("insufficient", balance["status"]!.GetValue<string>());
        Assert.Contains("не хватает 10170.00 BYN", Text(drafted));

        var why = Block(await Offline("почему так?"), "explain")["explanation"]!;
        Assert.Contains(why["assumptions"]!.AsArray(), a => a!["fragile"]!.GetValue<bool>()
                                                         && a["warning"]!.GetValue<string>().Contains("не хватает 10170.00 BYN"));
    }

    [Fact]
    public async Task Offline_will_the_money_last_for_a_payment_to_alfa()
    {
        var reply = await Offline("Хватит ли мне денег на оплату ООО Альфа на 1250 BYN?");

        var text = Text(reply);
        Assert.Contains("Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 15145.00 BYN.", text);
        Assert.Contains("основному счёту BY02BPSB30121962750139330010", text);
        Assert.Contains("BY03BPSB30121692710539330020 не учитывал", text);

        var why = Block(await Offline("почему ты так решил?"), "explain")["explanation"]!;
        Assert.Contains(why["assumptions"]!.AsArray(), a => a!["text"]!.GetValue<string>().Contains("1250.00 BYN (оплата ООО Альфа)"));
        Assert.Contains(why["calculations"]!.AsArray(),
            c => c!.GetValue<string>() == "Прогноз остатка на 31.12.2026 = 24950.00 − 1250.00 − 8555.00 = 15145.00 BYN — денег хватит");
    }

    [Fact]
    public async Task Offline_balance_shows_every_account()
    {
        var text = Text(await Offline("покажи баланс"));

        Assert.Contains("BY02BPSB30121962750139330010: 24950.00 BYN", text);
        Assert.Contains("BY03BPSB30121692710539330020: 19830.00 BYN", text);
    }

    [Fact]
    public async Task Offline_vague_transfer_is_clarified_without_calling_the_bank()
    {
        var reply = await Offline("Переведи денег");

        Assert.Contains("Укажите сумму и получателя", Text(reply));
        Assert.DoesNotContain(reply["blocks"]!.AsArray(), b => b!["type"]!.GetValue<string>() is "confirm" or "draft");
    }

    [Fact]
    public async Task Offline_bank_failure_is_reported_and_explained()
    {
        await InjectBankFault("500", 10);

        var reply = await Offline("Сколько я заплатил Гамме в ноябре?");

        Assert.Equal("BANK_ERROR", Block(reply, "error")["error"]!["code"]!.GetValue<string>());
        Assert.Contains("Не удалось", Block(reply, "error")["error"]!["message"]!.GetValue<string>());
        Assert.Empty(Text(reply));
    }

    // ------------------------------------------------------------ retries

    [Fact]
    public async Task A_single_bank_500_is_retried_and_the_retry_is_explained()
    {
        await InjectBankFault("500", 1);

        var reply = await Say("покажи платежи Бете, проверим сбой");

        Assert.DoesNotContain(reply["blocks"]!.AsArray(), b => b!["type"]!.GetValue<string>() == "error");
        Assert.Contains("запрос повторён автоматически", Text(reply));

        var why = Block(await Say("почему ты так решил?"), "explain")["explanation"]!;
        Assert.Contains(why["facts"]!.AsArray(), f => f!["text"]!.GetValue<string>().StartsWith("Первая попытка обращения к банку завершилась ошибкой (500"));
        Assert.Contains(why["steps"]!.AsArray(), s => s!["result"]!.GetValue<string>().Contains("(с 2-й попытки)"));

        var audit = await Gateway().GetStringAsync("/api/gateway/v1/audit?limit=50");
        Assert.Contains("bankRetries", audit);
    }

    [Fact]
    public async Task Payment_from_bank_data_is_signed_only_after_human_approval_and_is_explained_and_audited()
    {
        var reply = await Say("оплати ООО Бета 3400 как в прошлый раз");

        Assert.Equal("AWAIT_CONFIRM", reply["state"]!.GetValue<string>());
        var confirm = Block(reply, "confirm")["confirm"]!;
        var tokenId = confirm["tokenId"]!.GetValue<string>();
        var document = confirm["document"]!;
        Assert.Equal("3400.00", document["amount"]!.GetValue<string>());
        Assert.Equal("ООО Бета", document["counterparty"]!["name"]!.GetValue<string>());
        Assert.Equal("200000102", document["counterparty"]!["unp"]!.GetValue<string>());
        Assert.Equal("BY02BPSB30121962750118273645", document["counterparty"]!["account"]!.GetValue<string>());
        Assert.Equal("BY02BPSB30121962750139330010", document["debitAccount"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(document["purpose"]!.GetValue<string>()));
        Assert.NotEqual("2026114", document["number"]!.GetValue<string>());

        // Before the human answers, the explanation says nothing was sent.
        var pending = JsonNode.Parse(await Agent().GetStringAsync("/api/agent/v1/sessions/e2e/explain"))!["explanation"]!;
        Assert.Equal("PENDING", pending["confirmation"]!["status"]!.GetValue<string>());
        Assert.Contains(pending["facts"]!.AsArray(), f => f!["text"]!.GetValue<string>().Contains("2026114"));
        Assert.Equal(3, pending["steps"]!.AsArray().Count);

        // The human approves in the UI channel (gateway), not through the agent.
        var decision = await Gateway().PostAsJsonAsync($"/api/gateway/v1/confirmations/{tokenId}", new { decision = "approve" });
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        var decided = JsonNode.Parse(await decision.Content.ReadAsStringAsync())!;
        Assert.Equal("SIGNED", decided["status"]!.GetValue<string>());
        var auditId = decided["auditId"]!.GetValue<string>();

        var again = await Gateway().PostAsJsonAsync($"/api/gateway/v1/confirmations/{tokenId}", new { decision = "approve" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var why = Block(await Say("почему ты так решил?"), "explain")["explanation"]!;
        Assert.Equal("SIGNED", why["confirmation"]!["status"]!.GetValue<string>());
        Assert.DoesNotContain(auditId, why["confirmation"]!["text"]!.GetValue<string>());
        Assert.Equal(auditId, why["confirmation"]!["auditRef"]!.GetValue<string>());
        Assert.Contains("явного подтверждения", why["summary"]!.GetValue<string>());

        var audit = JsonNode.Parse(await Gateway().GetStringAsync("/api/gateway/v1/audit?limit=200"))!["items"]!.AsArray();
        var actions = audit.Select(e => e!["action"]!.GetValue<string>()).ToArray();
        Assert.Contains("CONFIRMATION_REQUESTED", actions);
        Assert.Contains("CONFIRMATION_APPROVED", actions);
        Assert.Contains("PAYMENT_SIGNED", actions);
        Assert.Contains("CONFIRMATION_REFUSED", actions);
        Assert.Contains("TOOL_CALL_OK", actions);
        var approved = audit.First(e => e!["action"]!.GetValue<string>() == "CONFIRMATION_APPROVED")!;
        Assert.Equal(auditId, approved["eventId"]!.GetValue<string>());
        Assert.Equal("3400.00", approved["details"]!["requisites"]!["amount"]!.GetValue<string>());

        // Approval was recorded before the sign result: the journal is ordered newest first.
        Assert.True(Array.IndexOf(actions, "PAYMENT_SIGNED") < Array.IndexOf(actions, "CONFIRMATION_APPROVED"));
        Assert.True(File.Exists(_auditPath));
    }

    [Fact]
    public async Task Declined_payment_is_not_signed_and_the_explanation_says_so()
    {
        var reply = await Say("оплати ООО Бета 3400 как в прошлый раз");
        var tokenId = Block(reply, "confirm")["confirm"]!["tokenId"]!.GetValue<string>();

        var decision = await Gateway().PostAsJsonAsync($"/api/gateway/v1/confirmations/{tokenId}", new { decision = "decline" });
        Assert.Equal("DECLINED", JsonNode.Parse(await decision.Content.ReadAsStringAsync())!["status"]!.GetValue<string>());

        var why = Block(await Say("почему так?"), "explain")["explanation"]!;
        Assert.Equal("DECLINED", why["confirmation"]!["status"]!.GetValue<string>());
        Assert.Contains("не отправлен", why["summary"]!.GetValue<string>());

        var audit = await Gateway().GetStringAsync("/api/gateway/v1/audit?limit=200");
        Assert.Contains("CONFIRMATION_DECLINED", audit);
        Assert.DoesNotContain("PAYMENT_SIGNED", audit);
    }

    [Fact]
    public async Task Bank_500_is_explained_with_cause_and_effect()
    {
        // A single 500 is healed by the automatic retry; three in a row are a real failure.
        await InjectBankFault("500", HttpBankApiClient.MaxAttempts);

        var reply = await Say("покажи платежи Бете, проверим сбой");
        var error = Block(reply, "error")["error"]!;
        Assert.Equal("BANK_ERROR", error["code"]!.GetValue<string>());
        Assert.Contains("получить список платёжных документов", error["message"]!.GetValue<string>());

        var why = Block(await Say("почему ты так решил?"), "explain")["explanation"]!;
        var gap = why["gaps"]!.AsArray().First()!;
        Assert.Equal("api_error", gap["kind"]!.GetValue<string>());
        Assert.Contains("не могу назвать платежи", gap["impact"]!.GetValue<string>());
        Assert.Contains("3 попытки подряд завершились ошибкой", gap["what"]!.GetValue<string>());
        Assert.Empty(why["facts"]!.AsArray());
    }

    [Fact]
    public async Task Forecast_on_bank_fixtures_gives_a_verdict_with_formulas_and_explains_it()
    {
        var reply = await Say("хватит ли денег до конца месяца на счёте BY02BPSB30121962750139330010?");

        var text = string.Join(" ", reply["blocks"]!.AsArray()
            .Where(b => b!["type"]!.GetValue<string>() == "text")
            .Select(b => b!["text"]!.GetValue<string>()));
        Assert.Contains("Хватит до конца месяца: к 31.12.2026 на счёте ожидается около 16395.00 BYN.", text);

        var why = Block(await Say("почему ты так решил?"), "explain")["explanation"]!;
        var calculations = why["calculations"]!.AsArray().Select(c => c!.GetValue<string>()).ToArray();
        Assert.Equal(
        [
            "Расход по счёту за 22 дн. (с 11.11.2026 по 02.12.2026) = 1250.00 + 3400.00 + 4200.00 = 8850.00 BYN",
            "Ожидаемый регулярный расход за 29 дн. = 8850.00 × 29 / 30 = 8555.00 BYN",
            "Прогноз остатка на 31.12.2026 = 24950.00 − 0.00 − 8555.00 = 16395.00 BYN — денег хватит"
        ], calculations);
        Assert.Contains(why["facts"]!.AsArray(), f => f!["text"]!.GetValue<string>().Contains("24950.00 BYN"));
        Assert.Contains(why["facts"]!.AsArray(), f => f!["text"]!.GetValue<string>().Contains("Платежи с других счетов клиента (3)"));
        Assert.Contains(why["gaps"]!.AsArray(), g => g!["what"]!.GetValue<string>().StartsWith("Поступления на счёт не учтены"));
        Assert.All(why["assumptions"]!.AsArray(), a => Assert.True(a!["fragile"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task Forecast_counts_a_draft_waiting_for_confirmation_as_an_upcoming_debit()
    {
        var draft = await Say("оплати ООО Бета 3400 как в прошлый раз");
        Assert.Equal("AWAIT_CONFIRM", draft["state"]!.GetValue<string>());

        // The draft waits for the human in the first session; the question is asked in a second one.
        var reply = await Say("хватит ли денег до конца месяца на счёте BY02BPSB30121962750139330010?", "e2e-forecast");
        var text = string.Join(" ", reply["blocks"]!.AsArray()
            .Where(b => b!["type"]!.GetValue<string>() == "text")
            .Select(b => b!["text"]!.GetValue<string>()));
        Assert.Contains("около 12995.00 BYN", text);

        var why = Block(await Say("почему ты так решил?", "e2e-forecast"), "explain")["explanation"]!;
        Assert.Contains(why["calculations"]!.AsArray(), c => c!.GetValue<string>() == "Подготовленные и запланированные списания = 3400.00 BYN");
        Assert.Contains(why["facts"]!.AsArray(), f => f!["text"]!.GetValue<string>().Contains("Ещё не отправлен и вычтен из остатка")
                                                      && f["text"]!.GetValue<string>().Contains("ООО Бета"));
    }

    [Fact]
    public async Task Empty_search_names_the_period_and_offers_to_expand_it()
    {
        var reply = await Offline("Сколько я заплатил Гамме в феврале?");
        var text = Text(reply);
        Assert.Contains("феврал", text);
        Assert.Contains("не нашлось", text);
        Assert.Contains("расширить период", text);
    }

    private sealed class HumanAttributeNamesModel : IChatModel
    {
        public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
        {
            var last = request.Messages[^1];
            if (last.Role == "user" && last.Content == "Оплати ООО Гамма 500 BYN")
                return Task.FromResult(ScriptModel.Say("Подготовить черновик платежа?"));

            if (last.Role == "user" && last.Content == "да")
                return Task.FromResult(ScriptModel.Call("documents.save", new
                {
                    attributes = new
                    {
                        amount = 500,
                        currency = "BYN",
                        counterpartyName = "ООО Гамма"
                    }
                }));

            return request.Messages[^1].Role == "user"
                ? Task.FromResult(ScriptModel.Call("documents.save", new
                {
                    attributes = new Dictionary<string, string?>
                    {
                        ["amount"] = "4200.00",
                        ["currency"] = "BYN",
                        ["purpose"] = "Оплата по договору",
                        ["recipient"] = "ООО Гамма",
                        ["unp"] = "100000222",
                        ["recipientAccount"] = "BY00BPSB30121962750139330088",
                        ["bic"] = "BPSBBY2X",
                        ["debitAccount"] = DemoBank.Account,
                        ["docDate"] = "02.12.2026"
                    }
                }))
                : Task.FromResult(ScriptModel.Say("Черновик платежа подготовлен. Проверьте реквизиты."));
        }
    }

    private async Task<JsonNode> Human(string text, string session = "human")
    {
        var response = await Authorized(_human.CreateClient())
            .PostAsJsonAsync($"/api/agent/v1/sessions/{session}/messages", new { text });
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    [Fact]
    public async Task Affirmative_reply_saves_a_draft_with_numeric_amount_and_counterparty_name()
    {
        Assert.Contains("Подготовить черновик платежа?", Text(await Human("Оплати ООО Гамма 500 BYN")));

        var reply = await Human("да");

        Assert.Equal("DRAFT", reply["state"]!.GetValue<string>());
        var document = Block(reply, "draft")["draft"]!["document"]!;
        Assert.Equal("500.00", document["amount"]!.GetValue<string>());
        Assert.Equal("BYN", document["currency"]!.GetValue<string>());
        Assert.Equal("ООО Гамма", document["counterparty"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Human_attribute_names_create_a_real_draft_through_bank_and_gateway()
    {
        var reply = await Human("Переведи 4200 BYN ООО Гамма");

        var draft = Block(reply, "draft")["draft"]!;
        Assert.Equal("4200.00", draft["document"]!["amount"]!.GetValue<string>());
        Assert.Equal("ООО Гамма", draft["document"]!["counterparty"]!["name"]!.GetValue<string>());

        var text = Text(reply);
        Assert.DoesNotContain("read-only", text);
        Assert.DoesNotContain("BANK_ERROR", text);
    }

    public void Dispose()
    {
        _human.Dispose();
        _agent.Dispose();
        _gateway.Dispose();
        _offline.Dispose();
        _bank.Dispose();
        foreach (var path in new[] { _dbPath, _auditPath })
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }
}
