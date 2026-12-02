using System.Security.Claims;
using System.Text.Json.Nodes;
using Tit.Bank.Contracts;
using Tit.ToolGateway.Audit;
using Tit.ToolGateway.Confirmations;
using Tit.ToolGateway.Drafts;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

/// <summary>
/// ТЗ 3.1 «Безопасность и подтверждение»: подтверждение до отправки, полные реквизиты,
/// «нет»/молчание не отправляют платёж, факт подтверждения — в структурированном журнале.
/// </summary>
public sealed class ConfirmationAuditTests
{
    private const long ClientId = 2000000020;

    private readonly FakeBankApiClient _fake = new();
    private readonly DraftStore _store = new();
    private readonly MutableClock _clock = new();
    private readonly GatewayAudit _audit;
    private readonly ConfirmationService _service;

    public ConfirmationAuditTests()
    {
        _audit = new GatewayAudit(null, _clock);
        _service = new ConfirmationService(_fake, _store, _clock, _audit);
    }

    private static ClaimsPrincipal User(string subject = "2000000020") => new(new ClaimsIdentity(
        [new Claim("sub", subject), new Claim("client_id", subject)], "test"));

    private static readonly (string, string?)[] FullRequisites =
    [
        ("COMMON_COLUMNS_DOC_DATE", "02.12.2026"),
        ("COMMON_COLUMNS_DOC_NUMBER", "2026120"),
        ("COMMON_COLUMNS_CUSTOMER_ACCOUNT", "BY02BPSB30121962750139330010"),
        ("COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "933"),
        ("PAYMENT_PURPOSE", "Оплата по счёту №15"),
        ("COMMON_COLUMNS_CONTRAGENT", "ООО Бета"),
        ("COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER", "200000102"),
        ("COMMON_COLUMNS_CONTRAGENT_ACCOUNT", "BY02BPSB30121962750118273645"),
        ("COMMON_COLUMNS_CONTRAGENT_BANK_BIC", "BPSBBY2X"),
        ("CONTRAGENT_BANK_NAME", "ОАО 'СБЕР БАНК' Г.МИНСК")
    ];

    private DocumentDto SeedDocument(long id = 700, params (string, string?)[] requisites)
    {
        var document = FakeBankApiClient.Document(id, "3400.00", requisites.Length == 0 ? FullRequisites : requisites)
            with { Status = new StatusDto(17010, "Готов к подписанию", null, null, null) };
        _fake.Documents.Add(document);
        _store.Put(new DraftSnapshot(id, ClientId, "s1",
            document.Attributes.ToDictionary(a => a.EnumName, a => a.Value), "READY"));
        return document;
    }

    private async Task<Tit.ToolContracts.ToolResult> RequestPayment(long draftId = 700) =>
        await new ConfirmRequestPaymentTool(_service, _store, _fake).InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json($$"""{"draftId":{{draftId}}}"""),
            default);

    private IReadOnlyList<JsonObject> Events(string action) =>
        _audit.Recent(ClientId, 500).Where(e => e["action"]!.GetValue<string>() == action).ToArray();

    [Fact]
    public async Task Request_records_full_requisites_shown_to_the_person()
    {
        SeedDocument();

        var result = await RequestPayment();

        Assert.True(result.Ok);
        Assert.False(string.IsNullOrWhiteSpace(result.Data!["auditId"]!.GetValue<string>()));
        Assert.Contains("только после явного подтверждения", result.Data["notice"]!.GetValue<string>());

        var requested = Assert.Single(Events("CONFIRMATION_REQUESTED"));
        var requisites = requested["details"]!["requisites"]!;
        Assert.Equal("3400.00", requisites["amount"]!.GetValue<string>());
        Assert.Equal("ООО Бета", requisites["recipient"]!.GetValue<string>());
        Assert.Equal("200000102", requisites["recipientUnp"]!.GetValue<string>());
        Assert.Equal("BY02BPSB30121962750118273645", requisites["recipientAccount"]!.GetValue<string>());
        Assert.Equal("Оплата по счёту №15", requisites["purpose"]!.GetValue<string>());
        Assert.Equal("BY02BPSB30121962750139330010", requisites["debitAccount"]!.GetValue<string>());
        Assert.Equal(0, _fake.SignCalls);
    }

    [Fact]
    public async Task Incomplete_draft_is_not_offered_for_confirmation()
    {
        SeedDocument(701, ("COMMON_COLUMNS_CONTRAGENT", "ООО Бета"));

        var result = await RequestPayment(701);

        Assert.False(result.Ok);
        Assert.Equal("DRAFT_INCOMPLETE", result.Error!.Code);
        Assert.Contains("счёт получателя", result.Error.Message);
        Assert.Empty(Events("CONFIRMATION_REQUESTED"));
    }

