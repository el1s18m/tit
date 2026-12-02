using System.Text.Json.Nodes;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Audit;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Drafts;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

/// <summary>Before the human decides, the payment is compared with the debit account's balance: a warning, never a block.</summary>
public sealed class BalanceCheckTests
{
    private const long ClientId = 2000000020;
    private const string Account = "BY02BPSB30121962750139330010";

    private readonly FakeBankApiClient _fake = new();
    private readonly DraftStore _store = new();
    private readonly ConfirmationService _service;

    public BalanceCheckTests()
    {
        var clock = new MutableClock();
        _service = new ConfirmationService(_fake, _store, clock, new GatewayAudit(null, clock));
    }

    private static readonly (string, string?)[] Requisites =
    [
        ("COMMON_COLUMNS_DOC_DATE", "02.12.2026"),
        ("COMMON_COLUMNS_DOC_NUMBER", "2026120"),
        ("COMMON_COLUMNS_CUSTOMER_ACCOUNT", Account),
        ("COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "933"),
        ("PAYMENT_PURPOSE", "Оплата по счёту №15"),
        ("COMMON_COLUMNS_CONTRAGENT", "ООО Бета"),
        ("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "200000102"),
        ("COMMON_COLUMNS_CONTRAGENT_ACCOUNT", "BY02BPSB30121962750118273645"),
        ("COMMON_COLUMNS_CONTRAGENT_BANK_BIC", "BPSBBY2X"),
        ("CONTRAGENT_BANK_NAME", "ОАО 'СБЕР БАНК' Г.МИНСК")
    ];

    private void SeedDraft(long id, string amount)
    {
        var document = FakeBankApiClient.Document(id, amount, Requisites)
            with { Status = new StatusDto(17010, "Готов к подписанию", null, null, null) };
        _fake.Documents.Add(document);
        _store.Put(new DraftSnapshot(id, ClientId, "s1",
            document.Attributes.ToDictionary(a => a.EnumName, a => a.Value), "READY"));
    }

    private void SeedOtherPending(long id, string amount, string account = Account) =>
        _fake.Documents.Add(FakeBankApiClient.Document(id, amount,
                Requisites.Select(r => r.Item1 == "COMMON_COLUMNS_CUSTOMER_ACCOUNT" ? (r.Item1, account) : r).ToArray())
            with { Status = new StatusDto(17010, "Готов к подписанию", null, null, null) });

    private async Task<JsonNode> Check(long draftId = 700)
    {
        var result = await new ConfirmRequestPaymentTool(_service, _store, _fake).InvokeAsync(
            FakeBankApiClient.Context(), FakeBankApiClient.Json($$"""{"draftId":{{draftId}}}"""), default);
        Assert.True(result.Ok, result.Error?.Message);
        Assert.False(string.IsNullOrWhiteSpace(result.Data!["tokenId"]!.GetValue<string>()));
        return result.Data["balanceCheck"]!;
    }

    [Fact]
    public async Task Enough_money_shows_what_remains_after_this_and_other_prepared_payments()
    {
        _fake.Accounts[Account] = (ClientId, 24950m);
        SeedDraft(700, "3400.00");
        SeedOtherPending(701, "2000.00");
        SeedOtherPending(702, "999.00", "BY03BPSB30121692710539330020"); // another account: not counted

        var check = await Check();

        Assert.Equal("ok", check["status"]!.GetValue<string>());
        Assert.Equal("19550.00", check["remaining"]!.GetValue<string>());
        Assert.Equal("24950.00 − 3400.00 − 2000.00 = 19550.00", check["formula"]!.GetValue<string>());
        Assert.Equal(1, check["otherPending"]!["count"]!.GetValue<int>());
        Assert.Contains("останется 19550.00 BYN", check["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Not_enough_money_is_a_warning_and_the_token_is_still_issued()
    {
        _fake.Accounts[Account] = (ClientId, 1000m);
        SeedDraft(700, "3400.00");

        var check = await Check();

        Assert.Equal("insufficient", check["status"]!.GetValue<string>());
        Assert.Contains("не хватает 2400.00 BYN", check["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Enough_for_this_payment_but_not_together_with_other_prepared_ones()
    {
        _fake.Accounts[Account] = (ClientId, 4000m);
        SeedDraft(700, "3400.00");
        SeedOtherPending(701, "2000.00");

        var check = await Check();

        Assert.Equal("tight", check["status"]!.GetValue<string>());
        Assert.Contains("не хватит 1400.00 BYN", check["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Unavailable_balance_does_not_block_the_confirmation()
    {
        SeedDraft(700, "3400.00"); // the fake bank has no balance for this account → 404

        var check = await Check();

        Assert.Equal("unavailable", check["status"]!.GetValue<string>());
        Assert.Contains("проверить не удалось", check["text"]!.GetValue<string>());
    }
}
