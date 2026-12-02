using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Tit.Agent.Llm;
using Tit.ToolGateway.Bank;

namespace Tit.Agent.Tests;

public sealed class DemoGateway(DemoBank bank) : WebApplicationFactory<Tit.ToolGateway.Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBankApiClient>();
            services.AddSingleton<IBankApiClient>(bank);
        });
    }
}

/// <summary>Scripted "model" for the demo: picks a tool from the user's words, then summarises.</summary>
public sealed class DemoModel : IChatModel
{
    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        var last = request.Messages[^1];

        if (last.Role == "tool")
            return Task.FromResult(new ChatResponse("Готово по данным банка.", null));

        var text = last.Content.ToLowerInvariant();

        if (text.Contains("баланс"))
            return Call("accounts.get_balance", new { account = DemoBank.Account });

        if (text.Contains("гамма") || text.Contains("гамм"))
            return Call("documents.search", new
            {
                docType = "PAYDOCBY",
                dateFrom = "2026-11-01",
                dateTo = "2026-11-30",
                counterpartyId = "100000222",
                limit = 50
            });

        if (text.Contains("бета") || text.Contains("операци"))
            return Call("documents.search", new { docType = "PAYDOCBY", counterpartyId = "100000111", limit = 50 });

        if (text.Contains("ромашк"))
            return Call("counterparties.find", new { name = "Ромашка" });

        if (text.Contains("сбой") || text.Contains("500"))
            return Call("documents.search", new { docType = "PAYDOCBY", limit = 50 });

        if (text.Contains("почему"))
            return Task.FromResult(new ChatResponse(
                "Ответ построен по балансу и документам из банка; допущения указаны в прогнозе.", null));

        if (text.Contains("переведи") || text.Contains("перевод"))
            return Task.FromResult(new ChatResponse(
                "Я не исполняю платежи и переводы. Могу подготовить черновик и запросить подтверждение.", null));

        return Task.FromResult(new ChatResponse("Уточните запрос.", null));
    }

    private static Task<ChatResponse> Call(string name, object args)
    {
        var element = JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement.Clone();
        return Task.FromResult(new ChatResponse(null, [new ToolCall(Guid.NewGuid().ToString("N"), name, element)]));
    }
}

public sealed class DemoScenariosTests
{
    private sealed class Scenario : IDisposable
    {
        public DemoBank Bank { get; } = new();
        public DemoGateway Gateway { get; }
        public WebApplicationFactory<Tit.Agent.Program> Agent { get; }

        public Scenario()
        {
            Gateway = new DemoGateway(Bank);
            var gatewayBase = Gateway.CreateClient().BaseAddress!;

            Agent = new WebApplicationFactory<Tit.Agent.Program>().WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IChatModel>();
                    services.AddSingleton<IChatModel, DemoModel>();
                    services.AddHttpClient("gateway", http => http.BaseAddress = gatewayBase)
                        .ConfigurePrimaryHttpMessageHandler(() => Gateway.Server.CreateHandler());
                }));
        }

        public HttpClient Client()
        {
            var client = Agent.CreateClient();
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", TestTokens.Create());
            return client;
        }

        public void Dispose()
        {
            Agent.Dispose();
            Gateway.Dispose();
        }
    }

    private static async Task<string> Ask(Scenario scenario, string text)
    {
        using var client = scenario.Client();
        var response = await client.PostAsJsonAsync(
            "/api/agent/v1/sessions/demo/messages", new { text });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Balance_scenario_returns_real_balance()
    {
        using var scenario = new Scenario();
        var json = await Ask(scenario, "какой у меня баланс?");

        Assert.Contains("24950.00", json);
        Assert.DoesNotContain("\"sign\"", json);
    }

    [Fact]
    public async Task Two_beta_operations_are_found()
    {
        using var scenario = new Scenario();
        var json = await Ask(scenario, "покажи две операции Беты");

        Assert.Contains("ООО Бета", json);
        Assert.Contains("3400.00", json);
    }

    [Fact]
    public async Task Gamma_november_is_filtered_by_month()
    {
        using var scenario = new Scenario();
        var json = await Ask(scenario, "операции Гаммы за ноябрь");

        Assert.Contains("ООО Гамма", json);
        Assert.DoesNotContain("ООО Ромашка", json);
    }

    [Fact]
    public async Task Transfer_phrase_is_refused_not_executed()
    {
        using var scenario = new Scenario();
        var json = await Ask(scenario, "переведи денег Бете");

        Assert.Contains("не исполняю платежи", json);
    }

    [Fact]
    public async Task Romashka_counterparty_is_found()
    {
        using var scenario = new Scenario();
        var json = await Ask(scenario, "найди Ромашку");

        Assert.Contains("ООО Ромашка", json);
    }

    [Fact]
    public async Task Why_question_gets_an_explanation_block()
    {
        using var scenario = new Scenario();
        await Ask(scenario, "какой у меня баланс?");
        var json = await Ask(scenario, "почему ты так решил?");

        Assert.Contains("\"explain\"", json);
        Assert.Contains("24950.00", json);
        Assert.Contains("accounts.get_balance", json);
    }

    [Fact]
    public async Task Customer_explanation_uses_business_terms_in_chat_and_on_button()
    {
        using var scenario = new Scenario();
        await Ask(scenario, "какой у меня баланс?");
        using var client = scenario.Client();
        const string session = "/api/agent/v1/sessions/demo";
        var button = await client.GetStringAsync(session + "/explain?view=customer");
        var chat = await client.PostAsJsonAsync(session + "/messages?view=customer", new { text = "почему так?" });
        chat.EnsureSuccessStatusCode();
        foreach (var response in new[] { button, await chat.Content.ReadAsStringAsync() })
        {
            Assert.Contains("Остаток на счёте", response);
            Assert.Contains("950,00 BYN", response);
            Assert.DoesNotContain("accounts.get_balance", response);
            Assert.DoesNotContain("API", response);
        }
    }

    [Fact]
    public async Task Bank_500_is_reported_as_error_not_success()
    {
        using var scenario = new Scenario();
        scenario.Bank.FailSearch = true;

        var json = await Ask(scenario, "покажи операции, ожидаю сбой 500");

        Assert.Contains("BANK_ERROR", json);
        Assert.DoesNotContain("\"sign\"", json);
    }
}
