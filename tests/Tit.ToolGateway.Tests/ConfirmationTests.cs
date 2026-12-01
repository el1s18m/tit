using System.Security.Claims;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Tests;

public sealed class MutableClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class ConfirmationTests
{
    private readonly FakeBankApiClient _fake = new();
    private readonly DraftStore _store = new();
    private readonly MutableClock _clock = new();
    private readonly ConfirmationService _service;

    public ConfirmationTests()
    {
        _service = new ConfirmationService(_fake, _store, _clock);
    }

    private static ClaimsPrincipal User(string subject) => new(new ClaimsIdentity(
        [new Claim("sub", subject), new Claim("client_id", subject)], "test"));

    private DraftSnapshot SeedDraft(string amountText = "3400.00")
    {
        var document = FakeBankApiClient.Document(555, amountText,
            ("COMMON_COLUMNS_CUSTOMER_ACCOUNT", "BY02BPSB30121962750139330010"),
            ("COMMON_COLUMNS_CONTRAGENT_ACCOUNT", "BY00BPSB30121962750139330099"),
            ("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "100000111"),
            ("COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "933"),
            ("PAYMENT_PURPOSE", "Оплата по счёту"));
        _fake.Documents.Add(document);

        var draft = new DraftSnapshot(
            555, 2000000020, "s1", document.Attributes.ToDictionary(a => a.EnumName, a => a.Value), "READY");
        _store.Put(draft);
        return draft;
    }

    private async Task<ConfirmationToken> Issue() =>
        await _service.IssueAsync(SeedDraft(), FakeBankApiClient.Context());

    [Fact]
    public async Task Approve_signs_once()
    {
        var token = await Issue();

        var outcome = await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        Assert.Equal("SIGNED", outcome.Status);
        Assert.Equal(1, _fake.SignCalls);
    }

    [Fact]
    public async Task Second_approve_is_already_processed()
    {
        var token = await Issue();
        await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        var second = await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        Assert.Equal("ALREADY_PROCESSED", second.Status);
        Assert.Equal(1, _fake.SignCalls);
    }

    [Fact]
    public async Task Concurrent_approve_signs_once()
    {
        var token = await Issue();

        var results = await Task.WhenAll(
            _service.DecideAsync(token.Id, "approve", User("2000000020")),
            _service.DecideAsync(token.Id, "approve", User("2000000020")));

        Assert.Equal(1, _fake.SignCalls);
        Assert.Single(results, r => r.Status == "SIGNED");
        Assert.Single(results, r => r.Status == "ALREADY_PROCESSED");
    }

    [Fact]
    public async Task Decline_does_not_sign()
    {
        var token = await Issue();
        var outcome = await _service.DecideAsync(token.Id, "decline", User("2000000020"));

        Assert.Equal("DECLINED", outcome.Status);
        Assert.Equal(0, _fake.SignCalls);
    }

    [Fact]
    public async Task Expired_rejected()
    {
        var token = await Issue();
        _clock.Now = _clock.Now.AddMinutes(6);

        var outcome = await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        Assert.Equal("EXPIRED", outcome.Status);
        Assert.Equal(0, _fake.SignCalls);
    }

    [Fact]
    public async Task Tampered_amount_rejected()
    {
        var token = await Issue();
        var draft = _store.GetOwned(555, 2000000020, "s1")!;
        var tampered = draft.Attributes.ToDictionary(a => a.Key, a => a.Value);
        tampered["COMMON_COLUMNS_AMOUNT"] = "500.00";
        _store.Update(draft with { Attributes = tampered });

        var outcome = await _service.DecideAsync(token.Id, "approve", User("2000000020"));

        Assert.Equal("HASH_MISMATCH", outcome.Status);
        Assert.Equal(0, _fake.SignCalls);
    }

    [Fact]
    public async Task Foreign_user_rejected()
    {
        var token = await Issue();
        var outcome = await _service.DecideAsync(token.Id, "approve", User("2000000030"));

        Assert.Equal("FORBIDDEN", outcome.Status);
        Assert.Equal(0, _fake.SignCalls);
    }

    [Fact]
    public async Task Unknown_token_is_not_found()
    {
        var outcome = await _service.DecideAsync("missing", "approve", User("2000000020"));
        Assert.Equal("NOT_FOUND", outcome.Status);
    }

    [Fact]
    public void Hash_is_stable_and_requisite_sensitive()
    {
        var draft = new DraftSnapshot(1, 20, "s1", new Dictionary<string, string?>
        {
            ["COMMON_COLUMNS_AMOUNT"] = "100.00",
            ["COMMON_COLUMNS_CONTRAGENT_ACCOUNT"] = "BY00"
        }, "READY");

        var same = draft with { Attributes = new Dictionary<string, string?>(draft.Attributes) };
        var changed = draft with { Attributes = new Dictionary<string, string?>
        {
            ["COMMON_COLUMNS_AMOUNT"] = "101.00",
            ["COMMON_COLUMNS_CONTRAGENT_ACCOUNT"] = "BY00"
        } };

        Assert.Equal(CanonicalDraft.Hash(draft), CanonicalDraft.Hash(same));
        Assert.NotEqual(CanonicalDraft.Hash(draft), CanonicalDraft.Hash(changed));
    }
}