    [Fact]
    public async Task Approval_is_logged_before_signing_and_sign_result_is_logged()
    {
        SeedDocument();
        var tokenId = (await RequestPayment()).Data!["tokenId"]!.GetValue<string>();

        var outcome = await _service.DecideAsync(tokenId, "approve", User());

        Assert.Equal("SIGNED", outcome.Status);
        Assert.Equal(1, _fake.SignCalls);

        var approved = Assert.Single(Events("CONFIRMATION_APPROVED"));
        Assert.Equal(outcome.AuditId, approved["eventId"]!.GetValue<string>());
        Assert.Equal("approve", approved["details"]!["decision"]!.GetValue<string>());
        Assert.Equal("2000000020", approved["details"]!["decidedBy"]!.GetValue<string>());

        var signed = Assert.Single(Events("PAYMENT_SIGNED"));
        Assert.Equal(outcome.AuditId, signed["details"]!["confirmationEventId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Decline_is_logged_and_nothing_is_signed()
    {
        SeedDocument();
        var tokenId = (await RequestPayment()).Data!["tokenId"]!.GetValue<string>();

        var outcome = await _service.DecideAsync(tokenId, "decline", User());

        Assert.Equal("DECLINED", outcome.Status);
        Assert.Equal(0, _fake.SignCalls);
        var declined = Assert.Single(Events("CONFIRMATION_DECLINED"));
        Assert.Contains("не отправлен", declined["details"]!["result"]!.GetValue<string>());
        Assert.Empty(Events("PAYMENT_SIGNED"));
    }

    [Fact]
    public async Task Silence_expires_the_token_is_logged_and_never_signs()
    {
        SeedDocument();
        var tokenId = (await RequestPayment()).Data!["tokenId"]!.GetValue<string>();

        _clock.Now = _clock.Now.Add(ConfirmationService.Ttl).AddSeconds(1);
        Assert.Equal(1, _service.ExpireStale());

        Assert.Single(Events("CONFIRMATION_EXPIRED"));
        Assert.Equal("READY", _store.GetOwned(700, ClientId, "s1")!.State);

        var late = await _service.DecideAsync(tokenId, "approve", User());
        Assert.Equal("EXPIRED", late.Status);
        Assert.Equal(0, _fake.SignCalls);
        Assert.Single(Events("CONFIRMATION_EXPIRED"));
    }

    [Fact]
    public async Task Requisites_changed_in_bank_after_showing_are_not_signed()
    {
        SeedDocument();
        var tokenId = (await RequestPayment()).Data!["tokenId"]!.GetValue<string>();

        // Someone edits the amount in the bank document after the person saw the card.
        await _fake.PatchDocumentAsync(ClientId, 700,
            new Dictionary<string, string?> { ["COMMON_COLUMNS_AMOUNT"] = "9999.00" }, null, "t", default);

        var outcome = await _service.DecideAsync(tokenId, "approve", User());

        Assert.Equal("HASH_MISMATCH", outcome.Status);
        Assert.Equal(0, _fake.SignCalls);
        var refused = Assert.Single(Events("CONFIRMATION_REFUSED"));
        Assert.Equal("HASH_MISMATCH", refused["details"]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Repeated_and_foreign_decisions_are_logged_as_refusals()
    {
        SeedDocument();
        var tokenId = (await RequestPayment()).Data!["tokenId"]!.GetValue<string>();

        Assert.Equal("FORBIDDEN", (await _service.DecideAsync(tokenId, "approve", User("2000000030"))).Status);
        Assert.Equal("SIGNED", (await _service.DecideAsync(tokenId, "approve", User())).Status);
        Assert.Equal("ALREADY_PROCESSED", (await _service.DecideAsync(tokenId, "approve", User())).Status);

        Assert.Equal(1, _fake.SignCalls);
        Assert.Equal(2, Events("CONFIRMATION_REFUSED").Count);
    }

    [Fact]
    public async Task Status_tool_reports_who_and_when_decided()
    {
        SeedDocument();
        var tokenId = (await RequestPayment()).Data!["tokenId"]!.GetValue<string>();
        await _service.DecideAsync(tokenId, "approve", User());

        var status = await new ConfirmGetStatusTool(_service, _store, _clock).InvokeAsync(
            FakeBankApiClient.Context(), FakeBankApiClient.Json($$"""{"tokenId":"{{tokenId}}"}"""), default);

        Assert.Equal("SIGNED", status.Data!["status"]!.GetValue<string>());
        Assert.Equal("approve", status.Data["decision"]!.GetValue<string>());
        Assert.NotNull(status.Data["decidedAt"]);
        Assert.NotNull(status.Data["decisionAuditId"]);
    }

    [Fact]
    public void Audit_never_stores_tokens()
    {
        _audit.Write("TEST", ClientId, "s1", new
        {
            accessToken = "secret",
            note = "Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c2lnbmF0dXJlc2ln"
        });

        var line = _audit.Recent(ClientId, 1)[0].ToJsonString();
        Assert.DoesNotContain("secret", line);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", line);
    }

    [Fact]
    public async Task New_draft_does_not_inherit_bank_stamps_of_the_source_document()
    {
        _fake.Documents.Add(FakeBankApiClient.Document(123, "3400.00",
            ("COMMON_COLUMNS_DOC_REFERENCE", "IFT0000020095191"),
            ("COMMON_COLUMNS_DATE_RECEIVED", "10.11.2026 14:22:22"),
            ("COMMON_COLUMNS_DATE_EXECUTION", "10.11.2026 14:24:16"),
            ("COMMON_COLUMNS_DOC_NUMBER", "2026111"),
            ("COMMON_COLUMNS_CONTRAGENT", "ООО Бета")));

        var result = await new DraftCreateTool(_fake, _store).InvokeAsync(
            FakeBankApiClient.Context(), FakeBankApiClient.Json("""{"sourceDocumentId":123}"""), default);

        Assert.True(result.Ok);
        var attributes = result.Data!["attributes"]!.AsObject();
        Assert.False(attributes.ContainsKey("COMMON_COLUMNS_DOC_REFERENCE"));
        Assert.False(attributes.ContainsKey("COMMON_COLUMNS_DATE_RECEIVED"));
        Assert.False(attributes.ContainsKey("COMMON_COLUMNS_DATE_EXECUTION"));
        Assert.NotEqual("2026111", attributes["COMMON_COLUMNS_DOC_NUMBER"]!.GetValue<string>());
        Assert.Equal("ООО Бета", attributes["COMMON_COLUMNS_CONTRAGENT"]!.GetValue<string>());
    }
}
