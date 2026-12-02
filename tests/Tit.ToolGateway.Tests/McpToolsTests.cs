using System.Security.Claims;
using Tit.Bank.Contracts;
using Tit.ToolGateway.Cabinet;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Drafts;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

public sealed class McpToolsTests
{
    private readonly FakeBankApiClient _fake = new();
    private readonly DraftStore _store = new();

    private static DocumentDto Ready(long id = 555) => new(
        id,
        "PAYDOCBY",
        [
            new AttributeDto("COMMON_COLUMNS_AMOUNT", "3400.00"),
            new AttributeDto("COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "933"),
            new AttributeDto("COMMON_COLUMNS_DOC_DATE", "15.10.2026"),
            new AttributeDto("COMMON_COLUMNS_CONTRAGENT", "ООО Бета"),
            new AttributeDto("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "100000111"),
            new AttributeDto("PAYMENT_PURPOSE", "Оплата по счёту № 15")
        ],
        new StatusDto(17010, "Готов к подписанию", null, "Warning", "#F5A623"),
        2000000020,
        null,
        "MOBILE_CLIENT",
        false);

    [Fact]
    public async Task Search_returns_document_views_and_accepts_optional_doc_type()
    {
        _fake.Documents.Add(Ready());

        var tool = new DocumentSearchTool(new CabinetService(_fake));
        var result = await tool.InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json("""{"statusId":17010,"limit":10}"""),
            default);

        Assert.True(result.Ok);
        Assert.Equal(1, result.Data!["count"]!.GetValue<int>());
        var item = result.Data["items"]!.AsArray()[0]!;
        Assert.Equal("3400.00", item["amount"]!.GetValue<string>());
        Assert.Equal("BYN", item["currency"]!.GetValue<string>());
        Assert.Equal("ООО Бета", item["counterparty"]!["name"]!.GetValue<string>());
        Assert.Equal(100, _fake.LastQuery!.Limit); // the whole page, for the status summary; items are cut to 10
        Assert.Equal(1, result.Data["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task Save_creates_a_draft_owned_by_the_session()
    {
        var tool = new DocumentsSaveTool(_fake, _store);
        var result = await tool.InvokeAsync(
            FakeBankApiClient.Context(sessionId: "session-7"),
            FakeBankApiClient.Json("""{"attributes":{"COMMON_COLUMNS_AMOUNT":"500.00"}}"""),
            default);

        Assert.True(result.Ok);
        var draftId = result.Data!["draftId"]!.GetValue<long>();
        Assert.Equal("500.00", result.Data["document"]!["amount"]!.GetValue<string>());
        Assert.NotNull(_store.GetOwned(draftId, 2000000020, "session-7"));
    }

    [Fact]
    public async Task Save_updates_an_existing_draft()
    {
        _store.Put(new DraftSnapshot(77, 2000000020, "s1",
            new Dictionary<string, string?> { ["COMMON_COLUMNS_AMOUNT"] = "1.00" }, "DRAFT"));
        _fake.Documents.Add(Ready(77));

        var tool = new DocumentsSaveTool(_fake, _store);
        var result = await tool.InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json("""{"draftId":77,"attributes":{"COMMON_COLUMNS_AMOUNT":"900.00"}}"""),
            default);

        Assert.True(result.Ok);
        Assert.Equal(77, _fake.LastPatchedDocumentId);
        Assert.Equal("900.00", _fake.LastPatch!["COMMON_COLUMNS_AMOUNT"]);
    }

    [Fact]
    public async Task Set_favorite_toggles_the_flag()
    {
        _fake.Documents.Add(Ready());

        var tool = new DocumentsSetFavoriteTool(_fake);
        var result = await tool.InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json("""{"documentId":555,"isFavorite":true}"""),
            default);

        Assert.True(result.Ok);
        Assert.True(_fake.LastPatchIsFavorite);
        Assert.True(result.Data!["isFavorite"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Get_status_reads_draft_state_not_only_used()
    {
        var clock = new MutableClock();
        var service = new ConfirmationService(_fake, _store, clock);
        var ctx = FakeBankApiClient.Context();

        _store.Put(new DraftSnapshot(90, 2000000020, "s1",
            new Dictionary<string, string?> { ["COMMON_COLUMNS_AMOUNT"] = "10.00" }, "READY"));
        var token = await service.IssueAsync(_store.GetOwned(90, 2000000020, "s1")!, ctx);

        var tool = new ConfirmGetStatusTool(service, _store, clock);
        var pending = await tool.InvokeAsync(ctx,
            FakeBankApiClient.Json($$"""{"tokenId":"{{token.Id}}"}"""), default);
        Assert.Equal("PENDING", pending.Data!["status"]!.GetValue<string>());

        _store.Update(_store.GetOwned(90, 2000000020, "s1")! with { State = "SIGNED" });
        var signed = await tool.InvokeAsync(ctx,
            FakeBankApiClient.Json($$"""{"tokenId":"{{token.Id}}"}"""), default);
        Assert.Equal("SIGNED", signed.Data!["status"]!.GetValue<string>());

        _store.Update(_store.GetOwned(90, 2000000020, "s1")! with { State = "DECLINED" });
        var declined = await tool.InvokeAsync(ctx,
            FakeBankApiClient.Json($$"""{"tokenId":"{{token.Id}}"}"""), default);
        Assert.Equal("DECLINED", declined.Data!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Get_status_reports_expired_and_unknown()
    {
        var clock = new MutableClock();
        var service = new ConfirmationService(_fake, _store, clock);
        var ctx = FakeBankApiClient.Context();

        _store.Put(new DraftSnapshot(91, 2000000020, "s1",
            new Dictionary<string, string?> { ["COMMON_COLUMNS_AMOUNT"] = "10.00" }, "AWAIT_CONFIRM"));
        var token = await service.IssueAsync(_store.GetOwned(91, 2000000020, "s1")!, ctx);
        var tool = new ConfirmGetStatusTool(service, _store, clock);

        _store.Update(_store.GetOwned(91, 2000000020, "s1")! with { State = "AWAIT_RECONCILE" });
        var unknown = await tool.InvokeAsync(ctx,
            FakeBankApiClient.Json($$"""{"tokenId":"{{token.Id}}"}"""), default);
        Assert.Equal("UNKNOWN", unknown.Data!["status"]!.GetValue<string>());

        clock.Now = clock.Now.Add(ConfirmationService.Ttl).AddSeconds(1);
        var expired = await tool.InvokeAsync(ctx,
            FakeBankApiClient.Json($$"""{"tokenId":"{{token.Id}}"}"""), default);
        Assert.Equal("EXPIRED", expired.Data!["status"]!.GetValue<string>());
    }
}
