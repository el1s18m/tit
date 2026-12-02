using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Tests;

public sealed class DocumentAttributesTests
{
    [Fact]
    public void Maps_human_names_to_bank_enums()
    {
        var input = new Dictionary<string, string?>
        {
            ["amount"] = "4200.5",
            ["currency"] = "BYN",
            ["purpose"] = "Оплата по договору",
            ["recipient"] = "ООО Гамма",
            ["unp"] = "100000222",
            ["debitAccount"] = "BY02BPSB30121962750139330010"
        };

        Assert.True(DocumentAttributes.TryNormalize(input, out var normalized, out var error));
        Assert.Null(error);
        Assert.Equal("4200.50", normalized["COMMON_COLUMNS_AMOUNT"]);
        Assert.Equal("BYN", normalized["COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE"]);
        Assert.Equal("Оплата по договору", normalized["PAYMENT_PURPOSE"]);
        Assert.Equal("ООО Гамма", normalized["COMMON_COLUMNS_CONTRAGENT"]);
        Assert.Equal("100000222", normalized["COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"]);
        Assert.Equal("BY02BPSB30121962750139330010", normalized["COMMON_COLUMNS_CUSTOMER_ACCOUNT"]);
    }

    [Fact]
    public void Keeps_canonical_names_untouched()
    {
        var input = new Dictionary<string, string?>
        {
            ["COMMON_COLUMNS_DOC_REFERENCE"] = "REF-1",
            ["COMMON_COLUMNS_AMOUNT"] = "10"
        };

        Assert.True(DocumentAttributes.TryNormalize(input, out var normalized, out _));
        Assert.Equal("REF-1", normalized["COMMON_COLUMNS_DOC_REFERENCE"]);
        Assert.Equal("10.00", normalized["COMMON_COLUMNS_AMOUNT"]);
    }

    [Fact]
    public void Rejects_alias_collision_instead_of_overwriting()
    {
        var input = new Dictionary<string, string?>
        {
            ["amount"] = "10.00",
            ["COMMON_COLUMNS_AMOUNT"] = "20.00"
        };

        Assert.False(DocumentAttributes.TryNormalize(input, out _, out var error));
        Assert.Contains("дважды", error);
    }

    [Fact]
    public void Rejects_unknown_attribute_and_names_the_allowed_ones()
    {
        var input = new Dictionary<string, string?> { ["readOnlyAmount"] = "1.00" };

        Assert.False(DocumentAttributes.TryNormalize(input, out _, out var error));
        Assert.Contains("Неизвестный реквизит", error);
        Assert.Contains("COMMON_COLUMNS_AMOUNT", error);
    }

    [Fact]
    public void Rejects_amount_that_is_not_a_positive_number()
    {
        var input = new Dictionary<string, string?> { ["amount"] = "-5" };

        Assert.False(DocumentAttributes.TryNormalize(input, out _, out var error));
        Assert.Contains("Сумма", error);
    }

    [Fact]
    public async Task Save_tool_creates_a_draft_from_human_attribute_names()
    {
        var fake = new FakeBankApiClient();
        var tool = new Tit.ToolGateway.Tools.DocumentsSaveTool(fake, new Tit.ToolGateway.Drafts.DraftStore());

        var result = await tool.InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json("""{"attributes":{"amount":"4200.00","purpose":"Оплата по договору","recipient":"ООО Гамма"}}"""),
            default);

        Assert.True(result.Ok);
        Assert.Equal("4200.00", fake.LastPatch!["COMMON_COLUMNS_AMOUNT"]);
        Assert.Equal("Оплата по договору", fake.LastPatch["PAYMENT_PURPOSE"]);
        Assert.Equal("ООО Гамма", fake.LastPatch["COMMON_COLUMNS_CONTRAGENT"]);
    }

    [Theory]
    [InlineData("""{"attributes":{"amount":"-5"}}""", "INVALID_AMOUNT")]
    [InlineData("""{"attributes":{"amount":1e100}}""", "INVALID_AMOUNT")]
    [InlineData("""{"attributes":{"amount":{"value":500}}}""", "INVALID_ARGUMENTS")]
    [InlineData("""{"attributes":{"amount":500,"recipientAccount":123}}""", "INVALID_ARGUMENTS")]
    public async Task Save_tool_rejects_malformed_values_before_the_bank(string args, string errorCode)
    {
        var fake = new FakeBankApiClient();
        var tool = new Tit.ToolGateway.Tools.DocumentsSaveTool(fake, new DraftStore());

        var result = await tool.InvokeAsync(FakeBankApiClient.Context(), FakeBankApiClient.Json(args), default);

        Assert.False(result.Ok);
        Assert.Equal(errorCode, result.Error!.Code);
        Assert.Null(fake.LastPatch);
    }

    [Fact]
    public async Task Save_tool_rejects_unknown_attribute_before_the_bank()
    {
        var fake = new FakeBankApiClient();
        var tool = new Tit.ToolGateway.Tools.DocumentsSaveTool(fake, new Tit.ToolGateway.Drafts.DraftStore());

        var result = await tool.InvokeAsync(
            FakeBankApiClient.Context(),
            FakeBankApiClient.Json("""{"attributes":{"amount":"4200.00","readOnlyAmount":"1.00"}}"""),
            default);

        Assert.False(result.Ok);
        Assert.Equal("INVALID_ARGUMENTS", result.Error!.Code);
        Assert.Null(fake.LastPatch);
    }
}
