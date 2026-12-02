using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Tit.Agent.Llm;
using Tit.Agent.Tools;
using Tit.ToolContracts;

namespace Tit.Agent.Tests;

public static class TestTokens
{
    public const string Key = ClientTokenDefaults.DefaultKey;

    public static string Create(long clientId = 2000000020, string subject = "2000000020")
    {
        var handler = new JsonWebTokenHandler();
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = ClientTokenDefaults.Issuer,
            Audience = ClientTokenDefaults.Audience,
            Expires = DateTime.UtcNow.AddHours(1),
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", subject),
                new Claim("client_id", clientId.ToString())
            ]),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(Key)),
                SecurityAlgorithms.HmacSha256)
        };

        return handler.CreateToken(descriptor);
    }
}

internal sealed class TextModel(string text) : IChatModel
{
    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct) =>
        Task.FromResult(new ChatResponse(text, null));
}

internal sealed class ConfirmModel : IChatModel
{
    private bool _called;

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        if (_called)
            return Task.FromResult(new ChatResponse("Черновик готов. Подтвердите в приложении.", null));

        _called = true;
        return Task.FromResult(new ChatResponse(null,
        [
            new ToolCall("c1", "confirmations.request_payment",
                JsonDocument.Parse("""{"draftId":555}""").RootElement.Clone())
        ]));
    }
}

internal sealed class ConfirmToolClient : IMcpToolClient
{
    private static readonly DocumentView View = new(
        555,
        "PAYDOCBY",
        new StatusView(17010, "Готов к подписанию", "Warning", "#F5A623"),
        false,
        "15",
        "15.10.2026",
        "3400.00",
        "BYN",
        new CounterpartyView("ООО Бета", "100000111", "BY00", "БПС-Банк", "BPSBBY2X"),
        "BY02BPSB30121962750139330010",
        "Оплата по счёту № 15",
        []);

    public Task<IReadOnlyList<ToolDescriptor>> ListToolsAsync(
        string token, string sessionId, string step, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ToolDescriptor>>(
        [
            TestCatalog.Descriptor("confirmations.request_payment"),
            TestCatalog.Descriptor("confirmations.get_status")
        ]);

    public Task<ToolResult> CallAsync(
        string name, JsonElement args, string token, string sessionId, string step,
        CancellationToken ct) =>
        Task.FromResult(ToolResult.OkResult(
            JsonSerializer.SerializeToNode(new
            {
                tokenId = "t1",
                draftId = 555,
                state = "AWAIT_CONFIRM",
                expiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                document = View
            })!,
            ToolMeta.Create("test")));
}

public sealed class AgentHost(IChatModel model, IMcpToolClient? tools = null) :
    WebApplicationFactory<Tit.Agent.Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IChatModel>();
            services.AddSingleton(model);
            if (tools is not null)
            {
                services.RemoveAll<IMcpToolClient>();
                services.AddSingleton(tools);
            }
        });
    }
}

public sealed class SessionApiTests
{
    private static HttpClient Client(AgentHost host, string token = "")
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token == "" ? TestTokens.Create() : token);
        return client;
    }

    [Fact]
    public async Task Create_session_returns_id_and_client()
    {
        using var host = new AgentHost(new TextModel("ok"));
        var response = await Client(host).PostAsync("/api/agent/v1/sessions", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("sessionId").GetString()));
        Assert.Equal(2000000020, json.RootElement.GetProperty("clientId").GetInt64());
    }

    [Fact]
    public async Task Message_returns_blocks()
    {
        using var host = new AgentHost(new TextModel("Здравствуйте."), new FakeToolClient());
        var response = await Client(host).PostAsJsonAsync(
            "/api/agent/v1/sessions/s1/messages", new { text = "привет" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.NotEmpty(json.RootElement.GetProperty("blocks").EnumerateArray());
    }

    [Fact]
    public async Task Agent_has_no_sign_route()
    {
        using var host = new AgentHost(new TextModel("ok"));
        var response = await Client(host).PostAsync("/api/agent/v1/sessions/s1/sign", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?view=customer")]
    public async Task Await_confirm_when_model_requests_payment(string view)
    {
        using var host = new AgentHost(new ConfirmModel(), new ConfirmToolClient());
        var response = await Client(host).PostAsJsonAsync(
            "/api/agent/v1/sessions/s1/messages" + view, new { text = "подготовь платёж ООО Бета 3400" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("AWAIT_CONFIRM", json.RootElement.GetProperty("state").GetString());
        Assert.Equal("s1", json.RootElement.GetProperty("sessionId").GetString());

        var blocks = json.RootElement.GetProperty("blocks").EnumerateArray().ToArray();
        Assert.NotEmpty(blocks);

        var confirm = blocks.Single(b => b.GetProperty("type").GetString() == "confirm");
        Assert.True(confirm.GetProperty("confirm").GetProperty("requiresExplicit").GetBoolean());
        Assert.Equal("t1", confirm.GetProperty("confirm").GetProperty("tokenId").GetString());

        var document = confirm.GetProperty("confirm").GetProperty("document");
        Assert.Equal("3400.00", document.GetProperty("amount").GetString());
        Assert.Equal("ООО Бета",
            document.GetProperty("counterparty").GetProperty("name").GetString());

        if (view == "?view=customer")
            Assert.Single(blocks);
        else
            Assert.Contains(blocks, b => b.GetProperty("type").GetString() == "draft");
    }

    [Fact]
    public async Task Bank_token_is_rejected()
    {
        using var host = new AgentHost(new TextModel("ok"), new FakeToolClient());
        var handler = new JsonWebTokenHandler();
        var bankToken = handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "tit-bank-mock",
            Audience = "tit",
            Expires = DateTime.UtcNow.AddMinutes(5),
            Subject = new ClaimsIdentity([new Claim("sub", "2000000020")]),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                    "tit-bank-mock-development-key-change-in-production")),
                SecurityAlgorithms.HmacSha256)
        });

        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", bankToken);
        var response = await client.PostAsJsonAsync("/api/agent/v1/sessions", new { });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Trace_is_per_session_and_requires_auth()
    {
        using var host = new AgentHost(new TextModel("ok"), new FakeToolClient());
        var client = Client(host);
        await client.PostAsJsonAsync("/api/agent/v1/sessions/s1/messages", new { text = "привет" });

        var trace = await client.GetAsync("/api/agent/v1/sessions/s1/trace");
        Assert.Equal(HttpStatusCode.OK, trace.StatusCode);

        var anonymous = await host.CreateClient().GetAsync("/api/agent/v1/sessions/s1/trace");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }
}
