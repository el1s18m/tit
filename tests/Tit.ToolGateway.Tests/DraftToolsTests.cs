using Tit.Bank.Contracts;
using Tit.ToolGateway.Drafts;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

public sealed class DraftToolsTests
{
    private readonly FakeBankApiClient _fake = new();
    private readonly DraftStore _store = new();

    private Task<Tit.ToolContracts.ToolResult> Create(string json, long clientId = 2000000020) =>
        new DraftCreateTool(_fake, _store).InvokeAsync(
            FakeBankApiClient.Context(clientId), FakeBankApiClient.Json(json), default);

    [Fact]
    public async Task Create_injects_identity_from_token()
    {
        var result = await Create("{}");

        Assert.True(result.Ok);
        Assert.Equal(2000000020, _fake.LastCreate!.CustomerCreatorId);
        Assert.False(_fake.LastCreate.ClientId == 0);
    }

    [Fact]
    public async Task Create_uses_idempotency_key()
    {
        await Create("{}");
        Assert.False(string.IsNullOrWhiteSpace(_fake.LastIdempotencyKey));
    }

    [Fact]
    public async Task Text_amount_conflicting_with_document_is_surfaced()
    {
        _fake.Documents.Add(FakeBankApiClient.Document(123, "3400.00"));

        var result = await Create("""{"sourceDocumentId":123,"amount":"500.00"}""");

        Assert.False(result.Ok);
        Assert.Equal("AMOUNT_CONFLICT", result.Error!.Code);
        Assert.Contains("3400", result.Error.Message);
        Assert.Contains("500", result.Error.Message);
        Assert.Null(_fake.LastCreate);
    }

    [Fact]
    public async Task Create_from_document_with_matching_amount_copies_requisites()
    {
        _fake.Documents.Add(FakeBankApiClient.Document(123, "3400.00",
            ("COMMON_COLUMNS_CONTRAGENT", "ООО Бета"),
            ("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "100000111")));

        var result = await Create("""{"sourceDocumentId":123,"amount":"3400.00"}""");

        Assert.True(result.Ok);
        Assert.NotNull(_fake.LastCreate);
        Assert.True(_fake.LastPatch!.Count >= 2);
        Assert.Equal("ООО Бета", _fake.LastPatch["COMMON_COLUMNS_CONTRAGENT"]);
        Assert.Equal("3400.00", _fake.LastPatch["COMMON_COLUMNS_AMOUNT"]);
    }

    [Fact]
    public async Task Update_patches_bank_and_returns_snapshot()
    {
        var created = await Create("{}");
        var draftId = created.Data!["draftId"]!.GetValue<long>();

        var result = await new DraftUpdateTool(_fake, _store).InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json("{\"draftId\":" + draftId + ",\"attributes\":{\"COMMON_COLUMNS_AMOUNT\":\"10.00\"}}"),
            default);

        Assert.True(result.Ok);
        Assert.Equal(draftId, _fake.LastPatchedDocumentId);
        Assert.Equal("10.00", _fake.LastPatch!["COMMON_COLUMNS_AMOUNT"]);
    }

    [Fact]
    public async Task Update_foreign_draft_is_rejected()
    {
        var created = await Create("{}", clientId: 2000000020);
        var draftId = created.Data!["draftId"]!.GetValue<long>();

        var result = await new DraftUpdateTool(_fake, _store).InvokeAsync(
            FakeBankApiClient.Context(clientId: 2000000030),
            FakeBankApiClient.Json("{\"draftId\":" + draftId + ",\"attributes\":{\"COMMON_COLUMNS_AMOUNT\":\"10.00\"}}"),
            default);

        Assert.False(result.Ok);
        Assert.Equal("DRAFT_NOT_FOUND", result.Error!.Code);
        Assert.Null(_fake.LastPatchedDocumentId);
    }

    [Fact]
    public async Task Update_draft_from_another_session_is_rejected()
    {
        var created = await Create("{}");
        var draftId = created.Data!["draftId"]!.GetValue<long>();

        var result = await new DraftUpdateTool(_fake, _store).InvokeAsync(
            FakeBankApiClient.Context(sessionId: "s2"),
            FakeBankApiClient.Json("{\"draftId\":" + draftId + ",\"attributes\":{\"COMMON_COLUMNS_AMOUNT\":\"10.00\"}}"),
            default);

        Assert.False(result.Ok);
        Assert.Equal("DRAFT_NOT_FOUND", result.Error!.Code);
        Assert.Null(_fake.LastPatchedDocumentId);
    }

    [Fact]
    public async Task Cancel_is_local_and_does_not_patch_bank()
    {
        var created = await Create("{}");
        var draftId = created.Data!["draftId"]!.GetValue<long>();

        var result = await new DraftCancelTool(_store).InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json($$"""{"draftId":{{draftId}}}"""),
            default);

        Assert.True(result.Ok);
        Assert.Equal("CANCELLED", result.Data!["state"]!.GetValue<string>());
        Assert.Null(_fake.LastPatchedDocumentId);
    }
}
