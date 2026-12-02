using System.Security.Claims;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Tests;

public sealed class SignUnknownTests
{
    private readonly FakeBankApiClient _fake = new();
    private readonly DraftStore _store = new();
    private readonly ConfirmationService _service;

    public SignUnknownTests()
    {
        _service = new ConfirmationService(_fake, _store, new MutableClock());
    }

    private static ClaimsPrincipal User(string subject) => new(new ClaimsIdentity(
        [new Claim("sub", subject), new Claim("client_id", subject)], "test"));

    private DraftSnapshot Seed()
    {
        var draft = new DraftSnapshot(555, 2000000020, "s1",
            new Dictionary<string, string?>
            {
                ["COMMON_COLUMNS_AMOUNT"] = "3400.00",
                ["COMMON_COLUMNS_CUSTOMER_ACCOUNT"] = "BY02BPSB30121962750139330010"
            }, "READY");
        _store.Put(draft);
        // The service re-reads the document from the bank before signing.
        _fake.Documents.Add(FakeBankApiClient.Document(555, "3400.00",
            ("COMMON_COLUMNS_CUSTOMER_ACCOUNT", "BY02BPSB30121962750139330010")));
        return draft;
    }

    [Fact]
    public async Task Sign_timeout_is_unknown_not_failed()
    {
        _fake.SignThrowsTimeout = true;
        var token = await _service.IssueAsync(Seed(), FakeBankApiClient.Context());

        var outcome = await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        Assert.Equal("UNKNOWN", outcome.Status);
        Assert.Equal("UNKNOWN_SIGN_OUTCOME", outcome.Error!.Code);
        Assert.True(outcome.Error.Retryable);
    }

    [Fact]
    public async Task Unknown_outcome_moves_draft_to_await_reconcile()
    {
        _fake.SignThrowsTimeout = true;
        var token = await _service.IssueAsync(Seed(), FakeBankApiClient.Context());

        await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        Assert.Equal("AWAIT_RECONCILE", _store.GetOwned(555, 2000000020, "s1")!.State);
    }

    [Fact]
    public async Task Timeout_is_not_auto_retried()
    {
        _fake.SignThrowsTimeout = true;
        var token = await _service.IssueAsync(Seed(), FakeBankApiClient.Context());
        await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        var second = await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        Assert.Equal("ALREADY_PROCESSED", second.Status);
        Assert.Equal(0, _fake.SignCalls);
    }

    [Fact]
    public async Task Status_tool_reports_used_token_as_done()
    {
        var token = await _service.IssueAsync(Seed(), FakeBankApiClient.Context());
        await _service.DecideAsync(token.Id, "decline", User("2000000020"));

        var status = _service.GetToken(token.Id);

        Assert.NotNull(status);
        Assert.True(status!.Used);
    }
}
